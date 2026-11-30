using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using Last.Battle;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // SNES Graphics' battle backgrounds. The battle shows its background as a prefab (bg_ff6_NN: a SpriteRenderer whose
    // sprite BG_FF6_NN is baked into the prefab), so serving the sprite's address through ArtSwap never reaches it
    // (0.4.1's no-ROM run: g_bg_ff6_01.png served, the PR's painting shown). Here: after BattleBackgroundController builds
    // or switches its background, the renderer gets our picture (snes_art/g_bg_ff6_NN.png, SnesArtBuild.Background) with
    // the PR sprite's own pivot and pixels per unit. The PR's sprite comes back with the row off (next battle).
    static class SnesBattleBg
    {
        internal static string Last = "none";
        internal static bool Enabled = true;   // on for players since 0.4.5 (with the SNES Graphics row); tests: bo snesbg enable|disable
        static readonly Dictionary<string, Sprite> made = new Dictionary<string, Sprite>(StringComparer.Ordinal);

        internal static void Patch(Harmony h)
        {
            Hooks.Patch(h, typeof(BattleBackgroundController), "CreateInstance", typeof(SnesBattleBg), postfix: nameof(After));
            Hooks.Patch(h, typeof(BattleBackgroundController), "SwitchBgSprite", typeof(SnesBattleBg), postfix: nameof(After));
        }

        static void After(BattleBackgroundController __instance)
        {
            try { Swap(__instance); }
            catch (Exception e) { Hooks.WarnOnce("snes battle bg", e); }
        }

        internal static string Swap(BattleBackgroundController c)
        {
            if (c == null || !Enabled || !SnesArt.Applied || SnesArt.Folder == null) return Last = "off";
            var obj = c.GetSpriteObj();
            var sr = obj != null ? obj.GetComponentInChildren<SpriteRenderer>(true) : null;
            var spr = sr != null ? sr.sprite : null;
            if (spr == null) return Last = "no background sprite";
            var name = spr.name ?? "";
            if (made.TryGetValue(name, out var have) && have != null && have.Pointer == spr.Pointer) return Last = $"{name}: already ours";
            if (!name.StartsWith("BG_FF6_", StringComparison.OrdinalIgnoreCase)) return Last = $"{name}: not an FF6 background";
            var file = Path.Combine(SnesArt.Folder, $"g_{name.ToLowerInvariant()}.png");
            if (!File.Exists(file)) return Last = $"{name}: no {Path.GetFileName(file)}";
            if (!made.TryGetValue(name, out var ours) || ours == null || ours.WasCollected)
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = Path.GetFileName(file) };
                if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(file))) return Last = $"{name}: unreadable PNG";
                tex.filterMode = FilterMode.Point;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.hideFlags = HideFlags.HideAndDontSave;
                var pivot = new Vector2(spr.pivot.x / Math.Max(1f, spr.rect.width), spr.pivot.y / Math.Max(1f, spr.rect.height));
                ours = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot, spr.pixelsPerUnit, 0, SpriteMeshType.FullRect);
                ours.name = name;
                ours.hideFlags = HideFlags.HideAndDontSave;
                made[name] = ours;
            }
            sr.sprite = ours;
            Last = $"{name}: SNES background on '{sr.gameObject.name}' ({spr.rect.width}x{spr.rect.height}, ppu {spr.pixelsPerUnit})";
            Kit.Info($"[snes art] {Last}");
            return Last;
        }

        // bo snesbg: the battle's background (and swap it now)
        internal static string Describe(string[] a = null)
        {
            if (a != null && a.Length > 1) Enabled = a[1] == "enable" || (a[1] != "disable" && Enabled);
            var c = Object.FindObjectOfType<BattleBackgroundController>();
            if (c == null) return $"no battle background; last: {Last}";
            var r = Swap(c);
            var sr = c.GetSpriteObj()?.GetComponentInChildren<SpriteRenderer>(true);
            return $"{r}; renderer sprite {sr?.sprite?.name} tex {sr?.sprite?.texture?.name} {sr?.sprite?.texture?.width}x{sr?.sprite?.texture?.height}";
        }
    }
}
