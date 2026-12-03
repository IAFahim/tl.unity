using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Tl.Unity.Editor
{
    [CustomEditor(typeof(TlClip))]
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public sealed class TlClipEditor : UnityEditor.Editor
    {
        public const string MissingType = "This clip's code was not found (a compile error, or the clip type was renamed or removed). Its values are kept; fix the code to edit them.";
        public const string Unchained = "Baked value";

        public static System.Func<string, string> LiveValue;

        public static System.Action<TlChainRequest> ChainToHost;

        public sealed class TlChainRequest
        {
            public UnityEngine.Object Clip;
            public string ParamPath;
            public string Field;
            public string Suggested;
            public global::Tl.ParamType Type;
            public Rect Button;
        }

        public static string ParamNameFor(string field)
        {
            var name = new System.Text.StringBuilder();
            for (var i = 0; i < field.Length; i++)
            {
                var c = field[i];
                if (char.IsUpper(c) && i > 0 && field[i - 1] != '_' && !char.IsUpper(field[i - 1]))
                    name.Append('_');
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')
                    name.Append(char.ToLowerInvariant(c));
            }
            if (name.Length == 0 || (name[0] >= '0' && name[0] <= '9'))
                name.Insert(0, '_');
            return name.ToString();
        }

        public const double LiveEvery = 0.25;

        readonly Dictionary<string, (double at, string text)> _live = new Dictionary<string, (double, string)>();

        public override bool RequiresConstantRepaint() => EditorApplication.isPlaying && LiveValue != null;

        string Live(string param)
        {
            var now = EditorApplication.timeSinceStartup;
            if (!_live.TryGetValue(param, out var shown) || now - shown.at >= LiveEvery)
                _live[param] = shown = (now, LiveValue?.Invoke(param));
            return shown.text;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var data = serializedObject.FindProperty(nameof(TlClip.Data));
            if (data == null || data.managedReferenceValue == null)
            {
                EditorGUILayout.HelpBox(MissingType, MessageType.Warning);
                return;
            }
            var precombined = Precombined((data.managedReferenceValue as TlClipData)?.ClipType);
            var end = data.GetEndProperty();
            var field = data.Copy();
            var enter = true;
            while (field.NextVisible(enter) && !SerializedProperty.EqualContents(field, end))
            {
                enter = false;
                var chain = data.FindPropertyRelative(field.name + "_Param");
                if (chain == null || chain.propertyType != SerializedPropertyType.String)
                {
                    EditorGUILayout.PropertyField(field, true);
                    continue;
                }
                DrawChained(field, chain, precombined);
            }
            serializedObject.ApplyModifiedProperties();
        }

        public static bool Precombined(System.Type clipType)
        {
            var kind = clipType == null ? null : (global::Tl.TimelineKindAttribute)System.Attribute.GetCustomAttribute(clipType, typeof(global::Tl.TimelineKindAttribute));
            return kind != null && (kind.Associative || kind.Combine != global::Tl.KindCombine.Custom);
        }

        void DrawChained(SerializedProperty field, SerializedProperty chain, bool precombined)
        {
            var wanted = TypeOf(field);
            var names = new List<string> { Unchained };
            foreach (var param in TlProjectSettings.instance.Params)
                if (param.Type == wanted)
                    names.Add(param.Name);
            var current = chain.stringValue;
            var chained = !string.IsNullOrEmpty(current);
            var index = chained ? names.IndexOf(current) : 0;
            if (index < 0)
            {
                names.Add(current);
                index = names.Count - 1;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                var label = new GUIContent(field.displayName + (chained ? " (default)" : ""), chained ? "Plays the value of param " + current + " for each entity; this number is used when the entity has no value for it." : field.tooltip);
                EditorGUILayout.PropertyField(field, label, true);
                var picked = EditorGUILayout.Popup(index, names.ToArray(), GUILayout.Width(120));
                if (picked != index)
                    chain.stringValue = picked == 0 ? string.Empty : names[picked];
                if (ChainToHost != null && GUILayout.Button(new GUIContent("Chain…", "Chain " + field.displayName + " to a value of the game, through the host's picker."), GUILayout.Width(56)))
                    ChainToHost(new TlChainRequest
                    {
                        Clip = serializedObject.targetObject,
                        ParamPath = chain.propertyPath,
                        Field = field.displayName,
                        Suggested = chained ? current : ParamNameFor(field.name),
                        Type = wanted,
                        Button = GUILayoutUtility.GetLastRect(),
                    });
            }
            if (!chained)
                return;
            if (!TlProjectSettings.instance.TryParamType(current, out var type))
                EditorGUILayout.HelpBox("'" + current + "' is not a param in Project Settings > Tl, so the clip plays its baked value. Add it there or pick another.", MessageType.Warning);
            else if (type != wanted)
                EditorGUILayout.HelpBox("'" + current + "' is a " + type + " param but " + field.displayName + " needs a " + wanted + " one, so the clip plays its baked value.", MessageType.Warning);
            else if (EditorApplication.isPlaying && Live(current) is string live)
                EditorGUILayout.HelpBox(live, MessageType.Info);
            if (precombined)
                EditorGUILayout.HelpBox("This kind is precombined. Entities with a param row play this clip per entity, which costs them more; entities without params keep the precombined tables.", MessageType.Info);
        }

        static global::Tl.ParamType TypeOf(SerializedProperty field) => field.propertyType switch
        {
            SerializedPropertyType.Float => global::Tl.ParamType.Float,
            SerializedPropertyType.Boolean => global::Tl.ParamType.Bool,
            _ => global::Tl.ParamType.Int,
        };
    }
}
