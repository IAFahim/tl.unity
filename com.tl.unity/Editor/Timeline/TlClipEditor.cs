using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Tl.Unity.Editor
{
    [CustomEditor(typeof(TlClip))]
    public sealed class TlClipEditor : UnityEditor.Editor
    {
        public const string MissingType = "This clip's code was not found (a compile error, or the clip type was renamed or removed). Its values are kept; fix the code to edit them.";
        public const string Unchained = "Baked value";

        public static System.Func<string, string> LiveValue;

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
                EditorGUILayout.HelpBox("This kind is precombined. A chained clip plays per entity instead, which costs more per entity.", MessageType.Info);
        }

        static global::Tl.ParamType TypeOf(SerializedProperty field) => field.propertyType switch
        {
            SerializedPropertyType.Float => global::Tl.ParamType.Float,
            SerializedPropertyType.Boolean => global::Tl.ParamType.Bool,
            _ => global::Tl.ParamType.Int,
        };
    }
}
