using System.ComponentModel;

using PF = Tl.PlaybackFlags;
using static Tl.PlaybackFlags;
using static Tl.PlaybackMotion;
using static Tl.KindStore;

namespace Tl;

public interface IPlaybackSlots
{
    int Length { get; }
    ref Playback this[int index] { get; }
    bool StartsPending { get; }
    bool TryAdd(in Playback playback);
    bool Admit(ushort timeline);
    void Close(int index);
    void Purge(int index);
    MotionHistory HistoryOf(int slot);
    void SetHistory(int slot, in MotionHistory history);
    [EditorBrowsable(EditorBrowsableState.Never)]
    uint InstanceKeyOf(int slot);
    [EditorBrowsable(EditorBrowsableState.Never)]
    void SetInstanceKey(int slot, uint key);
}

public enum AdvanceResult : byte
{
    Kept,
    Removed,
    Unknown,
}
internal enum PlaybackMotion : byte
{
    Stayed,
    Stepped,
    Wrapped,
    Handed,
    Returned,
    Parked,
    Held,
    Removed,
    Unknown,
}


public static unsafe class PlaybackRules
{
    public static bool Rebind(ref Playback slot, LibraryTimeline* timelines, int timelineCount)
    {
        if (slot.Timeline == 0 || (slot.Flags & Stopping) != 0 || (uint)(slot.Timeline - 1) >= (uint)timelineCount || timelines[slot.Timeline - 1].Duration == 0)
        {
            slot = default;
            return false;
        }
        var tl = timelines + (slot.Timeline - 1);
        if (slot.Tick >= tl->Duration) slot.Tick = (ushort)(tl->Loop != 0 ? slot.Tick % tl->Duration : tl->Duration - 1);
        slot.Flags &= ~Began;
        if ((slot.Flags & (StartPending | Ended)) == 0) slot.Flags |= ReenterPending;
        return true;
    }

    public const PlaybackFlags Parked = StartPending | Ended;

    [MethodImpl(Inline)]
    public static bool IsParked(PlaybackFlags flags) => (flags & Parked) == Parked;

    public static bool Resumes(PlaybackFlags flags, bool forward)
        => (flags & (Parked | Paused | Stopping)) == Parked && ((flags & PF.Reverse) != 0) != forward;

    public static bool Unpark(ref Playback slot, bool forward)
    {
        if (!Resumes(slot.Flags, forward)) return false;
        slot.Flags &= ~Ended;
        return true;
    }

    [MethodImpl(Inline)]
    public static bool IsLive(in Playback slot) => slot.Timeline != 0 && (slot.Flags & Stopping) == 0;

