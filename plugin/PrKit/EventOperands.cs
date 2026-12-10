using System;
using System.Collections.Generic;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Interpreter;
using Last.Interpreter.Instructions;
using ItemPolicy = System.Func<int, int, int?>;

namespace PrKit
{
    public static class EventOperands
    {
        const string ItemGrantKey = "pr.ff6.event-item-grant.v1";
        static (int Priority, ItemPolicy Choose)[] itemPolicies = Array.Empty<(int, ItemPolicy)>();

        // Choose a content ID using the incoming ID and count for one native GetItem call.
        public static bool RegisterItemGrant(Harmony harmony, ItemPolicy choose, int priority = 0)
        {
            if (choose == null) throw new ArgumentNullException(nameof(choose));
            if (!Game.Is(PrGame.FF6)) return false;
            var domain = AppDomain.CurrentDomain;
            lock (domain)
            {
                if (domain.GetData(ItemGrantKey) is not Action<ItemPolicy, int> subscribe)
                {
                    var method = AccessTools.DeclaredMethod(typeof(External.Item), "GetItem", new[] { typeof(MainCore) });
                    if (method != null && (Hooks.ShortNativeCode(method) ?? Hooks.SharedWith(method, out _)) is string reason)
                    {
                        Kit.Warn($"[patch] event item grant: {reason}");
                        return false;
                    }
                    var report = new HookGroup(harmony, typeof(EventOperands), "event item grant")
                        .Add(method, prefix: nameof(BeforeItemGrant), finalizer: nameof(RestoreItemGrant)).Apply();
                    if (!report.Success) return false;
                    subscribe = SubscribeItem;
                    domain.SetData(ItemGrantKey, subscribe);
                }
                subscribe(choose, priority);
                return true;
            }
        }

        static void SubscribeItem(ItemPolicy choose, int priority)
        {
            var updated = new List<(int Priority, ItemPolicy Choose)>(itemPolicies);
            if (updated.Exists(p => p.Choose == choose)) return;
            int index = updated.FindIndex(p => p.Priority < priority);
            updated.Insert(index < 0 ? updated.Count : index, (priority, choose));
            Volatile.Write(ref itemPolicies, updated.ToArray());
        }

        public static void BeforeItemGrant(MainCore __0, bool __runOriginal,
            out (Il2CppStructArray<int> Values, int Original) __state)
        {
            __state = default;
            if (!__runOriginal) return;
            try
            {
                var values = __0?.op?.iValues;
                if (values == null || values.Length < 2) return;
                int content = values[0], count = values[1];
                foreach (var (_, choose) in Volatile.Read(ref itemPolicies))
                {
                    int? selected;
                    try { selected = choose(content, count); }
                    catch (Exception e) { Hooks.WarnOnce("EventOperands." + choose.Method.Name, e); continue; }
                    if (!selected.HasValue) continue;
                    if (selected.Value != content)
                    {
                        __state = (values, content);
                        values[0] = selected.Value;
                    }
                    return;
                }
            }
            catch (Exception e) { Hooks.WarnOnce("EventOperands.ItemGrant", e); }
        }

        public static void RestoreItemGrant((Il2CppStructArray<int> Values, int Original) __state) =>
            RestoreInt(__state, 0, "EventOperands.ItemGrantRestore");

        internal static void RestoreInt((Il2CppStructArray<int> Values, int Original) state, int index, string context)
        {
            try { if (state.Values != null) state.Values[index] = state.Original; }
            catch (Exception e) { Hooks.WarnOnce(context, e); }
        }
    }
}
