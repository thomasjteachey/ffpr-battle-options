using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using Last.Management;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // The NES and SNES monster pictures stay in the game's asset cache. ArtSwap puts them there when the row goes on, and a
    // battle takes them from there. After the battle the game drops that battle's pictures from the cache, and it
    // loaded its own for the next one: a monster was drawn in the old style in its first battle only (until 0.5.133).
    // So a dropped picture goes back in, a few looked at each frame, and all of them before a battle loads its monsters.
    internal static class EnemyArtKeep
    {
        const int PerFrame = 12;
        static readonly List<(string Address, Sprite Art)> kept = new List<(string, Sprite)>();
        static int next, putBack, replaced;
        internal static bool Off;       // test runs: "bo art keep off", the way it was

        internal static void Install(Harmony h) =>
            Hooks.Patch(h, typeof(InstantiateManager), "LoadEnemyAssets", typeof(EnemyArtKeep), prefix: nameof(LoadPre));

        // the monster art was switched: what ArtSwap put in the cache now (nothing: it's off)
        internal static void Changed(bool on)
        {
            kept.Clear();
            next = 0;
            if (!on) return;
            try
            {
                var cache = ResourceManager.Instance?.completeAssetDic;
                if (cache == null) return;
                foreach (var address in cache.Keys)
                    if (address != null && SnesArt.EnemyAddress(address) && ArtSwap.Serves(address) &&
                        cache[address]?.TryCast<Sprite>() is { } art)
                        kept.Add((address, art));
            }
            catch (Exception e) { Hooks.WarnOnce("monster art kept", e); }
        }

        internal static void Tick() => Look(Math.Min(PerFrame, kept.Count));

        static void LoadPre() => Look(kept.Count);

        static void Look(int count)
        {
            if (count == 0 || Off) return;
            try
            {
                var files = ResourceManager.Instance;
                var cache = files?.completeAssetDic;
                var loading = files?.loadOperationDic;
                if (cache == null || loading == null) return;
                for (; count > 0; count--)
                {
                    next = (next + 1) % kept.Count;
                    var (address, art) = kept[next];
                    // (a file the game is loading stays its own: its loads stop for good at a name that is already there)
                    if (!art || !ArtSwap.Serves(address) || loading.ContainsKey(address)) continue;
                    if (!cache.ContainsKey(address)) { cache[address] = art; putBack++; }
                    else if (cache[address]?.Pointer != art.Pointer) { cache[address] = art; replaced++; }
                }
            }
            catch (Exception e) { Hooks.WarnOnce("monster art put back", e); }
        }

        // test runs: each monster in the battle and whose picture it has (a PNG of ours names its texture)
        internal static string DescribeBattle()
        {
            int ours = 0, game = 0;
            var names = new List<string>();
            foreach (var monster in UnityEngine.Object.FindObjectsOfType<BattleEnemyEntity>())
            {
                var sprite = monster.characterSR?.sprite;
                if (sprite == null) continue;
                bool mine = sprite.texture?.name?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) == true;
                if (mine) ours++; else game++;
                names.Add($"{sprite.name} {(mine ? "ours" : "the game's")}");
            }
            return $"monsters drawn: {ours} ours, {game} the game's [{string.Join(", ", names)}]; {Describe()}";
        }

        internal static string Describe() => $"monster art: {kept.Count} pictures kept, {putBack} put back, {replaced} in the place of the game's";
    }
}
