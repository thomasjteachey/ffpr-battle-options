using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Last.Entity.Field;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // Smooth walking: a fix, on by default; Config menu: Smooth Walking (off for players whose other mod sets the
    // walking speed, GitHub issue 192). The Pixel Remasters'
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
    //  * FF IV only: the frame that takes the timer past half the step stops it at exactly half
    //    (FieldEntity.UpdateEntity), so what the timer held past that point is lost once a tile.
    // The fix, for the player's own steps (walk, dash, ship, chocobo at the speed GetMoveSpeed gives;
    // scripted moves at other speeds are left alone so cutscene timing doesn't change):
    //  * a step's time is set so the player moves an even number of pixels a frame: the nearest of
    //    1, 2, 4, 8 (dividing the 16 px tile) or 1/2, 1/3, 1/4 px a frame at the game's frame rate.
    //    Walking at 60 fps: 1 px a frame, 16 frames a tile (the SNES's own walk, 10% slower than the
    //    PR's 0.24 s); dash 2 px a frame (the SNES's Sprint Shoes; also Brave New World's 0.1 s dash).
    //  * the step's timer counts whole frames (deltaTime rounded to frames, so a dropped frame
    //    still counts) instead of the frame's measured time, which wobbles by a millisecond or two
    //    and flips the rounding;
    //  * the step's time is kept here (own), not read back from the game's timer: read back in FF IV after the stop
    //    at half, the step ended a hair short on about every other tile and the party stood still for a frame;
    //  * the time past one tile carries into the next step;
    //  * vsync on when the screen's refresh rate is a multiple of 60 Hz and the game has its usual
    //    60 fps cap (still 60 fps: vSyncCount = refresh / 60). Not in a headless test run.
    class SmoothWalk : Feature
    {
        internal static bool On => Settings.SmoothWalking?.Value ?? true;   // Config menu: Smooth Walking; tests: "bo walkfix off"

        // the step under way (one player)
        static IntPtr mine;              // the FieldPlayer whose step is ours
        static IntPtr seenPlayer;        // the step last seen: a new one has another start or end
        static Vector3 seenStart, seenDest;
        static float pending = -1f;      // time past the last finished tile, for the next step
        static int pendingFrame;
        static float own;                // our step's time; the game's timer is set from it every frame
        static bool halfStop;            // this game stops a step's timer at half the step (seen in FF IV)
        const float Phase = 0.1f;        // the step timer's fraction of a frame (frames)
        internal static int Steps, Shaped, Carried, Idle, UpdateCalls;   // counts (test)
        internal static string LastShape = "";

        // Only FieldPlayer.UpdateEntity (no parameters) is hooked. Not MoveTo: it takes Nullable<> value
        // types (speedId, inputAxis), and its hook crashed the game in coreclr the first time the
        // player walked (2026-11-29; WcEvents' note on MainCore.Execute's Nullable<int> is the same).
        // A step MoveTo started is found at the next update instead: moveTime > 0 with another start or end.
        public override void Apply(Harmony h)
        {
            var update = AccessTools.DeclaredMethod(typeof(FieldPlayer), "UpdateEntity");
            bool b = update != null && Hooks.Patch(h, update, typeof(SmoothWalk), nameof(Update_Prefix), nameof(Update_Postfix));
            Hooked = b;
            Kit.Info($"[walk] smooth walking {(On ? "on" : "off")}: FieldPlayer.UpdateEntity {(b ? "hooked" : "NOT hooked")}");
            try { diag = System.IO.File.Exists(System.IO.Path.Combine(Game.BepInExDir, "battleoptions_walklog")); }
            catch (Exception) { }
            if (diag) Kit.Info("[walkdiag] on (BepInEx/battleoptions_walklog): odd walking frames are logged");
            if (diag) TraceOrder(h);
        }

        // diagnostics: the order of the input controller (MoveTo), the player's update and the camera within a
        // frame, around each new step. Seen on the Deck 2026-11-29: pad (MoveTo) -> key -> upd -> cam, so a new
        // step starts in the frame it is asked for.
        static readonly List<string> ev = new List<string>();
        static int evFrame, traceDumps;
        static Vector3 evDest;
        static FieldPlayer evPlayer;

        static void Ev(string what)
        {
            int f = Time.frameCount;
            if (f != evFrame)
            {
                // keep the last three frames
                ev.Add($"-- f{f}");
                while (ev.Count > 60) ev.RemoveAt(0);
                evFrame = f;
            }
            var p = evPlayer;
            if (p == null) { ev.Add(what); return; }
            var d = p.destPos;
            bool newStep = d != evDest && p.moveTime > 0f;
            evDest = d;
            var lp = p.transform.localPosition;
            ev.Add($"{what} pos {lp.x:0.##},{lp.y:0.##} timer {p.moveTimer:0.####}/{p.moveTime:0.####}{(newStep ? " NEW STEP" : "")}");
            if (newStep && traceDumps < 12)
            {
                traceDumps++;
                // the events of this frame and the two before
                int from = ev.Count - 1, seen = 0;
                for (; from > 0; from--) if (ev[from].StartsWith("-- f") && ++seen == 3) break;
                Kit.Info("[walkorder] " + string.Join(" | ", ev.GetRange(from, ev.Count - from)));
            }
        }

        static void TraceOrder(Harmony h)
        {
            var asm = typeof(FieldPlayer).Assembly;
            foreach (var (type, name, tag) in new[] { ("CameraFollowing", "UpdateController", "cam"),
                         ("Last.Map.FieldPlayerKeyController", "OnTouchPadCallback", "pad"), ("Last.Map.FieldPlayerKeyController", "OnKey", "key"),
                         ("Last.Map.FieldPlayerKeyController", "OnKeyDown", "keydown"),
                         ("Last.Entity.Field.FieldPlayer", "UpdateEntity", "upd") })
            {
                try
                {
                    var t = asm.GetType(type);
                    var m = t != null ? AccessTools.DeclaredMethod(t, name) : null;
                    if (m == null) { Kit.Info($"[walkorder] no {type}.{name}"); continue; }
                    h.Patch(m, prefix: new HarmonyMethod(typeof(SmoothWalk), "O_" + tag) { priority = Priority.First },
                            postfix: new HarmonyMethod(typeof(SmoothWalk), "O_" + tag + "_end") { priority = Priority.Last });
                    Kit.Info($"[walkorder] tracing {type}.{name}");
                }
                catch (Exception e) { Kit.Info($"[walkorder] {type}.{name}: {e.Message}"); }
            }
        }

        static void O(string s) { try { Ev(s); } catch (Exception) { } }
        static void O_cam() => O("cam");
        static void O_cam_end() => O("cam end");
        static void O_pad() => O("pad");
        static void O_pad_end() => O("pad end");
        static void O_key() => O("key");
        static void O_key_end() => O("key end");
        static void O_keydown() => O("keydown");
        static void O_keydown_end() => O("keydown end");
        static void O_upd(FieldPlayer __instance) { evPlayer = __instance; O("upd"); }
        static void O_upd_end() => O("upd end");

        // --- diagnostics in real play (2026-11-29, the user on the Deck: "a visible hitch every so often"):
        // only while BepInEx/battleoptions_walklog exists. Each walking frame whose move differs from the
        // frame before is logged with the frame times and the camera's move; a summary every 5 s.
        static bool diag;
        static int dF = -10, dLines;
        static Vector3 dPos, dCam;
        static float dDt, dNextSum;
        static int dPrevPx = -1, dGc0, dGc2;
        static long dIlUsed;
        static readonly SortedDictionary<string, int> dHist = new SortedDictionary<string, int>();
        static readonly SortedDictionary<string, int> dCamHist = new SortedDictionary<string, int>();
        static float dMaxDt;
        static int dFrames;

        static void Diag(FieldPlayer p)
        {
            int f = Time.frameCount;
            var pos = p.transform.localPosition;
            var cm = Camera.main;
            var cam = cm != null ? cm.transform.position : Vector3.zero;
            float dt = Time.unscaledDeltaTime;
            if (f == dF + 1 && p.moveTime > 0f)
            {
                var d = pos - dPos; var dc = cam - dCam;
                float px = Math.Max(Math.Abs(d.x), Math.Abs(d.y));
                float cpx = Math.Max(Math.Abs(dc.x), Math.Abs(dc.y));
                int ipx = (int)Math.Round(px * 100);
                string k = px.ToString("0.##"), kc = cpx.ToString("0.###");
                dHist[k] = dHist.TryGetValue(k, out var n) ? n + 1 : 1;
                dCamHist[kc] = dCamHist.TryGetValue(kc, out var m) ? m + 1 : 1;
                dFrames++;
                dMaxDt = Math.Max(dMaxDt, dDt);
                try
                {
                    // the game's own collector (IL2CPP's): a collection is a frame's stall the .NET counts don't show
                    // (its counters are stripped: a collection shows as the heap's used size dropping)
                    long used = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
                    if (dIlUsed > 0 && used < dIlUsed && dLines < 400)
                    {
                        dLines++;
                        Kit.Info($"[walkdiag] f{f} il2cpp gc: heap {dIlUsed / 1024} -> {used / 1024} KB (this frame {dt * 1000:0.0} ms, last {dDt * 1000:0.0} ms)");
                    }
                    dIlUsed = used;
                }
                catch (Exception) { }
                if (dPrevPx >= 0 && ipx != dPrevPx && dLines < 400)
                {
                    dLines++;
                    string gc = "";
                    try
                    {
                        int g0 = GC.CollectionCount(0), g2 = GC.CollectionCount(2);
                        gc = $" gc .net {g0 - dGc0}/{g2 - dGc2}";
                        dGc0 = g0; dGc2 = g2;
                    }
                    catch (Exception) { }
                    Kit.Info($"[walkdiag] f{f} moved {k} px (was {dPrevPx / 100f:0.##}), cam {kc}, frame {dDt * 1000:0.0} ms (this {dt * 1000:0.0}), " +
                             $"timer {p.moveTimer:0.####}/{p.moveTime:0.####} state {(int)p.moveState} fix {(On ? "on" : "off")} vsync {QualitySettings.vSyncCount}{gc}");
                }
                dPrevPx = ipx;
            }
            else dPrevPx = -1;
            if (Time.unscaledTime >= dNextSum && dFrames > 0)
            {
                dNextSum = Time.unscaledTime + 5f;
                var sb = new StringBuilder($"[walkdiag] last 5 s: {dFrames} walking frames, longest {dMaxDt * 1000:0.0} ms; player px a frame ");
                foreach (var kv in dHist) sb.Append($"{kv.Key}: {kv.Value}  ");
                sb.Append("| camera ");
                foreach (var kv in dCamHist) sb.Append($"{kv.Key}: {kv.Value}  ");
                Kit.Info(sb.ToString());
                dHist.Clear(); dCamHist.Clear(); dFrames = 0; dMaxDt = 0f;
            }
            dF = f; dPos = pos; dCam = cam; dDt = dt;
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
            // FF IV's airships (4.44 px a frame) and low flyer (1.33) step tile by tile as the party does
            bool flies = Game.Current == PrGame.FF4 && (state == 2 || state == 4);
            if (state != 0 && state != 1 && state != 3 && state != 5 && !flies) return;
            if (p.moveTimer > 1e-4f) return;   // already under way (not one we saw begin)
            float speed = p.GetMoveSpeed();
            bool diagonal;
            if (Math.Abs(t - speed) <= speed * 0.02f) diagonal = false;
            else if (Math.Abs(t - speed * 1.4142135f) <= speed * 0.03f) diagonal = true;
            else return;   // a scripted move at its own speed
            float d = Math.Max(Math.Abs(b.x - a.x), Math.Abs(b.y - a.y));   // the longer axis, px
            if (d <= 0f) return;
            float v = d / (t * fps);   // px a frame now
            // whole pixels a frame that divide the step (16 px: 1, 2, 4 or 8), the nearest to the game's
            // speed, or a pixel every 2-4 frames; nothing in between (4/3 px a frame, Brave New World's 0.2 s
            // walk, is 1, 1, 2: a judder; 3 px, its 0.1 s dash, is 3, 3, 3, 3, 3, 1 a tile: the Deck,
            // 2026-11-29). BNW's dash is 2 px a frame, as its walk is 1.
            int bestP, bestQ;
            if (v >= 0.75f)
            {
                int steps = (int)Math.Round(d);
                bestP = Math.Max(1, (int)Math.Round(v));
                if (steps >= 1 && Math.Abs(d - steps) < 0.01f)
                {
                    double best = double.MaxValue;
                    for (int px = 1; px <= steps; px++)
                    {
                        if (steps % px != 0) continue;
                        double off = Math.Abs(Math.Log(px / (double)v));
                        if (off < best - 1e-9) { best = off; bestP = px; }
                    }
                }
                bestQ = 1;
            }
            else { bestP = 1; bestQ = Math.Min(4, Math.Max(2, (int)Math.Round(1f / v))); }
            float shaped = d * bestQ / (bestP * fps);
            if (Math.Abs(shaped - t) > 1e-5f) { p.moveTime = shaped; Shaped++; }
            mine = p.Pointer;
            // the time past the last tile (when this step follows it within two frames); else a
            // tenth of a frame, so half-pixel positions never land on the rounding's tie
            // The timer's fraction of a frame stays at a tenth: with half a frame or more the rounding puts the
            // player on the tile's last pixel a frame early, so the step's last frame stands still and the next
            // step's first moves 2 px (the Deck, 2026-11-29: a phase of .53 after a stall's short frames)
            float start = Phase / fps;
            if (pending >= 0f && Time.frameCount - pendingFrame <= 2)
            {
                float whole = (float)Math.Floor(pending * fps + 1e-3f);
                start = Math.Min((whole + Phase) / fps, shaped * 0.5f);
                Carried++;
            }
            pending = -1f;
            p.moveTimer = own = start;
            LastShape = $"state {state}{(diagonal ? " diagonal" : "")}, {d:0.##} px in {t:0.####} s = {v:0.###} px/frame at {fps:0.#} fps" +
                        (shaped != t ? $" -> {bestP}/{bestQ} px/frame, {shaped:0.####} s" : " (kept)") + $", timer from {start:0.#####}";
        }

        // the hook is taken: a second patch of the same method is refused (its native code is a shared stub), so the CRT
        // Filter gets the player from here
        internal static bool Hooked;

        public static void Update_Prefix(FieldPlayer __instance)
        {
            PixelCrt.Player = __instance;
            try
            {
                PartyFollowers.RestoreLeader();
                SnesMaps.RestoreStepDepth();
                UpdateCalls++;
                if (logLeft > 0) Sample(__instance);   // before this frame's move: the last frame's
                if (diag) Diag(__instance);
                if (TestRun.Headless) lastPlayer = __instance;
                if (!On) return;
                float dt = Time.deltaTime;
                if (dt <= 0f) return;
                float fps = FrameRate();
                // whole frames: a stall's long frame counts 3 (45 ms), and every frame at least 1. The short
                // frames after a stall (7 and 13 ms on the Deck, 2026-11-29) were queued under vsync and are each
                // shown for a whole refresh: counted 0 they stood still (3, 0, 1 px). Until 0.3.3 such a frame
                // added the game's raw time, which moved the timer's fraction of a frame (see Begin).
                if (Time.timeScale < 0.75f) return;   // slowed time: the game's own count
                int n = Math.Max(1, (int)Math.Round(dt * fps));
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
                    float timer = __instance.moveTimer, half = t * 0.5f;
                    if (Math.Abs(timer - own) > 1e-4f)
                    {
                        if (own > half && Math.Abs(timer - half) < 1e-5f) halfStop = true;   // the game's stop: our time stands
                        else own = timer;   // set by something else
                    }
                    float after = own + quantum, from = after - dt;   // the game adds dt: a whole number of frames
                    // past half, a frame a little long would start below it and be stopped there a second time
                    if (halfStop && own >= half && from < half) from = half;
                    __instance.moveTimer = from;
                    own = after;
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

        public static void Update_Postfix(FieldPlayer __instance)
        {
            try { SnesMaps.ApplyStepDepth(__instance); }
            catch (Exception e) { Hooks.WarnOnce("snes tiles step depth", e); }
            PartyFollowers.AfterLeader(__instance);
        }

        // --- vsync: even frames on a 60 Hz (120, 180, 240 Hz) screen -------------------------------

        static float nextCheck;
        static bool vsyncOurs;

        public override void Update()
        {
            try
            {
                if (!On)
                {
                    if (vsyncOurs) { QualitySettings.vSyncCount = 0; vsyncOurs = false; }
                    return;
                }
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

        struct Frame { public int F, N; public float Dt, X, Y, Timer, Time, CamX, CamY; public Vector3[] Cams; public string Sprite, Texture; }
        static readonly List<Frame> log = new List<Frame>();
        static int logLeft;
        // every enabled camera, by name (the field draws through several: main, tile map, render texture);
        // the background scrolls with them, not with the player's sprite
        static readonly List<string> camNames = new List<string>();

        // headless tests: the player's steps at a vehicle's speed without one (MoveTo sets the speed from moveState)
        static FieldPlayer lastPlayer;
        internal static string TestMoveState(int state)
        {
            if (!TestRun.Headless) return "error: headless runs only";
            if (lastPlayer == null) return "error: no field player yet";
            lastPlayer.ChangeMoveState((FieldPlayerConstants.MoveState)state, true);
            return $"move state {(int)lastPlayer.moveState}";
        }

        internal static string StartLog(int frames)
        {
            log.Clear();
            camNames.Clear();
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
            var cams = new Vector3[8];
            string sprite = "none", texture = "none";
            foreach (var sr in p.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (sr == null || sr.sprite == null || sr.gameObject.name != "VisualInstanceBody") continue;
                sprite = sr.sprite.name;
                texture = sr.sprite.texture?.name ?? "none";
                break;
            }
            try
            {
                if (camNames.Count == 0)
                    foreach (var k in Camera.allCameras)
                        if (k != null && camNames.Count < cams.Length) camNames.Add(k.name);
                foreach (var k in Camera.allCameras)
                {
                    if (k == null) continue;
                    int i = camNames.IndexOf(k.name);
                    if (i >= 0) cams[i] = k.transform.position;
                }
            }
            catch (Exception) { }
            log.Add(new Frame { F = Time.frameCount, N = (int)Math.Round(Time.deltaTime * FrameRate()), Dt = Time.deltaTime, X = pos.x, Y = pos.y, Timer = p.moveTimer, Time = p.moveTime, CamX = c.x, CamY = c.y, Cams = cams, Sprite = sprite, Texture = texture });
        }

        // each camera's move a frame on calm frames (px: frames), and its first moves
        static void DescribeCams(StringBuilder sb)
        {
            for (int ci = 0; ci < camNames.Count; ci++)
            {
                var h = new SortedDictionary<string, int>();
                var seq = new StringBuilder();
                for (int i = 2; i + 1 < log.Count; i++)
                {
                    bool calm = log[i - 2].N == 1 && log[i - 1].N == 1 && log[i].N == 1 && log[i + 1].N == 1;
                    var d = log[i].Cams[ci] - log[i - 1].Cams[ci];
                    float st = Math.Max(Math.Abs(d.x), Math.Max(Math.Abs(d.y), Math.Abs(d.z)));
                    string k = st.ToString("0.###");
                    if (calm) h[k] = h.TryGetValue(k, out var n) ? n + 1 : 1;
                    if (seq.Length < 300) seq.Append(k).Append(' ');
                }
                var last = log.Count > 0 ? log[log.Count - 1].Cams[ci] : Vector3.zero;
                string how = "";
                try
                {
                    foreach (var k in Camera.allCameras)
                    {
                        if (k == null || k.name != camNames[ci]) continue;
                        var rt = k.targetTexture;
                        how = $" (ortho {k.orthographic} size {k.orthographicSize:0.###}, {k.pixelWidth}x{k.pixelHeight} px, " +
                              $"target {(rt != null ? $"{rt.width}x{rt.height} filter {rt.filterMode}" : "screen")}, depth {k.depth:0.#})";
                        break;
                    }
                }
                catch (Exception) { }
                sb.Append($"cam '{camNames[ci]}'{how} at {last.x:0.###},{last.y:0.###},{last.z:0.###}: calm moves ");
                foreach (var kv in h) sb.Append($"{kv.Key}: {kv.Value}  ");
                sb.Append($"| {seq}\n");
            }
        }

        internal static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append($"fix {(On ? "on" : "off")}, {log.Count} frames{(logLeft > 0 ? $" ({logLeft} to go)" : "")}, ");
            sb.Append($"fps cap {Application.targetFrameRate}, vsync {QualitySettings.vSyncCount}, screen {Screen.currentResolution.refreshRate} Hz, ");
            sb.Append($"steps {Steps} shaped {Shaped} carried {Carried} idle {Idle}, stop at half {(halfStop ? "seen" : "not seen")}, player updates hooked {UpdateCalls}; last: {LastShape}\n");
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
            var frames = new StringBuilder();
            string previous = null;
            foreach (var f in log)
                if (f.Sprite != previous)
                {
                    frames.Append($"f{f.F}:{f.Sprite} ");
                    previous = f.Sprite;
                }
            sb.Append($"sprite texture {(log.Count > 0 ? log[0].Texture : "none")}; sprite frames {frames}\n");
            DescribeCams(sb);
            for (int i = 0; i < Math.Min(log.Count, 24); i++)
            {
                var f = log[i];
                sb.Append($"  f{f.F} dt {f.Dt * 1000:0.00} pos {f.X:0.###},{f.Y:0.###} timer {f.Timer:0.####}/{f.Time:0.####} cam {f.CamX:0.###},{f.CamY:0.###}\n");
            }
            return sb.ToString();
        }
    }
}
