#if FF6_BUILD
using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using PrKit;
using UnityEngine;
using ConditionType = Last.Defaine.ConditionType;
using State = Last.Management.BattleAnimatorBase.SpriteEntityState;

namespace BattleOptions
{
    // A fix, not a setting (the remaster's own behavior): a party member whom Petrify or KO catches away from their spot
    // (stepping out to act) is cured or revived where they stand, because the cure only changes the pose. On the Deck
    // (12-19, BNW Hidon, CRT, SNES party sprites) back-row Strago and Relm, petrified mid-step, stood 27 units in front
    // of the line after a Remedy. When a fighter's KO or Petrify ends and they stand off their spot, the game's own
    // walk home (ResetMovePosition: back to BattleUtility.GetPositionPlayer for their row and slot, the SNES layout's
    // spot when SNES Battle Backgrounds show it) takes them back.
    class PartyHome : Feature
    {
        internal static bool On = true;   // tests only ("bo partyhome off"); players always have it
        internal static int Walks;
        internal static string LastWalk = "none";
        internal static bool Hooked;

        // (FF6BattlePlayerAnimatorBase.ChangeState can't be hooked: identical-code folding shares its native code
        // with BattlePlayerAnimatorBase's. The party's poses are read once a frame in battle instead.)
        public override void Apply(Harmony h)
        {
            Hooked = true;
            Kit.Info("[party home] a fighter cured of Petrify or revived away from their spot walks home (the party read each battle frame)");
        }

        // KO and Petrify stop a fighter where they stand; nothing else does. The pose alone can't tell: Petrify shows
        // as Dying, which is also the low-HP kneel, and a kneeling fighter still acts. On the Deck (12-24, BNW White-D)
        // Strago knelt after a counter to the first spell of his X-Magic, still stepped out, stood up to cast the
        // second, and was walked home in the middle of the turn; the game's own step back then took him out to the
        // stepped-out spot again, and he stayed there.
        static bool Stopped(BattlePlayerData player)
        {
            var parameter = player.BattleUnitDataInfo?.Parameter;
            if (parameter == null) return false;
            if (parameter.CurrentHP <= 0) return true;
            var conditions = parameter.CurrentConditionList;
            if (conditions == null) return false;
            foreach (var c in conditions)
                if (c != null && (c.ConditionType == (int)ConditionType.UnableFight || c.ConditionType == (int)ConditionType.Mineralization))
                    return true;
            return false;
        }

        // still down or getting up (KO shows as DownStart/Down, Life as Revive)
        static bool GettingUp(State s) => s == State.Down || s == State.DownStart || s == State.Revive;

        const float KneelSettles = 0.5f;   // s: a cure that leaves the Dying pose left the low-HP kneel, not Petrify's pose
        const float GiveUp = 30f;          // s: a fighter who never got up

        static readonly Dictionary<IntPtr, State> seen = new();
        static readonly HashSet<IntPtr> stopped = new();          // KO'd or petrified now
        static readonly Dictionary<IntPtr, float> cured = new();   // when that ended, for a fighter not yet looked at standing

        public override void Update()
        {
            var battle = BattlePlugManager.Instance();
            if (battle == null || !battle.IsBattle())
            {
                if (seen.Count > 0) seen.Clear();
                if (stopped.Count > 0) stopped.Clear();
                if (cured.Count > 0) cured.Clear();
                return;
            }
            var players = battle.GetPlayerUnits();
            if (players == null) return;
            foreach (var player in players)
            {
                try
                {
                    if (player?.ownedCharacterData == null) continue;
                    var actor = battle.EventCommand.GetPlayerEntity(player.ownedCharacterData.Id);
                    if (actor == null) continue;   // also a fighter already destroyed: a reset to the title cuts the battle short
                    var animator = actor.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
                    if (animator == null) continue;
                    var now = animator.GetState();
                    TestKneelTick(battle, player, actor.transform, animator, now);
                    var id = actor.Pointer;
                    bool had = seen.TryGetValue(id, out var before);
                    seen[id] = now;
                    if (had && before != now && TestRun.Running)
                        Kit.Info($"[party home] pose {player.ownedCharacterData.Name} {before} -> {now} at {actor.transform.localPosition.x:F2}");
                    if (Stopped(player)) { stopped.Add(id); cured.Remove(id); continue; }
                    if (stopped.Remove(id)) cured[id] = Time.unscaledTime;
                    if (!cured.TryGetValue(id, out var since)) continue;
                    float waited = Time.unscaledTime - since;
                    if (GettingUp(now)) { if (waited > GiveUp) cured.Remove(id); continue; }
                    if (now == State.Dying && waited < KneelSettles) continue;
                    cured.Remove(id);
                    // any other pose: the fighter is already walking or acting
                    if (!On || (now != State.Default && now != State.Dying)) continue;
                    WalkHomeIfAway(battle, player, animator.BattlePlayerEntity ?? actor.TryCast<BattlePlayerEntity>(), animator,
                        $"cured, {before} -> {now}");
                }
                catch (Exception e) { Hooks.WarnOnce("partyhome", e); }
            }
        }

