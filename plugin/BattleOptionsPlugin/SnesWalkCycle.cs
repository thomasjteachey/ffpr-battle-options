using System;
using HarmonyLib;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // FF VI with the SNES party sprites: the field walk shows its frames on the SNES's schedule.
    // The user (2026-12-03): the left/right walk "seems wrong and not like snes, it's staying in the
    // standing profile view too long".
    //
    // The SNES (C0/5866, checked in the emulator: Narshe, Terra, 1 px a frame, 16 frames a tile) picks
    // the pose from the walker's pixel position: (pos >> 3) & 3 into 7,8,7,6 (left; right the same
    // mirrored), 1,2,1,0 (down), 4,5,4,3 (up). Every tile is half standing pose, half a stride, and
    // the strides take turns:
    //   left: stride for the first 8 px, standing for the last 8     up:   stride, then standing
    //   right: standing, then the stride                             down: standing, then the stride
    // The PR plays its walks LinkToMovement (play_mode 3): one animation a tile, its frames spread
    // evenly over the step (SpriteAnimLastFieldEntity.UpdateLinkToMove: nowAnimTime = AnimTime * t;
    // decompiled in ff6-mod tools/decomp/walkanim), WalkL then WalkL-S on the next tile. FF VI's
    // WalkL is five frames, standing, standing, stride, stride, standing: the standing frame holds
    // 60% of a tile and comes three times in a row across a tile's edge, the stride only 40%.
    // Down and up are two frames (stride, standing), even, but the PR's down walk strides first.
    //
    // After the game has picked its frame, the frame is picked again from the step's progress t
    // the SNES way, out of the animation's own frames (the stride is the one that is not the
    // standing frame), so the alternate strides, flips and the art (ours or the PR's) stay the
    // game's. Nothing in the shared animation data changes: SNES sprites off is the PR's walk again.
    // Only FF VI (and the mods built on it): FF IV and V have their own walk tables (audit separately).
    class SnesWalkCycle : Feature
    {
        internal static bool On = true;            // tests: "bo walkcycle off"
        internal static int Picked, Skipped;       // counts (test)
        internal static string Last = "none";

        public override void Apply(Harmony h)
        {
            if (Game.Current != PrGame.FF6) return;
            bool b = Hooks.Patch(h, typeof(SpriteAnimLastFieldEntity), "UpdateLinkToMove", typeof(SnesWalkCycle),
                postfix: nameof(UpdateLinkToMove_Post));
            Kit.Info($"[walk] SNES walk cycle: SpriteAnimLastFieldEntity.UpdateLinkToMove {(b ? "hooked" : "NOT hooked")}");
        }

        static void UpdateLinkToMove_Post(SpriteAnimLastFieldEntity __instance, float t)
        {
            Sprite picked = CharaProbe.Frames > 0 && __instance.SpriteRenderer != null ? __instance.SpriteRenderer.sprite : null;
            Pick(__instance, t);
            if (CharaProbe.Frames > 0) CharaProbe.Note(__instance, __instance.SelectedKey, t, picked);
        }

        static void Pick(SpriteAnimLastFieldEntity __instance, float t)
        {
            if (!On || !SnesArt.PartyShown) return;
            try
            {
                var key = __instance.SelectedKey;
                if (key == null) return;
                // stand first: the SNES's right and down walks; stride first: left and up
                bool standFirst;
                if (key == "WalkL" || key == "WalkL-S" || key == "WalkB" || key == "WalkB-S") standFirst = false;
                else if (key == "WalkR" || key == "WalkR-S" || key == "Default" || key == "Default-S") standFirst = true;
                else return;
                if (__instance.PlayingMode != AnimationPlayMode.LinkToMovement) return;
                var frames = __instance.GetAnimationKeyFrameSpriteList(key);
                if (frames == null || frames.Length < 2) return;
                // the standing frame: the one the animation ends on (WalkL ..., 01; Default 00, 01)
                var stand = frames[frames.Length - 1];
                Sprite stride = null;
                for (int i = 0; i < frames.Length; i++)
                {
                    var f = frames[i];
                    if (f == null || stand == null || f.Pointer == stand.Pointer) continue;
                    if (stride != null && f.Pointer != stride.Pointer) { Skipped++; return; }   // a third picture: not a plain walk
                    stride = f;
                }
                if (stand == null || stride == null) { Skipped++; return; }
                // a step that has arrived stands, as the SNES does on a tile's edge
                var want = t >= 1f ? stand : (t < 0.5f) == standFirst ? stand : stride;
                var sr = __instance.SpriteRenderer;
                if (sr == null) return;
                Show(sr, want);
                Picked++;
                Last = $"{key} t {t:0.###} -> {(want.Pointer == stand.Pointer ? "standing" : "stride")} {want.name}";
            }
            catch (Exception e) { Hooks.WarnOnce("snes walk cycle", e); }
        }

        static readonly int MinV = Shader.PropertyToID("_MinV"), MaxV = Shader.PropertyToID("_MaxV");

        // The game draws a field character twice, VisualInstanceBody and VisualInstanceHead (the head goes over
        // tiles the body goes under), each clipped by its shader to the picked frame's row of the sheet
        // (_MinV.._MaxV, set on the renderer's own material with the sprite). The walk cycle's frame goes on both,
        // with its row: it used to go on the body alone, so the head kept the game's frame, and a frame on
        // another row of the sheet than the game's pick drew no body at all. Mog's Default_02 is a row above his
        // Default_00/01: walking down, his lower half vanished on every second step (the user, 2026-12-03).
        static void Show(SpriteRenderer main, Sprite want)
        {
            main.sprite = want;
            // the renderer may hold the art's own copy of the frame (the SNES sprites): its row is what the shader clips to
            var shown = main.sprite;
            var tex = shown == null ? null : shown.texture;
            var parent = main.transform.parent;
            if (tex == null || tex.height <= 0 || parent == null) return;
            var rect = shown.textureRect;
            float lo = rect.y / tex.height, hi = (rect.y + rect.height) / tex.height;
            for (int i = 0; i < parent.childCount; i++)
            {
                var r = parent.GetChild(i).GetComponent<SpriteRenderer>();
                if (r == null || r.sprite == null || r.sprite.texture == null || r.sprite.texture.Pointer != tex.Pointer) continue;
                if (r.Pointer != main.Pointer) r.sprite = want;
                var m = r.sharedMaterial;
                if (m == null || !m.HasProperty(MinV)) continue;
                m.SetFloat(MinV, lo);
                m.SetFloat(MaxV, hi);
            }
        }

        internal static string Describe() =>
            $"SNES walk cycle {(On ? "on" : "off")} (party sprites {(SnesArt.PartyShown ? "shown" : "off")}): picked {Picked}, skipped {Skipped}; last {Last}";
    }
}
