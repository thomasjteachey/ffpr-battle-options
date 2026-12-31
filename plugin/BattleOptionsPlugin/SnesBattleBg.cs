using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
#if FF6_BUILD
using HarmonyLib;
using Last.Defaine.User;
#endif
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Battle;
using Last.UI;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // The battle prefab holds its SpriteRenderer's sprite directly, so ArtSwap's asset lookup
    // does not reach it. This opt-in renderer replaces that sprite after the battle is created.
    // g_bg_ffX_XX.png is kept separate from party/enemy ArtSwap layers.
    // A place a mod shows in colors of its own keeps them here: the picture passes through BackdropLooks.Repainted.
    static class SnesBattleBg
    {
        internal static int Mode;
        internal static string Status = "off";
        static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        static SpriteRenderer renderer;
        static Sprite original, replacement;
        static int frames;
        static bool formationHooked, formationInitialized;
        // the remaster background's own animated parts (torches, water) and second layers: the SNES picture has its
        // own drawn in, so they are hidden while it shows
        static readonly BackdropLayers layers = new BackdropLayers();
        const float PartySpacing = 0.72f;

        // FFVI party positions use the same scale for either row. Other actors keep a fixed
        // offset so their battle movements stay relative to the spot where they were placed.
        static readonly List<(BattleSpriteEntity Actor, Vector3? LocalOffset)> layout = new();

        internal static bool Showing => Mode != Settings.BackgroundOff && renderer != null && replacement != null;

        internal static void Install(HarmonyLib.Harmony harmony)
        {
            formationHooked = BattleConstruction.ObserveFormation(harmony, FormationInitialized);
            // A battle's background swapped mid-battle (FF VI's Dance, scripted swaps; decompiled 12-10,
            // tools/decomp/dance_bg, dance_bg2): EffectReactionAction.ChangeBackGround destroys the background's sprite
            // object and instantiates the new one with the remaster's picture if it has loaded, else
            // InstantiateManager.UpdateLoad does on a later frame; both (and a battle's first background) then call
            // BattleBackgroundController.StartAnimation. SwitchBackGroundSprite changes the sprite on the same object.
            // The new picture is put on in the same frame, so the remaster's never shows.
            swapHooked = Hooks.Patch(harmony, typeof(BattleBackgroundController), nameof(BattleBackgroundController.StartAnimation),
                typeof(SnesBattleBg), postfix: nameof(BackgroundChanged));
            Hooks.Patch(harmony, typeof(EffectReactionAction), "SwitchBackGroundSprite", typeof(SnesBattleBg), postfix: nameof(BackgroundSpriteSwitched));
            if (!GameFeatures.HasSnesArt) return;
            BattleConstruction.ObservePlayer(harmony, actor => PlaceCreatedActor(actor, party: true));
            BattleConstruction.ObserveEnemy(harmony, actor => PlaceCreatedActor(actor, party: false));
#if FF6_BUILD
            var positionArgs = new[] { typeof(CorpsId), typeof(int) };
            var position = AccessTools.DeclaredMethod(typeof(BattleUtility), nameof(BattleUtility.GetPositionPlayer), positionArgs);
            if (Hooks.Patch(harmony, position, typeof(SnesBattleBg), postfix: nameof(ScaleFormationPosition)))
            {
                var sidePosition = AccessTools.DeclaredMethod(typeof(BattleUtility), nameof(BattleUtility.GetSideAttackPositionPlayer), positionArgs);
                Hooks.Patch(harmony, sidePosition, typeof(SnesBattleBg), postfix: nameof(ScaleFormationPosition));
                // Every animator move whose goal is the native formation's spot (decompiled 12-11,
                // tools/decomp/reset_move_position; callers.py 0x9223D0, 0x922620): an action's step forward,
                // the walk home after a status that held the pose ends (Petrify cured by Remedy: state
                // ResetMovePosition), and the Row command's steps back and forward.
                foreach (var name in FormationMoves)
                {
                    var move = Patching.Find(typeof(FF6BattlePlayerAnimatorBase), name, 0);
                    if (move == null) { Kit.Warn($"[snes background] no animator move {name}: it walks to the remaster's spot"); continue; }
                    harmony.Patch(move,
                        prefix: new HarmonyMethod(typeof(SnesBattleBg), nameof(BeginFormationMove)),
                        finalizer: new HarmonyMethod(typeof(SnesBattleBg), nameof(EndFormationMove)));
                }
            }
#endif
        }

#if FF6_BUILD
        static readonly string[] FormationMoves =
            { "FrontMoveSetting", "StartResetMovePosition", "CorpsBackMoveSetting", "CorpsFrontMoveSetting", "MoveCorpsBack", "MoveCorpsFront" };

        [ThreadStatic] static BattleSpriteEntity formationActor;

        // Convert the destination itself so a move between rows uses the displayed spacing.
        // Moves already relative to the actor do not consult these position lookups.
        public static void BeginFormationMove(FF6BattlePlayerAnimatorBase __instance, out BattleSpriteEntity __state)
        {
            __state = formationActor;
            formationActor = null;
            if (!Showing) return;
            var actor = __instance.BattlePlayerEntity;
            foreach (var entry in layout)
                if (entry.Actor == actor && !entry.LocalOffset.HasValue)
                {
                    formationActor = actor;
                    break;
                }
        }

        public static Exception EndFormationMove(Exception __exception, BattleSpriteEntity __state)
        {
            formationActor = __state;
            return __exception;
        }

        public static void ScaleFormationPosition(ref Vector3 __result)
        {
            if (formationActor == null) return;
            var scaled = PartySpot(formationActor.transform.parent, __result);
            if (checkingStepPath) checkedStepOffset = scaled.x - __result.x;
            __result = scaled;
        }
#endif

        static bool swapHooked;
        internal static bool SwapOff;   // test runs only (bo bgswap off): the old way, the swap left to Update
        static int swaps, gapFrames;

        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.Last)]     // after a mod's own hand on the remaster's scrolling (BackdropScroll)
        public static void BackgroundChanged() => Swapped("background swap");

        public static void BackgroundSpriteSwitched() => Swapped("background sprite switch");

        static void Swapped(string when)
        {
            try
            {
                if (Mode == Settings.BackgroundOff || replacement == null || SwapOff) return;
                swaps++;
                PrepareBackdrop(SnesArt.BattleArtFolder, when, swap: true);
            }
            catch (Exception e) { Hooks.WarnOnce("snesbg.swap", e); }
        }

        static void FormationInitialized(BattleController _)
        {
            formationInitialized = true;
            if (Mode != Settings.BackgroundOff) PrepareBackdrop(SnesArt.BattleArtFolder, "formation setup");
        }

        static void PlaceCreatedActor(BattleSpriteEntity actor, bool party)
        {
            if (Showing && !camerasPending) PlaceActor(actor, party);
        }

        static void PlaceFormation()
        {
            var battle = BattlePlugManager.Instance();
            var events = battle?.EventCommand;
            if (events == null) return;
            FitPartyRows();
            var players = battle.GetPlayerUnits();
            if (players != null)
                foreach (var player in players)
                    if (player?.ownedCharacterData is var character && character != null)
                        PlaceActor(events.GetPlayerEntity(character.Id), party: true);
            var enemies = battle.GetEnemyUnits();
            if (enemies != null)
                foreach (var enemy in enemies)
                    if (enemy != null) PlaceActor(events.GetEnemyEntity(enemy.UniqueId));
        }

        static void PlaceActor(BattleSpriteEntity actor, bool party = false)
        {
            if (actor == null) return;
            foreach (var entry in layout)
                if (entry.Actor == actor) return;
            var transform = actor.transform;
            if (party && Game.Current == PrGame.FF6)
            {
                var parent = transform.parent;
                MoveActor(actor, point => PartySpot(parent, point));
                layout.Add((actor, null));
                return;
            }
            Vector3 offset;
            switch (SnesFeetOffset(actor, out offset))
            {
                case Feet.Placed: snesFeetPlaced++; break;
                case Feet.NotReady when !feetGiveUp: feetPending = true; return;   // its picture isn't drawn yet: Update tries again
                default: offset = new Vector3(transform.position.x * (PartySpacing - 1f), 0f, 0f); break;
            }
            var localOffset = transform.parent == null ? offset : transform.parent.InverseTransformVector(offset);
            layout.Add((actor, localOffset));
            MoveActor(actor, point => point + localOffset);
        }

        enum Feet { NotListed, NotReady, Placed }
        static bool feetPending, feetGiveUp;
        static int snesFeetPlaced, feetTries;

        // An SNES picture (FF IV, V and VI) is drawn whole, one texel a SNES pixel: the size the SNES sprites are drawn
        // at (all three PRs: the battle camera and the backdrop's draw a unit a battle pixel, the SNES monster art is a
        // unit a pixel; the bundled pictures come staged 1.125 times bigger, SnesArtBuild.StageBackground and
        // tools/snes_art_45.py: undone here, exactly), the line the SNES window starts on against the top of the PR's
        // battle window, black around it. On the CRT Filter's grid
        // (PixelCrt: the largest whole scale that fits, under such a picture) every SNES pixel is then k by k screen
        // pixels, and every monster stands on its SNES line.
        internal static bool WholePicture => Showing && wholePicture;
        static bool wholePicture;
        static Texture2D wholeTex;
        static readonly Dictionary<string, Color32[]> natives = new Dictionary<string, Color32[]>(StringComparer.OrdinalIgnoreCase);
        static int pictureTop;          // the texture row (from its top) of the picture's line 0
        static float windowRow;         // the battle window's top edge in the battle picture's rows (from its top)
        // Each game's picture: its SNES lines; the picture line at the top edge of the SNES battle window (the SNES
        // shows picture line r on screen line r - 1 in all three; measured 12-10 with tools/snes_harness.py: the
        // window's frame starts on screen line 151 in FF VI, 140 in FF IV, which hides the picture's last 3 lines, and
        // 160 in FF V); and the top edge of the PR's battle window, from the screen's top, as a fraction of its height
        // (FF VI 500 of 720 lines, FF IV 1007 of 1440, FF V 532 of 720).
        static (int Lines, int WindowLine, float WindowTop) Layout => Game.Current switch
        {
            PrGame.FF4 => (144, 141, 1007f / 1440f),
            PrGame.FF5 => (160, 161, 133f / 180f),
            _ => (SnesArtBuild.BgLines, SnesArtBuild.BgLines, 25f / 36f),
        };
        static float WindowTop => Layout.WindowTop;
        const int PictureLeft = (SnesArtBuild.BackgroundWidth - 256) / 2;

        // The native 256-pixel picture (rows from the top) out of a staged one (Unity's rows, from the bottom): a
        // nearest-pixel stretch by 1.125 keeps every native pixel whole.
        static Color32[] Unstage(Color32[] staged, int lines)
        {
            const int w = SnesArtBuild.BackgroundWidth, h = SnesArtBuild.BackgroundHeight;
            const int sw = SnesArtBuild.StageWidth, x0 = (w - sw) / 2;
            int fittedH = (int)Math.Round(lines * (double)sw / 256);
            var native = new Color32[256 * lines];
            for (int y = 0; y < fittedH; y++)
            {
                int ny = Math.Min(lines - 1, (int)((y + 0.5) * lines / fittedH));
                int row = (h - 1 - (SnesArtBuild.StageTop + y)) * w + x0;
                for (int x = 0; x < sw; x++)
                    native[ny * 256 + Math.Min(255, (int)((x + 0.5) * 256 / sw))] = staged[row + x];
            }
            return native;
        }

        // The battle picture's size: its render target (FrontRenderTarget's battle texture, 384x216).
        static Vector2Int BattleSize()
        {
            try
            {
                var t = Last.Camera.FrontRenderTarget.GetRenderTex(Last.Camera.FrontRenderTarget.Type.kBattle);
                if (t != null && t.width > 0 && t.height > 0) return new Vector2Int(t.width, t.height);
            }
            catch (Exception) { }
            return new Vector2Int(384, 216);
        }

        // A point of the backdrop texture (texels from its top left) in the battle picture (its pixels from the top
        // left). The backdrop's camera draws into a texture of its own (512x256, a texel a unit) whose centre the game
        // shows as the battle picture, texel for texel (measured 12-10: picture columns 64-320 of 384 for texture
        // 128-384, rows offset by 20): not the cameras' whole views matched, which squeezed points 216/256 to the centre.
        static bool BattlePoint(float tx, float ty, Vector2Int battle, out Vector2 point)
        {
            point = Vector2.zero;
            var camera = CameraNamed("CameraBattlebackGround");
            if (camera == null) return false;
            var tex = replacement.texture;
            var local = new Vector3((tx - replacement.pivot.x) / replacement.pixelsPerUnit,
                (tex.height - ty - replacement.pivot.y) / replacement.pixelsPerUnit, 0f);
            var p = camera.WorldToScreenPoint(renderer.transform.TransformPoint(local));   // its target's pixels, from the bottom left
            int tw = camera.targetTexture != null ? camera.targetTexture.width : camera.pixelWidth;
            int th = camera.targetTexture != null ? camera.targetTexture.height : camera.pixelHeight;
            point = new Vector2(p.x - (tw - battle.x) * 0.5f, th - p.y - (th - battle.y) * 0.5f);
            return true;
        }

        static Transform fitted;
        static Vector3 fittedScale, fittedPos, fittedWorld;

        // The battle camera shows the backdrop camera's target on a quad. FF VI's quad is the target's own size in
        // battle pixels; FF IV and V draw a 512 x 256 target on a 564 x 257 quad (1.1 times as wide). A whole picture
        // wants one texel to a battle pixel, so while it shows the quad is the target's size, centred on the battle
        // camera (what BattlePoint assumes). Off puts it back.
        static void FitTarget()
        {
            var cam = CameraNamed("CameraBattle");
            var rt = CameraNamed("CameraBattlebackGround")?.targetTexture;
            if (rt == null || cam == null || !cam.orthographic || cam.orthographicSize <= 0f) return;
            Renderer quad = null;
            foreach (var r in Object.FindObjectsOfType<Renderer>())
            {
                var t = r?.sharedMaterial?.mainTexture;
                if (t != null && t.Pointer == rt.Pointer) { quad = r; break; }
            }
            if (quad == null) return;
            var tr = quad.transform;
            if (fitted == null || fitted.Pointer != tr.Pointer) { UnfitTarget(); fitted = tr; fittedScale = tr.localScale; fittedPos = tr.localPosition; fittedWorld = tr.position; }
            float unitPx = cam.pixelHeight / (2f * cam.orthographicSize);   // battle pixels a world unit
            if (unitPx <= 0f) return;
            // where the target's edges (texture coordinates 0 and 1) fall in the world: from the quad's mesh, whose
            // coordinates may stop short of the edges (FF IV and V: half a texel in, which dropped a row mid-picture)
            if (!UvSpan(quad, out var at0, out var per1))
            {
                var b = quad.bounds;
                at0 = b.min; per1 = b.size;
            }
            if (Math.Abs(per1.x) < 1e-3f || Math.Abs(per1.y) < 1e-3f) return;
            var s = tr.localScale;
            tr.localScale = new Vector3(s.x * rt.width / unitPx / Math.Abs(per1.x), s.y * rt.height / unitPx / Math.Abs(per1.y), s.z);
            if (!UvSpan(quad, out at0, out per1)) { var b = quad.bounds; at0 = b.min; per1 = b.size; }
            var c = cam.transform.position;
            tr.position += new Vector3(c.x - (at0.x + per1.x / 2f), c.y - (at0.y + per1.y / 2f), 0f);
            fitNote = $"quad '{quad.name}' fitted: texture 0..1 now world x {at0.x:0.##}+{per1.x:0.##}, y {at0.y:0.##}+{per1.y:0.##} (before: scale {fittedScale}, at {fittedPos})";
        }

        static string fitNote = "";

        // The world point of texture coordinate (0, 0) on a quad's mesh and the world distance from 0 to 1 on each
        // axis (signed), from its two corners farthest apart in texture coordinates; false when the mesh is not readable.
        static bool UvSpan(Renderer quad, out Vector3 at0, out Vector3 per1)
        {
            at0 = per1 = Vector3.zero;
            try
            {
                var mesh = quad.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null || !mesh.isReadable) return false;
                var v = mesh.vertices; var uv = mesh.uv;
                if (v == null || uv == null || v.Length < 3 || uv.Length != v.Length) return false;
                int lo = 0, hi = 0;
                for (int i = 1; i < v.Length; i++)
                {
                    if (uv[i].x + uv[i].y < uv[lo].x + uv[lo].y) lo = i;
                    if (uv[i].x + uv[i].y > uv[hi].x + uv[hi].y) hi = i;
                }
                Vector2 a = uv[lo], z = uv[hi];
                if (Math.Abs(z.x - a.x) < 1e-4f || Math.Abs(z.y - a.y) < 1e-4f) return false;
                var wa = quad.transform.TransformPoint(v[lo]);
                var wz = quad.transform.TransformPoint(v[hi]);
                float sx = (wz.x - wa.x) / (z.x - a.x), sy = (wz.y - wa.y) / (z.y - a.y);
                per1 = new Vector3(sx, sy, 0f);
                at0 = new Vector3(wa.x - a.x * sx, wa.y - a.y * sy, wa.z);
                uvNote = $"mesh uv ({a.x:0.#####}, {a.y:0.#####})-({z.x:0.#####}, {z.y:0.#####})";
                return true;
            }
            catch (Exception) { return false; }
        }

        static string uvNote = "";

        static void UnfitTarget()
        {
            try
            {
                if (fitted != null)
                {
                    var was = fitted.position;
                    fitted.localScale = fittedScale;
                    fitted.localPosition = fittedPos;
                    Kit.Info($"[snes background] quad '{fitted.name}' put back: local {fittedPos}, world {fitted.position} (was {was}; at fit {fittedWorld}), parent '{fitted.parent?.name}'");
                }
            }
            catch (Exception) { }   // gone with its battle
            fitted = null;
        }

        // Draws the native picture into wholeTex with its SNES window line on the battle window's top edge.
        static void DrawWhole(Color32[] picture)
        {
            FitTarget();
            var battle = BattleSize();
            int lines = battle.y, sh = Math.Max(16, Screen.height);
            windowRow = PixelCrt.PredictBattleGrid(lines, out int k, out float topRows) ? (WindowTop * sh - topRows) / k : WindowTop * lines;
            const int h = SnesArtBuild.BackgroundHeight;
            var (n, windowLine, _) = Layout;
            n = Math.Min(n, picture.Length / 256);
            pictureTop = (h - n) / 2;
            if (BattlePoint(PictureLeft, 0f, battle, out var top))
                // the texture row at the window's edge (whole battle rows), less the picture lines above it
                pictureTop = Mathf.Clamp(Mathf.RoundToInt(Mathf.Floor(windowRow + 0.01f) - top.y) - windowLine, 0, h - n);
            canvas ??= new Il2CppStructArray<Color32>(SnesArtBuild.BackgroundWidth * h);
            var black = new Color32[SnesArtBuild.BackgroundWidth];
            for (int i = 0; i < black.Length; i++) black[i] = new Color32(0, 0, 0, 255);
            for (int y = 0; y < h; y++) CopyLine(black, 0, y * black.Length, black.Length);
            DrawLines(picture);
        }

        // The whole texture's pixels, from the bottom left, kept: a moving background draws its lines into them again
        static Il2CppStructArray<Color32> canvas;

        static void CopyLine(Color32[] from, int at, int to, int count) =>
            MemoryMarshal.AsBytes(new ReadOnlySpan<Color32>(from, at, count)).CopyTo(CanvasBytes().Slice(4 * to, 4 * count));

        static unsafe Span<byte> CanvasBytes() =>
            new Span<byte>((void*)IntPtr.Add(canvas.Pointer, 4 * IntPtr.Size), 4 * canvas.Length);   // past the array's header

        static void DrawLines(Color32[] picture)
        {
            const int h = SnesArtBuild.BackgroundHeight;
            var (n, windowLine, _) = Layout;
            n = Math.Min(n, picture.Length / 256);
            for (int y = 0; y < n; y++)
                CopyLine(picture, y * 256, (h - 1 - (pictureTop + y)) * SnesArtBuild.BackgroundWidth + PictureLeft, 256);
            // a window line past the picture (FF V): the SNES shows its tilemap's next row there, which repeats the
            // row above (FF V picture 1: screen line 159 = picture line 152), so those lines copy the lines 8 above
            for (int y = n; y < windowLine && pictureTop + y < h && y >= 8; y++)
                CopyLine(picture, (y - 8) * 256, (h - 1 - (pictureTop + y)) * SnesArtBuild.BackgroundWidth + PictureLeft, 256);
            wholeTex.SetPixels32(canvas);
            wholeTex.Apply(false, false);
        }

        // ---- the SNES's moving backgrounds -------------------------------------------------------------------------
        static SnesBattleMotion motion;         // the one shown; null: it stands still on the SNES too
        static Color32[] motionColors;          // its colors, a mod's where the place has those
        static double motionTime;
        static long motionTick;
        internal static bool MotionHeld;        // tests: hold a tick
        static int motionDraws;

        // The game's own time (it stops with the battle's pause), 60 ticks a second as on the SNES.
        static void Move()
        {
            if (motion == null || camerasPending || !wholePicture || MotionHeld) return;
            motionTime += Time.deltaTime * SnesFramesPerSecond;
            if (motion.Fall != 0 && RemasterBackdropMotion.Pace < 0.99f) ShowFall(); else ShowTick((long)motionTime);
        }

        // A falling picture that a mod slowed: line by line, not the SNES's six at once
        static void ShowFall()
        {
            int fallen = (int)((long)(motionTime * motion.Fall * RemasterBackdropMotion.Pace) % motion.Height);
            if (fallen < 0) fallen += motion.Height;
            if (fallen == motionTick) return;
            motionTick = fallen;
            motion.Draw((long)(motionTime * RemasterBackdropMotion.Pace), motionColors, wholeSource, fallen);
            DrawLines(wholeSource);
            motionDraws++;
        }

        const double SnesFramesPerSecond = 60.0988;

        internal static void ShowTick(long tick)
        {
            if (motion == null || tick == motionTick) return;
            bool same = motion.Same(tick, motionTick);
            motionTick = tick;
            if (same) return;
            motion.Draw(tick, motionColors, wholeSource);
            DrawLines(wholeSource);
            motionDraws++;
        }

        // Tests: hold the picture at a tick, or let it go on (-1)
        internal static string HoldMotion(long tick)
        {
            MotionHeld = tick >= 0;
            if (MotionHeld) ShowTick(tick); else motionTime = motionTick;
            return DescribeMotion();
        }

        internal static string DescribeMotion() => (motion == null ? "still on the SNES" :
            $"moves as on the SNES: {motion.PictureCount} pictures, lines in {motion.ShiftTicks} ticks, tick {motionTick}{(MotionHeld ? " (held)" : "")}, {motionDraws} drawn") +
            (RemasterBackdropMotion.Stopped.Length > 0 ? $"; the remaster's {RemasterBackdropMotion.Stopped} off" : "");

        // An enemy of a party with a party-feet table (SnesPartyFeet) stands its feet where the SNES draws them, on the
        // SNES picture's floor: the offset moving the bottom-centre of its picture there. Front attacks and first
        // strikes as listed; back attacks mirrored left to right (the SNES draws a back attack as the front formation
        // flipped: feet x -> 256 - x, the picture itself unflipped). Pincers: the SNES keeps a left-side monster where
        // the front formation has it and mirrors a right-side one about x = 160 (C1/14D7: x -> 320 - x for the
        // picture's box, so feet x -> 320 - x); the game's own pincer stands its right side ~50 SNES pixels nearer the
        // party, where wide monsters touch it. The side is the game's (the party's monster group: 1 right, 2 left), so
        // a monster faces the way the game turned it. Side attacks (the party on both sides): the SNES draws the front
        // formation 48 pixels to the right (measured on formations 128 and 163 with tools/snes_formation_shot.py
        // --type side: every monster moved exactly 48), where the game's own keeps its front layout and wide monsters
        // touch the right-hand party. Parties with no table keep the game's layout.
        const float SideAttackShift = 48f;

        static Feet SnesFeetOffset(BattleSpriteEntity actor, out Vector3 offset)
        {
            offset = Vector3.zero;
#if FF6_BUILD
            if (!wholePicture || actor.TryCast<BattleEnemyEntity>() == null) return Feet.NotListed;
            var battle = BattlePlugManager.Instance();
            var state = battle?.BattlePopPlug?.GetResult();
            bool back = state == BattlePopPlug.PreeMptiveState.BackAttack;
            bool pincer = state == BattlePopPlug.PreeMptiveState.EnemySideAttack;
            bool side = state == BattlePopPlug.PreeMptiveState.SideAttack;
            if (state != BattlePopPlug.PreeMptiveState.Normal && state != BattlePopPlug.PreeMptiveState.PreeMptive && !back && !pincer && !side)
                return Feet.NotListed;
            var party = battle.InstantiateManager?.battleEnemyInstanceData?.monsterParty;
            if (party == null || party.Id <= 0) party = battle.MonsterParty;
            if (party == null || party.Id <= 0) return Feet.NotListed;
            int slot = 0;
            var enemies = battle.GetEnemyUnits();
            if (enemies != null)
                foreach (var enemy in enemies)
                    if (enemy != null && battle.EventCommand?.GetEnemyEntity(enemy.UniqueId) == actor) { slot = enemy.UniqueId; break; }
            int monster = slot switch
            {
                1 => party.Monster1, 2 => party.Monster2, 3 => party.Monster3, 4 => party.Monster4, 5 => party.Monster5,
                6 => party.Monster6, 7 => party.Monster7, 8 => party.Monster8, 9 => party.Monster9, _ => 0,
            };
            if (monster <= 0 || !SnesPartyFeet.TryGet(party.Id, slot, monster, out var x, out var y)) return Feet.NotListed;
            if (back) x = 256f - x;
            if (side) x += SideAttackShift;
            int group = slot switch
            {
                1 => party.Monster1Group, 2 => party.Monster2Group, 3 => party.Monster3Group, 4 => party.Monster4Group,
                5 => party.Monster5Group, 6 => party.Monster6Group, 7 => party.Monster7Group, 8 => party.Monster8Group,
                9 => party.Monster9Group, _ => 0,
            };
            bool right = pincer && group != 2;
            if (right) x = 320f - x;
            string how = back ? " back attack" : pincer ? $" pincer {(right ? "right" : "left")}" : side ? " side attack" : "";
            var body = actor.CharacterSR?.MeshRenderer;
            if (body == null || !body.enabled || body.bounds.size.y <= 0f) return Feet.NotReady;
            var b = body.bounds;
            var feet = new Vector3(b.center.x, b.min.y, b.center.z);
            if (!ScreenPoint(x, y, feet, out var target)) return Feet.NotListed;
            offset = new Vector3(target.x - feet.x, target.y - feet.y, 0f);
            lastPlaced = $"party {party.Id} slot {slot} monster {monster}{how}: SNES ({x:0.#}, {y:0.#}), feet {feet:F1} -> {target:F1}; {lastMapping}";
            Kit.Info($"[snes feet] party {party.Id} slot {slot}{how}: SNES ({x:0.#}, {y:0.#}), moved {offset.x:F1}, {offset.y:F1}");
            return Feet.Placed;
#else
            return Feet.NotListed;
#endif
        }

        // A point of the SNES battle screen as a point of the actors' world at `near`'s depth: through the whole
        // picture (the SNES shows its line r on screen line r - 1) to the battle picture (BattlePoint), then the
        // actors' camera, which draws that picture (found by name: it culls every layer).
        static bool ScreenPoint(float x, float y, Vector3 near, out Vector3 world)
        {
            world = Vector3.zero;
            float px = PictureLeft + x, py = pictureTop + y + SnesArtBuild.ScreenLineOffset;
            var battle = BattleSize();
            var camera = CameraNamed("CameraBattle");
            if (camera == null || !BattlePoint(px, py, battle, out var b)) return false;
            var view = new Vector3(b.x / battle.x, 1f - b.y / battle.y, camera.WorldToViewportPoint(near).z);
            world = camera.ViewportToWorldPoint(view);
            lastMapping = $"texture ({px:0.#}, {py:0.#}) battle picture ({b.x:0.#}, {b.y:0.#}) of {battle.x}x{battle.y}; " +
                $"{Describe(CameraNamed("CameraBattlebackGround"))} / {Describe(camera)}";
            return true;
        }

        static string lastMapping = "", lastPlaced = "none";

        static string Describe(Camera c) => $"{c.name} {(c.orthographic ? $"ortho {c.orthographicSize:F3}" : $"persp {c.fieldOfView:F1}")} " +
            $"at {c.transform.position:F3} rot {c.transform.eulerAngles:F1} rect {c.rect} target {(c.targetTexture == null ? "screen" : $"{c.targetTexture.width}x{c.targetTexture.height}")} " +
            $"aspect {c.aspect:F3} mask {c.cullingMask:X}";

        static Camera CameraNamed(string name)
        {
            foreach (var camera in Camera.allCameras)
                if (camera != null && camera.enabled && camera.name == name) return camera;
            return null;
        }

        // A party member's spot in the game's formation -> on the SNES picture: nearer the middle, and on the SNES's
        // line (FitPartyRows). PartySpotBack undoes it.
        static float partyRise = 1f, partyShift;    // world y on the picture = the game's y * partyRise + partyShift

        static Vector3 PartySpot(Transform parent, Vector3 point) => MapParty(parent, point, PartySpacing, partyRise, partyShift);

        static Vector3 PartySpotBack(Transform parent, Vector3 point) =>
            MapParty(parent, point, 1f / PartySpacing, 1f / partyRise, -partyShift / partyRise);

        static Vector3 MapParty(Transform parent, Vector3 point, float spacing, float rise, float shift)
        {
            var world = parent == null ? point : parent.TransformPoint(point);
            world.x *= spacing;
            world.y = world.y * rise + shift;
            return parent == null ? world : parent.InverseTransformPoint(world);
        }

        // The SNES's lines for the party's feet, the same in every battle and in both rows (read from its battle memory,
        // 7E:61B9 + 32 n = a member's top line, 2026-12-30): 18 lines from member to member; a side attack stands the
        // first and third on one line and the second and fourth on another. The game spaces its members 19 apart from a
        // spot of its own, which stood the first one 8 pixels too high (off the raft on the Lete River).
        const float PartyFeetLine = 92f, PartyFeetStep = 18f, SideFeetLine = 102f, SideFeetStep = 44f;

        // Finds the line through the game's own spots that puts them on the SNES's. Once a battle, before its first
        // member is placed; the game's heights stay when the picture isn't whole or its cameras aren't on.
        static void FitPartyRows()
        {
#if FF6_BUILD
            if (!wholePicture) return;
            foreach (var (_, offset) in layout) if (!offset.HasValue) return;     // members placed already: their map stays
            partyRise = 1f; partyShift = 0f;
            bool side = BattlePlugManager.Instance()?.BattlePopPlug?.GetResult() == BattlePopPlug.PreeMptiveState.SideAttack;
            int last = side ? 1 : 3;
            float first = side ? SideFeetLine : PartyFeetLine, step = side ? SideFeetStep : PartyFeetStep;
            Vector3 Own(int n) => side ? BattleUtility.GetSideAttackPositionPlayer(CorpsId.Front, n) : BattleUtility.GetPositionPlayer(CorpsId.Front, n);
            float own0 = Own(0).y, own1 = Own(last).y;
            if (Mathf.Abs(own1 - own0) < 1f) { Kit.Warn($"[snes feet] the party's own spots are on one line ({own0:F1}, {own1:F1}): game heights"); return; }
            if (!ScreenPoint(128f, first, Vector3.zero, out var at0) || !ScreenPoint(128f, first + step * last, Vector3.zero, out var at1)) return;
            partyRise = (at1.y - at0.y) / (own1 - own0);
            partyShift = at0.y - own0 * partyRise;
            Kit.Info($"[snes feet] party{(side ? " side attack" : "")}: the game's y {own0:F1}..{own1:F1} -> {at0.y:F1}..{at1.y:F1}");
#endif
        }

        // Move the animator's existing path with the actor. Zero fields are still waiting
        // for the game to initialize them when the next animation starts.
        static void MoveActor(BattleSpriteEntity actor, Func<Vector3, Vector3> move)
        {
            if (actor == null) return;
            var transform = actor.transform;
            transform.localPosition = move(transform.localPosition);
            var animator = actor.GetAnimator();
            if (animator == null) return;
            if (animator.startPos != Vector3.zero) animator.startPos = move(animator.startPos);
            if (animator.currentPos != Vector3.zero) animator.currentPos = move(animator.currentPos);
            if (animator.goalPos != Vector3.zero) animator.goalPos = move(animator.goalPos);
#if FF6_BUILD
            if (animator.defaultPos != Vector3.zero) animator.defaultPos = move(animator.defaultPos);
#endif
            if (animator.protectedPos != Vector3.zero) animator.protectedPos = move(animator.protectedPos);
            if (animator.basePos != Vector3.zero) animator.basePos = move(animator.basePos);
        }

        internal static void Update(string folder)
        {
            if (Mode == Settings.BackgroundOff) { if (replacement != null) Off(); return; }
            if (replacement != null && (renderer == null || renderer.sprite != replacement))
            {
                gapFrames++;   // the remaster's picture back on: a swap the hooks missed is taken at once, not on the 10th frame
                if (!SwapOff && wholePicture && layout.Count > 0 && BattlePlugManager.Instance()?.IsBattle() == true)
                {
                    PrepareBackdrop(folder, "battle update (swap)", swap: true);
                    return;
                }
            }
            if (renderer != null && renderer.sprite == replacement)
            {
                layers.Hide(renderer);
                Move();
                // a field encounter's opening: the battle's cameras come on after its formation is set up. The whole
                // picture and everyone's places wait for them (until the battle ends, when Off clears this)
                if (camerasPending)
                {
                    if (++frames % 10 != 1 || !CamerasReady()) return;
                    camerasPending = false;
                    if (wholePicture) { DrawWhole(wholeSource); PlaceFormation(); }
                    else FitTarget();
                    Report("cameras on");
                    return;
                }
                // enemies whose pictures weren't drawn when the backdrop came: place them once they are (2 s at most)
                if (feetPending && ++frames % 10 == 1)
                {
                    feetPending = false;
                    if (++feetTries >= 12) { feetGiveUp = true; Kit.Warn("[snes feet] enemies not drawn after 2 s: game layout"); }
                    PlaceFormation();
                }
                return;
            }
            if (++frames % 10 != 1) return;
            if (BattlePlugManager.Instance()?.IsBattle() != true)
            {
                formationInitialized = false;
                if (replacement != null) Off();
                return;
            }
            if (formationHooked && !formationInitialized) return;
            PrepareBackdrop(folder, "battle update");
        }

        // swap: the battle's background changed mid-battle (Swapped). A whole picture replacing a whole picture keeps
        // what the first one set up (the fitted quad, everyone's places, the CRT grid's scale): only the picture changes.
        // Anything else starts over, as at the battle's start.
        static void PrepareBackdrop(string folder, string when, bool swap = false)
        {
            try
            {
                var bg = Object.FindObjectOfType<BattleBackgroundController>();
                var next = bg?.GetSpriteObj()?.GetComponentInChildren<SpriteRenderer>(true);
                if (next == null) { if (!swap) Off(); return; }   // mid-swap: the new object isn't there yet
                if (next == renderer && next.sprite == replacement) return;
                bool keep = swap && wholePicture && layout.Count > 0 && !camerasPending;
                if (keep) Release(); else Off();
                var sprite = next.sprite;
                if (sprite == null || !sprite.name.StartsWith($"BG_FF{(int)Game.Current}_", StringComparison.OrdinalIgnoreCase)) { if (keep) Off(); return; }
                var name = sprite.name.ToLowerInvariant();
                var file = PictureFile(folder, name);
                if (!File.Exists(file)) { Status = $"no {Path.GetFileName(file)}"; if (keep) Off(); return; }
                var rect = sprite.rect;
                var moving = GameFeatures.HasSnesArt ? SnesBattleMotion.Of(folder, sprite.name) : null;
                bool scrollingSky = name == "bg_ff6_08" && moving == null;     // (the game scrolls it, without the movement file)
                if (!textures.TryGetValue(file, out var tex) || tex == null)
                {
                    tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = Path.GetFileName(file) };
                    if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(file))) throw new InvalidDataException("bad background PNG");
                    if (scrollingSky) ExpandScrollingSky(tex, (int)rect.width, (int)rect.height);
                    tex.filterMode = FilterMode.Point;
                    tex.hideFlags = HideFlags.HideAndDontSave;
                    textures[file] = tex;
                }
                if (!scrollingSky && GameFeatures.HasSnesArt && tex.height != 256) throw new InvalidDataException("bad background frame");
                bool whole = !scrollingSky && (Game.Current == PrGame.FF4 || Game.Current == PrGame.FF5 || Game.Current == PrGame.FF6) &&
                    tex.width == SnesArtBuild.BackgroundWidth && tex.height == SnesArtBuild.BackgroundHeight;
                if (keep && !whole) { Off(); keep = false; }
                Color32[] picture = null;
                if (whole)
                {
                    if (!natives.TryGetValue(file, out var own)) natives[file] = own = Unstage(tex.GetPixels32(), Layout.Lines);
                    if (moving != null)
                    {
                        var colors = moving.Colors();
                        motionColors = BackdropLooks.Repainted(colors);
                        modColors = !ReferenceEquals(motionColors, colors);
                        moving.Draw(0, motionColors, picture = new Color32[256 * moving.Lines]);
                    }
                    else
                    {
                        picture = BackdropLooks.Repainted(own);
                        modColors = !ReferenceEquals(picture, own);
                    }
                    if (wholeTex == null)
                        wholeTex = new Texture2D(SnesArtBuild.BackgroundWidth, SnesArtBuild.BackgroundHeight, TextureFormat.RGBA32, false)
                        { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "snes picture 1:1", hideFlags = HideFlags.HideAndDontSave };
                }
                var shown = whole ? wholeTex : InModColors(tex);
                var made = Sprite.Create(shown, new Rect(0, 0, shown.width, shown.height),
                    new Vector2(0.5f, sprite.pivot.y / rect.height), sprite.pixelsPerUnit, 0, SpriteMeshType.FullRect);
                made.name = sprite.name;
                made.hideFlags = HideFlags.HideAndDontSave;
                renderer = next;
                original = sprite;
                replacement = made;
                next.sprite = made;
                layers.Hide(next);
                wholePicture = whole;
                wholeSource = picture;
                motion = whole ? moving : null;
                motionTime = motionTick = 0;
                motionDraws = 0;
                // an NES picture (a strip of scenery over black) keeps the remaster's layout: everyone stands where the
                // remaster puts them, and only the picture is fitted, so its pixels are the monsters' size and square
                bool strip = GameFeatures.HasNesArt;
                if (whole || strip) RemasterBackdropMotion.Stop(bg, next, sprite.name);
                camerasPending = (whole || strip) && !CamerasReady();
                if (whole) DrawWhole(picture);
                else if (strip && !camerasPending) FitTarget();
                if (!keep)
                {
                    snesFeetPlaced = feetTries = 0;
                    feetPending = feetGiveUp = false;
                }
                if (GameFeatures.HasSnesArt)
                {
                    SnesPartyFeet.Refresh();
                    if (!camerasPending) PlaceFormation();
                }
                pictureName = sprite.name;
                pictureDrawn = scrollingSky ? "SNES scrolling sky" : $"{GameFeatures.ArtSystem} picture {Path.GetFileName(file)}";
                Report(when);
            }
            catch (Exception e) { Status = $"error: {e.Message}"; Kit.Warn($"[{GameFeatures.ArtSystem.ToLowerInvariant()} background] {e}"); Off(); }
        }

        // The picture of a background: a place that shares its remaster background with others but had an original of its
        // own has a file named after its map (g_bg_ff3_12@map_30051.png: every floor; @map_30131_6: that one).
        static string PictureFile(string folder, string name)
        {
            var usual = Path.Combine(folder, "g_" + name + ".png");
            if (!GameFeatures.HasNesArt) return usual;
            var map = Master.Get<Last.Data.Master.Map>(MapScripts.MapId);
            foreach (var place in new[] { map?.MapName, map?.AssetName })
            {
                if (string.IsNullOrEmpty(place)) continue;
                var own = Path.Combine(folder, $"g_{name}@{place.ToLowerInvariant()}.png");
                if (File.Exists(own)) return own;
            }
            return usual;
        }

        static string pictureName = "", pictureDrawn = "";
        static bool modColors;          // the picture shown is in the colors a mod gives this place
        static Texture2D colored;

        // A picture that isn't drawn line by line (the scrolling sky), in the mod's colors: a copy, while it shows.
        static Texture2D InModColors(Texture2D own)
        {
            modColors = false;
            if (!GameFeatures.HasSnesArt) return own;
            var px = PaintedTextures.Pixels(own);
            var painted = BackdropLooks.Repainted(px);
            if (ReferenceEquals(painted, px)) return own;
            modColors = true;
            colored = new Texture2D(own.width, own.height, TextureFormat.RGBA32, false)
            { filterMode = own.filterMode, wrapMode = own.wrapMode, name = own.name + " (mod)", hideFlags = HideFlags.HideAndDontSave };
            colored.SetPixels32(painted);
            colored.Apply(false, true);
            return colored;
        }

        static void DropColored()
        {
            if (colored != null) Object.Destroy(colored);
            colored = null;
        }

        static Color32[] wholeSource;
        static bool camerasPending;

        static bool CamerasReady() => CameraNamed("CameraBattlebackGround") != null && CameraNamed("CameraBattle") != null;

        static void Report(string when)
        {
            var drawn = wholePicture ? $"SNES picture 1:1 from row {pictureTop} (window at battle row {windowRow:0.#})" : pictureDrawn;
            Status = $"{pictureName}: {drawn}{(modColors ? " in the mod's colors" : "")}; {(wholePicture ? DescribeMotion() + "; " : "")}{layers.Describe()}; {layout.Count} actors placed at {when}, {snesFeetPlaced} on SNES feet" +
                (camerasPending ? " (battle cameras not on yet)" : feetPending ? " (enemies still undrawn)" : "");
            Kit.Info($"[{GameFeatures.ArtSystem.ToLowerInvariant()} background] {Status}");
        }

        static void ExpandScrollingSky(Texture2D image, int width, int height)
        {
            // The native sky scrolls the entire background render target. The usual
            // centered SNES picture has black margins that then wrap across the sky.
            // Recover its cloud region and fill the original sprite's footprint.
            if (image.width != SnesArtBuild.BackgroundWidth || image.height != SnesArtBuild.BackgroundHeight)
                throw new InvalidDataException("bad sky background frame");
            Color32[] source = image.GetPixels32();
            var pixels = SnesArtBuild.ExpandScrollingBackground(source, width, height);
            if (!image.Resize(width, height)) throw new InvalidDataException("cannot resize sky background");
            image.SetPixels32(pixels);
            image.Apply(false, true);
        }

        // The picture off its old object (going with the swap) without undoing anyone's place or the quad's fit
        static void Release()
        {
            try { if (renderer != null && renderer.sprite == replacement) renderer.sprite = original; }
            catch (Exception) { }   // gone with the swap
            layers.Show();
            motion = null;
            RemasterBackdropMotion.Restore();
            if (replacement != null) Object.Destroy(replacement);
            DropColored();
            renderer = null;
            original = replacement = null;
        }

        internal static void Off()
        {
            foreach (var (actor, offset) in layout)
            {
                if (actor == null) continue;
                if (offset is Vector3 translation)
                    MoveActor(actor, point => point - translation);
                else
                {
                    var parent = actor.transform.parent;
                    MoveActor(actor, point => PartySpotBack(parent, point));
                }
            }
            layout.Clear();
            partyRise = 1f; partyShift = 0f;
            feetPending = wholePicture = camerasPending = false;
            wholeSource = null;
            motion = null;
            RemasterBackdropMotion.Restore();
            UnfitTarget();
            layers.Show();
            if (renderer != null && renderer.sprite == replacement) renderer.sprite = original;
            if (replacement != null) ClearBattleTargets();
            if (replacement != null) Object.Destroy(replacement);
            DropColored();
            renderer = null;
            original = replacement = null;
        }

        static void ClearBattleTargets()
        {
            var was = RenderTexture.active;
            int cleared = 0;
            try
            {
                foreach (var camera in Camera.allCameras)
                {
                    if (camera == null || (camera.name != "CameraBattle" && camera.name != "CameraBattlebackGround")) continue;
                    var target = camera.targetTexture;
                    if (target == null || !target.IsCreated()) continue;
                    RenderTexture.active = target;
                    GL.Clear(true, true, Color.clear);
                    cleared++;
                }
            }
            catch (Exception e) { Kit.Warn($"[snes background] cannot clear battle target: {e.Message}"); }
            finally { RenderTexture.active = was; }
            Kit.Info($"[snes background] cleared {cleared} battle targets on mode change");
        }

        internal static string Describe() => $"{GameFeatures.ArtSystem} background: mode {Mode}, {Status}, fighter spacing {(GameFeatures.HasSnesArt ? PartySpacing : 1f):0.00}, party y x{partyRise:0.000} {partyShift:+0.0;-0.0;+0.0}, " +
            $"enemies on SNES feet {snesFeetPlaced} ({SnesPartyFeet.Status}; last {lastPlaced}), " +
            (Showing ? "shown" : "not shown") + $", native formation actors {layout.Count}; swaps {swaps} (hook {swapHooked}), frames without it {gapFrames}";

