using PrKit;

namespace BattleOptions
{
    // Capabilities offered by Battle Options for the running game's profile.
    internal static class GameFeatures
    {
        internal static bool Supported => HasNesArt || HasSnesArt;
        internal static bool HasNesArt => Game.Current is PrGame.FF1 or PrGame.FF2 or PrGame.FF3;
        internal static bool HasSnesArt => Game.Current is PrGame.FF4 or PrGame.FF5 or PrGame.FF6;
        internal static string ArtSystem => HasNesArt ? "NES" : "SNES";
        internal static bool HasAtb => AtbDisplayHooks.HasGauge;
        internal static bool HasCastBars => HasAtb && Game.Current != PrGame.FF5;
        internal static bool HasEnemyGlow => HasAtb;
        internal static bool HasEnemyItems => HasAtb;
        internal static bool HasEsperRespec => Game.Current == PrGame.FF6;
        // the CRT Filter (PixelCrt.cs): each game once it has been checked there
        internal static bool HasCrtFilter => Game.Current == PrGame.FF6;
    }
}
