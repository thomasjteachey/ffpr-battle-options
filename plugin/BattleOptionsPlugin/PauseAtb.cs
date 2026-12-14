using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using Last.Management;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // Battle Mode: Pause. The game's Wait stops all time only in the battle's sub-menus (FF6's ATB
    // update, BattleProgressATBFF6.Update, returns while BattleUIManager.IsWaiting and SystemConfig's
    // ATBBattleType is Wait; tools/decomp/battle_options). Pause is Wait, and time also stops (the
    // user, 2026-11-18: "all bars should pause whenever an animation is occuring or i am choosing
    // something"):
    //  * while a character's turn is up: the game's queue of characters waiting for a command
    //    (BattleProgressATB.battleATBOrderUiStack: added when a gauge fills, PrePlayerOrder; left when
    //    a command is chosen, Remove; units that can't act dropped each frame) isn't empty, or a
    //    character is ready for a command and not queued yet (ReadyBeforeMenu, since 0.3.6);
    //  * while an action plays out, preparing to finishing (BattleActExection.GetStatingAct(): its
    //    state machine isn't in None). The engine's shared ATB update (BattleProgressATB.Update, the
    //    one FF6 overrides) stops for exactly this; tools/decomp/natb, tools/decomp/pause_anim.
    //    Not BattleActExection.nowState: ChangeState moves the state machine and never writes that
    //    field, so it stays None (0.1.3-0.2.0 read it and never held time for an action).
    // Then no ATB gauge fills, the party's or the enemies' (ATBCalc, which UpdateGaugeIncrease adds
    // each frame, answers 0; its hook runs last, after other mods' rates: Worlds Collide's SNES rates,
    // Brave New World's formula), no chosen action's wait counts down (UpdateChantTime, the Cast
    // Bars' clock, skipped) and no status timer runs (Conditions_Prefix). An action that lasts over
    // 20 s stops holding time (a state the game never left would otherwise stop the battle).
    //  * while a status effect's own animation plays outside an action (the engine's other check,
    //    !BattleUtility.IsStagingEnd(), which its shared update stops for before the status timers;
    //    FF6's override drops it): held since 0.3.6, with the same 20 s safety (Staging).
    class PauseAtb : Feature
    {
        internal static int Frozen;      // enemy gauge updates held (test)
        internal static int ChantsHeld;  // chant countdowns held (test)

        public override void Apply(Harmony h)
        {
            var hooks = BattleTimeHooks.Apply(h, Hold, Count, sharedProgress: true, chantPriority: Priority.Normal);
            Kit.Info($"[pause] {hooks.Gauges} ATB gauge calculations hooked, cast countdown {(hooks.Chants ? "hooked" : "NOT hooked")}, " +
                     $"status timers {(hooks.Conditions ? "hooked" : "NOT hooked")}");
        }

        // Status timers (the user, 2026-11-18: "ticking effects (regen/etc) are still ticking with atb
        // pause mode on"): BattleConditionController.Update counts every status's time (Regen, Sap and
        // Poison ticks, Stop/Sleep/Reflect/Freeze running out, Doom's countdown) and is the part of the
        // ATB update the game's own Wait skips in its menus; skipped here while time is held.
        // Another mod's own status clock in a prefix of the same method still runs (HarmonyX runs every
        // prefix), so the frame is also written to AppDomain data "pr.battle.timeHeldFrame": a mod
        // that keeps its own battle clock can skip that frame (Worlds Collide's SNES status clock does).
        // No mod needs the other; without this one the key is never set.
        internal static int ConditionsHeld;   // status updates held (test)

        static void Count(BattleTimePart part)
        {
            switch (part)
            {
                case BattleTimePart.Gauge: Frozen++; break;
                case BattleTimePart.Chant: ChantsHeld++; break;
                case BattleTimePart.Conditions: ConditionsHeld++; break;
            }
        }

        static int frame = -1;
        static bool up, held;
        static float animatingSince = -1f;
        static bool gaveUp;

        // time stops this frame (Pause chosen, the game in Wait, a turn up or an action playing); once a frame
        internal static bool Hold()
        {
            if (!Settings.Pause.Value) return false;
            int f = Time.frameCount;
            if (f == frame) return held;
            frame = f;
            up = false;
            held = false;
            var sys = SystemConfig.Instance();
            if (sys == null || sys.ATBBattleType != ATBBattleType.Wait) return false;
            up = Waiting() > 0;
            if (!up) up = ReadyBeforeMenu();
            else ReadyEnded(Time.unscaledTime);
            if (up && Running()) { up = false; RunHeldOff++; }
            held = Animating() || up;   // Animating first: it times every action, held or not
            WatchStall(held, Time.unscaledTime);
            return held;
        }

        // The party running away (the run buttons held: BattleUIManager.IsEscape): a turn being up doesn't stop time
        // then (the user, 2026-12-14: "time shuld continue while i'm running"), as in the game's own Wait mode, so
        // the escape charges and the battle goes on around it. An action playing still stops it.
        internal static int RunHeldOff;   // frames a turn up didn't hold time because the party was running (test)

        internal static bool ForceRun;    // test (bo run on): the run buttons held, as the game's own flag says

        static bool Running()
        {
            try
            {
                var ui = Last.UI.BattleUIManager.Instance;
                if (ui == null) return false;
                if (ForceRun && !ui.IsEscape()) ui.SetIsAEscape(true);
                return ui.IsEscape();
            }
            catch (Exception e) { Hooks.WarnOnce("PauseAtb.Running", e); return false; }
        }

        // A long hold logged with its reasons, every time (the Deck, 2026-12-04 03:43: a battle stopped with no menu
        // and no input under Pause; the once-a-session notes had already been spent, and nothing said why): after
        // StallLog s held in a row, then every StallRepeat s while it lasts, and when time runs again. Capped a session.
        const float StallLog = 15f, StallRepeat = 30f;
        const int StallLines = 40;
        static float heldSince = -1f, stallNext;
        static int stallLines;
        static bool stallLogged;

        static void WatchStall(bool nowHeld, float now)
        {
            if (!nowHeld)
            {
                if (stallLogged && stallLines < StallLines)
                {
                    stallLines++;
                    Kit.Info($"[pause] time runs again after {now - heldSince:0.0} s held");
                }
                heldSince = -1f;
                stallLogged = false;
                return;
            }
            if (heldSince < 0f) { heldSince = now; stallNext = now + StallLog; return; }
            if (now < stallNext || stallLines >= StallLines) return;
            stallNext = now + StallRepeat;
            stallLogged = true;
            stallLines++;
            string why;
            try { why = Why(); }
            catch (Exception e) { why = "(state unread: " + e.GetType().Name + ")"; }
            Kit.Info($"[pause] time held {now - heldSince:0} s in a row: {why}");
        }

        // why time is held now: the reasons, the queue of turns up and each party member's gauge and state
        static string Why()
        {
            var parts = new List<string>();
            var bm = BattlePlugManager.Instance();
            var atb = bm?.BattleProgress?.TryCast<BattleProgressATB>();
            var stack = atb?.battleATBOrderUiStack?.orderUiStack;
            if (stack != null && stack.Count > 0)
            {
                var names = new List<string>();
                foreach (var p in stack) names.Add(p?.GetOwnedCharacterData()?.Name ?? "?");
                parts.Add($"turns up {stack.Count} [{string.Join(", ", names)}]");
            }
            if (Ready) parts.Add($"a ready turn without its menu{(readyGaveUp ? " (given up)" : "")}");
            if (Acting) parts.Add($"an action playing{(gaveUp ? " (given up)" : "")}");
            if (StatusAnimating) parts.Add($"a status animation{(stagingGaveUp ? " (given up)" : "")}");
            if (parts.Count == 0) parts.Add("no reason left (held from earlier this frame)");
            var g = atb?.gaugeStatusDictionary;
            var ex = bm?.BattleActExection;
            var players = bm?.GetPlayerUnits();
            if (players != null)
            {
                var who = new List<string>();
                foreach (var p in players)
                {
                    if (p == null) continue;
                    string s = (p.GetOwnedCharacterData()?.Name ?? "?") + " " + (g != null && g.ContainsKey(p) ? g[p].ToString("0") : "-");
                    if (atb != null && atb.IsActSelectCheck(p)) s += " ready";
                    if (ex != null && ex.IsStackAct(p)) s += " act-queued";
                    var conds = p.BattleUnitDataInfo?.Parameter?.CurrentConditionList;
                    if (conds != null && conds.Count > 0)
                    {
                        var ids = new List<string>();
                        foreach (var c in conds) if (c != null) ids.Add(c.Id.ToString());
                        s += " cond " + string.Join("/", ids);
                    }
                    who.Add(s);
                }
                parts.Add("party: " + string.Join("; ", who));
            }
            var enemies = bm?.GetEnemyUnits();
            if (enemies != null && g != null)
            {
                var e = new List<string>();
                foreach (var u in enemies) if (u != null && g.ContainsKey(u)) e.Add(g[u].ToString("0"));
                parts.Add("enemies " + string.Join(" ", e));
            }
            var ui = Last.UI.BattleUIManager.Instance;
            if (ui != null) parts.Add($"battle UI waiting {ui.IsWaiting()} forced {ui.IsForceWaiting()}");
            return string.Join(" | ", parts);
        }

        // A character whose turn is ready (the game's own test: gauge full, able to act, nothing being cast:
        // BattleProgressATB.IsActSelectCheck) and who isn't in the queue of turns up yet, with no act queued
        // (BattleActExection.IsStackAct): the frames between a gauge filling and the game putting that
        // character's command menu up (the user, 2026-11-29: "when i get my turn on PAUSE mode, it seems to
        // sometimes keep ticking the other bars"; 0.1.3-0.3.5 held only once the character was in the queue).
        // Held no longer than 20 s in a row; the first few such waits are logged with their length.
        internal static bool Ready;       // this frame (test)
        internal static int ReadyHeld;    // such waits held (test)
        static bool readyOff, readyGaveUp;
        static float readySince = -1f;
        static int readyLogged;

        static bool ReadyBeforeMenu()
        {
            float now = Time.unscaledTime;
            Ready = false;
            if (!readyOff)
            {
                try { Ready = AnyReady(); }
                catch (Exception e)
                {
                    readyOff = true;   // a member this game's build lacks: the queue alone, as before
                    Hooks.WarnOnce("pause.ready", e);
                }
            }
            if (!Ready) { ReadyEnded(now); return false; }
            if (readySince < 0f) readySince = now;
            if (!readyGaveUp && now - readySince > 20f)
            {
                readyGaveUp = true;
                Hooks.NoteOnce("pause-ready-gave-up", () => "[pause] a ready turn waited over 20 s for its menu: time runs on until it comes");
            }
            return !readyGaveUp;
        }

        static void ReadyEnded(float now)
        {
            if (readySince >= 0f)
            {
                ReadyHeld++;
                if (readyLogged < 5 && now - readySince > 0.05f)
                {
                    readyLogged++;
                    Kit.Info($"[pause] a turn was ready {now - readySince:0.00} s before its menu came up (time held)");
                }
            }
            readySince = -1f;
            readyGaveUp = false;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool AnyReady()
        {
            var bm = BattlePlugManager.Instance();
            var atb = bm?.BattleProgress?.TryCast<BattleProgressATB>();
            var players = bm?.GetPlayerUnits();
            if (atb == null || players == null) return false;
            var ex = bm.BattleActExection;
            foreach (var p in players)
            {
                if (p == null || !atb.IsActSelectCheck(p)) continue;
                if (ex != null && ex.IsStackAct(p)) continue;   // its command is chosen, waiting to play
                return true;
            }
            return false;
        }

        // a character's turn is up (test, and the menu's help)
        internal static bool TurnUp() { Hold(); return up; }

        internal static bool Acting;      // an action is playing (this frame; test)
        internal static int ActionsHeld;  // actions time was held for (test)
        static int heldLogged, stagingLogged;
        static float stagingSince = -1f;

        static bool Animating()
        {
            var ex = BattlePlugManager.Instance()?.BattleActExection;
            Acting = ex != null && ex.GetStatingAct();
            float now = Time.unscaledTime;
            if (!Acting)
            {
                if (animatingSince >= 0f)
                {
                    ActionsHeld++;
                    if (heldLogged < 3)
                    {
                        heldLogged++;
                        Kit.Info($"[pause] time held {now - animatingSince:0.00} s for an action");
                    }
                }
                animatingSince = -1f;
                gaveUp = false;
                return Staging(now);
            }
            StagingEnded(now);
            if (animatingSince < 0f) animatingSince = now;
            if (!gaveUp && now - animatingSince > 20f)
            {
                gaveUp = true;
                Hooks.NoteOnce("pause-gave-up", () => "[pause] an action held time over 20 s: time runs on until it ends");
            }
            return !gaveUp;
        }

        // A status effect's animation outside any action (the engine's !IsStagingEnd: Poison, Sap and
        // Regen ticks, seen 0.5-2.5 s on the Deck, 2026-11-29): held since 0.3.6 (the user: "all bars
        // should pause whenever an animation is occuring"), no longer than 20 s in a row; the first few logged.
        internal static bool StatusAnimating;   // this frame (test)
        internal static int StagingHeld;        // such animations held (test)
        static bool stagingGaveUp;

        static bool Staging(float now)
        {
            StatusAnimating = !BattleUtility.IsStagingEnd();
            if (!StatusAnimating) { StagingEnded(now); return false; }
            if (stagingSince < 0f) stagingSince = now;
            if (!stagingGaveUp && now - stagingSince > 20f)
            {
                stagingGaveUp = true;
                Hooks.NoteOnce("pause-staging-gave-up", () => "[pause] a status animation held time over 20 s: time runs on until it ends");
            }
            return !stagingGaveUp;
        }

        static void StagingEnded(float now)
        {
            if (stagingSince >= 0f)
            {
                StagingHeld++;
                if (stagingLogged < 5 && now - stagingSince > 0.05f)
                {
                    stagingLogged++;
                    Kit.Info($"[pause] time held {now - stagingSince:0.00} s for a status animation");
                }
            }
            stagingSince = -1f;
            stagingGaveUp = false;
        }

        // characters waiting for a command
        internal static int Waiting()
        {
            var p = BattlePlugManager.Instance()?.BattleProgress?.TryCast<BattleProgressATB>();
            var stack = p?.battleATBOrderUiStack?.orderUiStack;
            return stack == null ? 0 : stack.Count;
        }
    }
}
