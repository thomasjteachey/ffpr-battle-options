#if FF4_BUILD || FF5_BUILD || FF6_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Data.Master;
using Misc;
using PrKit;

namespace BattleOptions
{
    // Status colours on SNES party sprites (FF IV Poison; FF V Poison, Berserk, Zombie; FF VI Poison, Zombie,
    // Berserk). The PR recolours a body with a shader that swaps colours listed per character and job
    // (serial_misc_assets skin_color): the remaster art's skin shades, and only for the statuses the remaster
    // lists. SNES art has other colours, so nothing changed. The SNES writes each status's colours into fixed
    // slots of the body's palette: with the SNES party art on, the swap gets those slots' colours and the SNES's
    // (skin.json, drawn with the art: FF VI by SnesArtBuild.Skin, FF IV/V by ff6-mod tools/snes_art_45.py).
    // FF IV's Berserk has no colour on the SNES; skin.json lists none, so the swap stays the PR's, which finds
    // no remaster colours in SNES art.
    static class SnesSkin
    {
        // body (art group) -> status (the PR's skin_color group) -> swaps
        static Dictionary<string, Dictionary<string, (string From, string To)[]>> bodies;
        static readonly Dictionary<(int, int), string> groupOf = new Dictionary<(int, int), string>();
        static readonly Dictionary<(string, int, int), MiscAssetDesc.SkinColorData> made =
            new Dictionary<(string, int, int), MiscAssetDesc.SkinColorData>();
        internal static int Served;

        internal static void Install(Harmony h)
        {
#if FF6_BUILD
            var m = AccessTools.DeclaredMethod(typeof(Last.Systems.ChangeSkinColorUtility),
                nameof(Last.Systems.ChangeSkinColorUtility.GetChangeSkinColorInfo));
            var post = nameof(UtilityPost);
#else
            var m = AccessTools.DeclaredMethod(typeof(Last.Battle.ChangeSkinColorConditionFunctionBase),
                nameof(Last.Battle.ChangeSkinColorConditionFunctionBase.GetChangeSkinColorInfo));
            var post = nameof(ConditionPost);
#endif
            if (m == null) { Kit.Warn("[snes skin] GetChangeSkinColorInfo not found: status colours stay the remaster's"); return; }
            h.Patch(m, postfix: new HarmonyMethod(typeof(SnesSkin), post));
#if !FF6_BUILD
            // The engine's Poison, Berserk and Zombie name their skin group only in FF VI (the game's serial type):
            // elsewhere the group is empty and the swap never starts. With SNES party art on, a status the SNES
            // colours gets its group back.
            foreach (var (type, status) in new[]
            {
                (typeof(Last.Battle.PoisonConditionFunction), "poison"),
                (typeof(Last.Battle.BersakConditionFunction), "bersak"),
                (typeof(Last.Battle.ZombieConditionFunction), "zombie"),
            })
            {
                var g = AccessTools.DeclaredMethod(type, "GetSkinColorGroup");
                if (g == null) { Kit.Warn($"[snes skin] {type.Name}.GetSkinColorGroup not found: no SNES {status} colour"); continue; }
                groupStatus[g.DeclaringType.FullName] = status;
                h.Patch(g, postfix: new HarmonyMethod(typeof(SnesSkin), nameof(GroupPost)));
            }
#endif
        }

#if !FF6_BUILD
        static readonly Dictionary<string, string> groupStatus = new Dictionary<string, string>();

        static void GroupPost(System.Reflection.MethodBase __originalMethod, ref string __result)
        {
            if (!string.IsNullOrEmpty(__result) || bodies == null) return;
            if (groupStatus.TryGetValue(__originalMethod.DeclaringType.FullName, out var status) && Colours(status))
                __result = status;
        }

        // Whether any SNES body has colours for this status (FF IV's Berserk has none).
        static bool Colours(string status)
        {
            foreach (var b in bodies.Values)
                if (b.ContainsKey(status)) return true;
            return false;
        }
#endif

        // The party art's folder when that layer is on, else null.
        internal static void Use(string folder)
        {
            bodies = null;
            made.Clear();
            if (folder == null) return;
            var path = Path.Combine(folder, SnesArtBuild.SkinFile);
            if (!File.Exists(path)) { Kit.Info($"[snes skin] no {SnesArtBuild.SkinFile} in {folder}: status colours stay the remaster's"); return; }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                bodies = Read(doc.RootElement);
                var statuses = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var b in bodies.Values) statuses.UnionWith(b.Keys);
                Kit.Info($"[snes skin] {bodies.Count} bodies, statuses {string.Join(",", statuses)}");
            }
            catch (Exception e) { bodies = null; Kit.Warn($"[snes skin] {path}: {e.Message}"); }
        }

        // {"bodies": {BODY: {status: [[from, to], ...]}}}, or FF VI's first form
        // {"groups": {BODY: [light, dark]}, "status": {status: [light, dark]}}.
        static Dictionary<string, Dictionary<string, (string, string)[]>> Read(JsonElement root)
        {
            var d = new Dictionary<string, Dictionary<string, (string, string)[]>>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("bodies", out var all))
            {
                foreach (var body in all.EnumerateObject())
                {
                    var s = d[body.Name] = new Dictionary<string, (string, string)[]>(StringComparer.OrdinalIgnoreCase);
                    foreach (var st in body.Value.EnumerateObject())
                    {
                        var rows = new List<(string, string)>();
                        foreach (var p in st.Value.EnumerateArray()) rows.Add((p[0].GetString(), p[1].GetString()));
                        if (rows.Count > 0) s[st.Name] = rows.ToArray();
                    }
                }
                return d;
            }
            var status = root.GetProperty("status");
            foreach (var body in root.GetProperty("groups").EnumerateObject())
            {
                var s = d[body.Name] = new Dictionary<string, (string, string)[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var st in status.EnumerateObject())
                    s[st.Name] = new[]
                    {
                        (body.Value[0].GetString(), st.Value[0].GetString()),
                        (body.Value[1].GetString(), st.Value[1].GetString()),
                    };
            }
            return d;
        }

