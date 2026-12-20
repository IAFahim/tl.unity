using System;
using UnityEditor.Timeline;
using UnityEngine.Timeline;

namespace Tl.Unity.Editor
{
    [CustomTimelineEditor(typeof(TlClip))]
    public sealed class TlClipTimelineEditor : ClipEditor
    {
        public const string EaseDoesNothing = "Ease In and Ease Out do nothing in Tl: a clip alone always plays at full strength. To hand over smoothly, overlap two clips on one track.";
        public const string BlendCurveDoesNothing = "A custom blend curve does nothing in Tl: overlapping clips crossfade in equal steps from the first tick of the overlap to its last.";
        public const string KeepsTheFirstClip = " has no IBlend, so where two of its clips overlap Tl keeps the earlier clip until it ends instead of blending them. Give the clip type IBlend to crossfade.";

        public override ClipDrawOptions GetClipOptions(TimelineClip clip)
        {
            var options = base.GetClipOptions(clip);
            var problem = IgnoredByTl(clip) ?? OverlapKeepsTheFirstClip(clip);
            if (problem != null)
                options.errorText = problem;
            return options;
        }

        static bool OverlapsIn(TimelineClip clip, uint rate) => clip.hasBlendIn &&
            TlTimelinePacker.Ticks(clip.start, rate) < TlTimelinePacker.Ticks(clip.start + clip.blendInDuration, rate);

        static bool OverlapsOut(TimelineClip clip, uint rate) => clip.hasBlendOut &&
            TlTimelinePacker.Ticks(clip.end - clip.blendOutDuration, rate) < TlTimelinePacker.Ticks(clip.end, rate);

        public static string IgnoredByTl(TimelineClip clip) => IgnoredByTl(clip, TlProjectSettings.instance.TicksPerSecond);

        internal static string IgnoredByTl(TimelineClip clip, uint rate)
        {
            if (clip.easeInDuration > 0 && !clip.hasBlendIn || clip.easeOutDuration > 0 && !clip.hasBlendOut)
                return EaseDoesNothing;
            if (OverlapsIn(clip, rate) && clip.blendInCurveMode == TimelineClip.BlendCurveMode.Manual
                || OverlapsOut(clip, rate) && clip.blendOutCurveMode == TimelineClip.BlendCurveMode.Manual)
                return BlendCurveDoesNothing;
            return null;
        }

        public static string OverlapKeepsTheFirstClip(TimelineClip clip)
        {
            var rate = TlProjectSettings.instance.TicksPerSecond;
            if (!OverlapsIn(clip, rate) && !OverlapsOut(clip, rate))
                return null;
            var clipType = (clip.asset as TlClip)?.Data?.ClipType;
            if (clipType == null || Blends(clipType))
                return null;
            return TlMenu.ShortName((clip.asset as TlClip).Data.MenuName) + KeepsTheFirstClip;
        }

        public static bool Blends(Type clipType)
        {
            try
            {
                return typeof(global::Tl.IBlend<>).MakeGenericType(clipType).IsAssignableFrom(clipType);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
