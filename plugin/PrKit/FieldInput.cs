using System;
using HarmonyLib;

namespace PrKit
{
    // The field's own input (walking, talking, the menu), kept off while something of a port's holds it. The remaster's
    // scenes come from its event procedure, whose state does that from the moment the party's step ends. A scene the
    // interpreter plays by itself (Integrator.Execute, as the event VM's) has no such state: a direction still held as the
    // party stepped onto a trigger took it a cell further, under the scene, and there it stood when the scene was over.
    public static class FieldInput
    {
        static Func<bool> held;

        public static void Hold(Harmony h, Func<bool> when)
        {
            bool first = held == null;
            held = when;
            if (!first) return;
            Hooks.Patch(h, typeof(FieldMap), "IsGameUiOperable", typeof(FieldInput), postfix: nameof(Operable_Postfix));   // the menu
            Hooks.Patch(h, typeof(InputDevice), "ObserveInput", typeof(FieldInput), prefix: nameof(Observe_Prefix));       // walking, talking
        }

        public static void Operable_Postfix(FieldMap __instance, ref bool __result)
        {
            if (__result && Hooks.IsA<FieldMap>(__instance) && held()) __result = false;
        }

        public static bool Observe_Prefix(InputDevice __instance) => !Hooks.IsA<InputDevice>(__instance) || !held();
    }
}
