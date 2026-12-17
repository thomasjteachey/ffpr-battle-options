using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Last.Battle;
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
    // Switching the sprites off shows them again. Field: only FF VI so far (FF IV/V/I-III unchecked against their
    // originals).
    // Battle (BattleGames): the remaster draws a copy of each party member's sprite as a shadow (SpriteAnimBattle's
    // shadow EntityMeshRenderer), placed for its own art; under the SNES sprites it showed beside the feet and
    // followed the victory pose (a tester, FF V, 2026-12-17: "shadows are doing weird things"). The SNES draws no
    // shadow under the party in battle (FF V checked with snes_battle_poses_ff5.py --shots, victory). FF IV and VI
    // are unchecked.
    class SnesShadows : Feature
    {
        internal static bool On = true;                 // tests: "bo shadows off"
        static readonly PrGame[] BattleGames = { PrGame.FF5 };
        static bool battle;
        // the party members made for battles (BattleConstruction), their shadows once their sprites exist, and the
        // shadow renderers this hid
        static readonly List<BattleSpriteEntity> battlePlayers = new List<BattleSpriteEntity>();
        static readonly List<EntityMeshRenderer> battleShadows = new List<EntityMeshRenderer>();
        static readonly Dictionary<IntPtr, MeshRenderer> hiddenBattle = new Dictionary<IntPtr, MeshRenderer>();
        static readonly Dictionary<IntPtr, SpriteRenderer> hidden = new Dictionary<IntPtr, SpriteRenderer>();
        static bool applied;

        public override void Apply(Harmony h)
        {
            battle = Array.IndexOf(BattleGames, Game.Current) >= 0;
            if (battle)
            {
                bool made = BattleConstruction.ObservePlayer(h, BattlePlayerMade);
                Kit.Info($"[shadows] battle party construction {(made ? "observed" : "NOT observed")}");
            }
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

        // A whole-scene search (FindObjectsOfType) costs 15-50 ms on the PC and more on the Deck: run twice a second it
        // made running on the field hitch every ~4 tiles (the user, 2026-12-04: "every 3 tiles i run up the camera
        // kind of jerks"; [perf] SnesShadows 30 ms/s, worst 54 ms). The Show/SwitchShadow hooks catch characters as
        // they appear, so the search runs only when the setting or the map changes, a few times while the new map
        // fades in (its characters arrive over the first frames), never while walking.
        static readonly int[] ScanAfter = { 2, 15, 45 };
        static int lastMap = int.MinValue, mapFrame, scansDone;

        static void BattlePlayerMade(BattleSpriteEntity entity)
        {
            battlePlayers.RemoveAll(p => p == null || p.Pointer == IntPtr.Zero);
            battleShadows.RemoveAll(s => s == null || s.Pointer == IntPtr.Zero);
            if (entity != null) battlePlayers.Add(entity);
        }

        // a party member's shadow, once its sprite animation is set up
        static void FindShadows()
        {
            for (int i = battlePlayers.Count - 1; i >= 0; i--)
            {
                var p = battlePlayers[i];
                if (p == null || p.Pointer == IntPtr.Zero) { battlePlayers.RemoveAt(i); continue; }
                var shadow = p.TryCast<BattlePlayerEntity>()?.spriteAnimBattle?.shadow;
                if (shadow == null) continue;
                battleShadows.Add(shadow);
                battlePlayers.RemoveAt(i);
            }
        }

        // every frame while a battle's sprites exist: the game turns a shadow back on (UseShadow) at times of its own
        static void UpdateBattle()
        {
            if (battlePlayers.Count == 0 && battleShadows.Count == 0 && hiddenBattle.Count == 0) return;
            try
            {
                if (battlePlayers.Count > 0) FindShadows();
                if (!Wanted)
                {
                    foreach (var r in hiddenBattle.Values)
                        if (r != null && r.Pointer != IntPtr.Zero) r.enabled = true;
                    hiddenBattle.Clear();
                    return;
                }
                for (int i = battleShadows.Count - 1; i >= 0; i--)
                {
                    var s = battleShadows[i];
                    if (s == null || s.Pointer == IntPtr.Zero) { battleShadows.RemoveAt(i); continue; }
                    var r = s.meshRenderer;
                    if (r == null || !r.enabled) continue;
                    r.enabled = false;
                    hiddenBattle[r.Pointer] = r;
                }
                if (hiddenBattle.Count > 32) hiddenBattle.Clear();   // the battles they belonged to are over
            }
            catch (Exception e) { Kit.Warn($"[shadows] battle: {e.Message}"); battleShadows.Clear(); battlePlayers.Clear(); }
        }

        public override void Update()
        {
            if (battle) UpdateBattle();
            if (Game.Current != PrGame.FF6) return;
            bool want = Wanted;
            if (want != applied)
            {
                applied = want;
                if (!want) { ShowAll(); return; }
                mapFrame = Time.frameCount;
                scansDone = 0;
            }
            if (!want) return;
            int map = MapScripts.MapId;
            if (map != lastMap)
            {
                lastMap = map;
                mapFrame = Time.frameCount;
                scansDone = 0;
            }
            if (scansDone >= ScanAfter.Length || Time.frameCount - mapFrame < ScanAfter[scansDone]) return;
            scansDone++;
            try { foreach (var s in Object.FindObjectsOfType<FieldShadowEntity>()) Hide(s); }
            catch (Exception e) { Kit.Warn($"[shadows] {e.Message}"); }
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
            if (battle)
            {
                sb.Append($"; battle shadows {battleShadows.Count} (waiting {battlePlayers.Count}), hidden {hiddenBattle.Count}");
                foreach (var s in battleShadows)
                    if (s != null && s.Pointer != IntPtr.Zero)
                        sb.Append($"\n  battle {s.gameObject.name} renderer {(s.meshRenderer == null ? "-" : s.meshRenderer.enabled.ToString())}");
            }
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
