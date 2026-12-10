using System;
using HarmonyLib;
using Last.Interpreter;
using SysCall = Last.Interpreter.Instructions.SystemCall.Current;

namespace PrKit.Ff6
{
    public static class SnesVeldtReturn
    {
        static Action<int> modeSet;
        static Func<MainCore, int?> beforeJoin;

        public static bool Apply(Harmony harmony, Action<int> onModeSet, Func<MainCore, int?> onBeforeJoin)
        {
            modeSet = onModeSet;
            beforeJoin = onBeforeJoin;
            var hooks = new HookGroup(harmony, typeof(SnesVeldtReturn), "Veldt return");
            if (modeSet != null) hooks.Add(typeof(SysCall), "SetGauMode", postfix: nameof(ModePostfix));
            if (beforeJoin != null) hooks.Add(typeof(SysCall), "JoinGauInBattle", prefix: nameof(JoinPrefix), args: new[] { typeof(MainCore) });
            return hooks.Apply().Success;
        }

        // The Veldt battle script's local that SetGauMode initializes.
        const int ModeLocal = 2;
        public static int Mode => DataStorage.Instance?.Get(DataStorage.Category.kScriptLocalVariable, ModeLocal) ?? -1;
        public static void SetMode(int mode) => DataStorage.Instance?.Set(DataStorage.Category.kScriptLocalVariable, ModeLocal, mode);

        public static void ModePostfix()
        {
            try { if (modeSet != null) modeSet(Mode); }
            catch (Exception e) { Hooks.WarnOnce("veldt-return-mode", e); }
        }

        public static bool JoinPrefix(MainCore __0, ref int __result)
        {
            try
            {
                var result = beforeJoin?.Invoke(__0);
                if (result.HasValue) { __result = result.Value; return false; }
            }
            catch (Exception e) { Hooks.WarnOnce("veldt-return-join", e); }
            return true;
        }
    }
}
