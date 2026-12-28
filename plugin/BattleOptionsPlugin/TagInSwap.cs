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
    // in by), with our jump in place of its own (NoRunIn_Prefix). The new one joins before the old one is taken off the
    // list, so a swap by the last one standing is never a moment with nobody left, which the game would call a defeat.
    //
    // The one who leaves keeps their HP, MP and lasting statuses (saved the way the end of a battle saves the party) and
    // can be tagged in again. Actions already aimed at them go to whoever took their place.
    sealed partial class TagIn
    {
        enum Step { None, Waiting, Leaving, Joining, Entering }

        const float JumpSeconds = 0.55f;
        const float JumpHeight = 0.45f, JumpHighest = 40f;     // a share of the way across; a pincer's is long
        const float WaitLimit = 45f, JoinLimit = 12f;          // s: give the swap up

        static Step step;
        static float since;
        static BattlePlayerData leaver, joiner;
        static BattlePlayerEntity leaverBody, joinerBody;
        static OwnedCharacterData incoming;
        static Vector3 home, away;   // the spot in the party, and the way off the screen from there
        static IntPtr shadeOf;       // whose shadow is being moved, and where it belongs
        static Vector3 shadeHome;
        static int place;            // in the party's list
        static readonly Dictionary<IntPtr, BattlePlayerData> replaced = new();   // this battle's leavers, and who took their place
        static readonly List<BattlePlayerData> gone = new();   // the leavers themselves, kept so that no new fighter gets their address

        internal static int Swaps;
        internal static string LastSwap = "none";

        static bool Holding => step is Step.Leaving or Step.Joining or Step.Entering;

        // ---- holding the battle -------------------------------------------------------------------------------------

        internal static int ActsHeld, TimeHeld, TimeWaited;   // frames (tests)

        public static bool Held_Prefix()
        {
            if (!Holding) return true;
            ActsHeld++;
            return false;
        }

        // Battle Mode Wait: time stands still in the game's sub-menus, and our window is one. The game asks
        // BattleUIManager.IsWaiting inside this update, which is too short to hook.
        public static bool HeldTime_Prefix()
        {
            if (open && SystemConfig.Instance()?.ATBBattleType == ATBBattleType.Wait)
            {
                TimeWaited++;
                return false;
            }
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

        // The game gives everyone who joins its own way in (Gau's leap on the Veldt: an effect that carries the picture to
        // where the body stood when it had loaded, which for ours is halfway through the jump). Ours waits off the screen.
        public static bool NoRunIn_Prefix(FF6BattlePlayerAnimatorBase __instance)
        {
            if (step != Step.Joining) return true;
            try
            {
                if (__instance.BattlePlayerEntity is { } body)
                {
                    var off = WayOut(body.transform);
                    PutAt(body, off);
                    if (body.Shadow != null) body.Shadow.transform.localPosition += off;
                }
            }
            catch (Exception e) { Hooks.WarnOnce("tag in run-in", e); }
            return false;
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
            // the turn is used: the command window goes to whoever is next, the gauge starts over (and stays empty while
            // they wait to leave, or the window would come back to them)
            battle.BattleProgress?.Remove(who);
            BattleUtility.RemoveActReady(who, false, false, false);
            if (battle.BattleProgress?.TryCast<BattleProgressATB>() is { } atb)
            {
                atb.ChangeATBGaugeByUnitData(who, 0f);
                atb.SetNotUpdateATBGaugeUnit(who);
            }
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
            home = leaverBody.transform.localPosition;
            away = WayOut(leaverBody.transform);
            place = Place(battle, leaver);
            step = Step.Leaving;
            since = 0f;
            Strike(leaverBody);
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

        // What the start of a side attack gives a fighter (BattleController.SetSideAttack), from the one who leaves: the
        // side of the screen they belong to and the way they face there (one side is mirrored)
        static void TakeSide(BattlePlayerData to, BattlePlayerEntity body)
        {
            body.transform.SetParent(leaverBody.transform.parent, false);
            body.StartSideAttackDirection = leaverBody.StartSideAttackDirection;
            if (body.CharacterSR != null && leaverBody.CharacterSR != null)
                body.CharacterSR.SetSideAttack(leaverBody.CharacterSR.SideAttackDirection);
            to.CurrentUnitPositionType = leaver.CurrentUnitPositionType;
            to.SetInitDirection(leaver.CurrentDirection);
            body.transform.localScale = leaverBody.transform.localScale;
        }

        // The new one is in the fight: the old one goes, and the new one starts to jump in
        static void Joined()
        {
            if (step != Step.Joining) return;
            try
            {
                var battle = BattlePlugManager.Instance();
                joiner = Fighter(battle, incoming.Id);
                joinerBody = joiner != null ? Body(battle, joiner) : null;
                if (joiner == null || joinerBody == null) { GiveUpJoining(battle); return; }
                Prepare(battle, joiner);
                var party = battle.BattleStatusControl.BattleStatusControlInfo.BattlePlayerDatasList;
                if (party.Remove(joiner)) party.Insert(Math.Clamp(place, 0, party.Count), joiner);
                replaced[leaver.Pointer] = joiner;
                gone.Add(leaver);
                // in the gauges' table at once: the ATB update that would add them is held, and a monster waiting to act
                // looks everyone up in it
                if (battle.BattleProgress?.TryCast<BattleProgressATB>() is { } atb)
                {
                    atb.AddGaugeStatus();
                    atb.ChangeATBGaugeByUnitData(joiner, 0f);
                }
                RetargetAll(battle);

                var animator = joinerBody.GetAnimator();
                animator.ChangeState(Pose.Custom);
                // the row they stood in: a back attack turns the rows round and a pincer puts everyone in front, at the start
                // of the battle only
                if (joiner.corps != null && leaver.corps != null) joiner.corps.Id = leaver.corps.Id;
                // Side and pincer attacks also give everyone a side and a spot of their own then. In the others the spot is
                // the row's and the place's.
                if (battle.BattlePopPlug?.GetResult() is BattlePopPlug.PreeMptiveState.SideAttack or BattlePopPlug.PreeMptiveState.EnemySideAttack)
                    TakeSide(joiner, joinerBody);
                else
                    home = PartyHome.Home(joiner, joinerBody, animator.TryCast<FF6BattlePlayerAnimatorBase>());
                joinerBody.transform.localPosition = home;
                animator.currentPos = home;
                TakeOff(battle, leaver, leaverBody);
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
                    if (leaver != null) battle?.BattleProgress?.TryCast<BattleProgressATB>()?.RemoveNotUpdateATBGaugeUnit(leaver);
                    if (battle != null && battle.IsBattle())
                        foreach (var body in new[] { leaverBody, joinerBody })
                            if (body != null && was != Step.Waiting) { Offset(body, 0f); Stand(body); }
                }
                catch (Exception e) { Hooks.WarnOnce("tag in stop", e); }
            }
            shadeOf = IntPtr.Zero;
            leaver = joiner = null;
            leaverBody = joinerBody = null;
            incoming = null;
            askedList = IntPtr.Zero;   // the Defend page asks again who can come in
        }

        // ---- one fighter --------------------------------------------------------------------------------------------

        static BattlePlayerEntity Body(BattlePlugManager battle, BattlePlayerData who) =>
            battle?.EventCommand?.GetPlayerEntity(who.ownedCharacterData.Id)?.TryCast<BattlePlayerEntity>();

        // by character id (EventCommand.GetPlayerData goes by another one)
        static BattlePlayerData Fighter(BattlePlugManager battle, int id)
        {
            foreach (var p in battle.GetPlayerUnits())
                if (p?.ownedCharacterData != null && p.ownedCharacterData.Id == id) return p;
            return null;
        }

        static int Place(BattlePlugManager battle, BattlePlayerData who)
        {
            var party = battle.BattleStatusControl.BattleStatusControlInfo.BattlePlayerDatasList;
            for (int i = 0; i < party.Count; i++) if (party[i]?.Pointer == who.Pointer) return i;
            return party.Count;
        }

        // From where they stand to just off the nearer side of the screen, in their own units (mirrored on one side of a
        // side attack)
        static Vector3 WayOut(Transform body)
        {
            var camera = EnemyAtb.CameraFor(body.gameObject.layer);
            if (camera == null) return new Vector3(160f, 0f, 0f);
            var at = camera.WorldToViewportPoint(body.position);
            float side = at.x >= 0.5f ? 1.08f : -0.08f;
            var edge = camera.ViewportToWorldPoint(new Vector3(side, at.y, at.z));
            return new Vector3(body.InverseTransformPoint(edge).x, 0f, 0f);
        }

        // The game adds this to the body's place in its next update; ours is on the screen in this frame too, or the new
        // one would be seen standing at the spot before the jump
        static void PutAt(BattlePlayerEntity body, Vector3 offset)
        {
            body.UpdateMovePos(BattleSpriteEntity.MovePostionType.Event, offset);
            if (body.moveObject != null) body.moveObject.transform.localPosition = body.GetTotalMovePos();
        }

        // Along the jump: 0 at their spot, 1 off the screen
        static void Offset(BattlePlayerEntity body, float along)
        {
            if (body == null) return;
            float t = Mathf.Clamp01(along);
            float up = t <= 0f || t >= 1f ? 0f : 4f * t * (1f - t) * Mathf.Min(Mathf.Abs(away.x) * JumpHeight, JumpHighest);
            PutAt(body, new Vector3(away.x * t, up, 0f));
            // The shadow goes along under them, on the ground. The game puts it back every frame at this base, mirrored
            // with the picture.
            var anim = body.SpriteAnimBattle;
            var picture = body.CharacterSR?.transform;
            if (anim == null || picture == null) return;
            if (shadeOf != body.Pointer) { shadeOf = body.Pointer; shadeHome = anim.shadowBasePosition; }
            bool mirrored = picture.localScale.x < 0f;
            var ground = shadeHome + new Vector3((mirrored ? -away.x : away.x) * t, 0f, 0f);
            anim.shadowBasePosition = ground;
            if (mirrored) ground.x = -ground.x;
            if (body.Shadow != null) body.Shadow.transform.localPosition = ground;   // in this frame too
        }

        static readonly string[] JumpFrames = { "HandsUp_00", "Win_00", "Default_00" };   // the first one they have
        const string JumpPose = "BattleOptions.TagIn";   // an animation of our own, of that one frame

        // The pose of the jump, held against the game's own (it would show them standing). An animation the body doesn't
        // know throws in every battle update, so ours is added first.
        static void Strike(BattlePlayerEntity body)
        {
            var animator = body?.GetAnimator();
            if (animator == null) return;
            if (animator.GetState() != Pose.Custom) animator.ChangeState(Pose.Custom);
            var anim = body.SpriteAnimBattle;
            var frames = anim?.battleCharaSpriteList;
            if (frames == null || anim.animList == null || anim.SelectedKey == JumpPose) return;
            if (!anim.animList.ContainsKey(JumpPose))
            {
                Sprite frame = null;
                foreach (var name in JumpFrames)
                    if (frame == null && frames.ContainsKey(name)) frame = frames[name];
                if (frame == null) return;
                anim.AddAnimList(JumpPose, new Sprite[] { frame });
            }
            anim.Play(JumpPose);
        }

        // tests: how far from its spot a body's picture is drawn
        static string Drawn(BattlePlayerEntity body)
        {
            var picture = body?.CharacterSR?.transform;
            if (picture == null) return "-";
            var off = body.transform.InverseTransformPoint(picture.position);
            return $"{off.x:F0},{off.y:F0}";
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
            Multipliers.Leave(who.BattleUnitDataInfo.Parameter);
            owned.SetParameter(owned.Parameter);
            new OwnedCharacterClient().SetOwnedCharacter(owned);

            battle.BattleStatusControl.BattleStatusControlInfo.BattlePlayerDatasList.Remove(who);
            battle.BattleActExection.RemoveAct(who, false);
            if (battle.BattleProgress?.TryCast<BattleProgressATB>() is { } atb)
            {
                atb.RemoveData(who);
                atb.RemoveNotUpdateATBGaugeUnit(who);
            }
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
