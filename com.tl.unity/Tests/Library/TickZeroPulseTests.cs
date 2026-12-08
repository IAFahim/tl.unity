using System;
using System.Collections.Generic;
using NUnit.Framework;
using Tl.Gen.Tlb;
using Tl.Generated;
using TlUnityGenerated;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Tl.Unity.Library.Tests
{
    public sealed unsafe class TickZeroPulseTests
    {
        const ushort Predecessor = 1, Source = 2, Witness = 3;

        [TestCase(ClipEvent.Start)]
        [TestCase(ClipEvent.End)]
        [TestCase(ClipEvent.Marker)]
        public void FiniteBackwardExitKeepsOnlyTheDeliveredPulse(ClipEvent trigger)
        {
            using var game = new Trial(trigger);
            game.Start(Source);
            game.Step();
            game.AssertSlot(0, Source, 0);
            game.AssertEffects(3, 1);

            game.Step(false);
            game.AssertSlot(0, 0, 0);
            game.AssertEffects(3, 1);
        }

        [Test]
        public void BackwardWrapKeepsThePulseFromTickZero()
        {
            using var game = new Trial(loops: true);
            game.Start(Source);
            game.Step();
            game.AssertSlot(0, Source, 0);
            game.AssertEffects(3, 1);

            game.Step(false);
            game.AssertSlot(0, Source, 3);
            game.AssertEffects(3, 1);
        }

        [Test]
        public void BackwardNextReturnKeepsTheSuccessorsTickZeroPulse()
        {
            using var game = new Trial(next: true);
            game.Start(Predecessor);
            game.Step();
            game.AssertSlot(0, Predecessor, 0);
            game.Step();
            game.AssertSlot(0, Predecessor, 1);
            game.AssertEffects(0, 0);
            game.Step();
            game.AssertSlot(0, Source, 0);
            game.AssertEffects(3, 1);

            game.Step(false);
            game.AssertSlot(0, Predecessor, 1);
            game.AssertEffects(3, 1);
        }

        [Test]
        public void ReverseBeforeFirstAdvanceParksWithThePulseStillApplied()
        {
            using var game = new Trial();
            game.Start(Source);
            game.Step();
            game.AssertSlot(0, Source, 0);
            game.AssertEffects(3, 1);

            game.Reverse(Source);
            game.Step();
            game.AssertSlot(0, Source, 0);
            Assert.IsTrue(PlaybackRules.IsParked(game.Slot(0).Flags));
            game.AssertEffects(3, 1);
        }

        [Test]
        public void BackwardExitFreesOnlyTheKeyedCopyAtZeroAndItsSlotCanBeReused()
        {
            using var game = new Trial();
            game.Start(Source, 42);
            game.Step();
            game.AssertSlot(0, Source, 0, 42);
            game.AssertEffects(3, 1);
            game.Step();
            game.Start(Source, 7);
            game.Step();
            game.AssertSlot(0, Source, 2, 42);
            game.AssertSlot(1, Source, 0, 7);
            game.AssertEffects(6, 2);

            game.Step(false);
            game.AssertSlot(0, Source, 1, 42);
            game.AssertSlot(1, 0, 0);
            game.AssertEffects(6, 2);

            game.Start(Source, 9);
            game.Step();
            game.AssertSlot(0, Source, 2, 42);
            game.AssertSlot(1, Source, 0, 9);
            game.AssertEffects(9, 3);
        }

        public enum Edit { FullPublish, SwapSource, SwapWitness, ReplaceMarker, RemoveMarker, RebindParameter, RemoveSecondKind }

        [TestCase(Edit.FullPublish, false)]
        [TestCase(Edit.FullPublish, true)]
        [TestCase(Edit.SwapSource, false)]
        [TestCase(Edit.SwapSource, true)]
        [TestCase(Edit.SwapWitness, false)]
        [TestCase(Edit.SwapWitness, true)]
        [TestCase(Edit.ReplaceMarker, false)]
        [TestCase(Edit.ReplaceMarker, true)]
        [TestCase(Edit.RemoveMarker, false)]
        [TestCase(Edit.RemoveMarker, true)]
        [TestCase(Edit.RebindParameter, false)]
        [TestCase(Edit.RebindParameter, true)]
        [TestCase(Edit.RemoveSecondKind, false)]
        [TestCase(Edit.RemoveSecondKind, true)]
        public void BackwardExitKeepsEffectsAfterSourceOrReachChanges(Edit edit, bool secondDisabled)
        {
            var trigger = edit is Edit.ReplaceMarker or Edit.RemoveMarker ? ClipEvent.Marker : ClipEvent.Start;
            var reenters = edit is Edit.FullPublish or Edit.SwapSource or Edit.ReplaceMarker or Edit.RemoveMarker or Edit.RemoveSecondKind;
            var expectedSecondary = secondDisabled ? 0 : 3;
            var expectedSecondaryCalls = secondDisabled ? 0 : 1;
            using var game = new Trial(trigger, second: true, bound: edit == Edit.RebindParameter);
            if (secondDisabled) game.EnableSecond(false);
            game.Start(Source);
            game.Step();
            game.AssertSlot(0, Source, 0);
            game.AssertEffects(3, 1, expectedSecondary, expectedSecondaryCalls);

            if (secondDisabled && edit == Edit.RemoveSecondKind) game.EnableSecond(true);
            game.Change(edit);
            if (secondDisabled && edit != Edit.RemoveSecondKind) game.EnableSecond(true);
            game.AssertSlot(0, Source, 0);
            Assert.AreEqual(reenters, (game.Slot(0).Flags & PlaybackFlags.ReenterPending) != 0);

            game.Step(false);
            if (reenters)
            {
                game.AssertSlot(0, Source, 0);
                Assert.AreEqual(PlaybackFlags.ReenterPending | PlaybackFlags.Began, game.Slot(0).Flags);
                game.AssertEffects(3, 1, expectedSecondary, expectedSecondaryCalls);
                game.Step(false);
            }
            game.AssertSlot(0, 0, 0);
            game.AssertEffects(3, 1, expectedSecondary, expectedSecondaryCalls);

            if (edit == Edit.RebindParameter)
            {
                game.Start(Source);
                game.Step();
                game.AssertSlot(0, Source, 0);
                game.AssertEffects(8, 2, secondDisabled ? 3 : 6, secondDisabled ? 1 : 2);
            }
        }

        sealed class Trial : IDisposable
        {
            readonly World _world = new World("Tick zero pulses");
            readonly EntityManager _entities;
            readonly Entity _row;
            readonly Entity _published;
            readonly SystemHandle _reach, _tick, _apply;
            readonly NativeArray<int> _feeds = new NativeArray<int>(2, Allocator.Persistent);
            readonly ParamTable _params = new ParamTable(1, 1, 1);
            readonly LibrarySettings _settings = LibrarySettings.Default;
            readonly BakeKinds _catalog = LibraryBake.Kinds(new[] { typeof(PrimaryPulseKind).Assembly });
            TypedTimeline _source, _witness;
            readonly TypedTimeline _predecessor;
            TlLibrary _library;

            public Trial(ClipEvent trigger = ClipEvent.Start, bool loops = false, bool next = false, bool second = false, bool bound = false)
            {
                _entities = _world.EntityManager;
                _predecessor = new TypedTimeline { Name = "predecessor", Duration = 2, Next = next ? "source" : null };
                _source = PulseTimeline(trigger, loops, second);
                _witness = WitnessTimeline(4);
                if (bound) _settings.Params = new[] { new LibraryParamDecl { Name = "delta", Type = ParamType.Int } };
                _library = new TlLibrary(_settings);
                Add(_library, bound, _predecessor, _source, _witness);
                Assert.AreEqual(next ? Source : 0, _library.Component.View.Timelines[Predecessor - 1].Next);
                _published = _library.Publish(_entities);
                _reach = _world.CreateSystem<TlKindReachSystem>();
                _tick = _world.CreateSystem<TimelineKindTickSystem>();
                _apply = _world.CreateSystem<TlKindSystem<TlAuto_Tl_Unity_Library_Tests_Jobs>>();

                var types = new List<ComponentType>
                {
                    typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying),
                    typeof(PrimaryPulseColumn), typeof(SecondaryPulseColumn), typeof(PulseCallProbe),
                };
                types.AddRange(PrimaryPulseKindKind.Types);
                types.AddRange(SecondaryPulseKindKind.Types);
                _row = _entities.CreateEntity(types.ToArray());
                _entities.SetComponentEnabled<TimelinePlaying>(_row, false);
                PrimaryPulseKindKind.Init(_entities, _row);
                SecondaryPulseKindKind.Init(_entities, _row);
                _entities.SetComponentData(_row, new PulseCallProbe { Calls = (nint)_feeds.GetUnsafePtr() });
                if (bound)
                {
                    _params.SetLayout(0, _params.AddLayout(new ushort[] { 0 }));
                    _params.ValuesOf(0)[0] = 3;
                    _entities.AddComponentData(_row, new TimelineParamRow { Value = 0 });
                    var paramHolder = _entities.CreateEntity();
                    _entities.AddComponentData(paramHolder, TimelineParams.For(_library.Component.Kinds, _params.Rows));
                }
            }

            public void Start(ushort timeline, uint key = 0)
                => _entities.GetBuffer<TimelineRequest>(_row).Add(TimelineRequest.Start(0, timeline, 0, key));

            public void Reverse(ushort timeline)
                => _entities.GetBuffer<TimelineRequest>(_row).Add(TimelineRequest.Reverse(0, timeline, true));

            public global::Tl.Playback Slot(int index)
            {
                var slots = stackalloc global::Tl.Playback[2];
                return TimelineTicks.Read(_entities, _row, slots, index + 1) > index ? slots[index] : default;
            }

            public void AssertSlot(int index, ushort timeline, ushort tick, uint key = 0)
            {
                var slot = Slot(index);
                uint actualKey = 0;
                if (_entities.HasComponent<PlaybackSideState>(_row))
                    foreach (var side in _entities.GetBuffer<PlaybackSideState>(_row, true))
                        if (side.Slot == index) actualKey = side.InstanceKey;
                Assert.AreEqual((timeline, tick, key), (slot.Timeline, slot.Tick, actualKey));
            }

            public void Step(bool forward = true)
            {
                _entities.SetComponentData(_published, new TimelineStep { Forward = forward });
                _reach.Update(_world.Unmanaged);
                _tick.Update(_world.Unmanaged);
                _apply.Update(_world.Unmanaged);
                _entities.CompleteAllTrackedJobs();
            }

            public void AssertEffects(int primary, int primaryCalls, int secondary = 0, int secondaryCalls = 0)
            {
                var first = _entities.GetComponentData<PrimaryPulseColumn>(_row);
                var second = _entities.GetComponentData<SecondaryPulseColumn>(_row);
                Assert.AreEqual((primary, primaryCalls, primaryCalls), (first.Value, _feeds[0], first.ApplyCalls));
                Assert.AreEqual((secondary, secondaryCalls, secondaryCalls), (second.Value, _feeds[1], second.ApplyCalls));
            }

            public void EnableSecond(bool enabled) => _entities.SetComponentEnabled<SecondaryPulseKindEnabled>(_row, enabled);

            public void Change(Edit edit)
            {
                if (edit == Edit.RebindParameter)
                {
                    _params.ValuesOf(0)[0] = 5;
                    return;
                }
                if (edit is Edit.FullPublish or Edit.SwapWitness) _witness = WitnessTimeline(5);
                if (edit != Edit.SwapWitness)
                {
                    ClipEvent? trigger = edit switch
                    {
                        Edit.ReplaceMarker => ClipEvent.Marker,
                        Edit.RemoveMarker => null,
                        _ => ClipEvent.Start,
                    };
                    var removeSecond = edit == Edit.RemoveSecondKind;
                    _source = PulseTimeline(trigger, second: !removeSecond, amount: removeSecond ? 3 : 5);
                }

                if (edit is Edit.SwapSource or Edit.SwapWitness or Edit.ReplaceMarker)
                {
                    var swapped = edit == Edit.SwapWitness ? Witness : Source;
                    _entities.AddComponent<Disabled>(_row);
                    Add(_library, false, swapped == Witness ? _witness : _source);
                    CollectionAssert.AreEqual(new[] { swapped }, _library.Swapped);
                    _library.Publish(_entities, _published, _library.Swapped);
                    Assert.IsTrue(_entities.HasComponent<Disabled>(_row));
                    AssertSlot(0, Source, 0);
                    Assert.AreEqual(swapped == Source, (Slot(0).Flags & PlaybackFlags.ReenterPending) != 0);
                    _entities.RemoveComponent<Disabled>(_row);
                    return;
                }

                var previous = _library;
                _library = new TlLibrary(_settings);
                if (edit == Edit.RemoveSecondKind)
                    foreach (var type in SecondaryPulseKindKind.Types) _entities.RemoveComponent(_row, type);
                Add(_library, false, _predecessor, _source, _witness);
                _library.Publish(_entities);
                previous.Dispose();
                if (edit == Edit.RemoveSecondKind)
                {
                    var kinds = _library.Component.View.Kinds;
                    var kind = kinds.IndexOf(typeof(SecondaryPulseKind).FullName);
                    Assert.AreEqual(0ul, kinds.Timelines[Source - 1].KindMask & (1ul << kind));
                    Assert.IsFalse(_entities.HasComponent<SecondaryPulseKindEnabled>(_row));
                }
            }

            void Add(TlLibrary library, bool bound, params TypedTimeline[] timelines)
            {
                var errors = new List<string>();
                var blobs = new List<BlobAssetReference<TlTimelineBlob>>();
                try
                {
                    foreach (var timeline in timelines) blobs.Add(Blob(timeline, bound && timeline.Name == "source"));
                    Assert.IsTrue(library.Add(blobs, errors), string.Join("\n", errors));
                    Assert.IsEmpty(errors);
                }
                finally
                {
                    foreach (var blob in blobs) blob.Dispose();
                }
            }

            BlobAssetReference<TlTimelineBlob> Blob(TypedTimeline timeline, bool bound)
            {
                var next = timeline.Next == null ? Array.Empty<string>() : new[] { timeline.Next };
                var manifest = LibraryBake.Manifest(next, Array.Empty<string>(), 60);
                var tlb = LibraryBake.BakeTyped(timeline, manifest);
                return TlTimelineBlobs.Create(KindGameBlobs.AssetOf(timeline.Name), 60, timeline.Name, tlb,
                    LibraryBake.KindPayload(timeline.Name, tlb, _catalog),
                    timeline.Next == null ? null : new[] { KindGameBlobs.AssetOf(timeline.Next) }, null,
                    bound ? new[] { new TlTimelineParam { Name = "delta", Type = ParamType.Int, Width = 4 } } : null);
            }

            static TypedTimeline WitnessTimeline(uint duration) => new TypedTimeline { Name = "witness", Duration = duration };

            static TypedTimeline PulseTimeline(ClipEvent? trigger, bool loops = false, bool second = false, int amount = 3)
            {
                var timeline = new TypedTimeline { Name = "source", Duration = 4, Loops = loops };
                if (trigger == ClipEvent.Marker)
                    timeline.Markers.Add(new TypedMarker { Type = typeof(CountedPulseMarker), Tick = 0, Data = BitConverter.GetBytes(amount) });
                if (trigger == ClipEvent.Start)
                    AddClip<CountedStartTrack, CountedStartClip>(timeline, amount);
                if (trigger == ClipEvent.End)
                    AddClip<CountedEndTrack, CountedEndClip>(timeline, amount);
                if (second) AddClip<CountedSecondTrack, CountedSecondClip>(timeline, 3);
                return timeline;
            }

            static void AddClip<TTrack, TClip>(TypedTimeline timeline, int amount)
            {
                var track = new TypedTrack { Type = typeof(TTrack) };
                track.Clips.Add(new TypedClip { Type = typeof(TClip), Start = 0, End = 1, Data = BitConverter.GetBytes(amount) });
                timeline.Tracks.Add(track);
            }

            public void Dispose()
            {
                _entities.CompleteAllTrackedJobs();
                _world.Dispose();
                _library.Dispose();
                _params.Dispose();
                _feeds.Dispose();
            }
        }
    }

    [TlState]
    public partial struct PrimaryPulseColumn { public int Value, ApplyCalls; }

    [TlState]
    public partial struct SecondaryPulseColumn { public int Value, ApplyCalls; }

    public unsafe struct PulseCallProbe : IComponentData
    {
        public nint Calls;

        public int Count(int kind, int value)
        {
            ((int*)Calls)[kind]++;
            return value;
        }
    }

    [TlKind(Accepts = KindEntries.Pulses, Mode = KindMode.Each)]
    public struct PrimaryPulseKind
    {
        public static void Apply(in int delta, ref PrimaryPulseColumn column)
        {
            column.Value += delta;
            column.ApplyCalls++;
        }
    }

    [TlKind(Accepts = KindEntries.Pulses, Mode = KindMode.Each)]
    public struct SecondaryPulseKind
    {
        public static void Apply(in int delta, ref SecondaryPulseColumn column)
        {
            column.Value += delta;
            column.ApplyCalls++;
        }
    }

    public struct CountedStartClip { public int Delta; }

    public struct CountedEndClip { public int Delta; }

    public struct CountedSecondClip { public int Delta; }

    public struct CountedPulseMarker { public int Delta; }

    public struct CountedStartTrack : ITrack<CountedStartTrack, CountedStartClip>, IBlend<CountedStartClip>
    {
        public void Blend(in CountedStartClip first, in CountedStartClip second, float factor, out CountedStartClip result) => result = first;

        [Pulse(typeof(PrimaryPulseKind), On = ClipEvent.Start)]
        public static int Feed(in Frame<CountedStartTrack, CountedStartClip> frame, in PulseCallProbe probe) => probe.Count(0, frame.Direction * frame.Clip.Delta);
    }

    public struct CountedEndTrack : ITrack<CountedEndTrack, CountedEndClip>, IBlend<CountedEndClip>
    {
        public void Blend(in CountedEndClip first, in CountedEndClip second, float factor, out CountedEndClip result) => result = first;

        [Pulse(typeof(PrimaryPulseKind), On = ClipEvent.End)]
        public static int Feed(in Frame<CountedEndTrack, CountedEndClip> frame, in PulseCallProbe probe) => probe.Count(0, frame.Direction * frame.Clip.Delta);
    }

    public struct CountedMarkerTrack : IMarker<CountedPulseMarker>
    {
        [Pulse(typeof(PrimaryPulseKind), On = ClipEvent.Marker)]
        public static int Feed(in MarkerFrame<CountedPulseMarker> frame, in PulseCallProbe probe) => probe.Count(0, frame.Direction * frame.Marker.Delta);
    }

    public struct CountedSecondTrack : ITrack<CountedSecondTrack, CountedSecondClip>, IBlend<CountedSecondClip>
    {
        public void Blend(in CountedSecondClip first, in CountedSecondClip second, float factor, out CountedSecondClip result) => result = first;

        [Pulse(typeof(SecondaryPulseKind), On = ClipEvent.Start)]
        public static int Feed(in Frame<CountedSecondTrack, CountedSecondClip> frame, in PulseCallProbe probe) => probe.Count(1, frame.Direction * frame.Clip.Delta);
    }
}
