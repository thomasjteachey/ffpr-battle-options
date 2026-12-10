using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Data.Master;
using Last.Data.User;
using Serial.FF6.Management;
using UsePolicy = System.Func<Last.Data.User.OwnedCharacterData, Last.Data.Master.Command, bool, bool?>;

namespace PrKit.Ff6
{
    public readonly record struct CommandUse(
        OwnedCharacterData Character, Command Command, bool NativeAvailable);

    public static class SnesCommandAvailability
    {
        static readonly List<(int Priority, UsePolicy Decide)> usability = new List<(int, UsePolicy)>();
        static readonly List<(int Priority, UsePolicy Decide)> release = new List<(int, UsePolicy)>();
        static readonly HashSet<(string Check, Func<CommandUse, bool?> Decide)> registered =
            new HashSet<(string, Func<CommandUse, bool?>)>();

        // The highest priority policy to return a decision owns the result. At equal priority,
        // an explicit denial wins. Each policy sees the same result from the engine.
        public static bool Register(Harmony h, Func<CommandUse, bool?> decide, int priority = 0) =>
            RegisterCheck(h, "usability", "IsAvailable", nameof(AfterCheck), usability, decide, priority,
                new[] { typeof(OwnedCharacterData), typeof(Command),
                    typeof(Il2CppSystem.Collections.Generic.IEnumerable<OwnedCharacterData>),
                    typeof(Il2CppSystem.Collections.Generic.IEnumerable<OwnedItemData>) });

        public static bool RegisterRelease(Harmony h, Func<CommandUse, bool?> decide, int priority = 0) =>
            RegisterCheck(h, "release", "IsCommandRelease", nameof(AfterRelease), release, decide, priority,
                new[] { typeof(OwnedCharacterData), typeof(Command) });

        static bool RegisterCheck(Harmony h, string check, string method, string postfix,
            List<(int Priority, UsePolicy Decide)> policies, Func<CommandUse, bool?> decide, int priority, Type[] args)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            string key = $"pr.ff6.command-{check}.v1";
            lock (AppDomain.CurrentDomain)
            {
                if (AppDomain.CurrentDomain.GetData(key) is not Action<UsePolicy, int> subscribe)
                {
                    var report = new HookGroup(h, typeof(SnesCommandAvailability), $"FF6 command {check}")
                        .Add(typeof(CommandAvailableData), method, postfix: postfix, args: args)
                        .Apply();
                    if (!report.Success) return false;
                    subscribe = (policy, rank) =>
                    {
                        int index = policies.FindIndex(p => p.Priority < rank);
                        policies.Insert(index < 0 ? policies.Count : index, (rank, policy));
                    };
                    AppDomain.CurrentDomain.SetData(key, subscribe);
                }
                if (registered.Add((check, decide)))
                    subscribe((character, command, available) => decide(new CommandUse(character, command, available)), priority);
                return true;
            }
        }

        public static void AfterCheck(CommandAvailableData __instance, OwnedCharacterData __0, Command __1, ref bool __result) =>
            Apply(usability, __instance, __0, __1, ref __result);

        public static void AfterRelease(CommandAvailableData __instance, OwnedCharacterData __0, Command __1, ref bool __result) =>
            Apply(release, __instance, __0, __1, ref __result);

        static void Apply(List<(int Priority, UsePolicy Decide)> policies, CommandAvailableData instance,
            OwnedCharacterData character, Command command, ref bool result)
        {
            if (command == null || !Hooks.IsA<CommandAvailableData>(instance)) return;
            int winner = 0;
            bool? decision = null;
            foreach (var policy in policies)
            {
                if (decision.HasValue && policy.Priority < winner) break;
                try
                {
                    var answer = policy.Decide(character, command, result);
                    if (!answer.HasValue) continue;
                    if (decision == null || answer == false) decision = answer;
                    winner = policy.Priority;
                }
                catch (Exception e) { Hooks.WarnOnce("CommandAvailability." + policy.Decide.Method.Name, e); }
            }
            if (decision.HasValue) result = decision.Value;
        }
    }
}
