using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using Serial.FF6.Management;
using Policy = System.Func<int, bool, bool?>;
using Status = (bool Installed, string Message, System.IntPtr OriginalCode);

namespace PrKit.Ff6
{
    public static class SnesEquipmentAccess
    {
        const string ServiceKey = "pr.ff6.accessory-only.v1";
        delegate byte AccessCheck(IntPtr self, int characterStatusId, IntPtr method);
        static AccessCheck original;
        static (int Priority, Policy Decide)[] policies = Array.Empty<(int, Policy)>();
        static Status status = (false, "not applied", IntPtr.Zero);
        static (Action<Policy, int> Add, Func<bool> Install, Func<Status> Describe)? service;

        public static bool Installed => service?.Describe().Installed ?? false;
        public static string State => service?.Describe().Message ?? "not applied";
        internal static IntPtr OriginalCode => service?.Describe().OriginalCode ?? IntPtr.Zero;

        // A decision owns the result at its priority. At equal priority a restriction wins.
        public static bool Register(Policy decide, int priority = 0)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            if (Game.Current != PrGame.FF6) return false;
            var domain = AppDomain.CurrentDomain;
            lock (domain)
            {
                if (domain.GetData(ServiceKey) is not ValueTuple<Action<Policy, int>, Func<bool>, Func<Status>> shared)
                {
                    shared = (AddPolicy, Install, () => status);
                    domain.SetData(ServiceKey, shared);
                }
                service = shared;
                shared.Item1(decide, priority);
                return shared.Item2();
            }
        }

        public static bool RetryWhenReady()
        {
            if (service is not { } shared || Installed) return false;
            try
            {
                if (Serial.ProviderManager.Instance?.CharacterInfomationProvider == null) return false;
                lock (AppDomain.CurrentDomain) return shared.Install();
            }
            catch (Exception e) { Hooks.WarnOnce("SnesEquipmentAccess.RetryWhenReady", e); return false; }
        }

        static void AddPolicy(Policy decide, int priority)
        {
            var next = new List<(int Priority, Policy Decide)>(policies);
            if (next.Exists(entry => entry.Decide == decide)) return;
            int index = next.FindIndex(entry => entry.Priority < priority);
            next.Insert(index < 0 ? next.Count : index, (priority, decide));
            Volatile.Write(ref policies, next.ToArray());
        }

        static bool Install()
        {
            if (status.Installed) return true;
            try
            {
                var method = AccessTools.Method(typeof(CharacterInfomationData), "IsChangeEquipmentOnlyAccessory", new[] { typeof(int) });
                original = null;
                bool installed = Hooks.ReplaceVirtual<CharacterInfomationData>(method, code =>
                {
                    original = Marshal.GetDelegateForFunctionPointer<AccessCheck>(code);
                    return (AccessCheck)Check;
                }, out string state, out var nativeCode);
                if (installed && original == null)
                {
                    installed = false;
                    state = "the vtable slot already has another replacement";
                }
                status = (installed, state, nativeCode);
                return installed;
            }
            catch (Exception e)
            {
                status = (false, e.Message, IntPtr.Zero);
                Hooks.WarnOnce("SnesEquipmentAccess.Install", e);
                return false;
            }
        }

        static byte Check(IntPtr self, int characterStatusId, IntPtr method)
        {
            byte native = original(self, characterStatusId, method);
            bool? answer = null;
            int priority = 0;
            foreach (var entry in Volatile.Read(ref policies))
            {
                if (answer.HasValue && entry.Priority < priority) break;
                try
                {
                    var decision = entry.Decide(characterStatusId, native != 0);
                    if (!decision.HasValue) continue;
                    if (answer == null || decision == true) answer = decision;
                    priority = entry.Priority;
                }
                catch (Exception e) { Hooks.WarnOnce("SnesEquipmentAccess." + entry.Decide.Method.Name, e); }
            }
            return answer.HasValue ? (byte)(answer.Value ? 1 : 0) : native;
        }
    }
}
