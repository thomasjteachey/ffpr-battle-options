#if FF6_BUILD
using System;
using System.Collections.Generic;
using Last.Battle;
using Last.Data.User;
using Last.Management;
using Last.UI;
using PrKit;
using UnityEngine;
using ConditionType = Last.Defaine.ConditionType;
using Pose = Last.Management.BattleAnimatorBase.SpriteEntityState;

namespace BattleOptions
{
    // Tag In's swap: whoever's turn it is jumps off the near side of the screen, and the other jumps in to the same spot.
    //
    // It waits for the action that is playing to end, then holds the battle for the second or so it takes: no new action
    // starts (UpdateExection) and no gauge, cast or status timer runs (the ATB update), as inside an action. The game's
    // own way to bring a fighter in mid-battle does the joining (EventCommand.InBattlePlayer, which Shadow or Gau come
    // in by), with our jump in place of its run. The new one joins before the old one is taken off the list, so a swap by
    // the last one standing is never a moment with nobody left, which the game would call a defeat.
    //
    // The one who leaves keeps their HP, MP and lasting statuses (saved the way the end of a battle saves the party) and
    // can be tagged in again. Actions already aimed at them go to whoever took their place.
    sealed partial class TagIn
    {
        enum Step { None, Waiting, Leaving, Joining, Entering }

        const float JumpSeconds = 0.55f, JumpHeight = 0.45f;   // height: a share of the way across
        const float WaitLimit = 45f, JoinLimit = 12f;          // s: give the swap up

        static Step step;
        static float since;
        static BattlePlayerData leaver, joiner;
        static BattlePlayerEntity leaverBody, joinerBody;
        static OwnedCharacterData incoming;
        static Vector3 home, away;   // the spot in the party, and the way off the screen from there
        static int place;            // in the party's list
        static readonly Dictionary<IntPtr, BattlePlayerData> replaced = new();   // this battle's leavers, and who took their place
        static readonly List<BattlePlayerData> gone = new();   // the leavers themselves, kept so that no new fighter gets their address

        internal static int Swaps;
        internal static string LastSwap = "none";

        static bool Holding => step is Step.Leaving or Step.Joining or Step.Entering;

        // ---- holding the battle -------------------------------------------------------------------------------------

        internal static int ActsHeld, TimeHeld;   // frames (tests)

        public static bool Held_Prefix()
        {
            if (!Holding) return true;
            ActsHeld++;
            return false;
        }

        public static bool HeldTime_Prefix()
        {
            if (!Holding) return true;
            TimeHeld++;
            return false;
        }

        // a command chosen while its target was being replaced
        public static void SetActData_Prefix(BattleActData battleActData)
        {
            if (replaced.Count == 0) return;
            try { Retarget(battleActData); }
            catch (Exception e) { Hooks.WarnOnce("tag in target", e); }
        }

        // ---- the steps ----------------------------------------------------------------------------------------------

        static void BeginSwap(BattlePlayerData who, OwnedCharacterData next)
        {
            var battle = BattlePlugManager.Instance();
            leaver = who;
            incoming = next;
            leaverBody = Body(battle, who);
            if (leaverBody == null) { EndSwap("no body"); return; }
            step = Step.Waiting;
            since = 0f;
            // the turn is used: the command window goes to whoever is next, the gauge starts over
            battle.BattleProgress?.Remove(who);
            BattleUtility.RemoveActReady(who, false, false, false);
            battle.InstantiateManager.LoadPlayerAsset(next.characterStatusId, next.JobId);
            Kit.Info($"[tag in] {who.ownedCharacterData.Name} out, {next.Name} in");
        }

        static void UpdateSwap()
        {
            if (step == Step.None) return;
            try
            {
                var battle = BattlePlugManager.Instance();
                if (battle == null || !battle.IsBattle()) { EndSwap("the battle is over"); return; }
                if (BattleUIManager.Instance?.IsPause() == true) return;
                since += Time.deltaTime;
                switch (step)
                {
                    case Step.Waiting: Wait(battle); break;
                    case Step.Leaving: Leave(battle); break;
                    case Step.Joining:
                        if (since > JoinLimit) GiveUpJoining(battle);
                        break;
                    case Step.Entering: Enter(); break;
                }
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("tag in swap", e);
                EndSwap("an error: " + e.Message);
            }
        }

