using System;
using HarmonyLib;
using Last.Battle;
using Last.Data.User;

namespace PrKit
{
    // Native setup phases can run before the battle becomes active in a runner's update.
    public static class BattleConstruction
    {
        static bool? formationHook, playerHook, enemyHook;
        static Action<BattleController> formation;
        static Action<BattleSpriteEntity> player, enemy;

        public static bool ObserveFormation(Harmony harmony, Action<BattleController> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            formationHook ??= Attach(harmony, "battle formation setup", typeof(BattleController),
                nameof(BattleController.InitBattleFormation), nameof(AfterFormation));
            if (formationHook != true) return false;
            formation += observer;
            return true;
        }

        public static bool ObservePlayer(Harmony harmony, Action<BattleSpriteEntity> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            var sprite = SpriteParameter("Last.Battle.BattlePlayerEntity");
            if (sprite == null) return false;
            playerHook ??= Attach(harmony, "battle player construction", typeof(BattleStatusControl),
                nameof(BattleStatusControl.CreateBattlePlayerData), nameof(AfterPlayer),
                sprite, typeof(OwnedCharacterData), typeof(Corps), typeof(int));
            if (playerHook != true) return false;
            player += observer;
            return true;
        }

        public static bool ObserveEnemy(Harmony harmony, Action<BattleSpriteEntity> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            var sprite = SpriteParameter("Last.Battle.BattleEnemyEntity");
            if (sprite == null) return false;
            enemyHook ??= Attach(harmony, "battle enemy construction", typeof(BattleStatusControl),
                nameof(BattleStatusControl.CreateBattleEnemyData), nameof(AfterEnemy), sprite, typeof(MonsterData));
            if (enemyHook != true) return false;
            enemy += observer;
            return true;
        }

        static Type SpriteParameter(string earlierType) => Game.Current == PrGame.FF6
            ? typeof(BattleSpriteEntity) : Hooks.TypeByName(earlierType);

        static bool Attach(Harmony harmony, string name, Type type, string method, string postfix, params Type[] args) =>
            new HookGroup(harmony, typeof(BattleConstruction), name).Add(type, method, postfix: postfix, args: args).Apply().Success;

        public static void AfterFormation(BattleController __instance, bool __runOriginal)
        {
            if (__runOriginal && Hooks.IsA<BattleController>(__instance)) Dispatch(formation, __instance);
        }

        public static void AfterPlayer(BattleStatusControl __instance, BattleSpriteEntity __0, bool __runOriginal)
        {
            if (__runOriginal && __0 != null && Hooks.IsA<BattleStatusControl>(__instance)) Dispatch(player, __0);
        }

        public static void AfterEnemy(BattleStatusControl __instance, BattleSpriteEntity __0, BattleEnemyData __result, bool __runOriginal)
        {
            if (__runOriginal && __0 != null && __result != null && Hooks.IsA<BattleStatusControl>(__instance)) Dispatch(enemy, __0);
        }

        static void Dispatch<T>(Action<T> observers, T value)
        {
            if (observers == null) return;
            foreach (Action<T> observer in observers.GetInvocationList())
            {
                try { observer(value); }
                catch (Exception e) { Hooks.WarnOnce("BattleConstruction." + observer.Method.Name, e); }
            }
        }
    }
}
