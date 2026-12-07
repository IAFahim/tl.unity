#if NET
using System.Runtime.Intrinsics.X86;
#endif

using static Tl.PlaybackFlags;
using static Tl.AdvanceResult;

namespace Tl;

public sealed partial class TimelineWorld
{
    internal SystemRegistry? _systems;
    internal ulong _generation;
    bool _glideViewEscaped;

    public unsafe Requests Requests(PlaybackTable players)
    {
        if (players is null) throw new ArgumentNullException(nameof(players));
        return new Requests(players.Consumer, -1, -1);
    }

    public void ApplyRequests(PlaybackTable players, bool forward = true) => ApplyRequests(players, forward, false);

    unsafe void ApplyRequests(PlaybackTable players, bool forward, bool ticking)
    {
        if (players is null) throw new ArgumentNullException(nameof(players));
        if (players.Kinds != null) players.Kinds.Sync();
        else SyncPlaybacks(players);
        var bad = Invalid(players, players.Consumer) ?? Invalid(players, players.Pending);
        if (bad != null)
        {
            RequestQueue.Clear(players.Consumer);
            RequestQueue.Clear(players.Pending);
            throw bad;
        }
        if (ticking) players.Kinds!.Defer();
        Drain(players, players.Consumer, forward);
        Drain(players, players.Pending, forward);
    }

    unsafe Exception? Invalid(PlaybackTable players, RequestQueue* queue)
    {
        for (var i = 0; i < queue->Count; i++)
        {
            ref readonly var record = ref queue->Item(i);
            if ((uint)record.Entity >= (uint)players.EntityCapacity)
                return new ArgumentOutOfRangeException(nameof(record), $"Request names entity {record.Entity} outside the table capacity.");
            if (record.Op == RequestOp.Start && record.Timeline > _view.TimelineCount)
                return new ArgumentException($"Request starts timeline {record.Timeline}; the loaded library holds {_view.TimelineCount}.");
#if TL_CHECKED
            if (record.Op == RequestOp.Start && record.Timeline != 0 && players.Kinds?.Unreachable(record.Entity, record.Timeline) is { } unreachable) return unreachable;
#endif
        }
        return null;
    }

    public unsafe void Tick(PlaybackTable players, bool forward = true, TlWorkers? workers = null)
    {
        if (players is null) throw new ArgumentNullException(nameof(players));
        var kinds = players.Kinds ?? throw new InvalidOperationException("Tick needs a KindStore attached to the PlaybackTable; use Advance for kind-free playback.");
        ClosingList.Clear(players.Closing);
        ApplyRequests(players, forward, true);
        kinds.TickPass(forward, workers);
    }

    public unsafe void Advance(PlaybackTable players, bool forward = true)
    {
        if (players is null) throw new ArgumentNullException(nameof(players));
        if (players.Kinds != null) throw new InvalidOperationException("A PlaybackTable with a KindStore advances through Tick, not Advance.");
        SyncPlaybacks(players);
        var timelines = _view.Timelines;
        ClosingList.Clear(players.Closing);
        if (timelines == null) return;
        var count = _view.TimelineCount;
        if (players.Lazy(!_glideViewEscaped, forward)) { AdvanceLazy(players, timelines, count, forward); players.Judge(); }
        else
            for (var w = 0; w < players.PlayingWords; w++)
                for (var bits = players.PlayingBits[w]; bits != 0; bits &= bits - 1)
                    AdvanceEntity(players, (w << 6) + KindStore.Tz(bits), timelines, count, forward);
    }

    unsafe void AdvanceLazy(PlaybackTable players, LibraryTimeline* timelines, int count, bool forward)
    {
        const int Block = 64;
        var tick = players.Clock + 1;
        var n = players.EntityCapacity;
        var found = stackalloc ulong[Block];
        var hits = stackalloc ulong[Block + PlaybackTable.MaxSlots];
        var held = 0;
        for (var first = 0; first < n; first += Block)
        {
            var due = 0;
            LazyTicks.Scan(players.Next + first, Math.Min(Block, n - first), tick, found, ref due, (ulong)first);
            for (var k = 0; k < due; k++)
            {
                var e = (int)found[k];
                if ((players.PlayingBits[e >> 6] >> e & 1) == 0) continue;
                var from = held;
                players.Next[e] = (ushort)(tick + 1 + LazyTicks.Scan(players.DueOf(e), players.CountOf(e), tick, hits, ref held, (ulong)e << 16));
                if (from == held) hits[held++] = (ulong)e << 16;
#if NET
                else if (Sse.IsSupported) for (var slots = players.SlotsOf(e); from < held; from++) Sse.Prefetch0(slots + (ushort)hits[from]);
#endif
#if TL_CHECKED
                Checked.Visited();
#endif
                if (held < Block) continue;
                Land(players, hits, held, timelines, count, forward, tick);
                held = 0;
            }
        }
        Land(players, hits, held, timelines, count, forward, tick);
        players.Clock = (ushort)tick;
    }