        static void Wait(BattlePlugManager battle)
        {
            if (since > WaitLimit) { EndSwap("the battle never paused for it"); return; }
            if (battle.BattleEndJugment?.GetEndJugment() is { } end && end != BattleEndJugment.ResultType.None) { EndSwap("the battle ended first"); return; }
            var conditions = leaver.BattleUnitDataInfo?.Parameter?.CurrentConditionList;
            if (Down(leaver.BattleUnitDataInfo?.Parameter) || Has(conditions, ConditionType.Sleep, ConditionType.Stop, ConditionType.Confusion, ConditionType.Paralysis))
            {
                EndSwap("the one leaving can't move");
                return;
            }
            var acts = battle.BattleActExection;
            if (acts == null || acts.GetStatingAct() || !BattleUtility.IsStagingEnd() || !battle.EventCommand.InBattleActionIsOver()) return;
            if (leaverBody == null) { EndSwap("no body"); return; }
            var animator = leaverBody.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
            home = leaverBody.transform.localPosition;
            away = WayOut(leaverBody.transform);
            place = Place(battle, leaver);
            step = Step.Leaving;
            since = 0f;
            Strike(leaverBody);
            if (animator != null && TestRun.Running) Kit.Info($"[tag in] jumps from {home.x:F0},{home.y:F0} by {away.x:F0}");
        }

        static void Leave(BattlePlugManager battle)
        {
            Strike(leaverBody);
            Offset(leaverBody, since / JumpSeconds);
            if (since < JumpSeconds) return;
            Offset(leaverBody, 1f);
            step = Step.Joining;
            since = 0f;
            Join(battle);
        }

        // The game's own join, into the leaver's slot (its copy of the party for this battle; the field's is untouched).
        // It takes the first free slot, so any other free one is filled for the moment it looks.
        static void Join(BattlePlugManager battle)
        {
            var slots = battle.InstantiateManager.battlePlayerInstanceData.corpsList;
            var free = new List<Corps>();
            for (int i = 0; i < slots.Count; i++)
                if (slots[i] != null && slots[i].CharacterId == 0) free.Add(slots[i]);
            Corps slot = null;
            for (int i = 0; i < slots.Count; i++)
                if (slots[i] != null && slots[i].CharacterId == leaver.ownedCharacterData.Id) slot = slots[i];
            if (slot == null) { EndSwap("no place in the party"); return; }
            foreach (var other in free) other.CharacterId = -1;
            slot.CharacterId = 0;
            try
            {
                battle.EventCommand.SetInBattleCallBack((Il2CppSystem.Action)(Action)Joined);
                battle.EventCommand.InBattlePlayer(incoming.characterStatusId);
            }
            finally { foreach (var other in free) other.CharacterId = 0; }
            if (battle.EventCommand.InBattleActionIsOver() && step == Step.Joining) GiveUpJoining(battle);
        }

        static void GiveUpJoining(BattlePlugManager battle)
        {
            var slots = battle.InstantiateManager.battlePlayerInstanceData.corpsList;
            for (int i = 0; i < slots.Count; i++)
                if (slots[i] != null && (slots[i].CharacterId == 0 || slots[i].CharacterId == incoming.Id))
                {
                    slots[i].CharacterId = leaver.ownedCharacterData.Id;
                    break;
                }
            EndSwap("the game didn't bring them in");
        }

        // The new one is in the fight: the old one goes, and the new one starts to jump in
        static void Joined()
        {
            if (step != Step.Joining) return;
            try
            {
                var battle = BattlePlugManager.Instance();
                joiner = battle.EventCommand.GetPlayerData(incoming.Id);
                joinerBody = joiner != null ? Body(battle, joiner) : null;
                if (joiner == null || joinerBody == null) { GiveUpJoining(battle); return; }
                Prepare(battle, joiner);
                var party = battle.BattleStatusControl.BattleStatusControlInfo.BattlePlayerDatasList;
                if (party.Remove(joiner)) party.Insert(Math.Clamp(place, 0, party.Count), joiner);
                TakeOff(battle, leaver, leaverBody);
                replaced[leaver.Pointer] = joiner;
                gone.Add(leaver);
                RetargetAll(battle);

                var animator = joinerBody.GetAnimator();
                animator.ChangeState(Pose.Custom);
                home = PartyHome.Home(joiner, joinerBody, animator.TryCast<FF6BattlePlayerAnimatorBase>());
                joinerBody.transform.localPosition = home;
                away = WayOut(joinerBody.transform);
                step = Step.Entering;
                since = 0f;
                Strike(joinerBody);
                Offset(joinerBody, 1f);
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("tag in join", e);
                EndSwap("an error: " + e.Message);
            }
        }

