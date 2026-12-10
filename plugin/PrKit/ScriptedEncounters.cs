using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Interpreter;
using Last.Interpreter.Instructions;
using Policy = System.Func<bool, System.Collections.Generic.IReadOnlyList<int>, (int[] Parties, System.Action Completed)?>;

namespace PrKit
{
    public static class ScriptedEncounters
    {
        public readonly record struct CallState(Il2CppStructArray<int> Values, int[] Original, Action Completed);

        const string ServiceKey = "pr.field.scripted-encounters.v1";
        const string HookName = "scripted encounter parties";
        static readonly List<(int Priority, Policy Choose)> policies = new();

        // The first applicable policy in descending priority owns all of the party slots.
        public static HookReport Register(Harmony harmony, Policy choose, int priority = 0)
        {
            if (choose == null) throw new ArgumentNullException(nameof(choose));
            lock (AppDomain.CurrentDomain)
            {
                if (AppDomain.CurrentDomain.GetData(ServiceKey) is not ValueTuple<Action<Policy, int>, int, int> service)
                {
                    var args = new[] { typeof(MainCore) };
                    var report = new HookGroup(harmony, typeof(ScriptedEncounters), HookName)
                        .Add(typeof(External.Misc), "Encount", prefix: nameof(BeforeEncounter), finalizer: nameof(Restore), args: args)
                        .Add(typeof(External.Misc), "EncountBoss", prefix: nameof(BeforeBoss), finalizer: nameof(Restore), args: args)
                        .Apply();
                    service = (Subscribe, report.Installed, report.RequiredFailed);
                    AppDomain.CurrentDomain.SetData(ServiceKey, service);
                }
                var (subscribe, installed, failed) = service;
                if (installed > 0) subscribe(choose, priority);
                return new HookReport(HookName, installed, failed, 0);
            }
        }

        static void Subscribe(Policy choose, int priority)
        {
            if (policies.Exists(p => p.Choose == choose)) return;
            int index = policies.FindIndex(p => p.Priority < priority);
            policies.Insert(index < 0 ? policies.Count : index, (priority, choose));
        }

        public static void BeforeEncounter(MainCore __0, out CallState __state) =>
            Apply(__0, false, 4, out __state);

        public static void BeforeBoss(MainCore __0, out CallState __state) =>
            Apply(__0, true, 1, out __state);

        static void Apply(MainCore core, bool boss, int count, out CallState state)
        {
            state = default;
            try
            {
                var values = core?.op?.iValues;
                if (values == null || values.Length == 0 || policies.Count == 0) return;
                var original = new int[Math.Min(count, values.Length)];
                for (int i = 0; i < original.Length; i++) original[i] = values[i];
                var parties = Array.AsReadOnly(original);
                foreach (var (_, choose) in policies)
                {
                    (int[] Parties, Action Completed)? choice;
                    try { choice = choose(boss, parties); }
                    catch (Exception e) { Hooks.WarnOnce("ScriptedEncounters." + choose.Method.Name, e); continue; }
                    if (!choice.HasValue) continue;
                    var (chosen, completed) = choice.Value;
                    if (chosen == null || chosen.Length != original.Length)
                    {
                        Hooks.NoteOnce("ScriptedEncounters.length." + choose.Method.Name,
                            () => "[patch] scripted encounter policy returned the wrong number of party slots");
                        continue;
                    }
                    if (chosen.AsSpan().SequenceEqual(original))
                    {
                        state = new CallState(null, null, completed);
                        return;
                    }
                    state = new CallState(values, original, completed);
                    for (int i = 0; i < chosen.Length; i++) values[i] = chosen[i];
                    return;
                }
            }
            catch (Exception e)
            {
                RestoreOperands(state);
                state = default;
                Hooks.WarnOnce("ScriptedEncounters.Apply", e);
            }
        }

        public static void Restore(CallState __state, Exception __exception, bool __runOriginal)
        {
            if (!RestoreOperands(__state) || __exception != null || !__runOriginal) return;
            try { __state.Completed?.Invoke(); }
            catch (Exception e) { Hooks.WarnOnce("ScriptedEncounters.Completed", e); }
        }

        static bool RestoreOperands(CallState state)
        {
            if (state.Original == null) return true;
            try
            {
                for (int i = 0; i < state.Original.Length; i++) state.Values[i] = state.Original[i];
                return true;
            }
            catch (Exception e) { Hooks.WarnOnce("ScriptedEncounters.Restore", e); return false; }
        }
    }
}
