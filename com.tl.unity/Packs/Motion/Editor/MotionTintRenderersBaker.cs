using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Playables;

namespace TlPacks.Motion.Editor
{
    [BakingType]
    public struct ChildRendererToTint : IBufferElementData
    {
        public Entity Renderer;
    }

    public sealed class MotionTintRenderersBaker : Baker<PlayableDirector>
    {
        public override void Bake(PlayableDirector director)
        {
            var renderers = new List<Renderer>();
            GetComponentsInChildren(renderers);
            var rendererEntities = new List<Entity>();
            foreach (var renderer in renderers)
                if (renderer.gameObject != director.gameObject && GetComponentInParent<PlayableDirector>(renderer.gameObject) == director)
                    rendererEntities.Add(GetEntity(renderer.gameObject, TransformUsageFlags.Renderable));
            if (rendererEntities.Count == 0)
                return;
            var children = AddBuffer<ChildRendererToTint>(GetEntity(TransformUsageFlags.Dynamic));
            foreach (var rendererEntity in rendererEntities)
                children.Add(new ChildRendererToTint { Renderer = rendererEntity });
        }
    }
}