    unsafe void Land(PlaybackTable players, ulong* hits, int held, LibraryTimeline* timelines, int count, bool forward, int tick)
    {
#if !NET
        for (var k = 0; k < held; k++) System.Threading.Volatile.Read(ref players.SlotsOf((int)(hits[k] >> 16))[(ushort)hits[k]].Tick);
#endif
        players.Landed += held;
        for (var k = 0; k < held; k++)
        {
            var entity = (int)(hits[k] >> 16);
            var i = (ushort)hits[k];
            var slots = players.SlotsOf(entity);
            var n = players.CountOf(entity);
            if (i < n && slots[i].Timeline != 0)
            {
                LazyTicks.Shift(slots + i, 1, tick - 1, forward);
                var result = AdvanceSlot(players, entity, i, slots + i, timelines, count, forward);
                if (result == Unknown) { players.Thaw(entity, i); throw Lost(i, entity); }
                if (result == Removed) { slots = players.SlotsOf(entity); n = players.CountOf(entity); }
            }
            if (i < n)
            {
                var due = LazyTicks.Settle(slots + i, timelines, count, tick, forward);
                players.DueOf(entity)[i] = due;
                if ((ushort)(due - tick - 1) < (ushort)(players.Next[entity] - tick - 1)) players.Next[entity] = due;
                if (slots[i].Timeline != 0 && Holds(slots[i].Flags, forward)) continue;
            }
            var at = 0;
            while (at < n && (slots[at].Timeline == 0 || !Holds(slots[at].Flags, forward))) at++;
            if (at == n) players.SetPlaying(entity, false);
        }
    }

    static Exception Lost(int slot, int entity) => new ArgumentException($"Playback slot {slot} of entity {entity} names no timeline in the loaded library.");

    static bool Holds(PlaybackFlags f, bool forward)
        => PlaybackRules.Moves(f, forward) || PlaybackRules.IsParked(f) || (f & (Stopping | ReenterPending)) != 0 || ((f & (Paused | Ended)) != 0 && (f & StartPending) != 0);

    unsafe void AdvanceEntity(PlaybackTable players, int entity, LibraryTimeline* timelines, int count, bool forward)
    {
        var slots = players.SlotsOf(entity);
        var slotsCount = players.CountOf(entity);
        var holds = false;
        for (var i = 0; i < slotsCount; i++)
        {
            if (slots[i].Timeline == 0) continue;
            var result = AdvanceSlot(players, entity, i, slots + i, timelines, count, forward);
            if (result == Removed) { slots = players.SlotsOf(entity); continue; }
            if (result == Unknown) throw Lost(i, entity);
            holds = holds || Holds(slots[i].Flags, forward);
        }
        if (!holds) players.SetPlaying(entity, false);
#if TL_CHECKED
        Checked.Visited();
#endif
    }

    [MethodImpl(KindStore.Inline)]
    static unsafe AdvanceResult AdvanceSlot(PlaybackTable players, int entity, int index, Playback* slot, LibraryTimeline* timelines, int count, bool forward)
    {
        if (slot->Rate != 0 && PlaybackRules.Moves(slot->Flags, forward))
            return AdvanceRated(players, entity, index, slot, timelines, count, forward);
        var result = AdvanceMotion(players, entity, index, ref *slot, timelines, count, forward);
        if (result == Removed) players.RemoveSlot(entity, index);
        return result;
    }

