using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Last.Map;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // FF VI with the SNES party sprites: no shadow under the characters. The user (2026-12-03, Deck, world map):
    // "i see 2 shadows below mog". The remaster puts a shadow under every field character (FieldShadowEntity,
    // ShadowType Default, one SpriteRenderer); the SNES draws none (checked in the emulator, World of Balance:
    // nothing under the leader's feet). Mog's SNES frames end in a heavy black row, so his own feet read as a
    // shadow and the remaster's lighter one, placed for the remaster's Mog, shows a pixel or two below it (most
    // characters' SNES feet cover theirs). Test: pr/build/bo_world_shadow/shadow_gate.py in ff6-mod. With the SNES party sprites shown the
    // Default shadows are hidden; Unique ones (flying things, the airship's own) stay as the game draws them.
    // Switching the sprites off shows them again. Only FF VI so far (FF IV/V/I-III unchecked against their
    // originals).
    class SnesShadows : Feature
    {
        internal static bool On = true;                 // tests: "bo shadows off"
        static readonly Dictionary<IntPtr, SpriteRenderer> hidden = new Dictionary<IntPtr, SpriteRenderer>();
        static bool applied;
        static int nextScan;

        public override void Apply(Harmony h)
        {
            if (Game.Current != PrGame.FF6) return;
            bool show = Hooks.Patch(h, typeof(FieldShadowEntity), "Show", typeof(SnesShadows), postfix: nameof(Changed));
            bool swap = Hooks.Patch(h, typeof(FieldShadowEntity), "SwitchShadow", typeof(SnesShadows), postfix: nameof(Changed));
            Kit.Info($"[shadows] FieldShadowEntity.Show {(show ? "hooked" : "NOT hooked")}, SwitchShadow {(swap ? "hooked" : "NOT hooked")}");
        }

        static bool Wanted => On && SnesArt.PartyShown;

        static void Changed(FieldShadowEntity __instance)
        {
            try { if (Wanted) Hide(__instance); }
            catch (Exception e) { Kit.Warn($"[shadows] {e.Message}"); }
        }

        public override void Update()
        {
            if (Game.Current != PrGame.FF6) return;
            bool want = Wanted;
            if (want == applied && (!want || Time.frameCount < nextScan)) return;
            nextScan = Time.frameCount + 30;   // new maps and characters: looked for twice a second
            try
            {
                if (want) foreach (var s in Object.FindObjectsOfType<FieldShadowEntity>()) Hide(s);
                else ShowAll();
            }
            catch (Exception e) { Kit.Warn($"[shadows] {e.Message}"); }
            applied = want;
        }

        static bool IsDefault(FieldShadowEntity s)
        {
            var info = s.shadowInfo;
            return info == null || info.ShadowType == FieldShadowEntity.ShadowType.Default;
        }

        static void Hide(FieldShadowEntity s)
        {
            if (s == null || !IsDefault(s)) return;
            var r = s.ShadowVisualInstance;
            if (r == null || !r.enabled) return;
            r.enabled = false;
            hidden[r.Pointer] = r;
        }

        static void ShowAll()
        {
            foreach (var r in hidden.Values)
                if (r != null && r.Pointer != IntPtr.Zero) r.enabled = true;
            hidden.Clear();
        }

        // bo shadows: every field character's shadow, its type, renderer and where it is
        internal static string Describe()
        {
            var sb = new StringBuilder($"shadows: on {On} party sprites {SnesArt.PartyShown} hidden {hidden.Count}");
            foreach (var s in Object.FindObjectsOfType<FieldShadowEntity>())
            {
                var r = s.ShadowVisualInstance;
                var info = s.shadowInfo;
                sb.Append($"\n  {s.gameObject.name} active {s.gameObject.activeInHierarchy} type {(info == null ? "-" : info.ShadowType.ToString())}" +
                          $" renderer {(r == null ? "-" : $"{r.enabled} sprite {(r.sprite == null ? "none" : r.sprite.name)} pos {r.transform.position}")}");
            }
            return sb.ToString();
        }
    }
}
