using System;

namespace BattleOptions
{
    // The arithmetic of GuestWindows.cs, free of the game (BattleOptions.Tests checks it). Rectangles are x, y (up), width, height.
    readonly record struct Box(float X, float Y, float W, float H)
    {
        public float Right => X + W;
        public float Top => Y + H;
        public bool Empty => W <= 0f || H <= 0f;
        public Box With(Box b)
        {
            if (Empty) return b;
            if (b.Empty) return this;
            float x = Math.Min(X, b.X), y = Math.Min(Y, b.Y);
            return new Box(x, y, Math.Max(Right, b.Right) - x, Math.Max(Top, b.Top) - y);
        }
        public Box Inset(float by) => new Box(X + by, Y + by, W - 2f * by, H - 2f * by);
        public bool Touches(Box b) => X < b.Right && b.X < Right && Y < b.Top && b.Y < Top;
        public bool Holds(Box b, float slack) => b.X >= X - slack && b.Y >= Y - slack && b.Right <= Right + slack && b.Top <= Top + slack;
    }

    static class GuestRules
    {
        // a scene, a film or a curtain rather than a window: it covers the screen and is left alone
        internal static bool FillsScreen(Box drawn, Box screen) => drawn.W >= .8f * screen.W && drawn.H >= .8f * screen.H;

        // A window for the menu's column, not a message across the screen: the column would shrink that to an unreadable line.
        internal static bool Suits(Box window, float columnWidth) => !window.Empty && window.W <= 2f * columnWidth;

        // how tall a window is when it is as wide as the menu's column, no taller than most
        internal static float RoomFor(Box window, float columnWidth, float most) =>
            window.Empty ? 0f : Math.Min(most, columnWidth * window.H / window.W);

        // where a window goes: whole, in its own proportions, as large as the place allows (never larger than it was), centred
        internal static Box Into(Box window, Box place)
        {
            float scale = Math.Min(1f, Math.Min(place.W / window.W, place.H / window.H));
            float w = window.W * scale, h = window.H * scale;
            return new Box(place.X + (place.W - w) / 2f, place.Y + (place.H - h) / 2f, w, h);
        }

        // a window that runs off the screen comes back in, smaller only when the screen can't hold it
        internal static Box OnScreen(Box window, Box screen)
        {
            var at = window;
            if (at.W > screen.W || at.H > screen.H)
            {
                float scale = Math.Min(screen.W / at.W, screen.H / at.H);
                at = new Box(at.X, at.Y, at.W * scale, at.H * scale);
            }
            float x = Math.Min(Math.Max(at.X, screen.X), screen.Right - at.W);
            float y = Math.Min(Math.Max(at.Y, screen.Y), screen.Top - at.H);
            return new Box(x, y, at.W, at.H);
        }

        // The menu's right-hand column with a window of another mod under it: the time and gil windows come down to their lines,
        // the commands take what is left.
        internal const float LineWindow = 68f, TwoLineWindow = 100f;
        internal static (float Commands, float Time, float Counters) Column(float height, float gap, float room, float time, bool steps)
        {
            time = Math.Min(time, LineWindow);
            float counters = steps ? TwoLineWindow : LineWindow;
            return (height - time - counters - room - 3f * gap, time, counters);
        }
    }
}
