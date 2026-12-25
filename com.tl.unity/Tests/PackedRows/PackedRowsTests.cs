using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using Tl;
using Tl.Gen.Tlb;
using Tl.Unity;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Playback = Tl.Unity.Playback;

[assembly: TlPackedRows]

namespace PackedRows
{
    [TlState]
    public partial struct Lamp
    {
        public float Light;
        public int Beats;
    }

    [TlClip("PackedRows/Glow")]
    public struct GlowClip
    {
        public float Amount;
    }

    [TlKind(Combine = KindCombine.Sum)]
    public struct GlowKind
    {
        public static void Combine(ref float total, in float next) => total += next;
        public static void Apply(in float total, ref Lamp lamp) => lamp.Light += total;
    }

    [TlKind(Accepts = KindEntries.Pulses, Mode = KindMode.Each)]
    public struct BeatKind
    {
        public static void Apply(in int one, ref Lamp lamp) => lamp.Beats += one;
    }

    public struct GlowTrack : ITlTrack<GlowClip>
    {
        [Feeds(typeof(GlowKind))]
        public static float Evaluate(in TlFrame<GlowClip> frame) => frame.Clip.Amount;

        [Pulse(typeof(BeatKind), On = ClipEvent.Start)]
        public static int Beat(in TlFrame<GlowClip> frame) => 1;
    }

    [TestFixture]
    public unsafe class PackedRowsTests
    {
        const int Rows = 200, Duration = 40, First = 5, FirstEnd = 20, Second = 30;

        static float Amount(int tick) => tick >= First && tick < FirstEnd ? 2.5f : tick >= Second ? 1f : 0f;

        static byte[] Raw<T>(T value) where T : unmanaged
        {
            var bytes = new byte[sizeof(T)];
            fixed (byte* at = bytes) *(T*)at = value;
            return bytes;
        }

        static byte[] Library()
        {
            var names = new List<string> { "gleam", "glow", "halo" };
            var manifest = LibraryBake.Manifest(names, new List<string>(), 60);
            var kinds = LibraryBake.Kinds(new[] { typeof(GlowKind).Assembly });
            var parts = new List<global::Tl.LibraryPart>();
            foreach (var name in names)
            {
                var track = new TypedTrack { Type = typeof(TlNoSettings<GlowClip>) };
                foreach (var (start, end) in new[] { (First, FirstEnd), (Second, Duration) })
                    track.Clips.Add(new TypedClip { Type = typeof(GlowClip), Start = (uint)start, End = (uint)end, Data = Raw(new GlowClip { Amount = Amount(start) }) });
                var tlb = LibraryBake.BakeTyped(new TypedTimeline { Name = name, Duration = Duration, Loops = true, Tracks = { track } }, manifest);
                parts.Add(new global::Tl.LibraryPart { Name = name, Tlb = tlb, Kinds = LibraryBake.KindPayload(name, tlb, kinds) });
            }
            return global::Tl.LibraryAssembler.Assemble(parts, 60, global::Tl.LibrarySettings.Default);
        }

        [Test]
        public void TheGeneratedSystemPacksItsRowsAndKeepsEveryValue()
        {
            using var library = TlLibrary.FromBytes(Library());
            using var world = new World("TlPackedRows");
            var entities = world.EntityManager;
            library.Publish(entities);
            var tick = world.CreateSystem<TimelineKindTickSystem>();
            var apply = world.CreateSystem(typeof(TlKindSystem<>).MakeGenericType(typeof(GlowKind).Assembly.GetType("Tl.Generated.TlAuto_Tl_Unity_PackedRows_Tests_Jobs", true)));
            var types = new List<ComponentType> { typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying), typeof(Lamp) };
            types.AddRange(GlowKindKind.Types);
            types.AddRange(BeatKindKind.Types);
            var rows = new Entity[Rows];
            var light = new float[Rows];
            var beats = new int[Rows];
            for (var e = 0; e < Rows; e++)
            {
                rows[e] = entities.CreateEntity(types.ToArray());
                entities.SetComponentEnabled<TimelinePlaying>(rows[e], false);
                GlowKindKind.Init(entities, rows[e]);
                BeatKindKind.Init(entities, rows[e]);
                for (var k = 0; k <= e % 3; k++)
                    entities.GetBuffer<TimelineRequest>(rows[e]).Add(TimelineRequest.Start(-1, (ushort)(1 + k), (ushort)((e * 7 + k * 11) % Duration)));
            }
            var slots = stackalloc global::Tl.Playback[4];
            int packed = 0, after = 0, moved = 0;
            for (var step = 0; step < 3000 && after < 200; step++)
            {
                tick.Update(world.Unmanaged);
                apply.Update(world.Unmanaged);
                entities.CompleteAllTrackedJobs();
                packed = 0;
                for (var e = 0; e < Rows; e++)
                {
                    var raw = entities.GetBuffer<Playback>(rows[e], true);
                    var stored = (global::Tl.Playback*)raw.GetUnsafeReadOnlyPtr();
                    if (raw.Length != 0 && DenseSlots.IsDense(stored, raw.Length)) packed++;
                    var count = TimelineTicks.Read(entities, rows[e], slots, 4);
                    Assert.AreEqual(1 + e % 3, count);
                    for (var i = 0; i < count; i++)
                    {
                        if (stored[i].Tick != slots[i].Tick) moved++;
                        light[e] += Amount(slots[i].Tick);
                        if (step != 0 && slots[i].Tick is First or Second) beats[e]++;
                    }
                    var lamp = entities.GetComponentData<Lamp>(rows[e]);
                    if (step == 0) beats[e] = lamp.Beats;
                    Assert.AreEqual(light[e], lamp.Light, "step " + step + " row " + e);
                    Assert.AreEqual(beats[e], lamp.Beats, "step " + step + " row " + e);
                }
                if (packed == Rows) after++;
                else Thread.Sleep(1);
            }
            Assert.AreEqual(Rows, packed);
            Assert.Greater(moved, 0);
        }
    }
}
