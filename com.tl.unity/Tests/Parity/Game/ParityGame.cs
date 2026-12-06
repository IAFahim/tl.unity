using ParityPack;
using Tl;

namespace ParityGame
{
    [TlState]
    public partial struct Stage
    {
        public int Offset;
    }

    [TlClip("Parity/Line")]
    public struct LineClip
    {
        public int Line;
    }

    [TlClip("Parity/Reel")]
    public struct ReelClip : IBlend<ReelClip>
    {
        public int Reel;

        public void Blend(in ReelClip first, in ReelClip second, float factor, out ReelClip result)
            => result = new ReelClip { Reel = first.Reel + (int)((second.Reel - first.Reel) * factor) };
    }

    [TlClip("Parity/Batch")]
    public struct BatchClip
    {
        public int Value;
    }

    public struct BatchTrack : ITlTrack<BatchClip>
    {
        [Pulse(typeof(ScorePulse), On = ClipEvent.Start)]
        public static int Fire(in TlFrame<BatchClip> frame) => frame.Clip.Value;
    }

    [TlClip("Parity/Interrupt")]
    public struct InterruptClip
    {
        public int Value;
    }

    public struct InterruptTrack : ITlTrack<InterruptClip>
    {
        [Pulse(typeof(ScorePulse), On = ClipEvent.End)]
        public static int Fire(in TlFrame<InterruptClip> frame) => frame.Direction * frame.Clip.Value;
    }

    public struct LineTrack : ITlTrack<LineClip>
    {
        [Feeds(typeof(Caption))]
        public static int Which(in TlFrame<LineClip> frame, in Stage stage) => frame.Clip.Line + stage.Offset;
    }

    public struct ReelTrack : ITlTrack<ReelClip>
    {
        [Feeds(typeof(Reel))]
        public static int Which(in TlFrame<ReelClip> frame, in Stage stage) => frame.Clip.Reel + stage.Offset;
    }
}
