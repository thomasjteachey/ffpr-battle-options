using System;
using HarmonyLib;
using SysCall = Last.Interpreter.Instructions.SystemCall.Current;

namespace PrKit.Ff6
{
    // The game's completed JoinCharacter call. Mods can reconcile abilities, flags, or names
    // after the engine has built the owned character. No callback means vanilla behavior.
    public static class SnesCharacterJoin
    {
        static Action<int> joined;

        public static bool Apply(Harmony harmony, Action<int> onJoined)
        {
            joined = onJoined;
            return new HookGroup(harmony, typeof(SnesCharacterJoin), "character join")
                .Add(typeof(SysCall), "JoinCharacter", postfix: nameof(Postfix)).Apply().Success;
        }

        public static void Postfix(int characterStatusId)
        {
            try { joined?.Invoke(characterStatusId); }
            catch (Exception e) { Hooks.WarnOnce("character-join-policy", e); }
        }
    }
}
