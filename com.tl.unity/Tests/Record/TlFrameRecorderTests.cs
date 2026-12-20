using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Tl.Generated;
using Tl.Unity.Editor;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Scenes;
using Unity.Transforms;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.Timeline;

namespace Tl.Unity.Record.Tests
{
    public class TlFrameRecorderTests
    {
        const string TempAssetsFolder = "Assets/TlFrameRecorderTestTmp";
        const string ScenePathKey = "TlFrameRecorderTests.ScenePath";
        const string OutAKey = "TlFrameRecorderTests.OutA";
        const string OutBKey = "TlFrameRecorderTests.OutB";

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (EditorApplication.isPlaying)
                yield return new ExitPlayMode();

            if (Directory.Exists(TempAssetsFolder))
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(TempAssetsFolder);
            }

            DeleteDirectoryIfPresent(SessionState.GetString(OutAKey, string.Empty));
            DeleteDirectoryIfPresent(SessionState.GetString(OutBKey, string.Empty));
            SessionState.EraseString(OutAKey);
            SessionState.EraseString(OutBKey);
            SessionState.EraseString(ScenePathKey);
        }

        [UnityTest]
        public IEnumerator RecordsTicksAndPositionsDeterministicallyAndWarnsWithoutGraphics()
        {
            if (TlTimelinePacker.Catalog.Names.Count < TimelineKindSets.Registry.Count)
                Assert.Ignore("This project has more kinds than Tl allows, so tl.unity's test kinds are left out of the timeline kinds (IAFahim/tl.unity#75). This test runs in tl.unity's own project.");
            var scenePath = BuildTestScene();
            var outDir = NewTempDirectory();
            File.WriteAllText(Path.Combine(outDir, "stale.txt"), "stale");
            SessionState.SetString(ScenePathKey, scenePath);
            SessionState.SetString(OutAKey, outDir);

            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            yield return new EnterPlayMode();

            var hasGraphics = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;
            if (!hasGraphics)
                LogAssert.Expect(LogType.Warning, new Regex("TlFrameRecorder: no graphics device.*-nographics", RegexOptions.IgnoreCase));

            TlFrameRecorder.Start(new TlFrameRecorder.Settings
            {
                Frames = 120,
                Every = 2,
                Width = 320,
                Height = 180,
                OutputFolder = SessionState.GetString(OutAKey, string.Empty)
            });
            while (EditorApplication.isPlaying && TlFrameRecorder.IsRecording)
                yield return null;
            yield return null;
            Assert.IsTrue(EditorApplication.isPlaying, "recording keeps the Play session it joined running");

            yield return new ExitPlayMode();

            var result = TlFrameRecorder.LastResult;
            var recordedOut = SessionState.GetString(OutAKey, string.Empty);
            Assert.IsNotNull(result);
            Assert.IsTrue(result.Succeeded, result.Error);
            Assert.AreEqual(120, result.FramesRecorded);
            Assert.AreEqual(60, result.RowsWritten);
            Assert.AreEqual(0, Time.captureFramerate);
            Assert.IsFalse(File.Exists(Path.Combine(recordedOut, "stale.txt")), "old files are cleared before recording");

            var csvPath = Path.Combine(recordedOut, "ticks.csv");
            Assert.IsTrue(File.Exists(csvPath), "ticks.csv is written");
            var rows = ParseCsv(csvPath);
            Assert.AreEqual(60, rows.Count, "ticks.csv has 120 / 2 rows");

            for (var i = 0; i < rows.Count; i++)
            {
                Assert.AreEqual(i * 2, rows[i].Frame, "row frame column matches captured frame index");
                if (i > 0)
                    Assert.AreEqual(2, rows[i].Tick - rows[i - 1].Tick, "tick advances by exactly every per row");
            }

            var phase = AssertAuthoredSamples(rows);

            var pngs = Directory.GetFiles(recordedOut, "*.png");
            if (!hasGraphics)
            {
                Assert.AreEqual(0, result.PicturesWritten);
                Assert.AreEqual(0, pngs.Length, "no PNG pictures are written without a graphics device");
            }
            else
            {
                Assert.AreEqual(60, result.PicturesWritten);
                Assert.AreEqual(60, pngs.Length);
                foreach (var tick in new[] { 20 + phase, 60 + phase, 100 + phase })
                    Assert.IsTrue(File.Exists(Path.Combine(recordedOut, "tick_" + tick.ToString("D4", CultureInfo.InvariantCulture) + ".png")));
            }
        }

        static int AssertAuthoredSamples(List<(int Frame, int Tick, float3 Position)> rows)
        {
            Assert.LessOrEqual(rows[0].Tick, 20, "capture starts in time for the before-clip checkpoint");
            var phase = rows[0].Tick & 1;
            Assert.IsTrue(rows.Exists(row => row.Tick == 20 + phase), "before-clip checkpoint present");
            Assert.IsTrue(rows.Exists(row => row.Tick == 60 + phase), "mid-clip checkpoint present");
            Assert.IsTrue(rows.Exists(row => row.Tick == 100 + phase), "after-clip checkpoint present");
            foreach (var row in rows)
            {
                var applied = Math.Min(60, Math.Max(0, row.Tick - 29));
                Assert.AreEqual(applied * 0.125f, row.Position.x, 1e-3f, "authored displacement at the sampled tick");
            }
            return phase;
        }

        [TestCase(0, 0f, true)]
        [TestCase(1, 0f, true)]
        [TestCase(20, 0f, true)]
        [TestCase(19, 0f, true)]
        [TestCase(21, 0f, false)]
        [TestCase(22, 0f, false)]
        [TestCase(0, 0.0011f, false)]
        [TestCase(1, -0.0011f, false)]
        public void RecorderPositionChecksCoverBothPhasesWithoutAcceptingLateOrWrongRows(int firstTick, float error, bool valid)
        {
            var sample = new List<(int Frame, int Tick, float3 Position)>();
            for (var frame = 0; frame < 120; frame += 2)
            {
                var tick = firstTick + frame;
                var x = 0f;
                for (var step = 30; step < 90 && step <= tick; step++)
                    x += 7.5f / 60f;
                if (tick == 64 + (firstTick & 1)) x += error;
                sample.Add((frame, tick, new float3(x, 0.5f, 0f)));
            }

            if (valid)
                Assert.AreEqual(firstTick & 1, AssertAuthoredSamples(sample));
            else
                Assert.Throws<AssertionException>(() => AssertAuthoredSamples(sample));
        }

        [UnityTest]
        public IEnumerator RecordsByteIdenticalPicturesAcrossTwoRunsWithGraphics()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Requires a real graphics device; run without -nographics to verify deterministic PNG pictures.");

            const int frames = 60;
            const int every = 10;
            const int samples = frames / every;
            var scenePath = BuildTestScene();
            var outA = NewTempDirectory();
            var outB = NewTempDirectory();
            File.WriteAllText(Path.Combine(outB, "stale.png"), "stale");
            SessionState.SetString(ScenePathKey, scenePath);
            SessionState.SetString(OutAKey, outA);
            SessionState.SetString(OutBKey, outB);

            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            yield return new EnterPlayMode();
            yield return RecordActor(OutAKey, frames, every);
            yield return new ExitPlayMode();

            var resultA = TlFrameRecorder.LastResult;
            Assert.IsTrue(resultA != null && resultA.Succeeded, resultA?.Error);
            Assert.AreEqual(samples, resultA.PicturesWritten);

            EditorSceneManager.OpenScene(SessionState.GetString(ScenePathKey, string.Empty), OpenSceneMode.Single);
            yield return new EnterPlayMode();
            yield return RecordActor(OutBKey, frames, every);
            yield return new ExitPlayMode();

            var resultB = TlFrameRecorder.LastResult;
            var dirA = SessionState.GetString(OutAKey, string.Empty);
            var dirB = SessionState.GetString(OutBKey, string.Empty);
            Assert.IsTrue(resultB != null && resultB.Succeeded, resultB?.Error);
            Assert.AreEqual(samples, resultB.PicturesWritten);
            Assert.IsFalse(File.Exists(Path.Combine(dirB, "stale.png")));
            var csvA = Path.Combine(dirA, "ticks.csv");
            Assert.AreEqual(
                File.ReadAllText(csvA),
                File.ReadAllText(Path.Combine(dirB, "ticks.csv")),
                "ticks.csv matches across runs");

            var rows = ParseCsv(csvA);
            Assert.AreEqual(samples, rows.Count);
            Assert.AreEqual(samples, Directory.GetFiles(dirA, "*.png").Length);
            Assert.AreEqual(samples, Directory.GetFiles(dirB, "*.png").Length);
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                Assert.AreEqual(i * every, row.Frame, "capture frame index");
                Assert.AreEqual(rows[0].Tick + i * every, row.Tick, "timeline ticks between samples");
                var tick = row.Tick;
                var name = "tick_" + tick.ToString("D4", CultureInfo.InvariantCulture) + ".png";
                var pathA = Path.Combine(dirA, name);
                var pathB = Path.Combine(dirB, name);
                Assert.IsTrue(File.Exists(pathA), "missing " + pathA);
                Assert.IsTrue(File.Exists(pathB), "missing " + pathB);
                var bytesA = File.ReadAllBytes(pathA);
                var bytesB = File.ReadAllBytes(pathB);
                Assert.Greater(bytesA.Length, 8, "non-empty PNG " + name);
                Assert.AreEqual(0x89, bytesA[0]);
                Assert.AreEqual(0x50, bytesA[1]);
                Assert.AreEqual(0x4E, bytesA[2]);
                Assert.AreEqual(0x47, bytesA[3]);
                AssertActorVisible(bytesA, name);
                AssertActorVisible(bytesB, name);
                CollectionAssert.AreEqual(bytesA, bytesB, "PNG bytes are identical across runs for " + name);
            }
        }

        static IEnumerator RecordActor(string folderKey, int frames, int every)
        {
            var camera = Camera.main;
            var actor = GameObject.Find("Recorded Actor").transform;
            var manager = World.DefaultGameObjectInjectionWorld.EntityManager;
            using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<Playback>(), ComponentType.ReadOnly<LocalTransform>());
            void PlaceActor(Camera rendering)
            {
                if (rendering != camera || query.IsEmpty)
                    return;
                var position = manager.GetComponentData<LocalTransform>(query.GetSingletonEntity()).Position;
                actor.position = new Vector3(position.x, position.y, position.z);
            }

            void BeforeRender(ScriptableRenderContext context, Camera rendering) => PlaceActor(rendering);
            var dir = NewTempDirectory();
