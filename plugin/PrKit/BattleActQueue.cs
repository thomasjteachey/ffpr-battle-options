using System;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Last.Battle;

namespace PrKit
{
    public static class BattleActQueue
    {
        const string ServiceKey = "pr.ff6.act-queue.submission.v1";
        static Action<BattleActData, BattleActData, bool>[] observers =
            Array.Empty<Action<BattleActData, BattleActData, bool>>();

        // Observe the base and follow-up acts after normal-priority prefixes, before native submission.
        public static bool ObserveSubmission(Harmony harmony, Action<BattleActData, BattleActData, bool> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            if (!Game.Is(PrGame.FF6)) return false;
            var domain = AppDomain.CurrentDomain;
            lock (domain)
            {
                if (domain.GetData(ServiceKey) is not Action<Action<BattleActData, BattleActData, bool>> subscribe)
                {
                    var args = new[] { typeof(BattleActData), typeof(BattleActData), typeof(bool) };
                    var method = AccessTools.DeclaredMethod(typeof(BattleActExection), "SetBattleActData", args);
                    if (method != null && (Hooks.ShortNativeCode(method) ?? Hooks.SharedWith(method, out _)) is string reason)
                    {
                        Kit.Warn($"[patch] battle act submission: {reason}");
                        return false;
                    }
                    var report = new HookGroup(harmony, typeof(BattleActQueue), "battle act submission")
                        .Add(method, prefix: nameof(BeforeSubmission), priority: Priority.Last).Apply();
                    if (!report.Success) return false;
                    subscribe = Subscribe;
                    domain.SetData(ServiceKey, subscribe);
                }
                subscribe(observer);
                return true;
            }
        }

        static void Subscribe(Action<BattleActData, BattleActData, bool> observer)
        {
            if (!observers.Contains(observer)) Volatile.Write(ref observers, observers.Append(observer).ToArray());
        }

        public static void BeforeSubmission(BattleActData __0, BattleActData __1, bool __2, bool __runOriginal)
        {
            if (!__runOriginal) return;
            foreach (var observer in Volatile.Read(ref observers))
            {
                try { observer(__0, __1, __2); }
                catch (Exception e) { Hooks.WarnOnce("BattleActQueue." + observer.Method.Name, e); }
            }
        }
    }
}
