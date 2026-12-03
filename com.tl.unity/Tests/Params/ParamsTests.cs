using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Tl.Gen.Tlb;
using Tl.Unity;
using Tl.Unity.Editor;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

namespace ParamsGame
{
    [TestFixture]
    public class ParamsTests
    {
        const ushort Weave = 1;
        const int Frames = 70;
        bool _synchronousBefore;

        [SetUp]
        public void CompileBurstFirst()
        {
            _synchronousBefore = Unity.Burst.BurstCompiler.Options.EnableBurstCompileSynchronously;
            Unity.Burst.BurstCompiler.Options.EnableBurstCompileSynchronously = true;
        }

        [TearDown]
        public void RestoreBurst() => Unity.Burst.BurstCompiler.Options.EnableBurstCompileSynchronously = _synchronousBefore;

        [Test]
        public void BurstIsOnSoTheWeaveJobsRunCompiled() => Assert.IsTrue(Unity.Burst.BurstCompiler.IsEnabled, "Burst is off in this editor, so these tests would check managed jobs only");

        struct Values
        {
            public float Speed;
            public float Velocity;
            public int Amount;
        }

        static readonly Values Plain = new Values { Speed = 5f, Velocity = 1f, Amount = 7 };
        static readonly Values Full = new Values { Speed = 9f, Velocity = 2.5f, Amount = 11 };
        static readonly Values WalkOnly = new Values { Speed = 9f, Velocity = 1f, Amount = 7 };

        static unsafe byte[] Raw<T>(T value) where T : unmanaged
        {
            var bytes = new byte[sizeof(T)];
            fixed (byte* at = bytes) *(T*)at = value;
            return bytes;
        }

        static TypedTimeline Timeline(string name, Values values)
        {
            var walk = new TypedTrack { Type = typeof(WalkTrack), Data = Raw(new WalkTrack { Scale = 1f }) };
            walk.Clips.Add(new TypedClip { Type = typeof(WalkClip), Start = 0, End = 12, Data = Raw(new WalkClip { Speed = values.Speed, Priority = 1 }) });
            walk.Clips.Add(new TypedClip { Type = typeof(WalkClip), Start = 14, End = 20, Data = Raw(new WalkClip { Speed = 0.5f, Priority = 1 }) });
            var jump = new TypedTrack { Type = typeof(ArcTrack), Data = Raw(new ArcTrack { Scale = 1f }) };
            jump.Clips.Add(new TypedClip { Type = typeof(ArcClip), Start = 3, End = 15, Data = Raw(new ArcClip { Velocity = values.Velocity }) });
            var hit = new TypedTrack { Type = typeof(HitTrack), Data = Raw(new HitTrack { Scale = 1f }) };
            hit.Clips.Add(new TypedClip { Type = typeof(HitClip), Start = 2, End = 5, Data = Raw(new HitClip { Amount = values.Amount }) });
            var drift = new TypedTrack { Type = typeof(DriftTrack), Data = Raw(new DriftTrack { Scale = 1f }) };
            drift.Clips.Add(new TypedClip { Type = typeof(DriftClip), Start = 1, End = 18, Data = Raw(new DriftClip { Width = 0.75f }) });
            return new TypedTimeline { Name = name, Duration = 20, Loops = true, Tracks = { walk, jump, hit, drift } };
        }

        static byte[] Library(IReadOnlyList<(string name, Values values)> timelines, bool chained)
        {
            var names = new List<string>();
            foreach (var timeline in timelines) names.Add(timeline.name);
            var manifest = LibraryBake.Manifest(names, new List<string>(), 60);
            var kinds = LibraryBake.Kinds(new[] { typeof(Stride).Assembly });
            var parts = new List<global::Tl.LibraryPart>();
            foreach (var (name, values) in timelines)
            {
                var tlb = LibraryBake.BakeTyped(Timeline(name, values), manifest);
                parts.Add(new global::Tl.LibraryPart
                {
                    Name = name,
                    Tlb = tlb,
                    Kinds = LibraryBake.KindPayload(name, tlb, kinds),
                    Params = chained ? new[]
                    {
                        new global::Tl.LibraryParam { Name = "walk_speed", Track = 0, ClipStart = 0, FieldOffset = 0, Width = 4 },
                        new global::Tl.LibraryParam { Name = "lift", Track = 1, ClipStart = 3, FieldOffset = 0, Width = 4 },
                        new global::Tl.LibraryParam { Name = "hit", Track = 2, ClipStart = 2, FieldOffset = 0, Width = 4 },
                    } : null,
                });
            }
            var settings = global::Tl.LibrarySettings.Default;
            if (chained)
                settings.Params = new[]
                {
                    new global::Tl.LibraryParamDecl { Name = "walk_speed", Type = global::Tl.ParamType.Float },
                    new global::Tl.LibraryParamDecl { Name = "lift", Type = global::Tl.ParamType.Float },
                    new global::Tl.LibraryParamDecl { Name = "hit", Type = global::Tl.ParamType.Int },
                };
            return global::Tl.LibraryAssembler.Assemble(parts, 60, settings);
        }