        static void WalkHomeIfAway(BattlePlugManager battle, BattlePlayerData data, BattlePlayerEntity actor,
            FF6BattlePlayerAnimatorBase animator, string why)
        {
            // a pincer: the remaster's own walk home stays where the fighter is (StartResetMovePosition)
            if (battle.BattlePopPlug?.GetResult() == BattlePopPlug.PreeMptiveState.EnemySideAttack) return;
            if (data.corps == null || actor == null) return;
            var home = Home(data, actor, animator);
            var at = actor.transform.localPosition;
            if (Mathf.Abs(at.x - home.x) < 0.5f && Mathf.Abs(at.y - home.y) < 0.5f) return;
            animator.ResetMovePosition();
            Walks++;
            LastWalk = $"{data.ownedCharacterData.Name} {why}: from {at.x:F2},{at.y:F2} to {home.x:F2},{home.y:F2}, state {animator.GetState()}";
            Kit.Info($"[party home] {LastWalk}");
        }

        // the spot the walk home goes to, as StartResetMovePosition asks for it (the SNES layout's when it shows)
        internal static Vector3 Home(BattlePlayerData data, BattlePlayerEntity actor, FF6BattlePlayerAnimatorBase animator)
        {
            SnesBattleBg.BeginFormationMove(animator, out var held);
            try { return BattleUtility.GetPositionPlayer(data.corps, actor.corpsIndex); }
            finally { SnesBattleBg.EndFormationMove(null, held); }
        }

        // test ("bo dualcast <ability> <enemy> kneel"): this fighter drops to the low-HP kneel about a second and a half
        // after stepping out to act, as a counter to the first spell would leave them
        internal static IntPtr TestKneel;
        static int testKneelFrames;

        static void TestKneelTick(BattlePlugManager battle, BattlePlayerData player, Transform at, FF6BattlePlayerAnimatorBase animator, State now)
        {
            if (TestKneel == IntPtr.Zero || player.Pointer != TestKneel || player.corps == null) return;
            var entity = animator.BattlePlayerEntity;
            if (now != State.Default || entity == null) return;
            var home = Home(player, entity, animator);
            if (Mathf.Abs(at.localPosition.x - home.x) < 0.5f) { testKneelFrames = 0; return; }
            if (++testKneelFrames < 90) return;
            TestKneel = IntPtr.Zero;
            testKneelFrames = 0;
            player.BattleUnitDataInfo.Parameter.CurrentHP = 1;
            battle.BattleConditionController.InterruptAddCondition(player, ConditionType.Dying);
            Kit.Info($"[party home] test: {player.ownedCharacterData.Name} kneels at 1 HP, stepped out at {at.localPosition.x:F2} (home {home.x:F2})");
        }

        internal static string Test(string arg)
        {
            if (arg == "off") On = false;
            else if (arg == "on") On = true;
            return $"party home {(On ? "on" : "off")}, walks {Walks}, last {LastWalk}, away now: {Away()}";
        }

        // test: the fighters off their spot right now, with their pose ("nobody" when all stand at home)
        static string Away()
        {
            var battle = BattlePlugManager.Instance();
            var players = battle != null && battle.IsBattle() ? battle.GetPlayerUnits() : null;
            if (players == null) return "no battle";
            var away = new List<string>();
            foreach (var player in players)
            {
                if (player?.ownedCharacterData == null || player.corps == null) continue;
                var actor = battle.EventCommand.GetPlayerEntity(player.ownedCharacterData.Id);
                var animator = actor?.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
                var entity = animator?.BattlePlayerEntity ?? actor?.TryCast<BattlePlayerEntity>();
                if (animator == null || entity == null) continue;
                var home = Home(player, entity, animator);
                var at = actor.transform.localPosition;
                if (Mathf.Abs(at.x - home.x) >= 0.5f || Mathf.Abs(at.y - home.y) >= 0.5f)
                    away.Add($"{player.ownedCharacterData.Name} at {at.x:F2},{at.y:F2} (home {home.x:F2},{home.y:F2}, {animator.GetState()})");
            }
            return away.Count == 0 ? "nobody" : string.Join("; ", away);
        }
    }
}
#endif