        static void Enter()
        {
            Strike(joinerBody);
            Offset(joinerBody, 1f - since / JumpSeconds);
            if (since < JumpSeconds) return;
            Offset(joinerBody, 0f);
            Stand(joinerBody);
            Swaps++;
            LastSwap = $"{leaver.ownedCharacterData.Name} -> {incoming.Name}";
            Kit.Info($"[tag in] {LastSwap}, at {joinerBody.transform.localPosition.x:F0},{joinerBody.transform.localPosition.y:F0}");
            EndSwap(null);
        }

        static void EndSwap(string why)
        {
            if (step == Step.None) return;
            var was = step;
            step = Step.None;
            if (why != null)
            {
                LastSwap = "none: " + why;
                Kit.Info($"[tag in] stopped at {was}: {why}");
                try
                {
                    var battle = BattlePlugManager.Instance();
                    if (battle != null && battle.IsBattle())
                        foreach (var body in new[] { leaverBody, joinerBody })
                            if (body != null && was != Step.Waiting) { Offset(body, 0f); Stand(body); }
                }
                catch (Exception e) { Hooks.WarnOnce("tag in stop", e); }
            }
            leaver = joiner = null;
            leaverBody = joinerBody = null;
            incoming = null;
            askedList = IntPtr.Zero;   // the Defend page asks again who can come in
        }

        // ---- one fighter --------------------------------------------------------------------------------------------

        static BattlePlayerEntity Body(BattlePlugManager battle, BattlePlayerData who) =>
            battle?.EventCommand?.GetPlayerEntity(who.ownedCharacterData.Id)?.TryCast<BattlePlayerEntity>();

        static int Place(BattlePlugManager battle, BattlePlayerData who)
        {
            var party = battle.BattleStatusControl.BattleStatusControlInfo.BattlePlayerDatasList;
            for (int i = 0; i < party.Count; i++) if (party[i]?.Pointer == who.Pointer) return i;
            return party.Count;
        }

        // From where they stand to just off the nearer side of the screen, in the party's own units
        static Vector3 WayOut(Transform body)
        {
            var camera = EnemyAtb.CameraFor(body.gameObject.layer);
            if (camera == null) return new Vector3(160f, 0f, 0f);
            var at = camera.WorldToViewportPoint(body.position);
            float side = at.x >= 0.5f ? 1.08f : -0.08f;
            var edge = camera.ViewportToWorldPoint(new Vector3(side, at.y, at.z));
            var parent = body.parent;
            float from = parent != null ? parent.InverseTransformPoint(body.position).x : body.position.x;
            float to = parent != null ? parent.InverseTransformPoint(edge).x : edge.x;
            return new Vector3(to - from, 0f, 0f);
        }

        // Along the jump: 0 at their spot, 1 off the screen
        static void Offset(BattlePlayerEntity body, float along)
        {
            if (body == null) return;
            float t = Mathf.Clamp01(along);
            float up = t <= 0f || t >= 1f ? 0f : 4f * t * (1f - t) * Mathf.Abs(away.x) * JumpHeight;
            body.UpdateMovePos(BattleSpriteEntity.MovePostionType.Event, new Vector3(away.x * t, up, 0f));
        }

        static readonly string[] JumpPoses = { "HandsUp_00", "Win_00", "Default_00" };

        // The pose of the jump, held against the game's own (it would show them standing)
        static void Strike(BattlePlayerEntity body)
        {
            var animator = body?.GetAnimator();
            if (animator == null) return;
            if (animator.GetState() != Pose.Custom) animator.ChangeState(Pose.Custom);
            var sprites = body.SpriteAnimBattle?.battleCharaSpriteList;
            if (sprites == null) return;
            foreach (var pose in JumpPoses)
                if (sprites.ContainsKey(pose)) { body.SpriteAnimBattle.Play(pose); return; }
        }

