using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Tl.Unity.Editor
{
    [InitializeOnLoad]
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    static class TlTimelineSection
    {
        static readonly GUIContent ChannelLabel = new GUIContent("Channel", "Only one timeline plays per channel: starting another one on the same channel replaces it. None means no channel.");
        static readonly GUIContent EndLabel = new GUIContent("When it ends", "Stop, Loop, hold the last frame, or play the next timeline.");
        static readonly GUIContent NextLabel = new GUIContent("Play next", "The timeline that starts when this one ends.");

        static TlTimelineSection()
        {
            UnityEditor.Editor.finishedDefaultHeaderGUI += Draw;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
        }

        static void Release()
        {
            UnityEditor.Editor.finishedDefaultHeaderGUI -= Draw;
            AssemblyReloadEvents.beforeAssemblyReload -= Release;
        }

        static string[] BuildChannels()
        {
            var names = new string[TlProjectSettings.ChannelCount + 1];
            names[0] = "None";
            for (var i = 1; i < names.Length; i++)
                names[i] = TlProjectSettings.instance.HasCustomChannelName(i) ? TlProjectSettings.instance.ChannelName(i) + " (" + i + ")" : "Channel " + i;
            return names;
        }

        static void Draw(UnityEditor.Editor editor)
        {
            if (editor.targets.Length != 1 || !(editor.target is TimelineAsset timeline))
                return;
            var settings = TlDirectorTimelines.Settings(timeline);
            var end = settings != null ? settings.End : TlEnd.Stop;
            var next = settings != null ? settings.Next : null;
            var channel = settings != null ? settings.Channel : 0;
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Tl", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUI.BeginChangeCheck();
                channel = EditorGUILayout.Popup(ChannelLabel, Mathf.Clamp(channel, 0, TlProjectSettings.ChannelCount), BuildChannels());
                end = (TlEnd)EditorGUILayout.EnumPopup(EndLabel, end);
                if (end == TlEnd.Next)
                    next = (TimelineAsset)EditorGUILayout.ObjectField(NextLabel, next, typeof(TimelineAsset), false);
                if (EditorGUI.EndChangeCheck())
                    TlInspectorModel.SetSettings(timeline, end, end == TlEnd.Next ? next : null, channel);
                var hint = TlInspectorModel.FrameRateHint(timeline, TlProjectSettings.instance.TicksPerSecond);
                if (hint != null)
                {
                    EditorGUILayout.HelpBox(hint, MessageType.Info);
                    if (GUILayout.Button("Use " + TlProjectSettings.instance.TicksPerSecond + " frames per second"))
                    {
                        Undo.RecordObject(timeline, "Tl Frame Rate");
                        var editorSettings = timeline.editorSettings;
                        editorSettings.frameRate = TlProjectSettings.instance.TicksPerSecond;
                        EditorUtility.SetDirty(timeline);
                    }
                }
                var status = TlInspectorModel.Status(timeline);
                if (TlInspectorModel.EndProblem(TlDirectorTimelines.Settings(timeline)) != null)
                    EditorGUILayout.HelpBox(status, MessageType.Warning);
                else
                    EditorGUILayout.LabelField("Status", status, EditorStyles.wordWrappedLabel);
            }
        }
    }

    [CustomEditor(typeof(PlayableDirector))]
    [CanEditMultipleObjects]
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public sealed class TlDirectorEditor : UnityEditor.Editor
    {
        const string FoldoutKey = "Tl.DirectorFoldout";
        static readonly Type UnityDirectorEditor = Type.GetType("UnityEditor.DirectorEditor, UnityEditor");
        UnityEditor.Editor _unity;

        void OnDisable()
        {
            if (_unity != null)
                DestroyImmediate(_unity);
        }

        public override void OnInspectorGUI()
        {
            if (UnityDirectorEditor != null)
            {
                if (_unity == null)
                    _unity = CreateEditor(targets, UnityDirectorEditor);
                _unity.OnInspectorGUI();
            }
            else
                DrawDefaultInspector();
            if (targets.Length != 1)
                return;
            var director = (PlayableDirector)target;
            var also = director.GetComponent<TlAlsoPlays>();
            var plays = TlInspectorModel.Plays(director, also);
            var hasTl = plays.Exists(TlDirectorTimelines.HasTl);
            var open = SessionState.GetBool(FoldoutKey, true);
            open = EditorGUILayout.Foldout(open, "Tl", true);
            SessionState.SetBool(FoldoutKey, open);
            if (!open)
                return;
            using (new EditorGUI.IndentLevelScope())
            {
                foreach (var message in TlInspectorModel.DirectorMessages(director, also))
                    EditorGUILayout.HelpBox(message, MessageType.Warning);
                DrawAlsoPlays(director, also);
                if (hasTl)
                {
                    EditorGUILayout.HelpBox("For Tl tracks, set looping on the Timeline asset under Tl > When it ends.", MessageType.Info);
                    var names = string.Join(", ", plays.ConvertAll(t => t.name));
                    EditorGUILayout.LabelField("Plays", names, EditorStyles.wordWrappedLabel);
                }
            }
        }

        void DrawAlsoPlays(PlayableDirector director, TlAlsoPlays also)
        {
            EditorGUILayout.LabelField(new GUIContent("Also Plays", "Timelines this object can play besides its Playable, for example when code or another timeline starts them."));
            using (new EditorGUI.IndentLevelScope())
            {
                var count = also == null ? 0 : also.Timelines.Count;
                for (var i = 0; i < count; i++)
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    var current = also.Timelines[i];
                    var picked = (TimelineAsset)EditorGUILayout.ObjectField(current, typeof(TimelineAsset), false);
                    var onAwake = current != null && also.PlayOnAwake.Contains(current);
                    var playOnAwake = GUILayout.Toggle(onAwake, new GUIContent("Play On Awake", "Start this timeline by itself when the scene loads, next to the Playable."), GUILayout.Width(110));
                    var remove = GUILayout.Button("-", GUILayout.Width(22));
                    EditorGUILayout.EndHorizontal();
                    if (EditorGUI.EndChangeCheck() || remove)
                    {
                        Undo.RecordObject(also, "Also Plays");
                        var ticked = also.PlayOnAwake.IndexOf(current);
                        if (remove)
                        {
                            also.Timelines.RemoveAt(i);
                            if (ticked >= 0)
                                also.PlayOnAwake.RemoveAt(ticked);
                        }
                        else
                        {
                            also.Timelines[i] = picked;
                            if (playOnAwake && picked != null && ticked >= 0)
                                also.PlayOnAwake[ticked] = picked;
                            else if (playOnAwake && picked != null)
                                also.PlayOnAwake.Add(picked);
                            else if (ticked >= 0)
                                also.PlayOnAwake.RemoveAt(ticked);
                        }
                        EditorUtility.SetDirty(also);
                        GUIUtility.ExitGUI();
                    }
                }
                var onlyOnAwake = also == null ? 0 : also.PlayOnAwake.Count;
                for (var i = 0; i < onlyOnAwake; i++)
                {
                    var notListed = also.PlayOnAwake[i];
                    if (also.Timelines.Contains(notListed))
                        continue;
                    EditorGUILayout.BeginHorizontal();
                    using (new EditorGUI.DisabledScope(true))
                        EditorGUILayout.ObjectField(notListed, typeof(TimelineAsset), false);
                    GUILayout.Label(new GUIContent("Play On Awake", "Listed only under Play On Awake; it still starts when the scene loads."), GUILayout.Width(110));
                    var removeNotListed = GUILayout.Button("-", GUILayout.Width(22));
                    EditorGUILayout.EndHorizontal();
                    if (removeNotListed)
                    {
                        Undo.RecordObject(also, "Also Plays");
                        also.PlayOnAwake.RemoveAt(i);
                        EditorUtility.SetDirty(also);
                        GUIUtility.ExitGUI();
                    }
                }
                EditorGUI.BeginChangeCheck();
                var added = (TimelineAsset)EditorGUILayout.ObjectField("Add", null, typeof(TimelineAsset), false);
                if (EditorGUI.EndChangeCheck() && added != null)
                {
                    also = TlInspectorModel.AlsoPlays(director, true);
                    Undo.RecordObject(also, "Also Plays");
                    also.Timelines.Add(added);
                    EditorUtility.SetDirty(also);
                }
            }
        }
    }
}
