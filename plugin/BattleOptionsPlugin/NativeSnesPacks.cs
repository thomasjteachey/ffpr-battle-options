using System;
using System.IO;
using PrKit;

namespace BattleOptions
{
    // Older Battle Options releases copied imported sprites into Magicite's startup directory.
    // Remove only our stamped folders so Magicite does not hold those sprites after the live
    // ArtSwap layers take over. Other Magicite mods are untouched.
    static class NativeSnesPacks
    {
        const string Stamp = ".battle-options-external";

        internal static bool Offered(string folder) => File.Exists(Path.Combine(folder, "party-magicite", Stamp)) ||
            File.Exists(Path.Combine(folder, "enemies-magicite", Stamp));

        internal static void UnmountLegacy()
        {
            foreach (var category in new[] { "party", "enemies" })
            {
                var target = Path.Combine(MagiciteDir.ImportDir, "BattleOptions-SNES-" + category);
                if (!File.Exists(Path.Combine(target, Stamp))) continue;
                try { Directory.Delete(target, true); }
                catch (Exception e) { Kit.Warn($"[snes art] old Magicite {category} pack: {e.Message}"); }
            }
        }
    }
}
