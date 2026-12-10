using System;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Last.Battle;

namespace PrKit
{
    public static class BattleActCreation
    {
        const string ServiceKey = "pr.ff6.act-creation.v1";
        static Action<BattleActData>[] observers = Array.Empty<Action<BattleActData>>();

        // Observe the incoming act after normal-priority prefixes and before the provider builds it.
        public static bool Observe(Harmony harmony, Action<BattleActData> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            if (!Game.Is(PrGame.FF6)) return false;
            var domain = AppDomain.CurrentDomain;
            lock (domain)
            {
                if (domain.GetData(ServiceKey) is not Action<Action<BattleActData>> subscribe)
                {
                    var provider = Hooks.TypeByName("Serial.FF6.Calc.FunctionProvider");
                    var method = provider == null ? null : AccessTools.DeclaredMethod(provider, "CreateActFunction", new[] { typeof(BattleActData) });
                    if (method != null && (Hooks.ShortNativeCode(method) ?? Hooks.SharedWith(method, out _)) is string reason)
                    {
                        Kit.Warn($"[patch] battle act creation: {reason}");
                        return false;
                    }
                    var report = new HookGroup(harmony, typeof(BattleActCreation), "battle act creation")
                        .Add(method, prefix: nameof(BeforeCreate), priority: Priority.Last).Apply();
                    if (!report.Success) return false;
                    subscribe = Subscribe;
                    domain.SetData(ServiceKey, subscribe);
                }
                subscribe(observer);
                return true;
            }
        }

        static void Subscribe(Action<BattleActData> observer)
        {
            if (!observers.Contains(observer)) Volatile.Write(ref observers, observers.Append(observer).ToArray());
        }

        public static void BeforeCreate(BattleActData __0, bool __runOriginal)
        {
            if (!__runOriginal) return;
            foreach (var observer in Volatile.Read(ref observers))
            {
                try { observer(__0); }
                catch (Exception e) { Hooks.WarnOnce("BattleActCreation." + observer.Method.Name, e); }
            }
        }
    }
}
