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
        var run = stackalloc Playback[KindRules.MaxSampleSlots];
        run[0] = new Playback { Timeline = world.Find("run"), Channel = 1 };
        run[1] = new Playback { Timeline = terminal, Rate = 64 };
        run[2] = new Playback { Timeline = world.Find("whistle"), Rate = 8, Phase = 8 };
        var rows = new SampleRows { Run = run };
        var tables = new KindTables { Timelines = view.Timelines, TimelineCount = view.TimelineCount };

        Assert.True(KindRules.TickEntity(in tables, run, 3, ref rows, 0, 1));
        Assert.Equal(0, run[1].Timeline);
        Assert.Equal(5, rows.Count);
        for (var sample = 0; sample < 3; sample++)
        {
            var crossing = run[3 + sample];
            Assert.Equal(1, crossing.Channel);
            Assert.Equal(terminal, crossing.Timeline);
            Assert.Equal(sample + 1, crossing.Tick);
        }
        Assert.Equal(1, run[6].Channel);
        Assert.Equal(0, run[6].Timeline);
        Assert.Equal(2, run[7].Channel);
        Assert.Equal(run[2].Timeline, run[7].Timeline);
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
        public Playback* Run;
        public int Count;

        public KindEntry* Append(int row, LibraryFeeder* feeder) => throw new InvalidOperationException();
        public void Purge(int row, byte slot, ushort timeline) => throw new InvalidOperationException();
        public Playback* Reserve(int row, int used, int length) => Run;
        public void Sampled(int row, int samples) => Count = samples;
    }
}
