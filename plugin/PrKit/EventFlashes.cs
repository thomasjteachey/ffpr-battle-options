using System;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Interpreter;
using Last.Interpreter.Instructions;

namespace PrKit
{
    // Changes the opacity the flash instruction reads while preserving the event's timing.
    public static class EventFlashes
    {
        static Func<int, int, int, int, int?> opacity;

        public static bool Apply(Harmony harmony, Func<int, int, int, int, int?> chooseOpacity)
        {
            if (chooseOpacity == null) throw new ArgumentNullException(nameof(chooseOpacity));
            opacity = chooseOpacity;
            return Hooks.Patch(harmony, typeof(External.Fader), "Flash", typeof(EventFlashes),
                prefix: nameof(Prefix), args: new[] { typeof(MainCore) }, finalizer: nameof(Restore));
        }

        public static void Prefix(MainCore __0, out (Il2CppStructArray<int> Values, int Original) __state)
        {
            __state = default;
            try
            {
                var values = __0?.op?.iValues;
                if (values == null || values.Length < 4) return;
                int original = values[3];
                var chosen = opacity?.Invoke(values[0], values[1], values[2], original);
                if (!chosen.HasValue || chosen.Value == original) return;
                __state = (values, original);
                values[3] = Math.Clamp(chosen.Value, 0, 255);
            }
            catch (Exception e) { Hooks.WarnOnce("event-flash", e); }
        }

        public static void Restore((Il2CppStructArray<int> Values, int Original) __state) =>
            EventOperands.RestoreInt(__state, 3, "event-flash-restore");
    }
}
