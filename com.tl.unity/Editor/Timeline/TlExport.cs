using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Entities;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;

namespace Tl.Unity.Editor
{
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public static class TlExport
    {
        internal const string ProjectFile = "tl.project.json";

        [MenuItem("Tl/Export Library")]
        static void ExportSelected()
        {
            var timelines = Selection.GetFiltered<TimelineAsset>(SelectionMode.Assets);
            if (timelines.Length == 0)
            {
                EditorUtility.DisplayDialog("Export Library", "Select one or more Timeline assets in the Project window first.", "OK");
                return;
            }
            var path = EditorUtility.SaveFilePanel("Export Library", "", "game.tlib", "tlib");
            if (string.IsNullOrEmpty(path))
                return;
            var names = Export(timelines, path);
            Debug.Log("Tl exported " + names.Count + " timelines to " + path + ": " + string.Join(", ", names));
        }

        [MenuItem("Tl/Export")]
        static void ExportJsonSelected()
        {
            var timelines = Selection.GetFiltered<TimelineAsset>(SelectionMode.Assets);
            if (timelines.Length == 0)
            {
                EditorUtility.DisplayDialog("Export", "Select one or more Timeline assets in the Project window first.", "OK");
                return;
            }
            var directory = EditorUtility.SaveFolderPanel("Export JSON", "", "");
            if (string.IsNullOrEmpty(directory))
                return;
            try
            {
                var files = PrepareJson(timelines, out var names, out _, out _);
                if (WriteJson(directory, files, "Export JSON"))
                    Debug.Log("Tl exported " + names.Count + " timelines and tl.project.json to " + directory + ": " + string.Join(", ", names));
            }
            catch (Exception error)
            {
                EditorUtility.DisplayDialog("Export JSON", error.Message, "OK");
            }
        }

        public static List<string> ExportJson(IReadOnlyList<TimelineAsset> timelines, string directory)
        {
            var files = PrepareJson(timelines, out var names, out _, out _);
            WriteJson(directory, files);
            return names;
        }

        internal static List<(string name, string json)> PrepareJson(IEnumerable<TimelineAsset> timelines, out List<string> names, out string[] channelNames, out uint rate)
        {
            rate = TlProjectSettings.instance.TicksPerSecond;
            var baker = new TlBaker(null, Entity.Null, new HashSet<ComponentType>(), null);
            names = new List<string>();
            var files = new List<(string name, string json)>();
            var chained = new SortedSet<string>(StringComparer.Ordinal);
            var channels = 0;
            foreach (var timeline in TlDirectorTimelines.Closure(timelines))
            {
                if (!TlDirectorTimelines.HasTl(timeline))
                    continue;
                if (names.Contains(timeline.name))
                    throw new InvalidOperationException("Tl: two timelines are named " + timeline.name + "; rename one before exporting.");
                files.Add((FileName(timeline.name, ".json"), TlTimelinePacker.Json(timeline, rate, ref baker, out var count, chained)));
                channels = Math.Max(channels, count);
                names.Add(timeline.name);
            }
            if (names.Count == 0)
                throw new InvalidOperationException("Tl: nothing to export.");
            var projectFiles = files.Select(file => file.name).OrderBy(name => name, StringComparer.Ordinal).ToList();
            channelNames = Enumerable.Range(1, channels).Select(c => TlProjectSettings.instance.ChannelName(c)).ToArray();
            var project = Tl.Gen.Tlb.TlJson.ExportProject(projectFiles, channelNames, rate);
            files.Add((ProjectFile, WithParams(project, chained)));
            WarnUnchained(chained);
            return files;
        }

        internal static bool WriteJson(string directory, List<(string name, string json)> files, string dialogTitle = null)
        {
            directory = Path.GetFullPath(directory);
            Directory.CreateDirectory(directory);
            var paths = new HashSet<string>(FileNameComparer(directory));
            var changes = new List<(string path, byte[] bytes, byte[] previous)>();
            foreach (var (name, json) in files)
            {
                var path = Path.Combine(directory, name);
                if (!paths.Add(path))
                    throw new InvalidOperationException("Tl: more than one export would write " + name + ". Rename a Timeline before exporting.");
                var existing = ExistingAttributes(path);
                if ((existing.GetValueOrDefault() & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidOperationException("Tl: " + name + " is a folder or a link. Choose another folder.");
                var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                var previous = existing.HasValue ? File.ReadAllBytes(path) : null;
                if (previous == null || !previous.SequenceEqual(bytes))
                    changes.Add((path, bytes, previous));
            }
            var replacements = changes.Where(change => change.previous != null).Select(change => Path.GetFileName(change.path)).ToArray();
            if (replacements.Length != 0)
            {
                var message = "This folder already contains " + string.Join(", ", replacements) + ". Choose another folder or confirm replacement.";
                if (dialogTitle == null)
                    throw new InvalidOperationException(message);
                if (!EditorUtility.DisplayDialog(dialogTitle, message, "Replace", "Cancel"))
                    return false;
            }
            if (changes.Count > 0)
                PublishJson(directory, changes);
            return true;
        }

        static void PublishJson(string directory, List<(string path, byte[] bytes, byte[] previous)> changes)
        {
            var scratch = Path.Combine(directory, ".tl-export-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            var staged = changes.Select((change, i) => (file: Path.Combine(scratch, i + ".json"), backup: Path.Combine(scratch, i + ".backup"))).ToArray();
            var published = 0;
            var keepBackups = false;
            try
            {
                for (var i = 0; i < changes.Count; i++)
                    File.WriteAllBytes(staged[i].file, changes[i].bytes);
                for (; published < changes.Count; published++)
                {
                    var (path, _, previous) = changes[published];
                    var (file, backup) = staged[published];
                    if (previous == null)
                    {
                        File.Move(file, path);
                        continue;
                    }
                    var attributes = ExistingAttributes(path);
                    if (!attributes.HasValue || (attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || !File.ReadAllBytes(path).SequenceEqual(previous))
                        throw new IOException(Path.GetFileName(path) + " changed during export. Export again to confirm the replacement.");
                    File.Replace(file, path, backup);
                }
            }
            catch (Exception error)
            {
                try
                {
                    for (var i = Math.Min(published, changes.Count - 1); i >= 0; i--)
                        if (File.Exists(staged[i].backup))
                        {
                            if (File.Exists(changes[i].path))
                                File.Replace(staged[i].backup, changes[i].path, null);
                            else
                                File.Move(staged[i].backup, changes[i].path);
                        }
                        else if (i < published && changes[i].previous == null)
                            File.Delete(changes[i].path);
                }
                catch (Exception rollbackError)
                {
                    keepBackups = true;
                    throw new IOException("Tl could not restore the export folder. Check the backups in " + scratch + ".", new AggregateException(error, rollbackError));
                }
                throw;
            }
            finally
            {
                if (!keepBackups)
                    Directory.Delete(scratch, recursive: true);
            }
        }

        static StringComparer FileNameComparer(string directory)
        {
            var name = ".tl-case-" + Guid.NewGuid().ToString("N");
            var path = Path.Combine(directory, name);
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
            try
            {
                return File.Exists(Path.Combine(directory, name.ToUpperInvariant())) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            }
            finally
            {
                File.Delete(path);
            }
        }

        static FileAttributes? ExistingAttributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        static string FileName(string name, string extension)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(new[] { '/', '\\', '*', '?' }) >= 0)
                throw new InvalidOperationException("Tl: '" + name + "' cannot be used as a file name. Rename the Timeline first.");
            return name + extension;
        }

        public static Func<string, string> ParamSource;

        [MenuItem("Tl/Export Params Guide")]
        static void ExportGuide()
        {
            var timelines = AssetDatabase.FindAssets("t:TimelineAsset").Select(g => AssetDatabase.LoadAssetAtPath<TimelineAsset>(AssetDatabase.GUIDToAssetPath(g))).Where(t => t != null).ToList();
            var path = EditorUtility.SaveFilePanel("Export Params Guide", "", "tl-params.md", "md");
            if (string.IsNullOrEmpty(path))
                return;
            File.WriteAllText(path, ParamsGuide(timelines));
            Debug.Log("Tl wrote the params guide for " + timelines.Count + " timelines to " + path);
        }

        public static string ParamsGuide(IEnumerable<TimelineAsset> timelines)
        {
            var settings = TlProjectSettings.instance;
            var uses = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var param in settings.Params)
                uses[param.Name] = new List<string>();
            var chains = new List<TlClipChain>();
            foreach (var timeline in timelines.OrderBy(t => t.name, StringComparer.Ordinal))
                foreach (var track in timeline.GetOutputTracks().OfType<TlTrack>())
                    foreach (var clip in track.GetClips())
                    {
                        if (!(clip.asset is TlClip asset) || asset.Data == null)
                            continue;
                        chains.Clear();
                        asset.Data.Chains(chains);
                        foreach (var chain in chains)
                        {
                            if (!uses.TryGetValue(chain.Param, out var list))
                                uses[chain.Param] = list = new List<string>();
                            var value = asset.Data.GetType().GetField(chain.Field)?.GetValue(asset.Data);
                            list.Add(timeline.name + " / " + track.name + " / " + TlMenu.ShortName(asset.Data.MenuName) + "." + chain.Field + " at " + clip.start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " s, default " + Shown(value));
                        }
                    }
            var text = new System.Text.StringBuilder("# Tl params\n\n");
            text.Append(ParamSource == null ? "| Param | Type | Chained by |\n|---|---|---|\n" : "| Param | Type | Chained by | Source |\n|---|---|---|---|\n");
            foreach (var pair in uses)
            {
                var type = settings.TryParamType(pair.Key, out var declared) ? TypeName(declared) : "not in Project Settings > Tl, so these clips play their baked values";
                var by = pair.Value.Count == 0 ? "no clip, so a source for it changes nothing" : string.Join("<br>", pair.Value);
                text.Append("| ").Append(Cell(pair.Key)).Append(" | ").Append(type).Append(" | ").Append(Cell(by));
                if (ParamSource != null)
                    text.Append(" | ").Append(Cell(ParamSource(pair.Key) ?? "no source, every entity plays the default"));
                text.Append(" |\n");
            }
            return text.ToString();
        }

        static string Cell(string text) => text.Replace("|", "\\|").Replace("\n", " ");

        static string Shown(object value) => value switch
        {
            null => "none",
            float f => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
        };

        static void WarnUnchained(ICollection<string> chained)
        {
            foreach (var param in TlProjectSettings.instance.Params)
                if (!chained.Contains(param.Name))
                    Debug.LogWarning("Tl: param '" + param.Name + "' is in Project Settings > Tl, but no clip in these timelines chains it, so a source for it changes nothing.");
        }

        static string WithParams(string project, SortedSet<string> chained)
        {
            if (chained.Count == 0)
                return project;
            var root = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(project);
            var list = new System.Text.Json.Nodes.JsonArray();
            foreach (var name in chained)
            {
                TlProjectSettings.instance.TryParamType(name, out var type);
                list.Add(new System.Text.Json.Nodes.JsonObject { ["name"] = name, ["type"] = TypeName(type) });
            }
            root["params"] = list;
            return root.ToJsonString(TlTimelinePacker.JsonLayout);
        }

        static string TypeName(global::Tl.ParamType type) => type == global::Tl.ParamType.Float ? "float" : type == global::Tl.ParamType.Int ? "int" : "bool";

        internal static byte[] WithoutParams(byte[] project, List<(string name, global::Tl.ParamType type)> declared)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(project) as System.Text.Json.Nodes.JsonObject;
            if (root == null || !(root["params"] is System.Text.Json.Nodes.JsonArray rows))
                return project;
            foreach (var row in rows)
            {
                var name = row?["name"]?.GetValue<string>() ?? "";
                var type = row?["type"]?.GetValue<string>() ?? "";
                if (type == "float" || type == "int" || type == "bool")
                    declared.Add((name, type == "float" ? global::Tl.ParamType.Float : type == "int" ? global::Tl.ParamType.Int : global::Tl.ParamType.Bool));
                else
                    throw new InvalidOperationException("Tl: param '" + name + "' has type '" + type + "'; use float, int or bool.");
            }
            root.Remove("params");
            return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
        }

        static string WithoutChains(string json, List<(int track, uint start, string field, string param)> chains)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
            if (root == null || !(root["tracks"] is System.Text.Json.Nodes.JsonArray tracks))
                return json;
            var found = false;
            for (var track = 0; track < tracks.Count; track++)
            {
                if (!(tracks[track]?["clips"] is System.Text.Json.Nodes.JsonArray clips))
                    continue;
                foreach (var clip in clips)
                {
                    if (!(clip?["data"] is System.Text.Json.Nodes.JsonObject data))
                        continue;
                    var start = clip["start"]?.GetValue<uint>() ?? 0u;
                    foreach (var key in data.Select(pair => pair.Key).ToList())
                    {
                        if (!(data[key] is System.Text.Json.Nodes.JsonObject link) || !(link["param"] is System.Text.Json.Nodes.JsonValue param) || link.Any(pair => pair.Key != "param" && pair.Key != "default"))
                            continue;
                        chains.Add((track, start, key, param.GetValue<string>()));
                        var fallback = link["default"]?.DeepClone();
                        if (fallback == null)
                            data.Remove(key);
                        else
                            data[key] = fallback;
                        found = true;
                    }
                }
            }
            return found ? root.ToJsonString() : json;
        }

