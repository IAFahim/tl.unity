using System;
using UnityEngine.Playables;

namespace Tl.Unity
{
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public static class TlPreviewHook
    {
        public static Action<PlayableDirector> Evaluate;
        public static Action<PlayableDirector> MixerDestroyed;
        static Playable previousRoot;
        static ulong previousFrame;

        internal static void Dispatch(PlayableGraph graph, ulong frame, ref PlayableDirector owner)
        {
            var root = graph.GetRootPlayable(0);
            if (previousFrame == frame && previousRoot.Equals(root)) return;
            if (!(graph.GetResolver() is PlayableDirector director)) return;
            previousRoot = root;
            previousFrame = frame;
            owner = director;
            Evaluate(director);
        }
    }

    public sealed class TlPreviewMixer : PlayableBehaviour
    {
        PlayableDirector owner;

        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            if (UnityEngine.Application.isPlaying || TlPreviewHook.Evaluate == null)
                return;
            TlPreviewHook.Dispatch(playable.GetGraph(), info.frameId, ref owner);
        }

        public override void OnPlayableDestroy(Playable playable)
        {
            if (!ReferenceEquals(owner, null)) TlPreviewHook.MixerDestroyed?.Invoke(owner);
            owner = null;
        }
    }
}

namespace Tl.Unity
{
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public static class TlPreviewProperties
    {
        public static readonly string[] Transform =
        {
            "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z",
            "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w",
            "m_LocalScale.x", "m_LocalScale.y", "m_LocalScale.z",
        };
    }
}
