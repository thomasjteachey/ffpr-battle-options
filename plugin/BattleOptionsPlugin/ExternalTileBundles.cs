using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using HarmonyLib;
using PrKit;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace BattleOptions
{
    // Addressables keeps bundles cached between maps. Pick an entire verified profile at startup.
    static class ExternalTileBundles
    {
        static readonly Dictionary<string, string> replacements = new(StringComparer.OrdinalIgnoreCase);
        internal static bool Present { get; private set; }
        internal static bool Active { get; private set; }

        internal static void Install(Harmony harmony, string externalFolder, bool enabled)
        {
            string folder = Path.Combine(externalFolder, "tile_bundles");
            string manifest = Path.Combine(folder, "bundles.json");
            Present = File.Exists(manifest);
            if (!Present) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
                string stockFolder = Path.Combine(Game.StreamingAssets, "aa", "StandaloneWindows64");
                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    string name = entry.Name;
                    if (Path.GetFileName(name) != name || !name.EndsWith(".bundle", StringComparison.Ordinal))
                        throw new InvalidDataException($"invalid bundle name {name}");
                    string stock = Path.GetFullPath(Path.Combine(stockFolder, name));
                    string external = Path.GetFullPath(Path.Combine(folder, name));
                    if (!Matches(stock, entry.Value.GetProperty("stock").GetString()) ||
                        !Matches(external, entry.Value.GetProperty("replacement").GetString()))
                        throw new InvalidDataException($"bundle no longer matches the imported profile: {name}");
                    replacements.Add(stock, external);
                }
                if (replacements.Count == 0) return;
                var load = AccessTools.Method(typeof(AssetBundleResource), "BeginOperation");
                if (load == null) throw new InvalidOperationException("Addressables bundle hook is unavailable");
                if (enabled && !Hooks.Patch(harmony, load, typeof(ExternalTileBundles), prefix: nameof(UseReplacement)))
                    throw new InvalidOperationException("could not install the Addressables bundle hook");
                Active = enabled;
                Kit.Info($"[snes tiles] author bundle profile: {replacements.Count} bundles, active {Active}");
            }
            catch (Exception ex)
            {
                Kit.Warn($"[snes tiles] author bundle profile: {ex.Message}");
                replacements.Clear();
            }
        }

        static bool Matches(string path, string expected)
        {
            if (!File.Exists(path)) return false;
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return string.Equals(Convert.ToHexString(sha.ComputeHash(stream)), expected, StringComparison.OrdinalIgnoreCase);
        }

        static bool UseReplacement(AssetBundleResource __instance)
        {
            if (!Active || __instance.m_Options == null) return true;
            var handle = __instance.m_ProvideHandle;
            string original = handle.ResourceManager.TransformInternalId(handle.Location);
            if (string.IsNullOrEmpty(original) || !Path.IsPathRooted(original) ||
                !replacements.TryGetValue(Path.GetFullPath(original), out string external)) return true;
            // These local bundles were verified above. Use the game's provider to keep its
            // normal reference-counting and release the replacement with the other map assets.
            var bundle = AssetBundle.LoadFromFile(external);
            if (bundle == null) return true;
            __instance.m_AssetBundle = bundle;
            handle.Complete(__instance, true, null);
            Kit.Info($"[snes tiles] author bundle {Path.GetFileName(external)}");
            return false;
        }
    }
}
