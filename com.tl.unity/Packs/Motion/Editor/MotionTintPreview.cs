using System.Collections.Generic;
using Tl.Pack.Motion;
using Tl.Unity.Editor;
using Unity.Entities;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;

namespace TlPacks.Motion.Editor
{
    [InitializeOnLoad]
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public static class MotionTintPreview
    {
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        static readonly int LegacyColor = Shader.PropertyToID("_Color");
        static readonly Dictionary<PlayableDirector, List<(Renderer renderer, MaterialPropertyBlock before)>> s_Tinted = new Dictionary<PlayableDirector, List<(Renderer, MaterialPropertyBlock)>>();

        static MotionTintPreview()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess())
                return;
            TlPreview.Previewed += ShowTint;
            TlPreview.PreviewEnded += PutBack;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
        }

        static void Release()
        {
            foreach (var director in new List<PlayableDirector>(s_Tinted.Keys))
                PutBack(director);
            TlPreview.Previewed -= ShowTint;
            TlPreview.PreviewEnded -= PutBack;
            AssemblyReloadEvents.beforeAssemblyReload -= Release;
        }

        public static List<Renderer> RenderersTintedBy(PlayableDirector director)
        {
            var tinted = new List<Renderer>();
            foreach (var renderer in director.GetComponentsInChildren<Renderer>())
                if (renderer.gameObject == director.gameObject || renderer.GetComponentInParent<PlayableDirector>() == director)
                    tinted.Add(renderer);
            return tinted;
        }

        static void ShowTint(EntityManager entities, Entity entity, PlayableDirector director)
        {
            if (director == null || !entities.HasComponent<Tint>(entity))
                return;
            var tint = entities.GetComponentData<Tint>(entity);
            if (tint.Has == 0)
            {
                PutBack(director);
                return;
            }
            if (!s_Tinted.TryGetValue(director, out var shown))
            {
                shown = new List<(Renderer, MaterialPropertyBlock)>();
                foreach (var renderer in RenderersTintedBy(director))
                {
                    var before = new MaterialPropertyBlock();
                    renderer.GetPropertyBlock(before);
                    shown.Add((renderer, before));
                }
                s_Tinted[director] = shown;
            }
            var color = new Color(tint.Color.R, tint.Color.G, tint.Color.B, tint.Color.A);
            foreach (var (renderer, _) in shown)
            {
                if (renderer == null)
                    continue;
                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                block.SetColor(BaseColor, color);
                block.SetColor(LegacyColor, color);
                renderer.SetPropertyBlock(block);
            }
        }

        static void PutBack(PlayableDirector director)
        {
            if (ReferenceEquals(director, null) || !s_Tinted.TryGetValue(director, out var shown))
                return;
            foreach (var (renderer, before) in shown)
                if (renderer != null)
                    renderer.SetPropertyBlock(before.isEmpty ? null : before);
            s_Tinted.Remove(director);
        }
    }
}
