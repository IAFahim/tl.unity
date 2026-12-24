using KindPure;

namespace TlPhone
{
    public static class ShapeWorld
    {
        const int TimelineCount = 500;
        const int ShortestDuration = 30;

        public static PureWorld Make(byte[] library, int rows, int active)
        {
            var game = new PureWorld(rows, library, true);
            for (var e = 0; e < rows; e++)
                for (var k = 0; k < active; k++)
                    game.Start(e, (ushort)(1 + (e * 7 + k * 13) % TimelineCount), (ushort)((e * 31 + k * 17) % ShortestDuration));
            return game;
        }
    }
}