        sealed class Weaved : IDisposable
        {
            public readonly ParamWorld World;
            readonly global::Tl.ParamTable _table;

            public Weaved(bool attach, bool stale = false, bool fused = false, bool dense = false)
            {
                World = new ParamWorld(4, Library(new[] { ("weave", Plain) }, true), fused, dense);
                _table = new global::Tl.ParamTable(3, 3, 4);
                var index = World.Index;
                var speed = (ushort)index.ParamOf("walk_speed");
                var full = _table.AddLayout(new ushort[] { speed, (ushort)index.ParamOf("lift"), (ushort)index.ParamOf("hit") });
                var walk = _table.AddLayout(new ushort[] { speed });
                Write(full, 1, Full);
                Write(walk, 2, WalkOnly);
                for (var row = 0; row < 4; row++)
                {
                    if (row != 0)
                        World.Entities.AddComponentData(World.Rows[row], new TimelineParamRow { Value = row });
                    World.Start(row, Weave);
                }
                if (attach)
                {
                    var stamped = TimelineParams.For(World.Index, _table.Rows);
                    if (stale)
                        stamped.Stamp++;
                    World.Entities.SetComponentData(World.Entities.CreateEntity(typeof(TimelineParams)), stamped);
                }
            }

            unsafe void Write(int layout, int row, Values values)
            {
                _table.SetLayout(row, layout);
                var at = _table.ValuesOf(row);
                at[0] = BitConverter.SingleToInt32Bits(values.Speed);
                if (layout == 1)
                {
                    at[1] = BitConverter.SingleToInt32Bits(values.Velocity);
                    at[2] = values.Amount;
                }
            }

            public void Dispose()
            {
                World.Dispose();
                _table.Dispose();
            }
        }

        static ParamWorld Reference(params Values[] rows)
        {
            var timelines = new List<(string, Values)>();
            for (var i = 0; i < rows.Length; i++) timelines.Add(("row" + i, rows[i]));
            var world = new ParamWorld(rows.Length, Library(timelines, false));
            for (var row = 0; row < rows.Length; row++) world.Start(row, (ushort)(row + 1));
            return world;
        }

