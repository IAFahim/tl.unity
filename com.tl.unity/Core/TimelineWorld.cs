namespace Tl;

public sealed partial class TimelineWorld
{
    public TimelineWorld() => PlaybackEpoch = NextPlaybackEpoch();
}
