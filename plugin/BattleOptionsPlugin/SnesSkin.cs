#if FF6_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Data.Master;
using Last.Systems;
using Misc;
using PrKit;

namespace BattleOptions
{
    // Poison, Zombie and Berserk on SNES party sprites. The PR recolours a body with a shader that swaps colours
    // listed per character (ChangeSkinColorUtility.GetChangeSkinColorInfo, serial_misc_assets skin_color): the
    // remaster art's skin shades. SNES art has other skin colours, so Berserk left the faces as they were.
    // The SNES writes the status's two colours into the body palette's skin slots (SnesArtBuild.Skin): with the SNES
    // party art on, the swap gets that palette's two shades and the SNES's two colours.
    static class SnesSkin
    {
        const int ShaderSlots = 6;   // ChangeSkinColorUtility.BeforeColorShaderKeys: the rest keep old colours
        static Dictionary<string, string[]> groups, status;
        static readonly Dictionary<int, string> groupOf = new Dictionary<int, string>();
        static readonly Dictionary<(string, int), MiscAssetDesc.SkinColorData> made = new Dictionary<(string, int), MiscAssetDesc.SkinColorData>();
        internal static int Served;

        internal static void Install(Harmony h)
        {
            var m = AccessTools.DeclaredMethod(typeof(ChangeSkinColorUtility), nameof(ChangeSkinColorUtility.GetChangeSkinColorInfo));
            if (m == null) { Kit.Warn("[snes skin] GetChangeSkinColorInfo not found: status colours stay the remaster's"); return; }
            h.Patch(m, postfix: new HarmonyMethod(typeof(SnesSkin), nameof(InfoPost)));
        }

        // The party art's folder when that layer is on, else null.
        internal static void Use(string folder)
        {
            groups = status = null;
            made.Clear();
            if (folder == null) return;
            var path = Path.Combine(folder, SnesArtBuild.SkinFile);
            if (!File.Exists(path)) { Kit.Info($"[snes skin] no {SnesArtBuild.SkinFile} in {folder}: status colours stay the remaster's"); return; }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                groups = Read(doc.RootElement.GetProperty("groups"));
                status = Read(doc.RootElement.GetProperty("status"));
                Kit.Info($"[snes skin] {groups.Count} bodies, statuses {string.Join(",", status.Keys)}");
            }
            catch (Exception e) { groups = status = null; Kit.Warn($"[snes skin] {path}: {e.Message}"); }
        }

        static Dictionary<string, string[]> Read(JsonElement obj)
        {
            var d = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in obj.EnumerateObject())
                d[p.Name] = new[] { p.Value[0].GetString(), p.Value[1].GetString() };
            return d;
        }

        static void InfoPost(string skinColorGroupName, int characterId, ref MiscAssetDesc.SkinColorData __result)
        {
            try
            {
                if (groups == null || skinColorGroupName == null || !status.TryGetValue(skinColorGroupName, out var to)) return;
                if (made.TryGetValue((skinColorGroupName, characterId), out var cached)) { if (cached != null) { __result = cached; Served++; } return; }
                MiscAssetDesc.SkinColorData data = null;
                var g = GroupOf(characterId);
                if (g != null && groups.TryGetValue(g, out var from))
                {
                    data = new MiscAssetDesc.SkinColorData { character_id = characterId };
                    var before = new Il2CppReferenceArray<MiscAssetDesc.SkinColorRGB>(ShaderSlots);
                    var after = new Il2CppReferenceArray<MiscAssetDesc.SkinColorRGB>(ShaderSlots);
                    // Every slot set: a slot left out keeps whatever an earlier swap put there.
                    for (int i = 0; i < ShaderSlots; i++)
                    {
                        before[i] = Rgb(from[i % 2]);
                        after[i] = Rgb(to[i % 2]);
                    }
                    data.override_color_before = before;
                    data.override_color_after = after;
                    Kit.Info($"[snes skin] {skinColorGroupName} character {characterId} ({g}): {from[0]} {from[1]} -> {to[0]} {to[1]}");
                }
                made[(skinColorGroupName, characterId)] = data;
                if (data != null) { __result = data; Served++; }
            }
            catch (Exception e) { Hooks.WarnOnce("snes-skin", e); }
        }

        static MiscAssetDesc.SkinColorRGB Rgb(string hex) => new MiscAssetDesc.SkinColorRGB
        {
            red = Convert.ToInt32(hex.Substring(0, 2), 16),
            green = Convert.ToInt32(hex.Substring(2, 2), 16),
            blue = Convert.ToInt32(hex.Substring(4, 2), 16),
        };

        // The PR's character id (ChangeSkinColorConditionFunctionBase.GetCharacterId: the character status, + 90000
        // in Trance) -> the battle art group its job draws (character_asset), as the SNES art names it.
        static string GroupOf(int characterId)
        {
            if (groupOf.TryGetValue(characterId, out var known)) return known;
            string name = null;
            bool trance = characterId >= 90000;
            var cs = Master.Get<CharacterStatus>(trance ? characterId - 90000 : characterId);
            var assets = Master.All<CharacterAsset>();
            if (cs != null && assets != null)
            {
                int best = int.MaxValue;
                foreach (var kv in assets)
                {
                    var a = kv.Value;
                    if (a == null || a.JobId != cs.JobId || a.Id >= best) continue;
                    var n = a.AssetName;
                    if (n == null || !n.StartsWith("bc_", StringComparison.OrdinalIgnoreCase)) continue;
                    name = n.ToUpperInvariant();
                    best = a.Id;
                }
                if (name != null && trance) name += "_TR";
                groupOf[characterId] = name;
            }
            return name;
        }
    }
}
#endif