    [MethodImpl(KindStore.Inline)]
    static unsafe AdvanceResult AdvanceMotion(PlaybackTable players, int entity, int index, ref Playback slot, LibraryTimeline* timelines, int count, bool forward)
        => PlaybackRules.TryAdvance(ref slot, timelines, count, forward)
            ? Kept : AdvanceBoundary(players, entity, index, ref slot, timelines, count, forward);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static unsafe AdvanceResult AdvanceBoundary(PlaybackTable players, int entity, int index, ref Playback slot, LibraryTimeline* timelines, int count, bool forward)
    {
        if (!PlaybackRules.NeedsHistory(in slot, timelines, count))
            return PlaybackRules.Result(PlaybackRules.Move(ref slot, timelines, count, forward));
        var history = players.HistoryOf(entity, index);
        var result = PlaybackRules.Result(PlaybackRules.Move(ref slot, timelines, count, forward, &history));
        players.SetHistory(entity, index, history);
        return result;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static unsafe AdvanceResult AdvanceRated(PlaybackTable players, int entity, int index, Playback* slot, LibraryTimeline* timelines, int count, bool forward)
    {
        var crossings = PlaybackRules.Cross(ref *slot);
        var saved = stackalloc Playback[16];
        for (var i = 0; i < crossings; i++)
        {
            var result = AdvanceMotion(players, entity, index, ref *slot, timelines, count, forward);
            if (result == Removed)
            {
                for (var j = 0; j < i; j++) ClosingList.Add(players.Closing, entity, ~index, in saved[j]);
                players.RemoveSlot(entity, index);
            }
            if (result != Kept || (slot->Flags & (Ended | Paused)) != 0) return result;
            saved[i] = *slot;
        }
        return Kept;
    }

    unsafe void Drain(PlaybackTable players, RequestQueue* queue, bool forward)
    {
        var drained = queue->Count;
        RequestQueue.SortStable(queue);
        for (var i = 0; i < queue->Count; i++) ApplyRecord(players, queue->Item(i), forward);
        RequestQueue.Clear(queue);
        RequestQueue.Trim(queue, drained);
    }

    unsafe void SyncPlaybacks(PlaybackTable players)
    {
        if (players.LibraryEpoch == PlaybackEpoch) return;
        players.Thaw();
        if (players.LibraryEpoch != 0 || _generation != 0) RebindPlaybacks(players, null);
        else BindPlaybacks(players);
    }

    internal void BindPlaybacks(PlaybackTable players)
    {
        players.Library = this;
        players.LibraryEpoch = PlaybackEpoch;
    }

    internal unsafe void RebindPlaybacks(PlaybackTable players, KindStore? kinds)
    {
        ReadOnlySpan<ulong> changes = players.Library == this ? _changes : default;
        for (var pass = 0; pass < 2; pass++)
            for (var entity = 0; entity < players.EntityCapacity; entity++)
            {
                var slots = players.SlotsOf(entity);
                var count = players.CountOf(entity);
                for (var slot = 0; slot < count; slot++)
                {
                    ref var playback = ref slots[slot];
                    if (playback.Timeline == 0) continue;
                    if (pass == 0)
                    {
                        if ((playback.Flags & Stopping) != 0) continue;
                        if (playback.Timeline > _view.TimelineCount)
                            throw new ArgumentException($"Playback slot {slot} of entity {entity} names no timeline in the reloaded library.");
                        if (kinds?.Unreachable(entity, playback.Timeline) is { } error) throw error;
                        continue;
                    }
                    var side = (playback.Flags & HasSideState) != 0;
                    if (PlaybackRules.Rebind(ref playback, _view.Timelines, _view.TimelineCount))
                    {
                        if (side)
                        {
                            players.SetKey(entity, slot, 0);
                            var history = players.HistoryOf(entity, slot);
                            history.Rebind(changes, players.LibraryEpoch);
                            players.SetHistory(entity, slot, history);
                        }
                        if (kinds != null) players.SetPlaying(entity, true);
                    }
                    else
                    {
                        if (side) players.ClearSlot(entity, slot);
                        if (kinds != null) continue;
                        players.RemoveSlot(entity, slot);
                        slots = players.SlotsOf(entity);
                        count = players.CountOf(entity);
                    }
                }
            }
        BindPlaybacks(players);
    }

    unsafe void ApplyRecord(PlaybackTable players, in RequestRecord record, bool forward)
    {
        if (record.Op == RequestOp.Start && record.Timeline == 0) return;
        players.Edit(record.Entity);
        try
        {
            if (record.Op == RequestOp.Reset) { players.ResetEntity(record.Entity); return; }
            var slots = new PlaybackTable.Slots(players, record.Entity, forward);
            PlaybackRules.Apply(ref slots, _view.Timelines, _view.TimelineCount, record.Op, record.Timeline, record.At, record.InstanceKey);
            players.SetPlaying(record.Entity, true);
        }
        finally { players.Seal(record.Entity); }
    }
}