        static void Stand(BattlePlayerEntity body)
        {
            var states = body.AnimStateController;
            states.SetStandingState(AnimStateController.StandingState.Idle);
            if (body.GetAnimator()?.GetState() == Pose.Custom) body.GetAnimator().ChangeState(Pose.Default);
        }

        // What the start of a battle gives a fighter and the game's join doesn't: their poses' table and the statuses
        // their equipment starts them with
        static void Prepare(BattlePlugManager battle, BattlePlayerData who)
        {
            var conditions = battle.BattleConditionController;
            conditions.SetCharacterAssetPostureMasterListInBattleUnitData(who);
            if (who.corps != null) who.corps.CharacterId = who.ownedCharacterData.Id;
            var start = who.GetStartConditions();
            if (start == null) return;
            var list = new Il2CppSystem.Collections.Generic.List<Last.Data.Master.Condition>(start);
            var current = who.BattleUnitDataInfo.Parameter.CurrentConditionList;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == null) continue;
                bool has = false;
                for (int k = 0; current != null && k < current.Count; k++) has |= current[k]?.Id == list[i].Id;
                if (!has) conditions.InterruptAddCondition(who, list[i].Id);
            }
        }

        // The leaver's HP, MP and lasting statuses are saved as after a battle, then they leave it
        static void TakeOff(BattlePlugManager battle, BattlePlayerData who, BattlePlayerEntity body)
        {
            var conditions = battle.BattleConditionController;
            var current = who.BattleUnitDataInfo.Parameter.CurrentConditionList;
            var passing = new List<int>();
            for (int i = 0; current != null && i < current.Count; i++)
                if (current[i] != null && current[i].UntilType != 3 && current[i].UntilType != 19) passing.Add(current[i].Id);
            foreach (int id in passing) conditions.Remove(who, id, false);
            var owned = who.ownedCharacterData;
            owned.SetParameter(owned.Parameter);
            new OwnedCharacterClient().SetOwnedCharacter(owned);

            battle.BattleStatusControl.BattleStatusControlInfo.BattlePlayerDatasList.Remove(who);
            battle.BattleActExection.RemoveAct(who, false);
            battle.BattleProgress?.TryCast<BattleProgressATB>()?.RemoveData(who);
            who.SetIsRemove();
            if (body == null) return;
            body.SetPlay(false);
            body.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(body.gameObject);
        }

        // ---- who was aimed at ---------------------------------------------------------------------------------------

        static void RetargetAll(BattlePlugManager battle)
        {
            var acts = battle.BattleActExection;
            foreach (var list in new[] { acts.battleActDataStack, acts.chainActDataStack, acts.battleActDataStackInterrupt, acts.battleActSelectedList, acts.tempBattleActDataStack })
                for (int i = 0; list != null && i < list.Count; i++) Retarget(list[i]);
            foreach (var unit in battle.GetUnits())
            {
                if (unit == null) continue;
                if (AtbDisplayHooks.TryGetChant(unit, out var act, out _)) Retarget(act);
                var info = unit.BattleUnitDataInfo;
                if (info == null) continue;
                Retarget(info.TargetedUnitDatas);
                if (Heir(info.LastTargetedUnitData) is { } heir) info.LastTargetedUnitData = heir;
            }
        }

        static void Retarget(BattleActData act)
        {
            if (act == null) return;
            Retarget(act.TargetUnitDatas);
            Retarget(act.BeforeTargetUnitDatas);
            Retarget(act.ProtectUnitOthers);
            if (Heir(act.ProtectedTarget) is { } heir) act.ProtectedTarget = heir;
        }

        static void Retarget(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BattleUnitData> units)
        {
            for (int i = 0; units != null && i < units.Length; i++)
                if (Heir(units[i]) is { } heir) units[i] = heir;
        }

        // who stands where that fighter stood (null: they are still in the fight)
        static BattlePlayerData Heir(BattleUnitData unit)
        {
            BattlePlayerData heir = null;
            for (int i = 0; unit != null && i <= replaced.Count && replaced.TryGetValue(unit.Pointer, out var next); i++) unit = heir = next;
            return heir;
        }
    }
}
#endif
