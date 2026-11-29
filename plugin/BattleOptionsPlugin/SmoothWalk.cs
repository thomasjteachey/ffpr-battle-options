using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Last.Entity.Field;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // Smooth walking: a fix, always on, not a setting (the user, 2026-11-29). The Pixel Remasters'
    // field walk stutters (a player: "the pixel remaster games all still have a stuttering issue
    // because the characters walk too fast"). Decompiled (FieldEntity/FieldSpriteEntity.UpdateEntity,
    // FieldPlayer.MoveTo/GetMoveSpeed/UpdateMovingSetPosition; the same members in FF IV, V and VI):
    //  * one step is a tile, 16 px in 0.24 s / the walk or dash magnification (GetMoveSpeed);
    //    moveTimer += Time.deltaTime each frame and the position is the lerp from startPos to destPos,
    //    rounded to whole pixels. At 60 fps that is 14.4 frames a tile, 1.11 px a frame: 1 px most
    //    frames and 2 px on one, a hitch about four times a second (dashing: 2.22 px a frame).
    //  * a finished step snaps to its tile and the next MoveTo starts its timer at 0: the time past
    //    the tile is lost, so every tile takes a whole number of frames more than it should.
    //  * the game caps itself at 60 fps (SceneBoot.Start: Application.targetFrameRate) with vsync off
    //    (its quality level), so frames reach a 60 Hz screen unevenly.
    // The fix, for the player's own steps (walk, dash, ship, chocobo at the speed GetMoveSpeed gives;
    // scripted moves at other speeds are left alone so cutscene timing doesn't change):
    //  * a step's time is set so the player moves an even number of pixels a frame: the nearest of
    //    1, 2, 1/2, 2/3, 3/4 ... (p/q, q <= 4) px a frame at the game's frame rate. Walking at 60 fps:
    //    1 px a frame, 16 frames a tile (the SNES's own walk, 10% slower than the PR's 0.24 s); dash
    //    2 px a frame (the SNES's Sprint Shoes).
    //  * the step's timer counts whole frames (deltaTime rounded to frames, so a dropped frame
    //    still counts) instead of the frame's measured time, which wobbles by a millisecond or two
    //    and flips the rounding;
    //  * the time past one tile carries into the next step;
    //  * vsync on when the screen's refresh rate is a multiple of 60 Hz and the game has its usual
    //    60 fps cap (still 60 fps: vSyncCount = refresh / 60). Not in a headless test run.
    class SmoothWalk : Feature
    {
        internal static bool On = true;   // tests only ("bo walkfix off"); players always have it

        // the step under way (one player)
        static IntPtr mine;              // the FieldPlayer whose step is ours
        static IntPtr seenPlayer;        // the step last seen: a new one has another start or end
        static Vector3 seenStart, seenDest;
        static float pending = -1f;      // time past the last finished tile, for the next step
        static int pendingFrame;
        internal static int Steps, Shaped, Carried, Idle, UpdateCalls;   // counts (test)
        internal static string LastShape = "";

        // Only FieldPlayer.UpdateEntity (no parameters) is hooked. Not MoveTo: it takes Nullable<> value
        // types (speedId, inputAxis), and its hook crashed the game in coreclr the first time the
        // player walked (2026-11-29; WcEvents' note on MainCore.Execute's Nullable<int> is the same).
        // A step MoveTo started is found at the next update instead: moveTime > 0 with another start or end.
        public override void Apply(Harmony h)
        {
            var update = AccessTools.DeclaredMethod(typeof(FieldPlayer), "UpdateEntity");
            bool b = update != null && Hooks.Patch(h, update, typeof(SmoothWalk), nameof(Update_Prefix));
            Kit.Info($"[walk] smooth walking: FieldPlayer.UpdateEntity {(b ? "hooked" : "NOT hooked")}");
        }

        // the game's frame rate: the refresh rate under vsync, else its cap (60)
        static float FrameRate()
        {
            int v = QualitySettings.vSyncCount;
            if (v > 0)
            {
                int r = Screen.currentResolution.refreshRate;
                if (r > 0) return r / (float)v;
            }
            int cap = Application.targetFrameRate;
            return cap > 0 ? cap : 60f;
        }

        // a step just begun: its time set for whole pixels a frame, its timer from the last tile's time
        static void Begin(FieldPlayer p, float t, Vector3 a, Vector3 b, float fps)
        {
            Steps++;
            mine = IntPtr.Zero;
            int state = (int)p.moveState;   // Walk 0, Dush 1, AirShip 2, Ship 3, LowFlying 4, Chocobo 5, Gimmick 6, Unique 7
            if (state != 0 && state != 1 && state != 3 && state != 5) return;
            if (p.moveTimer > 1e-4f) return;   // already under way (not one we saw begin)
            float speed = p.GetMoveSpeed();
            bool diagonal;
            if (Math.Abs(t - speed) <= speed * 0.02f) diagonal = false;
            else if (Math.Abs(t - speed * 1.4142135f) <= speed * 0.03f) diagonal = true;
            else return;   // a scripted move at its own speed
            float d = Math.Max(Math.Abs(b.x - a.x), Math.Abs(b.y - a.y));   // the longer axis, px
            if (d <= 0f) return;
            float v = d / (t * fps);   // px a frame now
            // whole pixels a frame (1, 2, 3 ...), or a pixel every 2-4 frames; nothing in between (4/3 px
            // a frame, Brave New World's 0.2 s walk, is 1, 1, 2: still a judder)
            int bestP, bestQ;
            if (v >= 0.75f) { bestP = Math.Max(1, (int)Math.Round(v)); bestQ = 1; }
            else { bestP = 1; bestQ = Math.Min(4, Math.Max(2, (int)Math.Round(1f / v))); }
            float shaped = d * bestQ / (bestP * fps);
            if (Math.Abs(shaped - t) > 1e-5f) { p.moveTime = shaped; Shaped++; }
            mine = p.Pointer;
            // the time past the last tile (when this step follows it within two frames); else a
            // tenth of a frame, so half-pixel positions never land on the rounding's tie
            float start = 0.1f / fps;
            if (pending >= 0f && Time.frameCount - pendingFrame <= 2)
            {
                start = Math.Min(pending, shaped * 0.5f);
                Carried++;
            }
            pending = -1f;
            p.moveTimer = start;
            LastShape = $"state {state}{(diagonal ? " diagonal" : "")}, {d:0.##} px in {t:0.####} s = {v:0.###} px/frame at {fps:0.#} fps" +
                        (shaped != t ? $" -> {bestP}/{bestQ} px/frame, {shaped:0.####} s" : " (kept)") + $", timer from {start:0.#####}";
        }

        public static void Update_Prefix(FieldPlayer __instance)
        {
            try
            {
                UpdateCalls++;
                if (logLeft > 0) Sample(__instance);   // before this frame's move: the last frame's
                if (!On) return;
                float dt = Time.deltaTime;
                if (dt <= 0f) return;
                float fps = FrameRate();
                int n = (int)Math.Round(dt * fps);
                if (n < 1) return;   // slowed time (a timescale under one half): the game's own count
                float quantum = n / fps;
                float t = __instance.moveTime;
                if (t > 0f)
                {
                    Vector3 a = __instance.startPos, b = __instance.destPos;
                    if (__instance.Pointer != seenPlayer || a != seenStart || b != seenDest)
                    {
                        seenPlayer = __instance.Pointer; seenStart = a; seenDest = b;
                        Begin(__instance, t, a, b, fps);
                        t = __instance.moveTime;
                    }
                    if (__instance.Pointer != mine || __instance.pauseMoving) return;
                    float timer = __instance.moveTimer;
                    __instance.moveTimer = timer + quantum - dt;   // the game adds dt: a whole number of frames
                    float after = timer + quantum;
                    if (after >= t) { pending = after - t; pendingFrame = Time.frameCount; }
                }
                else if (pending >= 0f)
                {
                    // standing on the tile for a frame before the next step: that frame's time counts too
                    if (Time.frameCount - pendingFrame > 2) pending = -1f;
                    else if (Time.frameCount != pendingFrame) { pending += quantum; Idle++; }
                }
            }
            catch (Exception e) { Hooks.WarnOnce("walk.update", e); }
        }

        // --- vsync: even frames on a 60 Hz (120, 180, 240 Hz) screen -------------------------------

        static float nextCheck;
        static bool vsyncOurs;

        public override void Update()
        {
            try
            {
                if (TestRun.Headless || Time.unscaledTime < nextCheck) return;
                nextCheck = Time.unscaledTime + 2f;
                int r = Screen.currentResolution.refreshRate;
                int n = (int)Math.Round(r / 60.0);
                bool even = n >= 1 && Math.Abs(r - 60 * n) <= 1;
                if (QualitySettings.vSyncCount == 0 && Application.targetFrameRate == 60 && even)
                {
                    QualitySettings.vSyncCount = n;
                    vsyncOurs = true;
                    Kit.Info($"[walk] vsync {n} ({r} Hz screen, 60 fps)");
                }
                else if (vsyncOurs && QualitySettings.vSyncCount > 0 && (!even || QualitySettings.vSyncCount != n))
                {
                    QualitySettings.vSyncCount = 0;   // moved to a screen that isn't a multiple of 60 Hz
                    vsyncOurs = false;
                    Kit.Info($"[walk] vsync off ({r} Hz screen)");
                }
            }
            catch (Exception e) { Hooks.WarnOnce("walk.vsync", e); }
        }

        // --- test: the player's position each frame ("bo walk <frames>", then "bo walk") ----------

        struct Frame { public int F, N; public float Dt, X, Y, Timer, Time, CamX, CamY; }
        static readonly List<Frame> log = new List<Frame>();
        static int logLeft;

        internal static string StartLog(int frames)
        {
            log.Clear();
            logLeft = Math.Max(1, frames);
            Steps = Shaped = Carried = Idle = UpdateCalls = 0;
            return $"recording {logLeft} frames (fix {(On ? "on" : "off")})";
        }

        static void Sample(FieldPlayer p)
        {
            logLeft--;
            var pos = p.transform.localPosition;
            var cam = Camera.main;
            var c = cam != null ? cam.transform.position : Vector3.zero;
            log.Add(new Frame { F = Time.frameCount, N = (int)Math.Round(Time.deltaTime * FrameRate()), Dt = Time.deltaTime, X = pos.x, Y = pos.y, Timer = p.moveTimer, Time = p.moveTime, CamX = c.x, CamY = c.y });
        }

        internal static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append($"fix {(On ? "on" : "off")}, {log.Count} frames{(logLeft > 0 ? $" ({logLeft} to go)" : "")}, ");
            sb.Append($"fps cap {Application.targetFrameRate}, vsync {QualitySettings.vSyncCount}, screen {Screen.currentResolution.refreshRate} Hz, ");
            sb.Append($"steps {Steps} shaped {Shaped} carried {Carried} idle {Idle}, player updates hooked {UpdateCalls}; last: {LastShape}\n");
            // per-frame steps (px, the longer axis) and how often each comes
            var hist = new SortedDictionary<string, int>();
            var seq = new StringBuilder();
            int still = 0;
            for (int i = 1; i < log.Count; i++)
            {
                float dx = log[i].X - log[i - 1].X, dy = log[i].Y - log[i - 1].Y;
                // px per counted frame (a long frame, a headless run's 30-100 ms, counts as several);
                // each sample is the move of the frame before it
                int n = Math.Max(1, log[i - 1].N);
                float s = Math.Max(Math.Abs(dx), Math.Abs(dy)) / n;
                string k = s.ToString("0.##");
                hist[k] = hist.TryGetValue(k, out var c) ? c + 1 : 1;
                if (seq.Length < 600) seq.Append(k).Append(' ');
                if (s == 0f && log[i].Time > 0f) still++;
            }
            // the same for frames away from a long one (three 1-frame frames in a row: a headless run's
            // 30-100 ms frames make the player catch up a frame later), and the odd ones out
            var clean = new SortedDictionary<string, int>();
            var odd = new StringBuilder();
            for (int i = 2; i + 1 < log.Count; i++)
            {
                float dx = log[i].X - log[i - 1].X, dy = log[i].Y - log[i - 1].Y;
                float st = Math.Max(Math.Abs(dx), Math.Abs(dy));
                bool calm = log[i - 2].N == 1 && log[i - 1].N == 1 && log[i].N == 1 && log[i + 1].N == 1;
                string k = st.ToString("0.##");
                if (calm) clean[k] = clean.TryGetValue(k, out var c) ? c + 1 : 1;
                if (st != 0f && st != 1f && odd.Length < 400)
                    odd.Append($"f{log[i - 1].F} {k} px (frames {log[i - 2].N},{log[i - 1].N},{log[i].N}); ");
            }
            sb.Append("calm steps a frame (px: frames): ");
            foreach (var kv in clean) sb.Append($"{kv.Key}: {kv.Value}  ");
            sb.Append($"\nodd ones: {odd}\n");
            sb.Append("steps a frame (px per counted frame: frames): ");
            foreach (var kv in hist) sb.Append($"{kv.Key}: {kv.Value}  ");
            sb.Append($"\nstill while moving: {still}\nsequence: {seq}\n");
            float dtMin = float.MaxValue, dtMax = 0f;
            foreach (var f in log) { dtMin = Math.Min(dtMin, f.Dt); dtMax = Math.Max(dtMax, f.Dt); }
            if (log.Count > 0) sb.Append($"deltaTime {dtMin * 1000:0.00}-{dtMax * 1000:0.00} ms; first {log[0].X:0.##},{log[0].Y:0.##} last {log[log.Count - 1].X:0.##},{log[log.Count - 1].Y:0.##}\n");
            for (int i = 0; i < Math.Min(log.Count, 24); i++)
            {
                var f = log[i];
                sb.Append($"  f{f.F} dt {f.Dt * 1000:0.00} pos {f.X:0.###},{f.Y:0.###} timer {f.Timer:0.####}/{f.Time:0.####} cam {f.CamX:0.###},{f.CamY:0.###}\n");
            }
            return sb.ToString();
        }
    }
}
