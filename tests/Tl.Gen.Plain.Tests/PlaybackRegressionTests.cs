using Xunit;

namespace Tl.Gen.Plain.Tests;

public sealed unsafe class PlaybackRegressionTests
{
    [Fact]
    public void TerminalSamplesKeepTheirSourceSlotAfterRemoval()
    {
        using var world = LoadKindGame();
        var view = world.View;
        var terminal = world.Find("z_terminal_cues");
        Assert.NotEqual(0, terminal);
        var run = stackalloc Playback[3];
        var crossings = stackalloc KindCrossing[5];
        var history = stackalloc MotionHistory[3];
        new Span<MotionHistory>(history, 3).Clear();
        run[0] = new Playback { Timeline = world.Find("run"), Channel = 1 };
        run[1] = new Playback { Timeline = terminal, Rate = 64 };
        run[2] = new Playback { Timeline = world.Find("whistle"), Rate = 8, Phase = 8 };
        var rows = new SampleRows { Crossings = crossings, History = history };
        var tables = new KindTables { Timelines = view.Timelines, TimelineCount = view.TimelineCount };

        Assert.True(KindRules.TickEntity(in tables, run, 3, ref rows, 0, 1));
        Assert.Equal(0, run[1].Timeline);
        Assert.Equal(5, rows.Count);
        for (var sample = 0; sample < 3; sample++)
        {
            var crossing = crossings[sample];
            Assert.Equal(1, crossing.Slot);
            Assert.Equal(terminal, crossing.Timeline);
            Assert.Equal(sample + 1, crossing.Tick);
        }
        Assert.Equal(1, crossings[3].Slot);
        Assert.Equal(0, crossings[3].Timeline);
        Assert.Equal(2, crossings[4].Slot);
        Assert.Equal(run[2].Timeline, crossings[4].Timeline);
    }

    [Fact]
    public void StartingTheHandedOverTimelineKeepsBothOccupiedChannels()
    {
        using var world = LoadKindGame();
        using var players = new PlaybackTable(1);
        var run = world.Find("run");
        var source = world.Find("z_cross_channel");
        var destination = world.Find("waltz");
        Assert.NotEqual(0, source);
        players.Start(0, run);
        players.Start(0, source);
        world.ApplyRequests(players);
        world.Advance(players);
        world.Advance(players);

        Assert.True(players.Find(0, 2, out var handover));
        Assert.Equal(destination, handover.Timeline);
        Assert.Equal(0, handover.Tick);
        players.Start(0, destination);
        world.ApplyRequests(players);
        Assert.True(players.Find(0, 1, out var incumbent));
        Assert.Equal(run, incumbent.Timeline);
        Assert.True(players.Find(0, 2, out handover));
        Assert.Equal(destination, handover.Timeline);
    }

    static TimelineWorld LoadKindGame()
    {
        using var input = typeof(PlaybackRegressionTests).Assembly.GetManifestResourceStream("KindGame.tlib")!;
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        return new TimelineWorld(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
    }

    struct SampleRows : IKindRows
    {
        public KindCrossing* Crossings;
        public MotionHistory* History;
        public ushort Count;

        public KindEntry* Append(int row, LibraryFeeder* feeder, KindProvenance provenance) => throw new InvalidOperationException();
        public void Purge(int row, byte slot) => throw new InvalidOperationException();
        public KindCrossing* ReserveCrossings(int row, ushort length)
        {
            Assert.Equal(5, length);
            return Crossings;
        }
        public void Sampled(int row, ushort samples) => Count = samples;
        public MotionHistory HistoryOf(int row, int slot) => History[slot];
        public void SetHistory(int row, int slot, in MotionHistory history) => History[slot] = history;
        public void ClearSlot(int row, int slot) => History[slot] = default;
    }
}
