using System.Runtime.CompilerServices;

namespace Tl.Unity
{
    public static unsafe partial class TimelineTicks
    {
        public const ushort Inert = 0x8000;
        public const ushort Mask = 0x7FFF;
        public const int MaxCalm = 0x3FFE;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int SignedClockOffset(ulong word, ushort clock) => (word & global::Tl.SlotWord.ReverseBit) == 0 ? clock : -clock;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ushort Real(global::Tl.Playback* playback, ushort clock)
        {
            var word = *(ulong*)playback;
            if (global::Tl.SlotWord.PlainMask(word) == 0) return playback->Tick;
            return unchecked((ushort)(playback->Tick + SignedClockOffset(word, clock)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Decode(global::Tl.Playback* slot, ushort clock) => slot->Tick = Real(slot, clock);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Encode(global::Tl.Playback* slot, ushort clock)
        {
            var word = *(ulong*)slot;
            if (global::Tl.SlotWord.PlainMask(word) == 0) return;
            slot->Tick = unchecked((ushort)(slot->Tick - SignedClockOffset(word, clock)));
        }

        public static void Decode(global::Tl.Playback* slots, int count, ushort clock)
        {
            for (var i = 0; i < count; i++) Decode(slots + i, clock);
        }

        public static void Encode(global::Tl.Playback* slots, int count, ushort clock)
        {
            for (var i = 0; i < count; i++) Encode(slots + i, clock);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ushort DueAfterCalm(ushort now, int calmSteps) => (ushort)((now + 1 + calmSteps) & Mask);

        public static ushort Due(global::Tl.Playback* slot, in global::Tl.KindTables tables, in global::Tl.KindCalm calm, ulong worldReverse, ushort now)
        {
            var word = *(ulong*)slot;
            if ((word & global::Tl.SlotWord.TimelineMask) == 0 || global::Tl.SlotWord.IsInert(word)) return Inert;
            if (global::Tl.SlotWord.PlainMask(word) == 0) return DueAfterCalm(now, 0);
            var timelineIndex = slot->Timeline - 1;
            int tick = slot->Tick;
            var duration = timelineIndex < tables.TimelineCount ? unchecked((int)tables.Timelines[timelineIndex].Duration) : 0;
            var calmSteps = tick < duration
                ? calm.StepsBeforeEdge(timelineIndex, tick, duration, global::Tl.SlotWord.MovesForward(word, worldReverse))
                : 0;
            return DueAfterCalm(now, calmSteps > MaxCalm ? MaxCalm : calmSteps);
        }
    }

    static unsafe class KindCalmExtensions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int StepsBeforeEdge(this in global::Tl.KindCalm calm, int timelineIndex, int tick, int duration, bool forward)
        {
            var start = calm.Start == null ? -1 : calm.Start[timelineIndex];
            if (start >= 0) return (forward ? calm.Forward : calm.Backward)[start + tick];
            return forward ? duration - 1 - tick : tick;
        }
    }
}