        static void Run(ParamWorld weave, ParamWorld reference)
        {
            for (var frame = 0; frame < Frames; frame++)
            {
                var forward = frame < 50 || frame >= 62;
                weave.Step(forward);
                reference.Step(forward);
                for (var row = 0; row < weave.Rows.Length; row++)
                {
                    var a = weave.Motion(row);
                    var b = reference.Motion(row);
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(b.X), BitConverter.SingleToInt32Bits(a.X), "frame " + frame + " row " + row + " Motion.X " + a.X + " vs " + b.X);
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(b.Y), BitConverter.SingleToInt32Bits(a.Y), "frame " + frame + " row " + row + " Motion.Y " + a.Y + " vs " + b.Y);
                    Assert.AreEqual(reference.Health(row), weave.Health(row), "frame " + frame + " row " + row + " Health");
                }
            }
        }

        [Test]
        public void EachEntityPlaysItsOwnParamValuesAndMatchesARebakedLibraryBitForBit()
        {
            using var weave = new Weaved(true);
            using var reference = Reference(Plain, Full, WalkOnly, Plain);
            Run(weave.World, reference);
            Assert.AreNotEqual(reference.Motion(0).X, reference.Motion(1).X, "the rows must differ, or the test proves nothing");
            Assert.AreNotEqual(reference.Health(0), reference.Health(1), "the pulse must differ, or the test proves nothing");
        }

        [Test]
        public void EachEntityPlaysItsOwnParamValuesThroughTheFusedDenseJob()
        {
            using var weave = new Weaved(true, fused: true, dense: true);
            using var reference = Reference(Plain, Full, WalkOnly, Plain);
            Run(weave.World, reference);
        }

        sealed class LateRow : IDisposable
        {
            public readonly ParamWorld World;
            readonly global::Tl.ParamTable _table;

            public unsafe LateRow(bool dense)
            {
                World = new ParamWorld(2, Library(new[] { ("weave", Plain) }, true), true, dense);
                _table = new global::Tl.ParamTable(3, 3, 2);
                var index = World.Index;
                var full = _table.AddLayout(new ushort[] { (ushort)index.ParamOf("walk_speed"), (ushort)index.ParamOf("lift"), (ushort)index.ParamOf("hit") });
                _table.SetLayout(1, full);
                var at = _table.ValuesOf(1);
                at[0] = BitConverter.SingleToInt32Bits(Full.Speed);
                at[1] = BitConverter.SingleToInt32Bits(Full.Velocity);
                at[2] = Full.Amount;
                World.Entities.SetComponentData(World.Entities.CreateEntity(typeof(TimelineParams)), TimelineParams.For(index, _table.Rows));
                for (var row = 0; row < 2; row++) World.Start(row, Weave);
            }

            public void GiveRowOneItsParams() => World.Entities.AddComponentData(World.Rows[1], new TimelineParamRow { Value = 1 });

            public void Dispose()
            {
                World.Dispose();
                _table.Dispose();
            }
        }

        [Test]
        public void AnEntityThatIsDenseWhenItGetsParamsPlaysThemExactly()
        {
            using var dense = new LateRow(true);
            using var plain = new LateRow(false);
            for (var frame = 0; frame < Frames; frame++)
            {
                var forward = frame < 50 || frame >= 62;
                if (frame == 30)
                {
                    Assert.IsTrue(dense.World.IsDense(1), "row 1 must be dense before it gets params, or the test proves nothing");
                    Assert.IsFalse(plain.World.IsDense(1));
                    dense.GiveRowOneItsParams();
                    plain.GiveRowOneItsParams();
                }
                dense.World.Step(forward);
                plain.World.Step(forward);
                if (frame >= 30) Assert.IsFalse(dense.World.IsDense(1), "frame " + frame + ": a row with params went dense");
                for (var row = 0; row < 2; row++)
                {
                    var a = dense.World.Motion(row);
                    var b = plain.World.Motion(row);
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(b.X), BitConverter.SingleToInt32Bits(a.X), "frame " + frame + " row " + row + " Motion.X " + a.X + " vs " + b.X);
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(b.Y), BitConverter.SingleToInt32Bits(a.Y), "frame " + frame + " row " + row + " Motion.Y " + a.Y + " vs " + b.Y);
                    Assert.AreEqual(plain.World.Health(row), dense.World.Health(row), "frame " + frame + " row " + row + " Health");
                }
            }
            Assert.AreNotEqual(dense.World.Motion(0).X, dense.World.Motion(1).X, "row 1 must play its own values, or the test proves nothing");
        }

        [Test]
        public unsafe void AChainSetOnTheClipBakesIntoTheTimelineAndReachesTheEntity()
        {
            var settings = TlProjectSettings.instance;
            var added = !settings.TryParamType("walk_speed", out _);
            if (added)
                Assert.IsTrue(settings.TryAddParam("walk_speed", global::Tl.ParamType.Float, out _));
            var blob = default(BlobAssetReference<TlTimelineBlob>);
            try
            {
                var typed = Timeline("weave", Plain);
                var data = new global::Tl.Generated.ParamsGame_WalkClip_TlData { Speed = Plain.Speed, Priority = 1, Speed_Param = "nope" };
                var written = new List<(object item, TlClipData data)> { (typed.Tracks[0].Clips[0], data) };
                LogAssert.Expect(LogType.Warning, new Regex("Speed on the clip at tick 0 in weave .* is chained to 'nope', which is not a param in Project Settings > Tl\\. It plays its baked value\\."));
                Assert.AreEqual(0, TlTimelinePacker.Params(typed, written, null).Length);
                data.Speed_Param = "walk_speed";
                var chained = TlTimelinePacker.Params(typed, written, null);
                Assert.AreEqual(1, chained.Length);
                Assert.AreEqual("walk_speed", chained[0].Name.ToString());
                Assert.AreEqual(global::Tl.ParamType.Float, chained[0].Type);
                Assert.AreEqual(0, chained[0].Track);
                Assert.AreEqual(0u, chained[0].ClipStart);
                Assert.AreEqual(0, chained[0].FieldOffset);
                Assert.AreEqual(4, chained[0].Width);
                var manifest = LibraryBake.Manifest(new List<string> { "weave" }, new List<string>(), 60);
                var tlb = LibraryBake.BakeTyped(typed, manifest);
                var kinds = LibraryBake.Kinds(new[] { typeof(Stride).Assembly });
                blob = TlTimelineBlobs.Create(new Unity.Entities.Hash128(7, 1, 2, 3), 60, "weave", tlb, LibraryBake.KindPayload("weave", tlb, kinds), null, null, chained);
                using var library = new TlLibrary();
                var errors = new List<string>();
                Assert.IsTrue(library.Add(new[] { blob }, errors), string.Join("\n", errors));
                using var weave = new ParamWorld(2, library.Bytes);
                using var table = new global::Tl.ParamTable(1, 1, 2);
                var layout = table.AddLayout(new ushort[] { 0 });
                table.SetLayout(1, layout);
                table.ValuesOf(1)[0] = BitConverter.SingleToInt32Bits(WalkOnly.Speed);
                for (var row = 0; row < 2; row++)
                {
                    weave.Entities.AddComponentData(weave.Rows[row], new TimelineParamRow { Value = row });
                    weave.Start(row, Weave);
                }
                weave.Entities.SetComponentData(weave.Entities.CreateEntity(typeof(TimelineParams)), TimelineParams.For(weave.Index, table.Rows));
                Assert.AreEqual(0, weave.Index.ParamOf("walk_speed"));
                using var reference = Reference(Plain, WalkOnly);
                Run(weave, reference);
            }
            finally
            {
                if (blob.IsCreated)
                    blob.Dispose();
                if (added)
                    settings.RemoveParam("walk_speed");
            }
        }

        [Test]
        public void AChainSurvivesExportAndImportAsAParamWithItsDefault()
        {
            var settings = TlProjectSettings.instance;
            var added = !settings.TryParamType("walk_speed", out _);
            var hostSource = TlExport.ParamSource;
            if (added)
                Assert.IsTrue(settings.TryAddParam("walk_speed", global::Tl.ParamType.Float, out _));
            var made = new List<UnityEngine.Object>();
            var first = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tl-chain-" + Guid.NewGuid().ToString("N"));
            var second = first + "-again";
            var plain = first + "-plain";
            var library = first + ".tlib";
            var scene = first + "-scene";
            try
            {
                var timeline = ScriptableObject.CreateInstance<UnityEngine.Timeline.TimelineAsset>();
                timeline.name = "stride";
                made.Add(timeline);
                var track = timeline.CreateTrack<TlTrack>(null, "walk");
                track.Template = new global::Tl.Generated.ParamsGame_WalkClip_TlData();
                var clip = track.CreateClip<TlClip>();
                clip.start = 0.0;
                clip.duration = 0.5;
                var data = new global::Tl.Generated.ParamsGame_WalkClip_TlData { Speed = 2.5f, Priority = 1 };
                ((TlClip)clip.asset).Data = data;
                LogAssert.Expect(LogType.Warning, "Tl: param 'walk_speed' is in Project Settings > Tl, but no clip in these timelines chains it, so a source for it changes nothing.");
                TlExport.ExportJson(new[] { timeline }, plain);
                StringAssert.Contains("| walk_speed | float | no clip, so a source for it changes nothing |", TlExport.ParamsGuide(new[] { timeline }));
                Assert.IsNull(System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(plain, "tl.project.json")))["params"], "a project without chains stays readable by the plain tl tools");

                data.Speed_Param = "walk_speed";
                TlExport.ExportJson(new[] { timeline }, first);
                var speed = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(first, "stride.json")))["tracks"][0]["clips"][0]["data"]["Speed"];
                Assert.AreEqual("walk_speed", (string)speed["param"]);
                Assert.AreEqual(2.5, (double)speed["default"], 1e-9);
                var declared = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(first, "tl.project.json")))["params"][0];
                Assert.AreEqual("walk_speed", (string)declared["name"]);
                Assert.AreEqual("float", (string)declared["type"]);
                var guide = TlExport.ParamsGuide(new[] { timeline });
                StringAssert.Contains("| walk_speed | float | stride / walk / ", guide);
                StringAssert.Contains(".Speed at 0 s, default 2.5 |", guide);
                TlExport.ParamSource = name => name == "walk_speed" ? "player: 2 x MoveSpeed + 0.5" : null;
                StringAssert.Contains(", default 2.5 | player: 2 x MoveSpeed + 0.5 |", TlExport.ParamsGuide(new[] { timeline }), "a host fills the source column");
                TlExport.ParamSource = hostSource;
                TlExport.Export(new[] { timeline }, library);
                using (var exported = new ParamWorld(1, System.IO.File.ReadAllBytes(library)))
                    Assert.AreEqual(0, exported.Index.ParamOf("walk_speed"), "Tl > Export Library keeps the chain for the .NET host");
                var walker = new GameObject("Walker");
                made.Add(walker);
                var director = walker.AddComponent<UnityEngine.Playables.PlayableDirector>();
                director.playableAsset = timeline;
                director.playOnAwake = true;
                var scenePath = TlSceneExport.Export(new[] { walker }, scene);
                var bytes = System.IO.File.ReadAllBytes(library);
                var run = TlSceneRunner.Read(System.IO.File.ReadAllBytes(scenePath), bytes);
                Assert.AreEqual(1, run.Entities[0].Play.Count, "a scene with a chained clip exports and plays");
                Assert.AreEqual(TlSceneRunner.Run(run, bytes, 10), TlSceneRunner.Run(run, bytes, 10));

                if (added)
                    settings.RemoveParam("walk_speed");
                var imported = TlExport.ImportJson(System.IO.Path.Combine(first, "tl.project.json"));
                made.AddRange(imported);
                Assert.IsTrue(settings.TryParamType("walk_speed", out var type), "the import declares the project's params");
                Assert.AreEqual(global::Tl.ParamType.Float, type);
                var back = (global::Tl.Generated.ParamsGame_WalkClip_TlData)((TlClip)System.Linq.Enumerable.First(System.Linq.Enumerable.First(System.Linq.Enumerable.OfType<TlTrack>(imported[0].GetOutputTracks())).GetClips()).asset).Data;
                Assert.AreEqual(2.5f, back.Speed);
                Assert.AreEqual("walk_speed", back.Speed_Param);

                TlExport.ExportJson(imported, second);
                foreach (var file in new[] { "stride.json", "tl.project.json" })
                    Assert.AreEqual(System.IO.File.ReadAllText(System.IO.Path.Combine(first, file)), System.IO.File.ReadAllText(System.IO.Path.Combine(second, file)), file + " exports the same after an import");
            }
            finally
            {
                foreach (var item in made)
                    if (item != null)
                        UnityEngine.Object.DestroyImmediate(item);
                foreach (var directory in new[] { first, second, plain, scene })
                    if (System.IO.Directory.Exists(directory))
                        System.IO.Directory.Delete(directory, true);
                if (System.IO.File.Exists(library))
                    System.IO.File.Delete(library);
                TlExport.ParamSource = hostSource;
                if (added && settings.TryParamType("walk_speed", out _))
                    settings.RemoveParam("walk_speed");
            }
        }

        [Test]
        public void ChainingSuggestsTheFieldNameInSnakeCase()
        {
            Assert.AreEqual("jump_height", TlClipEditor.ParamNameFor("JumpHeight"));
            Assert.AreEqual("amount", TlClipEditor.ParamNameFor("Amount"));
            Assert.AreEqual("come_back", TlClipEditor.ParamNameFor("ComeBack"));
            Assert.AreEqual("hp", TlClipEditor.ParamNameFor("HP"));
            Assert.AreEqual("speed2", TlClipEditor.ParamNameFor("Speed2"));
            foreach (var field in new[] { "JumpHeight", "HP", "Speed2", "_x" })
                Assert.IsNull(TlProjectSettings.ParamNameProblem(TlClipEditor.ParamNameFor(field)), field);
        }

        [Test]
        public void AddingAParamIsUndoneAndTheSettingsFileFollows()
        {
            const string name = "undo_probe";
            var settings = TlProjectSettings.instance;
            var file = System.IO.Path.GetFullPath("ProjectSettings/TlSettings.asset");
            if (settings.TryParamType(name, out _))
                settings.RemoveParam(name);
            try
            {
                UnityEditor.Undo.IncrementCurrentGroup();
                Assert.IsTrue(settings.TryAddParam(name, global::Tl.ParamType.Int, out var error), error);
                StringAssert.Contains(name, System.IO.File.ReadAllText(file));
                UnityEditor.Undo.PerformUndo();
                Assert.IsFalse(settings.TryParamType(name, out _), "undo removes the param");
                StringAssert.DoesNotContain(name, System.IO.File.ReadAllText(file), "undo saves the settings file again");
                UnityEditor.Undo.PerformRedo();
                Assert.IsTrue(settings.TryParamType(name, out _), "redo adds it back");
                StringAssert.Contains(name, System.IO.File.ReadAllText(file));
            }
            finally
            {
                if (settings.TryParamType(name, out _))
                    settings.RemoveParam(name);
            }
        }

        [Test]
        public void ParamNamesAreCheckedWhenTheyAreAdded()
        {
            Assert.AreEqual("A param needs a name.", TlProjectSettings.ParamNameProblem(""));
            StringAssert.StartsWith("Param names use a to z", TlProjectSettings.ParamNameProblem("Jump"));
            StringAssert.StartsWith("Param names use a to z", TlProjectSettings.ParamNameProblem("2x"));
            Assert.IsNull(TlProjectSettings.ParamNameProblem("jump_height2"));
            Assert.IsNull(TlProjectSettings.ParamNameProblem("_hidden"));
        }

        [Test]
        public void WithoutTimelineParamsEveryEntityPlaysTheBakedDefaults()
        {
            using var weave = new Weaved(false);
            using var reference = Reference(Plain, Plain, Plain, Plain);
            Run(weave.World, reference);
        }

        [Test]
        public void ParamRowsStampedForAnotherLibraryBuildAreIgnoredSoEntitiesPlayTheBakedDefaults()
        {
            using var weave = new Weaved(true, stale: true);
            using var reference = Reference(Plain, Plain, Plain, Plain);
            Run(weave.World, reference);
        }

        [Test]
        public unsafe void ChainedKindsKeepTheSharedTablesForEntitiesWithoutParams()
        {
            using var weave = new Weaved(true);
            weave.World.Step(true);
            var index = weave.World.Index;
            foreach (var kind in new[] { "ParamsGame.Stride", "ParamsGame.Rise", "ParamsGame.Wound" })
            {
                var id = index.KindOf(KindIndex.IdOf(kind));
                Assert.IsTrue(index.Chained(id), kind + " is fed by a chained field");
                Assert.IsFalse(index.PerEntity(id), kind);
            }
            Assert.IsFalse(index.Chained(index.KindOf(KindIndex.IdOf("ParamsGame.Sway"))), "Sway is fed by an unchained clip");
            Assert.IsTrue(index.Values[index.KindOf(KindIndex.IdOf("ParamsGame.Stride"))].Data != null, "the shared span table is built for the chained kind");
            Assert.IsTrue(index.PulseValuesTable[index.KindOf(KindIndex.IdOf("ParamsGame.Wound"))].Data != null, "the shared pulse table is built for the chained kind");
            Assert.AreEqual(3, index.ParamCount);
            Assert.AreEqual(0, index.ParamOf("hit"), "params are numbered by name, not by declaration order");
            Assert.AreEqual(1, index.ParamOf("lift"));
            Assert.AreEqual(2, index.ParamOf("walk_speed"));
            Assert.AreEqual(global::Tl.ParamType.Int, index.ParamTypeOf(0));
            Assert.AreEqual(global::Tl.ParamType.Float, index.ParamTypeOf(2));
            Assert.AreEqual(-1, index.ParamOf("missing"));
        }
    }
}
