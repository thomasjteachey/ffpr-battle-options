#if FF6_BUILD
using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using PrKit;
using UnityEngine;
using State = Last.Management.BattleAnimatorBase.SpriteEntityState;

namespace BattleOptions
{
    // A fix, not a setting (the remaster's own behavior): a party member whom Petrify or KO catches away from their spot
    // (stepping out to act) is cured or revived where they stand, because the cure only changes the pose. On the Deck
    // (12-19, BNW Hidon, CRT, SNES party sprites) back-row Strago and Relm, petrified mid-step, stood 27 units in front
    // of the line after a Remedy. When such a held pose ends off the fighter's spot, the game's own walk home
    // (ResetMovePosition: back to BattleUtility.GetPositionPlayer for their row and slot, the SNES layout's spot when
    // SNES Battle Backgrounds show it) takes them back on the next frame.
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
            Kit.Info("[party home] a fighter cured or revived away from their spot walks home (party poses read each battle frame)");
        }

        // the poses a status holds a fighter in (Petrify shows as Dying; KO as DownStart/Down; Life as Revive)
        static bool Held(State s) => s == State.Dying || s == State.Down || s == State.DownStart || s == State.Revive;

        static readonly Dictionary<IntPtr, State> seen = new();

        public override void Update()
        {
            var battle = BattlePlugManager.Instance();
            if (battle == null || !battle.IsBattle()) { if (seen.Count > 0) seen.Clear(); return; }
            var players = battle.GetPlayerUnits();
            if (players == null) return;
            foreach (var player in players)
            {
                try
                {
                    if (player?.ownedCharacterData == null) continue;
                    var actor = battle.EventCommand.GetPlayerEntity(player.ownedCharacterData.Id);
                    var animator = actor?.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
                    if (animator == null) continue;
                    var now = animator.GetState();
                    bool had = seen.TryGetValue(actor.Pointer, out var before);
                    seen[actor.Pointer] = now;
                    if (had && before != now && TestRun.Running)
                        Kit.Info($"[party home] pose {player.ownedCharacterData.Name} {before} -> {now} at {actor.transform.localPosition.x:F2}");
                    if (!On || !had || before == now || !Held(before) || (now != State.Default && now != State.Dying)) continue;
                    WalkHomeIfAway(battle, player, animator.BattlePlayerEntity ?? actor.TryCast<BattlePlayerEntity>(), animator, $"{before} -> {now}");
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
            // the spot the walk home goes to, as StartResetMovePosition asks for it (the SNES layout's when it shows)
            SnesBattleBg.BeginFormationMove(animator, out var held);
            Vector3 home;
            try { home = BattleUtility.GetPositionPlayer(data.corps, actor.corpsIndex); }
            finally { SnesBattleBg.EndFormationMove(null, held); }
            var at = actor.transform.localPosition;
            if (Mathf.Abs(at.x - home.x) < 0.5f && Mathf.Abs(at.y - home.y) < 0.5f) return;
            animator.ResetMovePosition();
            Walks++;
            LastWalk = $"{data.ownedCharacterData.Name} {why}: from {at.x:F2},{at.y:F2} to {home.x:F2},{home.y:F2}, state {animator.GetState()}";
            Kit.Info($"[party home] {LastWalk}");
        }

        internal static string Test(string arg)
        {
            if (arg == "off") On = false;
            else if (arg == "on") On = true;
            return $"party home {(On ? "on" : "off")}, walks {Walks}, last {LastWalk}";
        }
    }
}
#endif