        [MenuItem("Tl/Import")]
        static void ImportProject()
        {
            var path = EditorUtility.OpenFilePanel("Import tl.project.json", "", "json");
            if (string.IsNullOrEmpty(path))
                return;
            var folder = EditorUtility.SaveFolderPanel("Import into", Application.dataPath, "");
            if (string.IsNullOrEmpty(folder))
                return;
            var assets = Path.GetFullPath(Application.dataPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full != assets && !full.StartsWith(assets + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                EditorUtility.DisplayDialog("Import", "Choose a folder inside this project's Assets folder.", "OK");
                return;
            }
            var relative = ("Assets" + full.Substring(assets.Length)).Replace('\\', '/');
            try
            {
                var timelines = ImportJson(path, relative);
                Debug.Log("Tl imported " + timelines.Count + " timelines into " + relative + ": " + string.Join(", ", timelines.Select(t => t.name)));
            }
            catch (Exception error)
            {
                EditorUtility.DisplayDialog("Import", error.Message, "OK");
            }
        }

        public static List<TimelineAsset> ImportJson(string projectPath, string folder = null)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(projectPath));
            var patterns = new List<string>();
            var channels = new List<string>();
            uint rate;
            var declared = new List<(string name, global::Tl.ParamType type)>();
            using (var project = Tl.Gen.Tlb.TlJson.ReadProject(WithoutParams(File.ReadAllBytes(projectPath), declared)))
            {
                var root = project.RootElement;
                rate = root.TryGetProperty("tickRate", out var tick) ? tick.GetUInt32() : 60u;
                foreach (var entry in root.GetProperty("timelines").EnumerateArray())
                    patterns.Add(entry.GetString());
                if (root.TryGetProperty("channels", out var names))
                    foreach (var entry in names.EnumerateArray())
                        channels.Add(entry.GetString());
            }
            if (rate != TlProjectSettings.instance.TicksPerSecond)
                Debug.LogWarning("Tl: " + projectPath + " runs at " + rate + " ticks per second and this project at " + TlProjectSettings.instance.TicksPerSecond + ". The timelines keep their times in seconds and export at this project's rate.");
            var sources = new List<(string name, string file, string json)>();
            var chainsOf = new Dictionary<string, List<(int track, uint start, string field, string param)>>();
            foreach (var file in Files(directory, patterns))
            {
                var chains = new List<(int track, uint start, string field, string param)>();
                var json = WithoutChains(File.ReadAllText(file), chains);
                var name = NameOf(json, file);
                if (sources.Any(s => s.name == name))
                    throw new InvalidOperationException("Tl: two timelines in " + projectPath + " are named " + name + ".");
                sources.Add((name, file, json));
                chainsOf[name] = chains;
            }
            if (sources.Count == 0)
                throw new InvalidOperationException("Tl: " + projectPath + " names no timeline files.");
            sources.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            var manifest = Tl.Gen.Tlb.LibraryBake.Manifest(sources.Select(s => s.name).ToList(), channels, rate);
            var clips = Mirrors(false);
            var markers = Mirrors(true);
            var resolver = Tl.Gen.Tlb.BakerAssemblyResolver.FromAssemblies(clips.Keys.Concat(markers.Keys).Select(t => t.Assembly).Append(typeof(TlNoSettings<>).Assembly).Distinct());
            var typed = new List<Tl.Gen.Tlb.TypedTimeline>();
            foreach (var source in sources)
            {
                try
                {
                    typed.Add(Tl.Gen.Tlb.TimelineJson.Read(Tl.Gen.Tlb.TimelineBaker.BakeJson(source.json, resolver, manifest: manifest), resolver, manifest));
                }
                catch (Tl.Gen.Tlb.BakeDiagnosticException error)
                {
                    throw new InvalidOperationException("Tl: " + source.file + ": " + error.Message, error);
                }
            }
            var paths = folder == null ? null : ImportPaths(folder, sources.Select(source => source.name));
            var added = ImportParams(projectPath, declared);
            var made = new List<TimelineAsset>();
            var created = new List<string>();
            const string undo = "Import Tl Timelines";
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            try
            {
                for (var i = 0; i < sources.Count; i++)
                {
                    var timeline = TlTimelines.CreateAsset();
                    timeline.name = sources[i].name;
                    made.Add(timeline);
                    if (paths == null)
                        continue;
                    CheckImportPath(paths[i]);
                    AssetDatabase.CreateAsset(timeline, paths[i]);
                    if (!AssetDatabase.Contains(timeline))
                        throw new InvalidOperationException("Import stopped. Unity could not create " + paths[i] + ".");
                    created.Add(paths[i]);
                    Undo.RegisterCreatedObjectUndo(timeline, undo);
                    Undo.RegisterCompleteObjectUndo(timeline, undo);
                }
                for (var i = 0; i < made.Count; i++)
                    Build(made[i], typed[i], made, channels, rate, clips, markers, chainsOf[sources[i].name]);
                if (paths != null)
                    foreach (var timeline in made)
                        AssetDatabase.SaveAssetIfDirty(timeline);
                TlProjectSettings.instance.AddParams(added, undo);
                Undo.SetCurrentGroupName(undo);
                Undo.CollapseUndoOperations(group);
                return made;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                foreach (var path in created)
                    if (File.Exists(path))
                        AssetDatabase.DeleteAsset(path);
                foreach (var timeline in made)
                    if (timeline != null && !AssetDatabase.Contains(timeline))
                        UnityEngine.Object.DestroyImmediate(timeline);
                throw;
            }
        }

        static string[] ImportPaths(string folder, IEnumerable<string> names)
        {
            var assets = Path.GetFullPath(Application.dataPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if ((full != assets && !full.StartsWith(assets + Path.DirectorySeparatorChar, StringComparison.Ordinal)) || !AssetDatabase.IsValidFolder(folder))
                throw new InvalidOperationException("Choose a folder inside this project's Assets folder.");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return names.Select(name =>
            {
                var path = folder + "/" + FileName(name, ".playable");
                if (!paths.Add(path))
                    throw new InvalidOperationException("Import stopped. More than one Timeline would be saved as " + path + ".");
                CheckImportPath(path);
                return path;
            }).ToArray();
        }

        static void CheckImportPath(string path)
        {
            if (ExistingAttributes(path).HasValue || AssetDatabase.LoadMainAssetAtPath(path) != null)
                throw new InvalidOperationException("Import stopped. " + path + " already exists. Import into a folder without these timelines.");
        }

        static List<TlParamSetting> ImportParams(string projectPath, List<(string name, global::Tl.ParamType type)> declared)
        {
            var added = new List<TlParamSetting>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var settings = TlProjectSettings.instance;
            foreach (var (declaredName, type) in declared)
            {
                var name = declaredName.Trim();
                var problem = TlProjectSettings.ParamNameProblem(name);
                if (problem != null)
                    throw new InvalidOperationException("Tl: " + projectPath + " declares the param '" + declaredName + "': " + problem);
                if (!seen.Add(name))
                    throw new InvalidOperationException("Tl: " + projectPath + " declares the param '" + name + "' more than once.");
                if (!settings.TryParamType(name, out var have))
                    added.Add(new TlParamSetting { Name = name, Type = type });
                else if (have != type)
                    Debug.LogWarning("Tl: " + projectPath + " declares the param '" + name + "' as " + TypeName(type) + ", and Project Settings > Tl has it as " + TypeName(have) + ". The project setting is kept.");
            }
            return added;
        }

        static void Build(TimelineAsset timeline, Tl.Gen.Tlb.TypedTimeline typed, List<TimelineAsset> made, List<string> channels, uint rate, Dictionary<Type, Type> clips, Dictionary<Type, Type> markers, List<(int track, uint start, string field, string param)> chains)
        {
            timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
            timeline.fixedDuration = typed.Duration / (double)rate;
            for (var trackIndex = 0; trackIndex < typed.Tracks.Count; trackIndex++)
            {
                var track = typed.Tracks[trackIndex];
                if (!track.Type.IsGenericType || track.Type.GetGenericTypeDefinition() != typeof(TlNoSettings<>))
                    Debug.LogWarning("Tl: the track " + (track.Name ?? track.Type.Name) + " in " + timeline.name + " has " + track.Type.Name + " settings, and a Unity Tl track has none. Its clips are imported without them.", timeline);
                foreach (var group in track.Clips.GroupBy(c => c.Type))
                {
                    if (!clips.TryGetValue(group.Key, out var mirror))
                    {
                        Debug.LogWarning("Tl: no Unity clip type plays " + group.Key.FullName + ", so its clips on the track " + (track.Name ?? group.Key.Name) + " in " + timeline.name + " are skipped.", timeline);
                        continue;
                    }
                    var template = (TlClipData)Activator.CreateInstance(mirror);
                    var lane = timeline.CreateTrack<TlTrack>(null, track.Name ?? TlMenu.ShortName(template.MenuName));
                    lane.Template = template;
                    foreach (var clip in group)
                    {
                        var item = lane.CreateClip<TlClip>();
                        item.start = clip.Start / (double)rate;
                        item.duration = (clip.End - clip.Start) / (double)rate;
                        if (clip.Name != null)
                            item.displayName = clip.Name;
                        var data = (TlClipData)Activator.CreateInstance(mirror);
                        Fill(data, Unpack(clip.Type, clip.Data), made, typed.Texts, timeline, "the clip at " + item.start.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s");
                        foreach (var chain in chains.Where(c => c.track == trackIndex && c.start == clip.Start))
                        {
                            var link = mirror.GetField(chain.field + "_Param", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                            if (link == null || link.FieldType != typeof(string))
                                Debug.LogWarning("Tl: " + chain.field + " on the clip at " + item.start.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s in " + timeline.name + " is chained to '" + chain.param + "', and the Unity clip cannot chain that field. It keeps its default.", timeline);
                            else
                                link.SetValue(data, chain.param);
                        }
                        ((TlClip)item.asset).Data = data;
                        EditorUtility.SetDirty(item.asset);
                    }
                    EditorUtility.SetDirty(lane);
                }
            }
            foreach (var marker in typed.Markers)
            {
                if (!markers.TryGetValue(marker.Type, out var mirror))
                {
                    Debug.LogWarning("Tl: no Unity marker type plays " + marker.Type.FullName + ", so the marker at tick " + marker.Tick + " in " + timeline.name + " is skipped.", timeline);
                    continue;
                }
                if (timeline.markerTrack == null)
                    timeline.CreateMarkerTrack();
                var item = timeline.markerTrack.CreateMarker<TlMarker>(marker.Tick / (double)rate);
                if (AssetDatabase.Contains(timeline) && !AssetDatabase.Contains(item))
                    AssetDatabase.AddObjectToAsset(item, timeline);
                var data = (TlMarkerData)Activator.CreateInstance(mirror);
                Fill(data, Unpack(marker.Type, marker.Data), made, typed.Texts, timeline, "the marker at tick " + marker.Tick);
                item.Data = data;
                EditorUtility.SetDirty(item);
            }
            var end = typed.Next != null ? TlEnd.Next : typed.Loops ? TlEnd.Loop : typed.Hold ? TlEnd.Hold : TlEnd.Stop;
            var next = typed.Next == null ? null : made.First(t => t.name == typed.Next);
            var channel = typed.Channel == null ? 0 : channels.IndexOf(typed.Channel) + 1;
            if (channel > 15)
            {
                Debug.LogWarning("Tl: " + timeline.name + " plays on channel " + typed.Channel + ", which is channel " + channel + " in its project, and Unity has channels 1 to 15. It plays on no channel.", timeline);
                channel = 0;
            }
            else if (channel > 0 && TlProjectSettings.instance.ChannelName(channel) != typed.Channel)
                Debug.LogWarning("Tl: " + timeline.name + " plays on channel " + typed.Channel + ", which is channel " + channel + " here and is named " + TlProjectSettings.instance.ChannelName(channel) + " in the Tl project settings. Rename it there to export the same name.", timeline);
            TlInspectorModel.SetSettings(timeline, end, next, channel);
            EditorUtility.SetDirty(timeline);
        }

        static void Fill(TlClipData data, object value, List<TimelineAsset> made, List<string> texts, TimelineAsset timeline, string where)
        {
            foreach (var field in data.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                var source = value.GetType().GetField(field.Name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (source == null)
                    continue;
                var read = source.GetValue(value);
                if (field.FieldType == source.FieldType)
                    field.SetValue(data, read);
                else if (read is TlCurve curve && field.FieldType == typeof(AnimationCurve))
                    field.SetValue(data, TlCurveAuthoring.Curve(curve));
                else if (read is TlText text && field.FieldType == typeof(string))
                    field.SetValue(data, text.IsNone ? "" : texts.FirstOrDefault(t => TlText.Of(t) == text) ?? "");
                else if (read is TimelineId id && field.FieldType == typeof(TimelineAsset))
                    field.SetValue(data, id.IsNone || id.Value > made.Count ? null : made[id.Value - 1]);
                else if (read is TlTimeline reference && field.FieldType == typeof(TimelineAsset))
                {
                    var target = reference.IsValid ? Find(reference, made) : null;
                    if (reference.IsValid && target == null)
                        Debug.LogWarning("Tl: " + field.Name + " on " + where + " in " + timeline.name + " names a timeline asset that is not in the import or this project, so it is left empty.", timeline);
                    field.SetValue(data, target);
                }
                else
                    Debug.LogWarning("Tl: " + field.Name + " on " + where + " in " + timeline.name + " is " + source.FieldType.Name + " in the clip and " + field.FieldType.Name + " in Unity, so it is left at its default.", timeline);
            }
        }

        static TimelineAsset Find(TlTimeline reference, List<TimelineAsset> made)
        {
            foreach (var timeline in made)
                if (TlTimelinePacker.AssetOf(timeline).ToAssetId().Equals(reference.Asset) || new global::Unity.Entities.Hash128(UnityEngine.Hash128.Compute(timeline.name).ToString()).ToAssetId().Equals(reference.Asset))
                    return timeline;
            foreach (var guid in AssetDatabase.FindAssets("t:TimelineAsset"))
                if (new global::Unity.Entities.Hash128(guid).ToAssetId().Equals(reference.Asset))
                    return AssetDatabase.LoadAssetAtPath<TimelineAsset>(AssetDatabase.GUIDToAssetPath(guid));
            return null;
        }

        static object Unpack(Type type, byte[] bytes)
        {
            return typeof(TlExport).GetMethod(nameof(UnpackAs), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).MakeGenericMethod(type).Invoke(null, new object[] { bytes });
        }

        static object UnpackAs<T>(byte[] bytes) where T : struct => System.Runtime.InteropServices.MemoryMarshal.Read<T>(bytes);

        static Dictionary<Type, Type> Mirrors(bool marker)
        {
            var mirrors = new Dictionary<Type, Type>();
            foreach (var type in TypeCache.GetTypesDerivedFrom<TlClipData>().OrderBy(t => t.Namespace == "Tl.Generated" ? 0 : 1).ThenBy(t => t.FullName, StringComparer.Ordinal))
            {
                if (type.IsAbstract || type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) == null || typeof(TlMarkerData).IsAssignableFrom(type) != marker)
                    continue;
                var clip = ((TlClipData)Activator.CreateInstance(type)).ClipType;
                if (clip != null && !mirrors.ContainsKey(clip))
                    mirrors.Add(clip, type);
            }
            return mirrors;
        }

        static IEnumerable<string> Files(string directory, List<string> patterns)
        {
            var files = new List<string>();
            foreach (var pattern in patterns)
            {
                var path = Path.Combine(directory, pattern);
                var found = pattern.IndexOfAny(new[] { '*', '?' }) < 0
                    ? new[] { path }
                    : Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path), pattern.Contains("**") ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
                foreach (var file in found.Select(f => Path.GetFullPath(f)))
                {
                    if (!File.Exists(file))
                        throw new InvalidOperationException("Import stopped. The project lists " + pattern + ", but that file is missing.");
                    if (!files.Contains(file))
                        files.Add(file);
                }
            }
            return files;
        }

        static string NameOf(string json, string file)
        {
            using (var document = System.Text.Json.JsonDocument.Parse(json))
                if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && document.RootElement.TryGetProperty("name", out var name) && name.ValueKind == System.Text.Json.JsonValueKind.String && name.GetString().Length > 0)
                    return name.GetString();
            return Path.GetFileNameWithoutExtension(file);
        }

        public static List<string> Export(IReadOnlyList<TimelineAsset> timelines, string path)
        {
            var rate = TlProjectSettings.instance.TicksPerSecond;
            var catalog = TlTimelinePacker.Catalog;
            var baker = new TlBaker(null, Entity.Null, new HashSet<ComponentType>(), null);
            var blobs = new List<BlobAssetReference<TlTimelineBlob>>();
            try
            {
                foreach (var timeline in TlDirectorTimelines.Closure(timelines))
                    if (TlDirectorTimelines.HasTl(timeline))
                        blobs.Add(TlTimelinePacker.Pack(timeline, rate, catalog, ref baker, timeline, out _));
                using var library = new TlLibrary();
                var errors = new List<string>();
                if (!library.Add(blobs, errors))
                    throw new InvalidOperationException(errors.Count > 0 ? errors[0] : "Tl: nothing to export.");
                File.WriteAllBytes(path, library.Bytes);
                var chained = new HashSet<string>(StringComparer.Ordinal);
                foreach (var blob in blobs)
                    for (var i = 0; i < blob.Value.Params.Length; i++)
                        chained.Add(blob.Value.Params[i].Name.ToString());
                WarnUnchained(chained);
                var names = new List<string>();
                foreach (var pair in library.Ids.OrderBy(p => p.Value))
                    foreach (var blob in blobs)
                        if (blob.Value.Asset == pair.Key)
                        {
                            names.Add(TlTimelineBlobs.NameOf(ref blob.Value));
                            break;
                        }
                return names;
            }
            finally
            {
                foreach (var blob in blobs)
                    blob.Dispose();
            }
        }
    }
}
