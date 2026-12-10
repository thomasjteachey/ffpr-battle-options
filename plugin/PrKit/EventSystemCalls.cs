using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Interpreter;
using Last.Interpreter.Instructions;

namespace PrKit
{
    public static class EventSystemCalls
    {
        static readonly Dictionary<string, Func<MainCore, string, int>> namespaces = new(StringComparer.Ordinal);
        static readonly Dictionary<string, Func<MainCore, int?>> exactCalls = new(StringComparer.Ordinal);
        static bool patched;

        // A custom namespace owns its calls and returns the interpreter's result (including wait codes).
        public static bool RegisterNamespace(Harmony harmony, string name, Func<MainCore, string, int> handler)
        {
            if (string.IsNullOrEmpty(name) || name.Contains(':')) throw new ArgumentException("Use the name before the colon.", nameof(name));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (!EnsurePatch(harmony)) return false;
            namespaces.Add(name, handler);
            return true;
        }

        // Return null to let the original run, or an interpreter result to handle this exact call.
        public static bool RegisterExact(Harmony harmony, string name, Func<MainCore, int?> handler)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A call name is required.", nameof(name));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (!EnsurePatch(harmony)) return false;
            exactCalls.Add(name, handler);
            return true;
        }

        static bool EnsurePatch(Harmony harmony) => patched || (patched =
            Hooks.Patch(harmony, typeof(External.Misc), "SystemCall", typeof(EventSystemCalls),
                        prefix: nameof(Prefix), args: new[] { typeof(MainCore) }));

        public static bool Prefix(MainCore __0, ref int __result)
        {
            bool custom = false;
            try
            {
                var values = __0?.op?.sValues;
                string name = values != null && values.Length > 0 ? values[0] : null;
                if (string.IsNullOrEmpty(name)) return true;
                if (exactCalls.TryGetValue(name, out var exact) && exact(__0) is int result)
                {
                    __result = result;
                    return false;
                }
                int separator = name.IndexOf(':');
                if (separator <= 0 || !namespaces.TryGetValue(name.Substring(0, separator), out var handler)) return true;
                custom = true;
                __result = handler(__0, name.Substring(separator + 1));
                return false;
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("event-system-call", e);
                if (!custom) return true;
                __result = 0;
                return false;
            }
        }
    }
}