#if !UNITY_7000_0_OR_NEWER
            Camera.onPreCull += PlaceActor;
#endif
            RenderPipelineManager.beginCameraRendering += BeforeRender;
            try
            {
                var settings = new TlFrameRecorder.Settings
                {
                    Frames = every,
                    Every = every,
                    Width = 320,
                    Height = 180,
                    Camera = camera,
                    OutputFolder = dir
                };
                yield return TlFrameRecorder.RecordInPlayMode(settings);
                var result = TlFrameRecorder.LastResult;
                Assert.IsTrue(result != null && result.Succeeded, result?.Error);
                Assert.AreEqual(1, result.PicturesWritten);
                settings.Frames = frames;
                settings.OutputFolder = SessionState.GetString(folderKey, string.Empty);
                yield return TlFrameRecorder.RecordInPlayMode(settings);
            }
            finally
            {
                RenderPipelineManager.beginCameraRendering -= BeforeRender;
#if !UNITY_7000_0_OR_NEWER
                Camera.onPreCull -= PlaceActor;
#endif
                DeleteDirectoryIfPresent(dir);
            }
        }

        static void AssertActorVisible(byte[] bytes, string name)
        {
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.IsTrue(image.LoadImage(bytes), name);
                Assert.AreEqual(320, image.width, name);
                Assert.AreEqual(180, image.height, name);
                var visible = 0;
                foreach (var pixel in image.GetPixels32())
                    if (pixel.r > 180 && pixel.g > 180 && pixel.b < 60)
                        visible++;
                Assert.GreaterOrEqual(visible, 16, "yellow actor visible in " + name);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(image);
            }
        }

        [Test]
        public void CommandLineParserAcceptsValidArgumentsAndAppliesDefaults()
        {
            var minimalOk = TlFrameRecorder.TryParseCommandLine(
                new[]
                {
                    "Unity",
                    "-batchmode",
                    "-projectPath", "C:/proj",
                    "-executeMethod", "Tl.Unity.Editor.TlFrameRecorder.RecordFromCommandLine",
                    "-tlRecordScene", "Assets/Scenes/Hello.unity",
                    "-tlRecordFrames", "240"
                },
                out var minimal,
                out var minimalError);

            Assert.IsTrue(minimalOk, minimalError);
            Assert.AreEqual("Assets/Scenes/Hello.unity", minimal.ScenePath);
            Assert.AreEqual(240, minimal.Frames);
            Assert.AreEqual(TlFrameRecorder.Settings.DefaultEvery, minimal.Every);
            Assert.AreEqual(TlFrameRecorder.Settings.DefaultWidth, minimal.Width);
            Assert.AreEqual(TlFrameRecorder.Settings.DefaultHeight, minimal.Height);
            Assert.IsNull(minimal.OutputFolder);

            var fullOk = TlFrameRecorder.TryParseCommandLine(
                new[]
                {
                    "-tlRecordScene", "Assets/Main.unity",
                    "-tlRecordFrames", "180",
                    "-tlRecordEvery", "3",
                    "-tlRecordOut", "Logs/Custom",
                    "-tlRecordWidth", "640",
                    "-tlRecordHeight", "360"
                },
                out var full,
                out var fullError);

            Assert.IsTrue(fullOk, fullError);
            Assert.AreEqual("Assets/Main.unity", full.ScenePath);
            Assert.AreEqual(180, full.Frames);
            Assert.AreEqual(3, full.Every);
            Assert.AreEqual("Logs/Custom", full.OutputFolder);
            Assert.AreEqual(640, full.Width);
            Assert.AreEqual(360, full.Height);
        }

        [Test]
        public void CommandLineParserRejectsBadArgumentsWithClearErrors()
        {
            AssertInvalidArgs(new[] { "-tlRecordFrames", "60" }, "-tlRecordScene");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity" }, "-tlRecordFrames");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity", "-tlRecordFrames", "0" }, "-tlRecordFrames");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity", "-tlRecordFrames", "abc" }, "-tlRecordFrames");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity", "-tlRecordFrames", "60", "-tlRecordEvery", "-1" }, "-tlRecordEvery");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity", "-tlRecordFrames", "60", "-tlRecordWidth", "0" }, "-tlRecordWidth");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity", "-tlRecordFrames", "60", "-tlRecordHeight", "-5" }, "-tlRecordHeight");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity", "-tlRecordFrames", "60", "-tlRecordOut" }, "-tlRecordOut");
            AssertInvalidArgs(new[] { "-tlRecordScene", "Assets/Hello.unity", "-tlRecordFrames", "60", "-tlRecordUnknown", "1" }, "-tlRecordUnknown");
        }

        [Test]
        public void CaptureFramerateStaysZeroWhenProjectTickRateIsRead()
        {
            Assert.AreEqual(60u, TlBaking.TicksPerSecond);
            Assert.AreEqual(0, Time.captureFramerate);
        }

        static void AssertInvalidArgs(string[] args, string expectedFlag)
        {
            var ok = TlFrameRecorder.TryParseCommandLine(args, out var settings, out var error);
            Assert.IsFalse(ok);
            Assert.IsNull(settings);
            StringAssert.Contains(expectedFlag, error);
        }

        static string NewTempDirectory()
        {
            var dir = Path.Combine(Path.GetTempPath(), "tl-record-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void DeleteDirectoryIfPresent(string dir)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Directory.Delete(dir, true);
        }

        static void SetUnlit(GameObject target, Color color)
        {
            var shader = GraphicsSettings.currentRenderPipeline == null
                ? Shader.Find("Unlit/Color")
                : Shader.Find("Universal Render Pipeline/Unlit");
            Assert.IsNotNull(shader);
            var material = new Material(shader) { color = color };
            AssetDatabase.CreateAsset(material, TempAssetsFolder + "/" + target.name + ".mat");
            var renderer = target.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        static string BuildTestScene()
        {
            if (Directory.Exists(TempAssetsFolder))
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(TempAssetsFolder);
            }
            AssetDatabase.CreateFolder("Assets", "TlFrameRecorderTestTmp");

            var timeline = TlTimelines.CreateAsset();
            AssetDatabase.CreateAsset(timeline, TempAssetsFolder + "/Move.playable");
            timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
            timeline.fixedDuration = 2.5;
            var track = timeline.CreateTrack<TlTrack>(null, "Force");
            track.Template = new ForceContract_ForceClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.displayName = "Push";
            clip.start = 0.5;
            clip.duration = 1.0;
            var data = (ForceContract_ForceClip_TlData)((TlClip)clip.asset).Data;
            data.Direction = new float3(1f, 0f, 0f);
            data.Strength = 7.5f;
            data.Falloff = AnimationCurve.Constant(0f, 1f, 1f);
            EditorUtility.SetDirty(clip.asset);
            EditorUtility.SetDirty(track);
            EditorUtility.SetDirty(timeline);
            AssetDatabase.SaveAssets();

            var objects = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var cube = new GameObject("Actor");
            cube.transform.position = new Vector3(0f, 0.5f, 0f);
            var director = cube.AddComponent<PlayableDirector>();
            director.playableAsset = timeline;
            director.playOnAwake = true;
            var objectsPath = TempAssetsFolder + "/Objects.unity";
            EditorSceneManager.SaveScene(objects, objectsPath);

            var main = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var camera = Camera.main;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.18f, 0.28f, 0.42f, 1f);
            camera.transform.position = new Vector3(3.75f, 4f, -10f);
            camera.transform.LookAt(new Vector3(3.75f, 0.5f, 0f));

            var visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visual.name = "Recorded Actor";
            UnityEngine.Object.DestroyImmediate(visual.GetComponent<Collider>());
            visual.transform.position = new Vector3(0f, -100f, 0f);
            SetUnlit(visual, Color.yellow);

            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.position = new Vector3(3.75f, 0f, 0f);
            ground.transform.localScale = new Vector3(2f, 1f, 0.6f);

            SetUnlit(ground, Color.gray);
            var host = new GameObject("Objects");
            var subScene = host.AddComponent<SubScene>();
            subScene.SceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(objectsPath);
            subScene.AutoLoadScene = true;

            var mainPath = TempAssetsFolder + "/Main.unity";
            EditorSceneManager.SaveScene(main, mainPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(objectsPath, ImportAssetOptions.ForceSynchronousImport);
            return mainPath;
        }

        static List<(int Frame, int Tick, float3 Position)> ParseCsv(string path)
        {
            var lines = File.ReadAllLines(path);
            Assert.Greater(lines.Length, 1);
            Assert.AreEqual("frame,tick,x,y,z", lines[0]);
            var rows = new List<(int, int, float3)>(lines.Length - 1);
            for (var i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                    continue;
                var parts = lines[i].Split(',');
                Assert.AreEqual(5, parts.Length, "csv row " + i + ": " + lines[i]);
                rows.Add((
                    int.Parse(parts[0], CultureInfo.InvariantCulture),
                    int.Parse(parts[1], CultureInfo.InvariantCulture),
                    new float3(
                        float.Parse(parts[2], CultureInfo.InvariantCulture),
                        float.Parse(parts[3], CultureInfo.InvariantCulture),
                        float.Parse(parts[4], CultureInfo.InvariantCulture))));
            }
            return rows;
        }
    }
}