#if FF6_BUILD
        static void UtilityPost(string skinColorGroupName, int characterId, int jobId, ref MiscAssetDesc.SkinColorData __result)
        {
            try { Serve(skinColorGroupName, characterId, jobId, Slots(Last.Systems.ChangeSkinColorUtility.BeforeColorShaderKeys), ref __result); }
            catch (Exception e) { Hooks.WarnOnce("snes-skin", e); }
        }
#else
        static void ConditionPost(Last.Battle.ChangeSkinColorConditionFunctionBase __instance, int characterId, int jobId,
            ref MiscAssetDesc.SkinColorData __result)
        {
            try
            {
                if (bodies == null) return;
                Serve(__instance.GetSkinColorGroup(), characterId, jobId,
                    Slots(Last.Battle.ChangeSkinColorConditionFunctionBase.BeforeColorShaderKeys), ref __result);
            }
            catch (Exception e) { Hooks.WarnOnce("snes-skin", e); }
        }
#endif

        static int Slots(Il2CppStructArray<int> keys) => keys != null && keys.Length > 0 ? keys.Length : 6;

        static void Serve(string status, int characterId, int jobId, int slots, ref MiscAssetDesc.SkinColorData result)
        {
            if (bodies == null || status == null) return;
            var key = (status, characterId, jobId);
            if (!made.TryGetValue(key, out var data))
            {
                var body = BodyOf(characterId, jobId);
                if (body != null && bodies.TryGetValue(body, out var forBody) && forBody.TryGetValue(status, out var swaps))
                {
                    data = new MiscAssetDesc.SkinColorData { character_id = characterId };
                    var before = new Il2CppReferenceArray<MiscAssetDesc.SkinColorRGB>(slots);
                    var after = new Il2CppReferenceArray<MiscAssetDesc.SkinColorRGB>(slots);
                    // Every slot set: a slot left out keeps whatever an earlier swap put there.
                    for (int i = 0; i < slots; i++)
                    {
                        before[i] = Rgb(swaps[i % swaps.Length].From);
                        after[i] = Rgb(swaps[i % swaps.Length].To);
                    }
                    data.override_color_before = before;
                    data.override_color_after = after;
                    Kit.Info($"[snes skin] {status} character {characterId} job {jobId} ({body}, {slots} slots): " +
                             string.Join(" ", Array.ConvertAll(swaps, s => $"{s.From}>{s.To}")) +
                             (swaps.Length > slots ? $"; only the first {slots} fit" : ""));
                }
                else Kit.Info($"[snes skin] {status} character {characterId} job {jobId}: " +
                              (body == null ? "no battle body" : $"{body} has no {status} colours") + "; the remaster's swap");
                made[key] = data;
            }
            if (data != null) { result = data; Served++; }
        }

        static MiscAssetDesc.SkinColorRGB Rgb(string hex) => new MiscAssetDesc.SkinColorRGB
        {
            red = Convert.ToInt32(hex.Substring(0, 2), 16),
            green = Convert.ToInt32(hex.Substring(2, 2), 16),
            blue = Convert.ToInt32(hex.Substring(4, 2), 16),
        };

        // The battle art group (character_asset, "bc_" names) a character draws, as the SNES art names it.
        // FF VI passes the character status (+ 90000 in Trance) and draws by that character's job; FF IV and V
        // pass the character and job (FF V draws each pair; FF IV each job).
        static string BodyOf(int characterId, int jobId)
        {
            if (groupOf.TryGetValue((characterId, jobId), out var known)) return known;
            var assets = Master.All<CharacterAsset>();
            if (assets == null) return null;
#if FF6_BUILD
            bool trance = characterId >= 90000;
            var cs = Master.Get<CharacterStatus>(trance ? characterId - 90000 : characterId);
            if (cs == null) return null;
            int job = cs.JobId, character = -1;
#else
            bool trance = false;
            int job = jobId, character = characterId;
#endif
            string exact = null, byJob = null;
            int exactId = int.MaxValue, jobOnlyId = int.MaxValue;
            foreach (var kv in assets)
            {
                var a = kv.Value;
                var n = a?.AssetName;
                if (n == null || a.JobId != job || !n.StartsWith("bc_", StringComparison.OrdinalIgnoreCase)) continue;
                if (a.CharacterStatusId == character && a.Id < exactId) { exact = n; exactId = a.Id; }
                if (a.Id < jobOnlyId) { byJob = n; jobOnlyId = a.Id; }
            }
            var name = (exact ?? byJob)?.ToUpperInvariant();
            if (name != null && trance) name += "_TR";
            groupOf[(characterId, jobId)] = name;
            return name;
        }
    }
}
#endif
