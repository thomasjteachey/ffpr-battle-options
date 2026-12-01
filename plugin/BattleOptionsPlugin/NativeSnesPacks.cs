using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PrKit;

namespace BattleOptions
{
    // Magicite scans its import directory once during startup. Mount our copies before its first Update.
    static class NativeSnesPacks
    {
        const string Stamp = ".battle-options-external";
        internal sealed record Coverage(HashSet<string> Sprites, HashSet<string> Atlases);
        internal static Coverage Party, Enemies;

        internal static bool Offered(string folder) => File.Exists(Path.Combine(folder, "party-magicite", Stamp)) ||
            File.Exists(Path.Combine(folder, "enemies-magicite", Stamp));

        internal static void Apply(string local, string shipped, bool party, bool enemies)
        {
            var import = MagiciteDir.ImportDir;
            var plugins = Path.Combine(Game.BepInExDir, "plugins");
            bool magicite = Directory.Exists(plugins) && Directory.EnumerateFiles(plugins, "Magicite.dll", SearchOption.AllDirectories).Any();
            Party = Mount(local, shipped, import, "party", magicite && party);
            Enemies = Mount(local, shipped, import, "enemies", magicite && enemies);
        }

        static Coverage Mount(string local, string shipped, string import, string category, bool wanted)
        {
            string pack = category + "-magicite";
            var source = Path.Combine(local, pack);
            if (!File.Exists(Path.Combine(source, Stamp))) source = Path.Combine(shipped, pack);
            var target = Path.Combine(import, "BattleOptions-SNES-" + category);
            var sourceStamp = Path.Combine(source, Stamp);
            var targetStamp = Path.Combine(target, Stamp);
            try
            {
                wanted &= File.Exists(sourceStamp);
                if (Directory.Exists(target) && !File.Exists(targetStamp))
                    throw new IOException($"{target} is already in use");
                if (!wanted)
                {
                    if (File.Exists(targetStamp)) Directory.Delete(target, true);
                    return null;
                }
                if (!File.Exists(targetStamp) || File.ReadAllText(targetStamp) != File.ReadAllText(sourceStamp))
                {
                    Directory.CreateDirectory(import);
                    var staging = Path.Combine(Path.GetDirectoryName(import), "BattleOptions-SNES-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                        {
                            string relative = Path.GetRelativePath(source, file);
                            var copy = Path.Combine(staging, relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(copy));
                            File.Copy(file, copy);
                        }
                        if (File.Exists(targetStamp)) Directory.Delete(target, true);
                        Directory.Move(staging, target);
                    }
                    finally
                    {
                        if (Directory.Exists(staging)) Directory.Delete(staging, true);
                    }
                }
                using var coverage = JsonDocument.Parse(File.ReadAllText(targetStamp));
                var root = coverage.RootElement;
                HashSet<string> Keys(string name) => new(root.GetProperty(name).EnumerateArray().Select(e => e.GetString()),
                    StringComparer.OrdinalIgnoreCase);
                var result = new Coverage(Keys("sprites"), Keys("atlases"));
                Kit.Info($"[snes art] Magicite {category}: {result.Sprites.Count} sprites and {result.Atlases.Count} atlases");
                return result;
            }
            catch (Exception e)
            {
                Kit.Warn($"[snes art] Magicite {category}: {e.Message}");
                return null;
            }
        }
    }
}
