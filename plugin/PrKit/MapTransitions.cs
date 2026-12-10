using System;
using System.Collections.Generic;
using System.Threading;
using HarmonyLib;
using Last.Management;
using Last.Map;
using Policy = System.Func<int, Last.Map.LoadData, bool, bool,
    (Last.Map.LoadData Destination, bool SkipFade, bool SkipBgm, System.Action Prepare)?>;

namespace PrKit
{
    public static class MapTransitions
    {
        const string ServiceKey = "pr.ff6.map-transition.v1";
        static (int Priority, Policy Choose)[] policies = Array.Empty<(int, Policy)>();

        // The first policy to supply a destination wins. Treat the incoming LoadData as read-only.
        public static bool Register(Harmony harmony, Policy choose, int priority = 0)
        {
            if (choose == null) throw new ArgumentNullException(nameof(choose));
            if (!Game.Is(PrGame.FF6)) return false;
            var domain = AppDomain.CurrentDomain;
            lock (domain)
            {
                if (domain.GetData(ServiceKey) is not Action<Policy, int> subscribe)
                {
                    var args = new[] { typeof(LoadData), typeof(bool), typeof(bool) };
                    var method = AccessTools.DeclaredMethod(typeof(EventProcedure), "EventGotoMap", args);
                    if (method != null && (Hooks.ShortNativeCode(method) ?? Hooks.SharedWith(method, out _)) is string reason)
                    {
                        Kit.Warn($"[patch] map transition: {reason}");
                        return false;
                    }
                    var report = new HookGroup(harmony, typeof(MapTransitions), "map transition")
                        .Add(method, prefix: nameof(BeforeGotoMap)).Apply();
                    if (!report.Success) return false;
                    subscribe = Subscribe;
                    domain.SetData(ServiceKey, subscribe);
                }
                subscribe(choose, priority);
                return true;
            }
        }

        static void Subscribe(Policy choose, int priority)
        {
            var updated = new List<(int Priority, Policy Choose)>(policies);
            if (updated.Exists(p => p.Choose == choose)) return;
            int index = updated.FindIndex(p => p.Priority < priority);
            updated.Insert(index < 0 ? updated.Count : index, (priority, choose));
            Volatile.Write(ref policies, updated.ToArray());
        }

        public static void BeforeGotoMap(ref LoadData __0, ref bool __1, ref bool __2, bool __runOriginal)
        {
            if (!__runOriginal || __0 == null) return;
            int source;
            try { source = UserDataManager.Instance()?.CurrentMapId ?? -1; }
            catch (Exception e) { Hooks.WarnOnce("MapTransitions.Source", e); return; }
            foreach (var (_, choose) in Volatile.Read(ref policies))
            {
                try
                {
                    var redirect = choose(source, __0, __1, __2);
                    if (redirect is not { } next || next.Destination == null) continue;
                    next.Prepare?.Invoke();
                    __0 = next.Destination;
                    __1 = next.SkipFade;
                    __2 = next.SkipBgm;
                    return;
                }
                catch (Exception e) { Hooks.WarnOnce("MapTransitions." + choose.Method.Name, e); }
            }
        }
    }
}