#if FF6_BUILD
        static readonly List<(BattleSpriteEntity Actor, FF6BattlePlayerAnimatorBase Animator, float X)> stepPlayers = new();
        static int steppingPlayer;
        static float stepDelta;
        static string stepResult;
        [ThreadStatic] static bool checkingStepPath;
        [ThreadStatic] static float checkedStepOffset;

        internal static string CheckStepPath()
        {
            var battle = BattlePlugManager.Instance();
            var players = battle?.GetPlayerUnits();
            if (players == null || players.Count == 0) return "error: no party in battle";
            var actor = battle.EventCommand.GetPlayerEntity(players[0].ownedCharacterData.Id);
            var animator = actor?.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
            if (animator == null) return "error: no player animator";
            var home = actor.transform.localPosition;
            checkedStepOffset = 0;
            checkingStepPath = true;
            try { animator.FrontMoveSetting(); }
            finally { checkingStepPath = false; }
            float delta = animator.goalPos.x - home.x;
            return $"action path delta {delta:F2} from {home.x:F2}; " +
                $"untranslated delta {delta - checkedStepOffset:F2}; formation offset {checkedStepOffset:F2}; encounter {battle.BattlePopPlug.GetResult()}";
        }

        static readonly List<(BattleSpriteEntity Actor, Vector3 Home)> homes = new();

        // test: bo snesbg home start records each party member's spot; bo snesbg home says how far each is from it
        // (a status that held the pose, cured: the walk home must end where the layout put them).
        internal static string CheckHome(string arg)
        {
            var battle = BattlePlugManager.Instance();
            var players = battle?.GetPlayerUnits();
            if (players == null || players.Count == 0) return "error: no party in battle";
            if (arg == "reset")
            {
                // the walk home a cured status starts (Remedy on Petrify): slot 0's animator, as the game calls it
                var animator = battle.EventCommand.GetPlayerEntity(players[0].ownedCharacterData.Id)?.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
                if (animator == null) return "error: no player animator";
                animator.ResetMovePosition();
                return $"home reset: slot 0 state {animator.GetState()}, goal {animator.goalPos.x:F2}";
            }
            if (arg == "start")
            {
                homes.Clear();
                foreach (var player in players)
                    if (battle.EventCommand.GetPlayerEntity(player.ownedCharacterData.Id) is var actor && actor != null)
                        homes.Add((actor, actor.transform.localPosition));
                return $"home recorded for {homes.Count} ({string.Join(", ", homes.ConvertAll(h => h.Home.x.ToString("F2")))})";
            }
            if (homes.Count == 0) return "error: no home recorded";
            float worst = 0;
            var parts = new List<string>();
            foreach (var (actor, home) in homes)
            {
                if (actor == null) continue;
                var at = actor.transform.localPosition;
                float d = Vector3.Distance(at, home);
                worst = Mathf.Max(worst, d);
                var state = actor.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>()?.GetState().ToString() ?? "?";
                parts.Add($"{at.x:F2},{at.y:F2} ({state})");
            }
            return $"home off by {worst:F2}: " + string.Join("; ", parts);
        }

        internal static string CheckStep(bool start)
        {
            if (!start) return stepResult ?? "waiting for action step";
            var battle = BattlePlugManager.Instance();
            var players = battle?.GetPlayerUnits();
            if (players == null || players.Count == 0) return "error: no party in battle";
            stepPlayers.Clear();
            foreach (var player in players)
            {
                var actor = battle.EventCommand.GetPlayerEntity(player.ownedCharacterData.Id);
                var animator = actor?.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
                if (animator != null) stepPlayers.Add((actor, animator, actor.transform.position.x));
            }
            if (stepPlayers.Count == 0) return "error: no player animator";
            steppingPlayer = -1;
            stepDelta = 0;
            stepResult = null;
            return "recording action step";
        }

        internal static void ObserveStep()
        {
            if (stepPlayers.Count == 0) return;
            if (steppingPlayer < 0)
                steppingPlayer = stepPlayers.FindIndex(p => p.Actor != null &&
                    p.Animator.GetState() == Last.Management.BattleAnimatorBase.SpriteEntityState.MoveFront);
            if (steppingPlayer < 0) return;
            var (actor, animator, home) = stepPlayers[steppingPlayer];
            if (actor != null && animator.GetState() == Last.Management.BattleAnimatorBase.SpriteEntityState.MoveFront)
            {
                float delta = actor.transform.position.x - home;
                if (Mathf.Abs(delta) > Mathf.Abs(stepDelta)) stepDelta = delta;
            }
            else
            {
                stepResult = $"action step delta {stepDelta:F2} from {home:F2}";
                stepPlayers.Clear();
            }
        }
