using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Last.Camera;
using Last.Entity.Field;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // CRT Filter (prototype): the field, world map and battles drawn on one whole-pixel grid, with
    // CRT scanlines that line up with it. Menus and text are drawn on top, on half-size cells (PixelMenus.cs puts
    // their pixel art on whole ones).
    //
    // How the game draws a frame (the HD-2D plugin's notes, ff6-mod pr/hd2d/README.md): off-screen
    // cameras draw the field into a 320x180 texture, the world map into 960x540 and battles into
    // 384x216 (FrontRenderTarget.GetRenderTex), the UI into another; then the screen camera
    // CameraFrontFilter draws the game's composite (PostProcessLite.GetMaterial()), which stretches
    // the visible part of _MainGameTex (_MainGameUL..VH) over the screen and the UI over that. The
    // stretch is by a fraction (180 lines -> 800 on the Steam Deck is 4.44), so pixels come out 4 or
    // 5 screen pixels tall, and the world map has three times the field's pixels.
    //
    // Here: just before CameraFrontFilter renders, the visible part of _MainGameTex is drawn into a
    // texture of our own at screen size by Shaders/PixelCrt.shader, k screen pixels per game pixel
    // (k whole, the largest that fits, centred), the world map at a third of its resolution so its
    // pixels match the field's, then the CRT. _MainGameTex points at ours while that camera renders
    // and goes back when it has, so no game code ever sees ours.
    class PixelCrt : Feature
    {
        enum Kind { None, Field, WorldMap, Battle }

        static Material mat;
        static RenderTexture output;
        static bool loadFailed;
        static Material swappedOn;
        static Texture original;
        static int mainGameTex, mainUL, mainUH, mainVL, mainVH, idSrc, idGrid, idOut, idCrt, idGamma;
        // the menus' layer (Pass 1)
        static RenderTexture overlayOut;
        static Material overlaySwappedOn;
        static Texture overlayOriginal;
        static int overlayTex, ovUL, ovUH, ovVL, ovVH, idOView, idOOut, idScreen, idCell;
        internal static string LastMenus = "menus not drawn yet";
        static Kind lastKind;
        static int worldCell;   // the world map's texels a grid cell, as last drawn
        static int lastW, lastH, errors;
        static readonly HashSet<string> logged = new HashSet<string>();
        static Camera.CameraCallback preRender, postRender, preCull;
        internal static string Last = "not drawn yet";

        public override void Apply(Harmony h)
        {
            mainGameTex = Shader.PropertyToID(TexName());
            mainUL = Shader.PropertyToID("_MainGameUL");
            mainUH = Shader.PropertyToID("_MainGameUH");
            mainVL = Shader.PropertyToID("_MainGameVL");
            mainVH = Shader.PropertyToID("_MainGameVH");
            idSrc = Shader.PropertyToID("_Src");
            idGrid = Shader.PropertyToID("_Grid");
            idOut = Shader.PropertyToID("_Out");
            idCrt = Shader.PropertyToID("_Crt");
            idGamma = Shader.PropertyToID("_Gamma");
            overlayTex = Shader.PropertyToID(Name(() => FrontRenderTarget.kOverlayTexName, "_OverlayTex"));
            ovUL = Shader.PropertyToID(Name(() => PostProcessLite.kOverlayUL, "_OverlayUL"));
            ovUH = Shader.PropertyToID(Name(() => PostProcessLite.kOverlayUH, "_OverlayUH"));
            ovVL = Shader.PropertyToID(Name(() => PostProcessLite.kOverlayVL, "_OverlayVL"));
            ovVH = Shader.PropertyToID(Name(() => PostProcessLite.kOverlayVH, "_OverlayVH"));
            idOView = Shader.PropertyToID("_OView");
            idOOut = Shader.PropertyToID("_OOut");
            idScreen = Shader.PropertyToID("_Screen");
            idCell = Shader.PropertyToID("_Cell");
            // the battle menus' sprite-anchored parts (target cursors, damage numbers, hit counts, status
            // timers, touch targets) all map a sprite's position through this (decompiled
            // tools/decomp/crt_ui_positions, callers.py 0x3F5220): put them where our picture has it
            Patching.Patch(h, AccessTools.Method(typeof(Last.UI.BattleCursorUtility), "AdjustBattleScreenScale"), typeof(PixelCrt),
                postfix: nameof(AdjustBattleScreenScale_Postfix));
            // the player, for the world map's sprite size (ScaleWorldSprites below): from SmoothWalk's hook of the same
            // method when it has one (a second patch is refused), else our own
            if (!SmoothWalk.Hooked)
            {
                var update = AccessTools.DeclaredMethod(typeof(Last.Entity.Field.FieldPlayer), "UpdateEntity");
                if (update != null) Patching.Patch(h, update, typeof(PixelCrt), postfix: nameof(PlayerUpdate_Postfix));
            }
            preRender = new Action<Camera>(OnPreRender);
            postRender = new Action<Camera>(OnPostRender);
            preCull = new Action<Camera>(OnPreCull);
            var pre = Camera.onPreRender;
            Camera.onPreRender = pre == null ? preRender : pre + preRender;
            var cull = Camera.onPreCull;
            Camera.onPreCull = cull == null ? preCull : cull + preCull;
            var post = Camera.onPostRender;
            Camera.onPostRender = post == null ? postRender : post + postRender;
            PixelMenus.Apply(h);   // menu art and the console fonts on the menus' cells
        }

        // The battle picture as last drawn: ours is k screen pixels a game pixel where the game's own
        // stretch is screen height / shown height, both centred on the screen.
        static bool battleDrawn;
        static float bGx, bGy, bD, bK, bOx, bOy, bRatio = 1f;
        internal static int Adjusted;   // test: battle UI positions moved

        // In the game (decompiled): result = e * (screen.h / battle.h) + screen / 2 - battle / 2, with e the
        // sprite's position from the battle picture's centre (GetUIPos clamps it to LIMIT_VIEW_VALUE
        // around 0). Only the e part scales with the picture, so only it is rescaled.
        public static void AdjustBattleScreenScale_Postfix(ref Vector3 __result)
        {
            if (!BattleActive || Math.Abs(bRatio - 1f) < 1e-4f) return;
            try
            {
                var screen = FrontRenderTarget.GetScreenSize();
                var size = FrontRenderTarget.GetSize(FrontRenderTarget.Type.kBattle);
                float cx = screen.x * 0.5f - size.x * 0.5f, cy = screen.y * 0.5f - size.y * 0.5f;
                __result.x = cx + (__result.x - cx) * bRatio;
                __result.y = cy + (__result.y - cy) * bRatio;
                Adjusted++;
            }
            catch (Exception e) { Once("adjust:" + e.GetType().Name, () => $"[crt] battle UI position: {e.Message}"); }
        }

        static bool BattleActive => battleDrawn && lastKind == Kind.Battle && Settings.CrtFilter?.Value == true && mat != null;

        // A battle camera's pixel (its texture's, from the bottom left) on screen, from the bottom left,
        // and screen pixels per battle pixel: where our picture draws it (EnemyAtb's gauges).
        internal static bool BattlePixelToScreen(float x, float y, out float sx, out float sy, out float scale)
        {
            sx = sy = 0;
            scale = bK / Math.Max(1f, bD);
            if (!BattleActive) return false;
            sx = (x - bGx) / bD * bK + bOx;
            sy = (y - bGy) / bD * bK + bOy;
            return true;
        }

        public override string Check() => $"[crt] Display {Words.DisplayChoices[ConfigMenu.DisplayIndex]}";

        static string Name(Func<string> game, string fallback)
        {
            try { var n = game(); if (!string.IsNullOrEmpty(n)) return n; }
            catch (Exception) { }
            return fallback;
        }

        static string TexName()
        {
            try
            {
                var n = FrontRenderTarget.kMainGameTexName;
                if (!string.IsNullOrEmpty(n)) return n;
            }
            catch (Exception) { }
            return "_MainGameTex";
        }

        static bool Load()
        {
            if (mat != null) return true;
            if (loadFailed) return false;
            loadFailed = true;   // one try
            try
            {
                byte[] bytes;
                using (var s = typeof(PixelCrt).Assembly.GetManifestResourceStream("BattleOptions.Shaders.pixel-crt.bundle"))
                {
                    if (s == null) { Kit.Warn("[crt] the shader bundle isn't in the DLL: CRT Filter off"); return false; }
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    bytes = ms.ToArray();
                }
                var bundle = AssetBundle.LoadFromMemory(bytes);
                if (bundle == null) { Kit.Warn("[crt] Unity couldn't open the shader bundle: CRT Filter off"); return false; }
                Shader shader = null;
                foreach (var o in bundle.LoadAllAssets(Il2CppType.Of<Shader>()))
                {
                    var sh = o?.TryCast<Shader>();
                    if (sh != null && sh.name == "Hidden/ExtraOptions/PixelCrt") shader = sh;
                }
                if (shader == null || !shader.isSupported)
                {
                    Kit.Warn($"[crt] the CRT shader {(shader == null ? "is missing" : $"isn't supported with {SystemInfo.graphicsDeviceType}")}: CRT Filter off");
                    return false;
                }
                shader.hideFlags = HideFlags.DontUnloadUnusedAsset;
                mat = new Material(shader) { name = "Extra Options CRT", hideFlags = HideFlags.HideAndDontSave };
                loadFailed = false;
                Kit.Info($"[crt] shader ready ({SystemInfo.graphicsDeviceType}, {QualitySettings.activeColorSpace} colour space)");
                return true;
            }
            catch (Exception e)
            {
                Kit.Warn($"[crt] shader: {e.Message}");
                return false;
            }
        }

        // The composite's camera. In a windowless test run the harness renders it into a texture of
        // its own (shot), so it's found by name, not by drawing to the screen.
        static bool IsFront(Camera cam) => (cam.name ?? "").IndexOf("FrontFilter", StringComparison.Ordinal) >= 0;

        // The world map's characters on the grid. The world map camera (CameraBirdView, a perspective camera into
        // the 960x540 BirdView) draws the player's sprite at ~3.24 texels a sprite pixel, not the 3 the grid takes
        // (one texel in the middle of each 3x3), so every fourth or fifth row was taken twice: the user (2026-12-04,
        // 1600x900, Mog on the World of Balance) saw his antenna and feet rows stretched. While that camera draws,
        // each character sprite is scaled about its own pivot (the feet) to exactly d texels a sprite pixel
        // at the depth it's drawn, and put back right after, so the game never sees the change. On the SNES the
        // world map's sprites aren't part of Mode 7 either: always the field's pixel size.
        internal static FieldPlayer Player;
        static IntPtr playerPtr;
        static SpriteRenderer[] playerSprites;
        static int spritesFrame;
        static readonly List<(Transform t, Vector3 s, Vector3 pos)> scaled = new List<(Transform, Vector3, Vector3)>();
        static int scaledFrame, scaledCount, scaledWorldActorCount;
        static float scaledFrom;
        internal static string LastWorldSprites => scaledFrame == 0 ? "world map sprites not scaled yet" :
            $"world map sprites: {scaledCount} at {scaledFrom:0.###} -> {worldCell} texels a pixel (f{scaledFrame})" +
            (scaledWorldActorCount > 0 ? $", {scaledWorldActorCount} world actor sprite(s)" : "");

        public static void PlayerUpdate_Postfix(FieldPlayer __instance) => Player = __instance;

        // test switch (`bo wmtrace on`): each world map camera draw logged
        internal static bool TraceWorldSprites;
        static string traceWhy, traceSprites = "";

        // test switch (`bo wmcam N`): the world map camera and the leader's sprite size, every frame for N frames
        internal static int CamFrames;

        // test switch (`bo wmscan N`): every character sprite drawn anywhere (any layer), logged when the set changes
        internal static int ScanFrames;
        static string lastScan;

        static void ScanCharacters()
        {
            ScanFrames--;
            try
            {
                var body = Player?.SpriteRenderer;
                Vector3 at = body != null ? body.transform.position : Vector3.zero;
                Transform pt = Player != null ? Player.transform : null;
                var sb = new System.Text.StringBuilder();
                int n = 0;
                foreach (var r in Object.FindObjectsOfType<Renderer>())
                {
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    var sr = r.TryCast<SpriteRenderer>();
                    string tex = sr != null ? sr.sprite?.texture?.name : r.sharedMaterial?.mainTexture?.name;
                    if (tex == null || !tex.StartsWith("f_mo_")) continue;
                    var par = r.transform.parent;
                    var d = r.transform.position - at;
                    sb.Append($"\n   {r.GetType().Name} {r.name} < {(par == null ? "-" : par.name)}{(par?.parent == null ? "" : " < " + par.parent.name)}{(par?.parent?.parent == null ? "" : " < " + par.parent.parent.name)} " +
                              $"layer {r.gameObject.layer} tex {tex}{(sr?.sprite == null ? "" : $" rect {sr.sprite.rect.x},{sr.sprite.rect.y} {sr.sprite.name}")} d ({d.x:0.#},{d.y:0.#},{d.z:0.#}) " +
                              $"scale {r.transform.lossyScale.y:0.###} order {r.sortingOrder} {(pt != null && r.transform.IsChildOf(pt) ? "PLAYER" : "other")}");
                    if (body?.sprite != null && sr?.sprite != null && sr.sprite.texture == body.sprite.texture && !(pt != null && r.transform.IsChildOf(pt)))
                    {
                        string who = "";
                        for (var x = r.transform; x != null; x = x.parent)
                            foreach (var c in x.GetComponents<Component>())
                            {
                                var tn = c.GetIl2CppType().FullName;
                                if (tn.StartsWith("Last.") || tn.StartsWith("Serial.")) who += $" {x.name}:{tn}";
                            }
                        bool listed = false;
#if FF6_BUILD
                        var ents = FieldMaps.Controller?.entityList;
                        var fe = r.GetComponentInParent<Last.Entity.Field.FieldEntity>();
                        if (ents != null && fe != null) for (int i = 0; i < ents.Count; i++) if (ents[i] != null && ents[i].Pointer == fe.Pointer) listed = true;
#endif
                        sb.Append($" [chain{who}; in entityList {listed}]");
                    }
                    n++;
                }
                string head = $"player {(Player == null ? "none" : Player.Pointer.ToString("x"))} body {(body == null ? "-" : (body.enabled && body.gameObject.activeInHierarchy).ToString())}";
                string sig = head + sb;
                if (sig == lastScan) return;
                lastScan = sig;
                Kit.Info($"[crt] wmscan f{Time.frameCount} t{Time.time:0.000}: {head}, {n} character sprites{sb}");
            }
            catch (Exception e) { Kit.Info($"[crt] wmscan: {e.Message}"); }
        }

        public override void Update()
        {
            if (ScanFrames > 0) ScanCharacters();
            if (CamFrames <= 0) return;
            CamFrames--;
            try
            {
                Camera bird = null;
                foreach (var c in Camera.allCameras) if (c != null && c.name == "CameraBirdView") bird = c;
                var r = Player?.SpriteRenderer;
                string size = "-";
                if (bird != null && bird.targetTexture != null && r != null && r.sprite != null)
                {
                    var t = r.transform;
                    Vector3 va = bird.WorldToViewportPoint(t.position), vb = bird.WorldToViewportPoint(t.position + t.up * (t.lossyScale.y / Math.Max(1e-4f, r.sprite.pixelsPerUnit)));
                    size = $"{Math.Abs(vb.y - va.y) * bird.targetTexture.height:0.###} texels a pixel, on {r.enabled && r.gameObject.activeInHierarchy}";
                }
                Kit.Info($"[crt] wmcam f{Time.frameCount} t{Time.time:0.000}: " + (bird == null ? "no world map camera" :
                    $"cam on {bird.enabled} pos {bird.transform.position} rot {bird.transform.eulerAngles} fov {bird.fieldOfView:0.###}, leader {size}"));
            }
            catch (Exception e) { Kit.Info($"[crt] wmcam: {e.Message}"); }
        }

        static void OnPreCull(Camera cam)
        {
            if (TraceWorldSprites && cam != null && cam.name == "CameraBirdView")
            {
                string body = "";
                try
                {
                    var r = Player?.SpriteRenderer;
                    if (r != null && r.sprite != null)
                        body = $", body {r.sprite.name} {r.sprite.rect.width}x{r.sprite.rect.height} ppu {r.sprite.pixelsPerUnit:0.##} tex {r.sprite.texture?.name} scale {r.transform.lossyScale.y:0.###} on {r.enabled && r.gameObject.activeInHierarchy}";
                }
                catch (Exception) { }
                Kit.Info($"[crt] wmtrace f{Time.frameCount} t{Time.time:0.000}: last picture {lastKind}, cell {worldCell}, player {(Player == null ? "none" : Player.Pointer == playerPtr ? "same" : "new")}{body}");
            }
            // This camera is the world map, whatever the filter drew last. Waiting for the filter to see a world map
            // picture (it looks after this camera has drawn) left the first frames back from a battle, a menu or a
            // load unscaled: the user (12-10, Deck, BNW on the Veldt) saw the leader shrink a few frames after each
            // battle. The grid's cell is the last world map picture's, else the camera's own lines over the filter's.
            if (cam == null || errors > 20 || mat == null || Settings.CrtFilter == null || !Settings.CrtFilter.Value ||
                cam.targetTexture == null || cam.name != "CameraBirdView") return;
            if (worldCell < 2) worldCell = (int)Math.Round(cam.targetTexture.height / (float)Math.Max(1, Settings.CrtLines.Value));
            if (worldCell < 2) return;
            try
            {
                ScaleWorldSprites(cam);
                if (TraceWorldSprites) Kit.Info($"[crt] wmtrace f{Time.frameCount}: {(scaledFrame == Time.frameCount ? $"{scaledCount} scaled from {scaledFrom:0.###}" : "none scaled")} ({traceWhy})");
            }
            catch (Exception e)
            {
                PutBack();
                Once("wmscale:" + e.GetType().Name, () => $"[crt] world map sprites: {e.Message}");
            }
        }

        static void ScaleWorldSprites(Camera cam)
        {
            var p = Player;
            // the player's renderers (the body, the head, the shadow), looked up again when the player changes and
            // once a second (a vehicle's sprites come and go)
            int n = 0;
            if (p != null && p.Pointer != IntPtr.Zero)
            {
                if (p.Pointer != playerPtr || playerSprites == null || Time.frameCount - spritesFrame > 60)
                {
                    playerPtr = p.Pointer;
                    spritesFrame = Time.frameCount;
                    playerSprites = p.GetComponentsInChildren<SpriteRenderer>(false);
                }
                // One character's sprites scale together, about its body sprite's pivot (the feet): a rider, the
                // chocobo and the chocobo's head drawn over the rider are separate sprites at their own offsets
                // (FieldRideOnEntity), and scaled each about its own pivot they came apart (a player's report,
                // 12-09: the rider and the chocobo's head out of place under the filter). Not the entity's own
                // position: on the world map the sprites hang under a BirdOffset far from it.
                // SNES sprites too (0.5.5 scaled them each about its own pivot, 0.5.7 undid it): measured frame by frame
                // (12-11, filter off vs on at the same frame), the grouping matches the unfiltered picture in every walking
                // frame and per-sprite scaling is a pixel off. The chocobo's head sits on the anchor, so a head a pixel
                // low in one frame is the art's, not the filter's.
                var anchor = Anchor(p);
                foreach (var renderer in playerSprites)
                    if (ScaleSprite(cam, renderer, anchor)) n++;
            }
            int actors = ScaleWorldActors(cam);
            if (TraceWorldSprites)
                traceWhy = $"player {(p == null ? "none" : $"{playerSprites?.Length ?? -1} renderers")}, {n} of the player's scaled, {actors} actors;{traceSprites}";
            traceSprites = "";
            if (n + actors > 0)
            {
                scaledCount = n + actors;
                scaledWorldActorCount = actors;
                scaledFrame = Time.frameCount;
            }
        }

        static int ScaleWorldActors(Camera cam)
        {
            var fc = FieldMaps.Controller;
            if (fc == null) return 0;
            int n = 0;
            // The map marks its world-view actors, including dismount puppets, in their properties.
            // Character entities use the sprite grid. Map props, effects and vehicles have their own scale.
            var entities = fc.entityList;
            if (entities != null)
                for (int i = 0; i < entities.Count; i++)
                {
                    var entity = entities[i];
                    if (entity != null && entity.Property?.BirdviewPuppet == true) n += ScaleActor(cam, entity);
                }
            // The resident party: the party's members as event actors, outside the map's entity list. After a
            // Veldt battle with Gau in the party the game hides the leader and shows its resident party entity in
            // its place for a few frames, which drew unscaled (the user, 12-10, Deck: the leader a frame too
            // big, two leaders overlapped).
            n += ScaleActors(cam, fc.residentPartyEntityList);
            // Party Followers' own characters, in none of the game's lists: left at the camera's size they had rows
            // and columns doubled or dropped (the user, 12-28, Deck: Edgar behind Celes on the World of Balance).
            foreach (var follower in PartyFollowers.OnScreen()) n += ScaleActor(cam, follower);
            return n;
        }

        static int ScaleActors<T>(Camera cam, Il2CppSystem.Collections.Generic.List<T> list) where T : Last.Entity.Field.FieldEntity
        {
            int n = 0;
            if (list != null)
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null) n += ScaleActor(cam, list[i]);
            return n;
        }

        static int ScaleActor(Camera cam, Last.Entity.Field.FieldEntity entity)
        {
            var actor = entity.TryCast<FieldCharaEntity>();
            if (actor == null) return 0;
            // The field character shader draws the body and head separately from the same animation frame.
            var anchor = Anchor(actor);
            int n = 0;
            if (ScaleSprite(cam, actor.SpriteRenderer, anchor)) n++;
            if (ScaleSprite(cam, actor.HeadSpriteRenderer, anchor)) n++;
            return n;
        }

        // test switch (`bo wmgroup off`): each sprite about its own pivot, as before 0.4.87
        internal static bool GroupScale = true;

        // where a character's sprites scale about: its body sprite's pivot; null: each about its own
        static Vector3? Anchor(FieldCharaEntity chara)
        {
            var body = chara?.SpriteRenderer;
            return body == null ? (Vector3?)null : body.transform.position;
        }

        static bool ScaleSprite(Camera cam, SpriteRenderer renderer, Vector3? anchor)
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                (cam.cullingMask & (1 << renderer.gameObject.layer)) == 0) return false;
            var sprite = renderer.sprite;
            if (sprite == null) return false;
            var t = renderer.transform;
            // A renderer under one already scaled scales with it.
            foreach (var (parent, _, _) in scaled)
                if (parent != null && t.IsChildOf(parent)) return false;
            // Measure a single sprite pixel through the world's projection at its pivot.
            float ppu = Math.Max(1e-4f, sprite.pixelsPerUnit);
            Vector3 va = cam.WorldToViewportPoint(t.position), vb = cam.WorldToViewportPoint(t.position + t.up * (t.lossyScale.y / ppu));
            if (va.z <= 0 || vb.z <= 0) return false;
            float texels = Math.Abs(vb.y - va.y) * cam.targetTexture.height;
            float f = worldCell / Math.Max(1e-3f, texels);
            if (TraceWorldSprites) traceSprites += $" {renderer.name} {texels:0.###}";
            if (f < 0.5f || f > 1.5f || Math.Abs(f - 1f) < 1e-4f) return false;   // not a character drawn near the grid's size
            scaled.Add((t, t.localScale, t.position));
            t.localScale = t.localScale * f;
            // the sprite's offset from the character's anchor shrinks with it
            if (GroupScale && anchor is Vector3 a) t.position = a + (t.position - a) * f;
            scaledFrom = texels;
            return true;
        }

        static void PutBack()
        {
            for (int i = scaled.Count - 1; i >= 0; i--)
            {
                var (t, s, pos) = scaled[i];
                try { if (t != null) { t.localScale = s; t.position = pos; } }
                catch (Exception) { }
            }
            scaled.Clear();
        }

        static void OnPreRender(Camera cam)
        {
            if (cam == null || errors > 20 || Settings.CrtFilter == null || !Settings.CrtFilter.Value) return;
            try
            {
                if (!IsFront(cam)) return;
                Restore();
                if (!Load()) return;
                Process();
            }
            catch (Exception e)
            {
                Restore();
                if (++errors <= 3 || errors == 21) Kit.Warn($"[crt] {e}" + (errors == 21 ? " (too many errors: CRT Filter stopped)" : ""));
            }
        }

        static void OnPostRender(Camera cam)
        {
            if (scaled.Count > 0 && cam != null && cam.name == "CameraBirdView") PutBack();
            if (cam == null || (swappedOn == null && overlaySwappedOn == null)) return;
            try { if (IsFront(cam)) Restore(); }
            catch (Exception) { }
        }

        static void Restore()
        {
            if (swappedOn != null)
            {
                try { if (original != null) swappedOn.SetTexture(mainGameTex, original); }
                catch (Exception) { }
                swappedOn = null;
                original = null;
            }
            if (overlaySwappedOn != null)
            {
                try { if (overlayOriginal != null) overlaySwappedOn.SetTexture(overlayTex, overlayOriginal); }
                catch (Exception) { }
                overlaySwappedOn = null;
                overlayOriginal = null;
            }
        }

        static Kind Classify(Texture tex)
        {
            if (Same(tex, FrontRenderTarget.Type.kField)) return Kind.Field;
            if (Same(tex, FrontRenderTarget.Type.kBirdView)) return Kind.WorldMap;
            if (Same(tex, FrontRenderTarget.Type.kBattle)) return Kind.Battle;
            // a snapshot of the scene for a transition: same size, same grid
            if (lastKind != Kind.None && tex.width == lastW && tex.height == lastH) return lastKind;
            return Kind.None;
        }

        static bool Same(Texture tex, FrontRenderTarget.Type t)
        {
            var rt = FrontRenderTarget.GetRenderTex(t);
            return rt != null && rt.Pointer == tex.Pointer;
        }

        static void Process()
        {
            var comp = PostProcessLite.GetMaterial();
            if (comp == null) return;
            int sw = Math.Max(16, Screen.width), sh = Math.Max(16, Screen.height);
            // the grid the menus line up with: the picture's, or the field's centred when there's none
            float k, oxs, oys;
            if (!ProcessMain(comp, sw, sh, out k, out oxs, out oys)) FieldGrid(comp, sw, sh, out k, out oxs, out oys);
            if (Settings.CrtMenuPixels.Value > 0) ProcessMenus(comp, sw, sh, k, oxs, oys);
        }

        // the game's picture: false when there's none of ours to draw (k, oxs, oys unset)
        static bool ProcessMain(Material comp, int sw, int sh, out float kOut, out float oxs, out float oys)
        {
            kOut = oxs = oys = 0;
            var src = comp.GetTexture(mainGameTex);
            if (src == null || (output != null && src.Pointer == output.Pointer)) return false;
            var rt = src.TryCast<RenderTexture>();
            if (rt != null && !rt.IsCreated())
            {
                Trail(Kind.None, src, "not created yet: left as is");
                return false;
            }
            var kind = Classify(src);
            Trail(kind, src, kind == Kind.None ? "not ours: left as is" : null);
            if (kind == Kind.None)
            {
                Once($"none:{src.name}:{src.width}x{src.height}", () => $"[crt] main image '{src.name}' {src.width}x{src.height} isn't the field, world map or battle: left as is");
                return false;
            }
            lastKind = kind;
            lastW = src.width;
            lastH = src.height;

            // the part of the game's picture the composite shows on screen
            var view = new Vector4(0, 1, 0, 1);
            if (comp.HasProperty(mainUL) && comp.HasProperty(mainUH)) { view.x = comp.GetFloat(mainUL); view.y = comp.GetFloat(mainUH); }
            if (comp.HasProperty(mainVL) && comp.HasProperty(mainVH)) { view.z = comp.GetFloat(mainVL); view.w = comp.GetFloat(mainVH); }
            if (view.y - view.x < 0.05f || view.w - view.z < 0.05f) view = new Vector4(0, 1, 0, 1);
            float visX = view.x * src.width, visW = (view.y - view.x) * src.width;
            float visY = view.z * src.height, visH = (view.w - view.z) * src.height;

            // the grid: the world map's 540 lines down to the field's 180 (3 texels a cell)
            int d = kind == Kind.WorldMap ? Math.Max(1, (int)Math.Round(visH / Settings.CrtLines.Value)) : 1;
            if (kind == Kind.WorldMap) worldCell = d;
            int gw = Math.Max(1, (int)(visW / d)), gh = Math.Max(1, (int)(visH / d));
            float gx = Mathf.Round(visX + (visW - gw * d) * 0.5f), gy = Mathf.Round(visY + (visH - gh * d) * 0.5f);

            // our texture covers the whole of the game's (the composite keeps its own UVs), at one texel
            // per screen pixel over the part it shows
            int ow = Math.Max(16, (int)Math.Round(sw / (view.y - view.x))), oh = Math.Max(16, (int)Math.Round(sh / (view.w - view.z)));
            EnsureOutput(ow, oh);
            // every scene at the field's pixel size (the user, 12-03: battles crop to match the field),
            // so a battle's 216 lines come out as big as the field's 180 and its edges go off screen
            // a battle on a whole SNES picture (SnesBattleBg.WholePicture): the largest whole scale that shows all of it
            int k = kind == Kind.Battle && SnesBattleBg.WholePicture ? Fit(gw, gh, sw, sh)
                : Settings.CrtMatchField.Value ? FieldScale(view, sw, sh) : Scale(gw, gh, sw, sh);
            float ox = Mathf.Round(view.x * ow) + Mathf.Floor((sw - k * gw) * 0.5f);
            float oy = Mathf.Round(view.z * oh) + Mathf.Floor((sh - k * gh) * 0.5f);

            if (kind == Kind.Battle)
            {
                battleDrawn = true;
                bGx = gx; bGy = gy; bD = d; bK = k;
                bOx = Mathf.Floor((sw - k * gw) * 0.5f);   // from the screen's bottom left
                bOy = Mathf.Floor((sh - k * gh) * 0.5f);
                bRatio = k / d / (sh / Math.Max(1f, visH));
            }

            bool crt = !Settings.CrtGridOnly.Value;
            mat.SetVector(idSrc, new Vector4(gx, gy, d, 0));
            mat.SetVector(idGrid, new Vector4(gw, gh, k, crt ? 1 : 0));
            mat.SetVector(idOut, new Vector4(ow, oh, ox, oy));
            mat.SetVector(idCrt, new Vector4(Mathf.Clamp01(Settings.CrtScanlines.Value), k >= 3 ? Mathf.Clamp01(Settings.CrtMask.Value) : 0,
                Math.Max(1f, Settings.CrtSharpness.Value), Math.Max(0.1f, Settings.CrtBrightness.Value)));
            mat.SetFloat(idGamma, QualitySettings.activeColorSpace == ColorSpace.Gamma ? 2.2f : 1f);
            var prev = RenderTexture.active;
            Graphics.Blit(src, output, mat, 0);
            RenderTexture.active = prev;

            comp.SetTexture(mainGameTex, output);
            swappedOn = comp;
            original = src;
            Last = $"{kind}: '{src.name}' {src.width}x{src.height}, shown {visW:0.#}x{visH:0.#} at ({visX:0.#},{visY:0.#}) -> grid {gw}x{gh} " +
                   $"({d} texel{(d == 1 ? "" : "s")} a cell) x{k} = {gw * k}x{gh * k} at ({ox},{oy}) in {ow}x{oh}, screen {sw}x{sh}, {(crt ? "CRT" : "grid only")}";
            Once($"{kind}:{src.width}x{src.height}:{sw}x{sh}:{view}", () => "[crt] " + Last + $" (uv {view.x:0.###}-{view.y:0.###}, {view.z:0.###}-{view.w:0.###}, source filter {src.filterMode})");
            kOut = k;
            oxs = Mathf.Floor((sw - k * gw) * 0.5f);
            oys = Mathf.Floor((sh - k * gh) * 0.5f);
            return true;
        }

        // no picture of ours (title, a menu over a snapshot): the field's grid, centred
        static void FieldGrid(Material comp, int sw, int sh, out float k, out float oxs, out float oys)
        {
            var view = new Vector4(0, 1, 0, 1);
            if (comp.HasProperty(mainUL) && comp.HasProperty(mainUH)) { view.x = comp.GetFloat(mainUL); view.y = comp.GetFloat(mainUH); }
            if (view.y - view.x < 0.05f) view = new Vector4(0, 1, 0, 1);
            k = FieldScale(view, sw, sh);
            int fw = 320, fh = 180;
            try
            {
                var f = FrontRenderTarget.GetRenderTex(FrontRenderTarget.Type.kField);
                if (f != null && f.width > 0) { fw = f.width; fh = f.height; }
            }
            catch (Exception) { }
            oxs = Mathf.Floor((sw - k * (int)((view.y - view.x) * fw)) * 0.5f);
            oys = Mathf.Floor((sh - k * fh) * 0.5f);
        }

        // The menus (Pass 1): on a grid lined up with the picture's, MenuPixels cells a game pixel, and the
        // same scanlines. Damage numbers, cursors and dialogue are all in this layer.
        static void ProcessMenus(Material comp, int sw, int sh, float k, float oxs, float oys)
        {
            var src = comp.GetTexture(overlayTex);
            if (src == null || (overlayOut != null && src.Pointer == overlayOut.Pointer)) return;
            var view = new Vector4(0, 1, 0, 1);
            if (comp.HasProperty(ovUL) && comp.HasProperty(ovUH)) { view.x = comp.GetFloat(ovUL); view.y = comp.GetFloat(ovUH); }
            if (comp.HasProperty(ovVL) && comp.HasProperty(ovVH)) { view.z = comp.GetFloat(ovVL); view.w = comp.GetFloat(ovVH); }
            if (view.y - view.x < 0.05f || view.w - view.z < 0.05f) view = new Vector4(0, 1, 0, 1);
            int ow = Math.Max(16, (int)Math.Round(sw / (view.y - view.x))), oh = Math.Max(16, (int)Math.Round(sh / (view.w - view.z)));
            if (overlayOut == null || overlayOut.width != ow || overlayOut.height != oh || !overlayOut.IsCreated())
            {
                if (overlayOut != null) { overlayOut.Release(); Object.Destroy(overlayOut); }
                overlayOut = new RenderTexture(ow, oh, 0, RenderTextureFormat.ARGB32)
                {
                    name = "Extra Options CRT menus",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
                overlayOut.Create();
            }
            // a cell: the game pixel (1) or a half of it (2), at least one screen pixel, at most 8
            int per = Math.Max(1, Settings.CrtMenuPixels.Value);
            float n = CellOf(k, per);
            menuCell = (int)n; menuX = oxs; menuY = oys; menuW = sw; menuH = sh;
            bool crt = !Settings.CrtGridOnly.Value;
            mat.SetVector(idOView, view);
            mat.SetVector(idOOut, new Vector4(ow, oh, Mathf.Round(view.x * ow), Mathf.Round(view.z * oh)));
            mat.SetVector(idScreen, new Vector4(sw, sh, crt ? 1 : 0, 0));
            mat.SetVector(idCell, new Vector4(n, oxs, oys, Math.Max(1f, k)));
            mat.SetVector(idCrt, new Vector4(Mathf.Clamp01(Settings.CrtScanlines.Value), k >= 3 ? Mathf.Clamp01(Settings.CrtMask.Value) : 0,
                Math.Max(1f, Settings.CrtSharpness.Value), Math.Max(0.1f, Settings.CrtBrightness.Value)));
            mat.SetFloat(idGamma, QualitySettings.activeColorSpace == ColorSpace.Gamma ? 2.2f : 1f);
            var prev = RenderTexture.active;
            Graphics.Blit(src, overlayOut, mat, 1);
            RenderTexture.active = prev;
            comp.SetTexture(overlayTex, overlayOut);
            overlaySwappedOn = comp;
            overlayOriginal = src;
            LastMenus = $"menus '{src.name}' {src.width}x{src.height} {(src as RenderTexture)?.format}, uv {view.x:0.###}-{view.y:0.###} {view.z:0.###}-{view.w:0.###} -> cells {n} px from ({oxs},{oys}), rows {k} px, {(crt ? "CRT" : "grid only")}";
            Once($"menus:{src.width}x{src.height}:{sw}x{sh}:{n}:{view}", () => "[crt] " + LastMenus);
        }

        static float CellOf(float k, int per) => Mathf.Clamp(Mathf.Floor(k / per), 1, 8);

        // The menus' cells: n screen pixels wide, a corner of one at (x, y) from the screen's bottom left. As last drawn, or
        // the field's before the first picture and on a screen of another size. False when the menus aren't put on cells.
        static int menuCell, menuW, menuH;
        static float menuX, menuY;
        internal static bool MenuCells(out int n, out float x, out float y)
        {
            n = 0;
            x = y = 0;
            if (Settings.CrtFilter?.Value != true || Settings.CrtMenuPixels.Value <= 0 || errors > 20 || !Load()) return false;
            int sw = Math.Max(16, Screen.width), sh = Math.Max(16, Screen.height);
            if (menuCell == 0 || sw != menuW || sh != menuH)
            {
                var comp = PostProcessLite.GetMaterial();
                if (comp == null) return false;
                FieldGrid(comp, sw, sh, out float k, out menuX, out menuY);
                menuCell = (int)CellOf(k, Math.Max(1, Settings.CrtMenuPixels.Value));
                menuW = sw;
                menuH = sh;
            }
            n = menuCell;
            x = menuX;
            y = menuY;
            return true;
        }

        // screen pixels per game pixel for a grid of gw x gh: the largest whole number that fits (Fill: the nearest)
        static int Fit(int gw, int gh, int sw, int sh) => Math.Max(1, (int)Math.Floor(Math.Min((float)sw / gw, (float)sh / gh) + 1e-4f));

        // How a battle on a whole SNES picture will be drawn, before its first frame: k screen pixels a battle pixel and
        // the screen rows above it (its `lines` rows centred). False when the CRT Filter is off (the game's own stretch).
        internal static bool PredictBattleGrid(int lines, out int k, out float topRows)
        {
            k = 1;
            topRows = 0;
            if (Settings.CrtFilter?.Value != true || loadFailed && mat == null) return false;
            int sw = Math.Max(16, Screen.width), sh = Math.Max(16, Screen.height), columns = lines * 16 / 9;
            try
            {
                var t = FrontRenderTarget.GetRenderTex(FrontRenderTarget.Type.kBattle);
                if (t != null && t.width > 0) columns = t.width;
            }
            catch (Exception) { }
            k = Fit(columns, lines, sw, sh);
            topRows = sh - k * lines - Mathf.Floor((sh - k * lines) * 0.5f);
            return true;
        }

        static int Scale(int gw, int gh, int sw, int sh)
        {
            float fit = Math.Min((float)sw / gw, (float)sh / gh);
            return Math.Max(1, Settings.CrtFill.Value ? (int)Math.Round(fit) : (int)Math.Floor(fit + 1e-4f));
        }

        // the field's scale on this screen: its 320x180 picture (the part the composite shows), even
        // while a battle or the world map is on
        static int FieldScale(Vector4 view, int sw, int sh)
        {
            int fw = 320, fh = 180;
            try
            {
                var f = FrontRenderTarget.GetRenderTex(FrontRenderTarget.Type.kField);
                if (f != null && f.width > 0 && f.height > 0) { fw = f.width; fh = f.height; }
            }
            catch (Exception) { }
            return Scale(Math.Max(1, (int)((view.y - view.x) * fw)), Math.Max(1, (int)((view.w - view.z) * fh)), sw, sh);
        }

        static void EnsureOutput(int w, int h)
        {
            if (output != null && output.width == w && output.height == h && output.IsCreated()) return;
            if (output != null) { output.Release(); Object.Destroy(output); }
            output = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
            {
                name = "Extra Options CRT",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            output.Create();
        }

        // Each change of the picture the filter works on (field, world map, battle, a map change's snapshot, a
        // picture left alone), with the map and frame: a trail for a black screen at a map change (the user's Deck,
        // 2026-12-04, Narshe's north exit right after the filter was switched off and on; not seen on the PC).
        static IntPtr trailTex;
        static Kind trailKind = (Kind)(-1);
        static int trailLines;

        static void Trail(Kind kind, Texture src, string note)
        {
            if (src.Pointer == trailTex && kind == trailKind) return;
            trailTex = src.Pointer;
            trailKind = kind;
            if (++trailLines > 400) return;
            Kit.Info($"[crt] f{Time.frameCount} map {MapScripts.MapId}: {kind} '{src.name}' {src.width}x{src.height}" + (note == null ? "" : $" ({note})") +
                     (trailLines == 400 ? " (trail ends here)" : ""));
        }

        static void Once(string key, Func<string> msg)
        {
            if (logged.Count > 100 || !logged.Add(key)) return;
            Kit.Info(msg());
        }
    }
}
