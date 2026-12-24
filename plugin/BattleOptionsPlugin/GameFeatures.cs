using System;
using System.Collections.Generic;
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
        // Display (PixelCrt.cs: Modern / Pixel Perfect / CRT): every game draws its field, world map and battles
        // through the same render targets and composite (Last.Camera), so it's offered wherever the mod runs
        internal static bool HasCrtFilter => Supported;
        // A mod with its own save list is installed (a randomizer, a hack's port): its story, chests or start aren't the
        // plain game's. Every such mod publishes its save tag as it loads (PrKit/ModSaves.cs), so ask after loading.
        internal static bool OtherGame =>
            AppDomain.CurrentDomain.GetData(BugReport.SaveTagsKey) is List<string> tags && tags.Count > 0;
    }
}
