using HarmonyLib;
using Last.Data.User;
using PrKit;

namespace BattleOptions
{
    // Both input modes use the item's native description for equipment help.
    sealed class EquipmentProgress : Feature
    {
        internal static bool Available { get; private set; }

        public override void Apply(Harmony harmony)
        {
            if (!Game.Is(PrGame.FF5, PrGame.FF6)) return;
            Available = Hooks.Patch(harmony, AccessTools.PropertyGetter(typeof(OwnedItemData), nameof(OwnedItemData.Deiscription)),
                typeof(EquipmentProgress), postfix: nameof(Describe), priority: Priority.Last);
        }

        static void Describe(OwnedItemData __instance, ref string __result)
        {
            if (Settings.EquipmentProgress?.Value != true) return;
            try
            {
                string progress = null;
#if FF5_BUILD
                progress = Ff5EquipmentProgress.Describe(__instance);
#elif FF6_BUILD
                progress = Ff6EquipmentProgress.Describe(__instance);
#endif
                if (progress != null)
                    __result = string.IsNullOrWhiteSpace(__result) ? progress : progress + "\n" + __result;
            }
            catch (System.Exception e) { Hooks.WarnOnce("equipment progress", e); }
        }

        internal static string Remaining(long count, string singular, string plural) =>
            $"{count} {(count == 1 ? singular : plural)} left";
    }
}
