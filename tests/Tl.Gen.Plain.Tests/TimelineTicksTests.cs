using Tl.Unity;
using Xunit;

namespace Tl.Gen.Plain.Tests;

public sealed unsafe class TimelineTicksTests
{
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(256u)]
    [InlineData(257u)]
    [InlineData(16382u)]
    [InlineData(16383u)]
    [InlineData(16384u)]
    [InlineData(65535u)]
    [InlineData(65536u)]
    [InlineData(2147483647u)]
    [InlineData(2147483648u)]
    [InlineData(uint.MaxValue)]
    public void DueMatchesLegacyAtWrapAndLimits(uint duration)
    {
        var timeline = new LibraryTimeline { Duration = duration };
        var tables = new KindTables { Timelines = &timeline, TimelineCount = 1 };
        ReadOnlySpan<ushort> ticks = [0, 1, 254, 255, 256, 16381, 16382, 16383, 16384, 32767, 32768, 65534, 65535];
        ReadOnlySpan<ushort> nowTicks = [0, 1, 16383, 32766, 32767, 32768, 65534, 65535];
        ReadOnlySpan<PlaybackFlags> directions = [PlaybackFlags.None, PlaybackFlags.Reverse];
        ReadOnlySpan<ulong> worldDirections = [0, SlotWord.ReverseBit];
        foreach (var tick in ticks)
        foreach (var now in nowTicks)
        foreach (var direction in directions)
        foreach (var worldReverse in worldDirections)
        {
            var slot = new Playback { Timeline = 1, Tick = tick, Flags = direction };
            Assert.Equal(LegacyDue(&slot, in tables, default, worldReverse, now),
                TimelineTicks.Due(&slot, in tables, default, worldReverse, now));
        }
    }

    [Fact]
    public void DueMatchesLegacyForMissingPausedEndedAndNonPlainSlots()
    {
        var timeline = new LibraryTimeline { Duration = 120 };
        var tables = new KindTables { Timelines = &timeline, TimelineCount = 1 };
        ReadOnlySpan<ushort> timelineIds = [0, 1, 2, ushort.MaxValue];
        ReadOnlySpan<byte> rates = [0, 16];
        foreach (var timelineId in timelineIds)
        foreach (var rate in rates)
        for (var flags = 0; flags <= byte.MaxValue; flags++)
        {
            var slot = new Playback { Timeline = timelineId, Tick = 25, Flags = (PlaybackFlags)flags, Rate = rate };
            var word = *(ulong*)&slot;
            Assert.Equal(LegacyDue(&slot, in tables, default, 0, 0x7FFF),
                TimelineTicks.Due(&slot, in tables, default, 0, 0x7FFF));
            Assert.Equal(word, *(ulong*)&slot);
        }

        var paused = new Playback { Timeline = 1, Flags = PlaybackFlags.Paused };
        var ended = new Playback { Timeline = 1, Flags = PlaybackFlags.Ended };
        var starting = new Playback { Timeline = 1, Flags = PlaybackFlags.Ended | PlaybackFlags.StartPending };
        Assert.Equal((ushort)0x8000, TimelineTicks.Due(&paused, in tables, default, 0, 0x7FFF));
        Assert.Equal((ushort)0x8000, TimelineTicks.Due(&ended, in tables, default, 0, 0x7FFF));
        Assert.Equal((ushort)0, TimelineTicks.Due(&starting, in tables, default, 0, 0x7FFF));
    }

    [Theory]
    [InlineData(false, false, 255)]
    [InlineData(false, true, 7)]
    [InlineData(true, false, 7)]
    [InlineData(true, true, 255)]
    public void DueMatchesLegacyWithDirectionSpecificCalmRows(bool slotReverse, bool worldReverse, int calmSteps)
    {
        var timelines = stackalloc LibraryTimeline[2];
        timelines[0].Duration = 1000;
        timelines[1].Duration = 1000;
        var tables = new KindTables { Timelines = timelines, TimelineCount = 2 };
        const int calmOffset = 11;
        const ushort tick = 300;
        var forward = stackalloc byte[1011];
        var backward = stackalloc byte[1011];
        forward[calmOffset + tick] = 255;
        forward[calmOffset + tick + 1] = 254;
        backward[calmOffset + tick] = 7;
        backward[calmOffset + tick + 1] = 8;
        var start = stackalloc int[] { -1, calmOffset };
        var calm = new KindCalm { Start = start, Forward = forward, Backward = backward };
        var reverse = SlotWord.WorldReverse(!worldReverse);
        var slot = new Playback { Timeline = 2, Tick = tick, Flags = slotReverse ? PlaybackFlags.Reverse : PlaybackFlags.None };
        const ushort now = 0x7FFF;
        Assert.Equal((ushort)calmSteps, TimelineTicks.Due(&slot, in tables, in calm, reverse, now));
        Assert.Equal(LegacyDue(&slot, in tables, in calm, reverse, now),
            TimelineTicks.Due(&slot, in tables, in calm, reverse, now));

        slot.Tick++;
        Assert.Equal(LegacyDue(&slot, in tables, in calm, reverse, now),
            TimelineTicks.Due(&slot, in tables, in calm, reverse, now));
        slot.Timeline = 1;
        Assert.Equal(LegacyDue(&slot, in tables, in calm, reverse, now),
            TimelineTicks.Due(&slot, in tables, in calm, reverse, now));
    }

    [Fact]
    public void ScalarHorizonAndLazyDeadlineHaveSeparateLimits()
    {
        var timeline = new LibraryTimeline { Duration = 60000 };
        var tables = new KindTables { Timelines = &timeline, TimelineCount = 1 };
        var start = -1;
        var calm = new KindCalm { Start = &start };
        var slot = new Playback { Timeline = 1 };
        Assert.Equal((byte)0, Horizon.OfKindRun(&slot, 1, in tables, default, 0, 1000));
        Assert.Equal((byte)0, Horizon.OfKindRun(&slot, 1, in tables, in calm, 0, 0));
        Assert.Equal((byte)7, Horizon.OfKindRun(&slot, 1, in tables, in calm, 0, 7));
        Assert.Equal((byte)255, Horizon.OfKindRun(&slot, 1, in tables, in calm, 0, 1000));
        Assert.Equal((byte)255, Horizon.OfRun(&slot, 1, &timeline, 1, 0, 1000));
        Assert.Equal((ushort)0x3FFF, TimelineTicks.Due(&slot, in tables, in calm, 0, 0));

        timeline.Duration = 65536;
        Assert.Equal((byte)0, Horizon.OfKindRun(&slot, 1, in tables, in calm, 0, 1000));
        Assert.Equal((ushort)0x3FFF, TimelineTicks.Due(&slot, in tables, in calm, 0, 0));
    }

    [Fact]
    public void RelativeClockMatchesLegacyAcrossUnsignedWrap()
    {
        ReadOnlySpan<ushort> ticksAndClocks = [0, 1, 0x7FFF, 0x8000, 0xFFFE, 0xFFFF];
        ReadOnlySpan<ushort> timelineIds = [0, 1];
        ReadOnlySpan<byte> rates = [0, 16];
        foreach (var tick in ticksAndClocks)
        foreach (var clock in ticksAndClocks)
        foreach (var timeline in timelineIds)
        foreach (var rate in rates)
        for (var flags = 0; flags <= byte.MaxValue; flags++)
        {
            var slot = new Playback { Timeline = timeline, Tick = tick, Channel = 3, Flags = (PlaybackFlags)flags, Rate = rate, Phase = 7 };
            var original = *(ulong*)&slot;
            var expected = slot;
            LegacyEncode(&expected, clock);
            TimelineTicks.Encode(&slot, 1, clock);
            Assert.Equal(*(ulong*)&expected, *(ulong*)&slot);
            Assert.Equal(tick, TimelineTicks.Real(&slot, clock));
            TimelineTicks.Decode(&slot, 1, clock);
            Assert.Equal(original, *(ulong*)&slot);
        }
    }

    [Fact]
    public void WarmClockAndDeadlineAllocateNothing()
    {
        var expected = RunClockAndDeadlines();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var actual = RunClockAndDeadlines();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(expected, actual);
        Assert.Equal(0, allocated);
    }

    static int RunClockAndDeadlines()
    {
        var timeline = new LibraryTimeline { Duration = 60000 };
        var tables = new KindTables { Timelines = &timeline, TimelineCount = 1 };
        var slot = new Playback { Timeline = 1, Tick = 20000, Flags = PlaybackFlags.Reverse };
        var sum = 0;
        for (var tick = 0x7F00; tick < 0x8100; tick++)
        {
            var clock = (ushort)(tick * 2);
            TimelineTicks.Encode(&slot, clock);
            TimelineTicks.Decode(&slot, clock);
            sum += TimelineTicks.Due(&slot, in tables, default, 0, (ushort)tick);
        }
        return sum;
    }

    static ushort LegacyDue(Playback* slot, in KindTables tables, in KindCalm calm, ulong worldReverse, ushort now)
    {
        var word = *(ulong*)slot;
        if ((word & SlotWord.TimelineMask) == 0 || SlotWord.IsInert(word)) return 0x8000;
        if (SlotWord.PlainMask(word) == 0) return (ushort)((now + 1) & 0x7FFF);
        var index = slot->Timeline - 1;
        int tick = slot->Tick;
        var duration = index < tables.TimelineCount ? (int)tables.Timelines[index].Duration : 0;
        var steps = 0;
        if (tick < duration)
        {
            var up = SlotWord.MovesForward(word, worldReverse);
            var at = calm.Start == null ? -1 : calm.Start[index];
            steps = at >= 0 ? (up ? calm.Forward : calm.Backward)[at + tick] : up ? duration - 1 - tick : tick;
            if (steps > 0x3FFE) steps = 0x3FFE;
        }
        return (ushort)((now + 1 + steps) & 0x7FFF);
    }

    static void LegacyEncode(Playback* slot, ushort clock)
    {
        if (SlotWord.PlainMask(*(ulong*)slot) == 0) return;
        slot->Tick = (slot->Flags & PlaybackFlags.Reverse) != 0 ? (ushort)(slot->Tick + clock) : (ushort)(slot->Tick - clock);
    }
}
