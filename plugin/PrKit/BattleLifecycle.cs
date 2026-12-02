using System;
using HarmonyLib;
using Last.Battle;
using UnityEngine;
using Outcome = Last.Battle.BattleEndJugment.ResultType;

namespace PrKit
{
    public static class BattleLifecycle
    {
        public static BattlePlugManager Current { get; private set; }

        public static event Action<BattlePlugManager> Entered;
        public static event Action<BattlePlugManager> FormationReady;
        public static event Action<Outcome> Exited;

        static int sampledFrame = -1, formationWait;
        static bool formationReported;
        static Outcome outcome;
        static HookReport? victoryPatch;
        static Action<BattlePlugManager> victory;

        // Call once from the mod's runner. The formation phase waits for enemies first.
        // Event encounters can omit a formation row, so deliver after the caller's frame limit.
        public static void Update(int formationWaitFrames = 30)
        {
            int frame = Time.frameCount;
            if (sampledFrame == frame) return;
            sampledFrame = frame;
            try
            {
                var battle = BattlePlugManager.Instance();
                if (battle != null && !battle.IsBattle()) battle = null;
                if (battle?.Pointer != Current?.Pointer)
                {
                    var previous = Current;
                    var previousOutcome = outcome;
                    Current = battle;
                    formationWait = 0;
                    formationReported = false;
                    outcome = Outcome.None;
                    if (previous != null) Dispatch(Exited, previousOutcome);
                    if (battle != null) Dispatch(Entered, battle);
                }
                if (battle == null) return;

                // Some shutdown paths discard the judge before IsBattle becomes false.
                // Retain the last terminal result and leave unknown exits as None.
                if (Exited != null && battle.BattleEndJugment?.GetEndJugment() is Outcome result && result != Outcome.None)
                    outcome = result;

                if (formationReported || FormationReady == null || battle.GetEnemyUnits()?.Length is not > 0) return;
                if (battle.MonsterParty == null && ++formationWait < formationWaitFrames) return;
                formationReported = true;
                Dispatch(FormationReady, battle);
            }
            catch (Exception e) { Hooks.WarnOnce("BattleLifecycle.Update", e); }
        }

        // The native victory result enters before EXP and loot are calculated. An escape,
        // defeat, restart, or an unrelated EXP query does not enter this phase.
        public static bool ObserveVictory(Harmony h, Action<BattlePlugManager> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            victoryPatch ??= new HookGroup(h, typeof(BattleLifecycle), "battle victory")
                .Add(typeof(BattleController), "StartWinResult", prefix: nameof(BeforeVictory), args: Type.EmptyTypes)
                .Apply();
            if (!victoryPatch.Value.Success) return false;
            victory += observer;
            return true;
        }

        public static void BeforeVictory(BattleController __instance)
        {
            try
            {
                if (!Hooks.IsA<BattleController>(__instance)) return;
                var battle = BattlePlugManager.Instance();
                if (battle == null) return;
                if (battle.Pointer == Current?.Pointer) outcome = Outcome.Win;
                Dispatch(victory, battle);
            }
            catch (Exception e) { Hooks.WarnOnce("BattleLifecycle.Victory", e); }
        }

        static void Dispatch<T>(Action<T> observers, T data)
        {
            if (observers == null) return;
            foreach (Action<T> observer in observers.GetInvocationList())
            {
                try { observer(data); }
                catch (Exception e) { Hooks.WarnOnce("BattleLifecycle." + observer.Method.Name, e); }
            }
        }
    }
}