    public static void Apply<TSlots>(ref TSlots slots, LibraryTimeline* timelines, int timelineCount, RequestOp op, ushort timeline, ushort at)
        where TSlots : struct, IPlaybackSlots
    {
        Apply(ref slots, timelines, timelineCount, op, timeline, at, 0);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Apply<TSlots>(ref TSlots slots, LibraryTimeline* timelines, int timelineCount, RequestOp op, ushort timeline, ushort at, uint key)
        where TSlots : struct, IPlaybackSlots
    {
        switch (op)
        {
            case RequestOp.Start:
                Start(ref slots, timelines, timelineCount, timeline, at, out _, key);
                return;
            case RequestOp.Stop:
                Stop(ref slots, timeline);
                return;
            case RequestOp.StopInstance:
                for (var i = 0; key != 0 && i < slots.Length; i++)
                    if ((slots[i].Flags & HasSideState) != 0 && slots.InstanceKeyOf(i) == key && IsLive(in slots[i])) { slots.Close(i); break; }
                return;
            case RequestOp.Seek:
            case RequestOp.Reverse:
            case RequestOp.Speed:
                for (var i = 0; i < slots.Length; i++)
                    if (Matches(in slots[i], timeline)) ApplyAt(ref slots, timelines, timelineCount, i, op, at);
                return;
            case RequestOp.StopChannel:
                StopChannel(ref slots, (byte)timeline);
                return;
            case RequestOp.Pause:
            case RequestOp.Resume:
                Pause(ref slots, timeline, op == RequestOp.Pause);
                return;
            case RequestOp.PauseChannel:
            case RequestOp.ResumeChannel:
            case RequestOp.SeekChannel:
            case RequestOp.ReverseChannel:
            case RequestOp.SpeedChannel:
                ApplyAt(ref slots, timelines, timelineCount, FindChannel(ref slots, (byte)timeline), op, at);
                return;
            case RequestOp.Reset:
                for (var i = 0; i < slots.Length; i++)
                {
                    slots.Purge(i);
                    slots.SetHistory(i, default);
                    slots.SetInstanceKey(i, 0);
                    slots[i] = default;
                }
                return;
            default:
                StopAll(ref slots);
                return;
        }
    }

    static void ApplyAt<TSlots>(ref TSlots slots, LibraryTimeline* timelines, int count, int index, RequestOp op, ushort at)
        where TSlots : struct, IPlaybackSlots
    {
        if (op is RequestOp.Seek or RequestOp.SeekChannel) Seek(ref slots, timelines, count, index, at);
        else if (op is RequestOp.Reverse or RequestOp.ReverseChannel) Reverse(ref slots, timelines, count, index, at != 0);
        else if (op is RequestOp.Speed or RequestOp.SpeedChannel) SetSpeed(ref slots, index, at);
        else PauseAt(ref slots, index, op == RequestOp.PauseChannel);
    }

    public static bool Start<TSlots>(ref TSlots slots, LibraryTimeline* timelines, int timelineCount, ushort timeline, ushort at, out bool replaced)
        where TSlots : struct, IPlaybackSlots
        => Start(ref slots, timelines, timelineCount, timeline, at, out replaced, 0);

    internal static bool Start<TSlots>(ref TSlots slots, LibraryTimeline* timelines, int timelineCount, ushort timeline, ushort at, out bool replaced, uint key)
        where TSlots : struct, IPlaybackSlots
    {
        replaced = false;
        if (timeline == 0 || (uint)(timeline - 1) >= (uint)timelineCount) return false;
        var tl = timelines + (timeline - 1);
        var duration = tl->Duration;
        if (duration == 0) return false;
        var tick = Clamp(at, duration, tl->Loop != 0);
        var channel = (byte)tl->Channel;
        if (!slots.Admit(timeline)) return false;
        var closing = FindChannel(ref slots, channel);
        var count = slots.Length;
        var free = count;
        if ((channel | key) == 0)
            for (free = 0; free < count && slots[free].Timeline != 0; free++) { }
        else for (var i = count - 1; i >= 0; i--)
        {
            ref var item = ref slots[i];
            if (item.Timeline == 0) free = i;
            else if (i != closing && IsLive(in item) && (channel != 0 && item.Timeline == timeline ||
                key != 0 && (item.Flags & HasSideState) != 0 && slots.InstanceKeyOf(i) == key)) return false;
        }
        if (closing >= 0)
        {
            if (slots.StartsPending && count >= PlaybackTable.MaxSlots && free == count) return false;
            slots.Close(closing);
            replaced = true;
            count = slots.Length;
            free = 0;
            while (free < count && slots[free].Timeline != 0) free++;
        }
        var playback = new Playback { Timeline = timeline, Tick = tick, Channel = channel, Flags = tick > 0 || slots.StartsPending ? StartPending : None };
        if (free < count) slots[free] = playback;
        else if (!slots.TryAdd(in playback)) return false;
        slots.Purge(free);
        slots.SetHistory(free, default);
        slots.SetInstanceKey(free, key);
        if (key != 0) slots[free].Flags |= HasSideState;
        return true;
    }

    public static bool Stop<TSlots>(ref TSlots slots, ushort timeline) where TSlots : struct, IPlaybackSlots
    {
        var found = false;
        for (var i = 0; i < slots.Length; i++)
            if (Matches(in slots[i], timeline)) { slots.Close(i); found = true; }
        return found;
    }

    public static bool StopChannel<TSlots>(ref TSlots slots, byte channel) where TSlots : struct, IPlaybackSlots
    {
        var index = FindChannel(ref slots, channel);
        if (index >= 0) slots.Close(index);
        return index >= 0;
    }

    public static void StopAll<TSlots>(ref TSlots slots) where TSlots : struct, IPlaybackSlots
    {
        for (var i = 0; i < slots.Length; i++)
            if (IsLive(in slots[i])) slots.Close(i);
    }

    public static int Find<TSlots>(ref TSlots slots, ushort timeline) where TSlots : struct, IPlaybackSlots
    {
        for (var i = 0; i < slots.Length; i++)
            if (Matches(in slots[i], timeline)) return i;
        return -1;
    }

    public static int FindChannel<TSlots>(ref TSlots slots, byte channel) where TSlots : struct, IPlaybackSlots
    {
        if (channel == 0) return -1;
        for (var i = 0; i < slots.Length; i++)
            if (IsLive(in slots[i]) && slots[i].Channel == channel) return i;
        return -1;
    }

    static ushort Clamp(ushort tick, uint duration, bool loop)
        => (ushort)(loop ? tick % duration : Math.Min(tick, duration - 1));

    public static bool Seek<TSlots>(ref TSlots slots, LibraryTimeline* timelines, int timelineCount, int index, ushort at) where TSlots : struct, IPlaybackSlots
    {
        if (index < 0) return false;
        ref var slot = ref slots[index];
        if ((uint)(slot.Timeline - 1) >= (uint)timelineCount) return false;
        var tl = timelines + (slot.Timeline - 1);
        var duration = tl->Duration;
        if (duration == 0) return false;
        var tick = Clamp(at, duration, tl->Loop != 0);
        slots.Purge(index);
        if ((slot.Flags & HasSideState) != 0) slots.SetHistory(index, default);
        if ((slot.Flags & StartPending) != 0)
        {
            slot.Tick = tick;
            slot.Flags &= ~Ended;
            return true;
        }
        slot.Tick = tick;
        slot.Phase = 0;
        slot.Flags = (slot.Flags & (PF.Reverse | Paused | HasSideState)) | ReenterPending;
        return true;
    }

    public static bool Reverse<TSlots>(ref TSlots slots, LibraryTimeline* timelines, int timelineCount, int index, bool reverse) where TSlots : struct, IPlaybackSlots
    {
        if (index < 0) return false;
        ref var slot = ref slots[index];
        var flags = reverse ? slot.Flags | PF.Reverse : slot.Flags & ~PF.Reverse;
        if ((flags & Parked) == Ended && (uint)(slot.Timeline - 1) < (uint)timelineCount && slot.Tick == (reverse ? timelines[slot.Timeline - 1].Duration - 1 : 0))
            flags = (flags & ~Ended) | StartPending;
        slot.Flags = flags;
        return true;
    }

    public static bool SetSpeed<TSlots>(ref TSlots slots, int index, ushort sixteenths) where TSlots : struct, IPlaybackSlots
    {
        if (index < 0) return false;
        ref var slot = ref slots[index];
        slot.Rate = sixteenths == 16 ? (byte)0 : sixteenths > 255 ? (byte)255 : (byte)sixteenths;
        if (slot.Rate == 0) slot.Phase = 0;
        return true;
    }

    [MethodImpl(Inline)]
    public static int Crossings(in Playback slot) => slot.Rate == 0 ? 1 : (slot.Phase + slot.Rate) >> 4;

    [MethodImpl(Inline)]
    public static int Crossed(in Playback slot) => slot.Rate == 0 ? 1 : slot.Rate <= slot.Phase ? 0 : (slot.Rate - slot.Phase + 15) >> 4;

    public static int Rewind(ref Playback slot, int crossed, LibraryTimeline* timelines, int timelineCount, bool forward)
    {
        var index = (uint)(slot.Timeline - 1);
        if (crossed <= 0 || index >= (uint)timelineCount || (slot.Flags & (Ended | Paused | Stopping | StartPending | ReenterPending)) != 0) return 0;
        var tick = slot.Tick + (forward == ((slot.Flags & PF.Reverse) == 0) ? -crossed : crossed);
        if ((uint)tick >= timelines[index].Duration) return 0;
        var from = slot;
        from.Tick = (ushort)tick;
        var walk = from;
        for (var j = 0; j < crossed; j++)
            if (Advance(ref walk, timelines, timelineCount, forward) != AdvanceResult.Kept || (walk.Flags & (Ended | Paused)) != 0) return 0;
        if (walk.Timeline != slot.Timeline || walk.Tick != slot.Tick || walk.Flags != slot.Flags) return 0;
        slot = from;
        return crossed;
    }

    [MethodImpl(Inline)]
    public static int Cross(ref Playback slot)
    {
        if (slot.Rate == 0) return 1;
        var sum = slot.Phase + slot.Rate;
        slot.Phase = (byte)(sum & 15);
        return sum >> 4;
    }

    public static bool Moves(PlaybackFlags flags, bool forward)
        => (flags & (Paused | Stopping)) == 0 && ((flags & Ended) == 0 || Resumes(flags, forward));

    public static bool HistoryBoundary(in Playback slot, LibraryTimeline* timelines, int count)
        => (uint)(slot.Timeline - 1) < (uint)count && (slot.Tick == 0 || slot.Tick + 1u >= timelines[slot.Timeline - 1].Duration);

    public static AdvanceResult Step(ref Playback slot, LibraryTimeline* timelines, int timelineCount, bool forward)
        => Step(ref slot, timelines, timelineCount, forward, (MotionHistory*)null);

    public static AdvanceResult Step(ref Playback slot, LibraryTimeline* timelines, int timelineCount, bool forward, ref MotionHistory history)
    {
        fixed (MotionHistory* state = &history) return Step(ref slot, timelines, timelineCount, forward, state);
    }

    static AdvanceResult Step(ref Playback slot, LibraryTimeline* timelines, int timelineCount, bool forward, MotionHistory* history)
    {
        for (var crossings = Moves(slot.Flags, forward) ? Cross(ref slot) : 1; crossings > 0; crossings--)
        {
            var result = TryAdvance(ref slot, timelines, timelineCount, forward)
                ? AdvanceResult.Kept : Result(Move(ref slot, timelines, timelineCount, forward, history));
            if (result != AdvanceResult.Kept || (slot.Flags & (Ended | Paused)) != 0) return result;
        }
        return AdvanceResult.Kept;
    }

    public static bool PauseAt<TSlots>(ref TSlots slots, int index, bool pause) where TSlots : struct, IPlaybackSlots
    {
        if (index < 0) return false;
        ref var slot = ref slots[index];
        slot.Flags = pause ? slot.Flags | Paused : slot.Flags & ~Paused;
        return true;
    }

    public static bool Pause<TSlots>(ref TSlots slots, ushort timeline, bool pause) where TSlots : struct, IPlaybackSlots
    {
        var found = false;
        for (var i = 0; i < slots.Length; i++)
            if (Matches(in slots[i], timeline)) found |= PauseAt(ref slots, i, pause);
        return found;
    }

    static bool Matches(in Playback slot, ushort timeline) => slot.Timeline == timeline && IsLive(in slot);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static PlaybackMotion Move(ref Playback slot, LibraryTimeline* timelines, int timelineCount, bool forward, MotionHistory* history = null)
    {
        var flags = slot.Flags;
        if ((flags & ReenterPending) != 0)
        {
            slot.Flags = flags & ~(ReenterPending | Began | StartPending);
            return Stayed;
        }
        if (IsParked(flags))
        {
            if (!Unpark(ref slot, forward)) return Stayed;
            flags = slot.Flags;
        }
        if ((flags & (Ended | Paused)) != 0)
        {
            slot.Flags = flags & ~StartPending;
            return Stayed;
        }
        if (timelines == null || slot.Timeline == 0 || slot.Timeline > timelineCount) return Unknown;
        var tl = timelines + (slot.Timeline - 1);
        var duration = tl->Duration;
        if (duration == 0)
        {
            slot.Flags = (flags | Ended) & ~StartPending;
            return Held;
        }
        var motion = Stepped;
        if (((flags & PF.Reverse) != 0) == forward)
        {
            if (slot.Tick == 0)
            {
                if (history != null && history->Return(ref slot, timelines, timelineCount))
                {
                    slot.Flags = flags & ~(Began | StartPending | Ended);
                    return Returned;
                }
                if (history != null && history->AtLimit || (tl->Loop == 0 && forward))
                {
                    slot.Flags = flags | Parked;
                    return PlaybackMotion.Parked;
                }
                if (tl->Loop != 0)
                {
                    if (history != null) history->Wrap(false);
                    slot.Tick = (ushort)(duration - 1);
                    motion = Wrapped;
                }
                else if (tl->Hold != 0)
                {
                    slot.Flags = flags | Ended;
                    motion = Held;
                }
                else return Removed;
            }
            else slot.Tick--;
        }
        else if ((uint)slot.Tick + 1u >= duration)
        {
            if (tl->Loop != 0)
            {
                slot.Tick = 0;
                if (history != null) history->Wrap(true);
                motion = Wrapped;
            }
            else if (tl->Next != 0 && (uint)(tl->Next - 1) < (uint)timelineCount)
            {
                if (history != null) history->Hand(in slot);
                slot.Timeline = tl->Next;
                slot.Tick = 0;
                slot.Flags = flags | StartPending;
                return Handed;
            }
            else if (tl->Hold != 0)
            {
                slot.Tick = (ushort)(duration - 1);
                slot.Flags = flags | Ended;
                motion = Held;
            }
            else return Removed;
        }
        else slot.Tick++;
        slot.Flags &= ~StartPending;
        return motion;
    }

    internal static bool NeedsHistory(in Playback slot, LibraryTimeline* timelines, int count)
        => HistoryBoundary(in slot, timelines, count) && ((slot.Flags & HasSideState) != 0 || timelines[slot.Timeline - 1].Next != 0);

    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(Inline)]
    public static bool TryAdvance(ref Playback slot, LibraryTimeline* timelines, int timelineCount, bool forward)
    {
        var flags = slot.Flags;
        if (!forward || (flags & (PF.Reverse | ReenterPending | Paused | Ended)) != 0) return false;
        var index = (uint)(slot.Timeline - 1);
        if (index >= (uint)timelineCount || slot.Tick + 1u >= timelines[index].Duration) return false;
        slot.Tick++;
        slot.Flags = flags & ~StartPending;
        return true;
    }

    public static AdvanceResult Advance(ref Playback slot, LibraryTimeline* timelines, int timelineCount, bool forward)
        => TryAdvance(ref slot, timelines, timelineCount, forward) ? AdvanceResult.Kept : Result(Move(ref slot, timelines, timelineCount, forward));

    internal static AdvanceResult Result(PlaybackMotion motion)
        => motion == Removed ? AdvanceResult.Removed : motion == Unknown ? AdvanceResult.Unknown : AdvanceResult.Kept;

    public static bool IsPlaying<TSlots>(ref TSlots slots, ushort timeline) where TSlots : struct, IPlaybackSlots
        => Find(ref slots, timeline) >= 0;

    public static bool Find<TSlots>(ref TSlots slots, byte channel, out Playback playback) where TSlots : struct, IPlaybackSlots
    {
        var i = FindChannel(ref slots, channel);
        if (i >= 0) { playback = slots[i]; return true; }
        playback = default;
        return false;
    }
}