#endif

        // How big things are drawn in the battle picture (its pixels): a texel of the shown backdrop (through
        // BattlePoint), and each monster's sprite pixel (its body's on-screen size over its sprite's pixels, through
        // CameraBattle). A whole picture wants both at 1.
        internal static string DescribeScale()
        {
            var parts = new List<string>();
            var battle = BattleSize();
            parts.Add($"battle picture {battle.x}x{battle.y}; window top at {WindowTop * battle.y:0.#} of its rows");
            foreach (var name in new[] { "CameraBattlebackGround", "CameraBattle" })
            {
                var c = CameraNamed(name);
                parts.Add(c == null ? $"{name} none" : Describe(c) + (c.orthographic ? $", {(c.targetTexture != null ? c.targetTexture.height : c.pixelHeight) / (2f * c.orthographicSize):0.###} target px a unit" : ""));
            }
            if (renderer != null && replacement != null && BattlePoint(PictureLeft, 40f, battle, out var p0) && BattlePoint(PictureLeft + 200f, 140f, battle, out var p1))
                parts.Add($"backdrop '{replacement.name}' {replacement.texture.width}x{replacement.texture.height} (whole {wholePicture}): a texel = {(p1.x - p0.x) / 200f:0.###} x {(p1.y - p0.y) / 100f:0.###} battle px; texture (112, 0) at ({p0.x - 0:0.#}, {p0.y - 40f * (p1.y - p0.y) / 100f:0.#})");
            else
                parts.Add($"backdrop: {(renderer == null ? "none replaced" : "no camera")}");
            var cam = CameraNamed("CameraBattle");
            var bgCam = CameraNamed("CameraBattlebackGround");
            var rt = bgCam?.targetTexture;
            if (rt != null)
            {
                foreach (var r in Object.FindObjectsOfType<Renderer>())
                {
                    var tex = r?.sharedMaterial?.mainTexture;
                    if (tex == null || tex.Pointer != rt.Pointer) continue;
                    var b = r.bounds;
                    var lo = cam != null ? cam.WorldToScreenPoint(b.min) : Vector3.zero;
                    var hi = cam != null ? cam.WorldToScreenPoint(b.max) : Vector3.zero;
                    parts.Add($"{fitNote}; {uvNote}");
                    parts.Add($"target drawn by renderer '{r.name}' (layer {r.gameObject.layer}, scale {r.transform.lossyScale}): world {b.min}-{b.max}, CameraBattle px ({lo.x:0.#}, {lo.y:0.#})-({hi.x:0.#}, {hi.y:0.#}), uv scale {r.sharedMaterial.mainTextureScale} offset {r.sharedMaterial.mainTextureOffset}");
                }
                foreach (var g in Object.FindObjectsOfType<UnityEngine.UI.RawImage>())
                {
                    if (g?.texture == null || g.texture.Pointer != rt.Pointer) continue;
                    var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                    g.rectTransform.GetWorldCorners(corners);
                    parts.Add($"target drawn by RawImage '{g.name}' rect {g.rectTransform.rect} uv {g.uvRect} corners {corners[0]}-{corners[2]} scale {g.rectTransform.lossyScale}");
                }
            }
            int n = 0;
            foreach (var e in Object.FindObjectsOfType<BattleSpriteEntity>())
            {
                var sr = e?.CharacterSR;
                var r = sr?.MeshRenderer;
                if (r == null || !r.enabled || cam == null) continue;
                var b = r.bounds;
                var lo = cam.WorldToViewportPoint(b.min);
                var hi = cam.WorldToViewportPoint(b.max);
                float w = Mathf.Abs(hi.x - lo.x) * battle.x, h = Mathf.Abs(hi.y - lo.y) * battle.y;
                var sprite = r.GetComponent<SpriteRenderer>()?.sprite;
                string px = sprite == null ? "" : $"; sprite '{sprite.name}' {sprite.rect.width}x{sprite.rect.height} px ppu {sprite.pixelsPerUnit:0.##} -> " +
                    $"{w / Math.Max(1f, sprite.rect.width):0.###} x {h / Math.Max(1f, sprite.rect.height):0.###} battle px a sprite px";
                parts.Add($"{e.gameObject.name}: {w:0.#}x{h:0.#} battle px, feet at ({(lo.x + hi.x) * 0.5f * battle.x:0.#}, {(1f - Mathf.Min(lo.y, hi.y)) * battle.y:0.#}){px}");
                if (++n >= 8) break;
            }
            return string.Join(" | ", parts);
        }

        internal static string DescribeBodies()
        {
            var parts = new List<string>();
            foreach (var e in Object.FindObjectsOfType<BattleSpriteEntity>())
            {
                var r = e?.CharacterSR?.MeshRenderer;
                if (r == null) continue;
                var a = e.GetAnimator();
                parts.Add($"{e.gameObject.name} root {e.transform.position} local {e.transform.localPosition} parent {e.transform.parent?.name} " +
                          $"base {a?.basePos} start {a?.startPos} current {a?.currentPos} goal {a?.goalPos} " +
                          $"body {r.transform.position} bounds {r.bounds.min}-{r.bounds.max}");
                if (parts.Count >= 12) break;
            }
            return string.Join(" | ", parts);
        }

        internal static string DescribeCursors()
        {
            var parts = new List<string>();
            foreach (var cursor in Object.FindObjectsOfType<Last.UI.Cursor>())
            {
                if (cursor == null || !cursor.gameObject.activeInHierarchy) continue;
                var constraint = cursor.positionConstraint;
                var sources = new List<string>();
                if (constraint != null)
                    for (int i = 0; i < constraint.sourceCount; i++)
                    {
                        var source = constraint.GetSource(i).sourceTransform;
                        sources.Add(source == null ? "null" : $"{source.name} {source.position}");
                    }
                parts.Add($"{cursor.name} rect {cursor.Rect?.position} local {cursor.Rect?.anchoredPosition} " +
                          $"image {cursor.image?.rectTransform?.position} local {cursor.image?.rectTransform?.localPosition} " +
                          $"constraint {constraint?.constraintActive} sources [{string.Join(", ", sources)}]");
                if (parts.Count >= 12) break;
            }
            parts.Add(EnemyInfo.DescribeTargetCursors());
            return string.Join(" | ", parts);
        }
    }
}
