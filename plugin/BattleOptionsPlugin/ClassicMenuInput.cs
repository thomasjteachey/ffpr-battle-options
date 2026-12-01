using System;
using HarmonyLib;
using Il2CppSystem.Input;
using Last.Defaine;
using Last.UI.KeyInput;
using PrKit;
using Device = Il2CppSystem.Input.KeyConfig.KeyValue.InputDeviceType;
using KeyHelpList = Il2CppSystem.Collections.Generic.List<Last.Management.KeyHelpIconManager.KeyHelpIconData>;
using MenuKey = Il2CppSystem.Input.Key;

namespace BattleOptions
{
    sealed class ClassicMenuInput : Feature
    {
        [ThreadStatic] static bool blockFormation;
        static IntPtr rosterMenu;
        static bool rosterWasCustom;

        static bool CustomRoster => InterfaceThemes.Active?.Field.Roster == true;

        public override void Apply(Harmony harmony)
        {
            var keyDown = AccessTools.Method(typeof(InputListener), nameof(InputListener.GetKeyDown),
                new[] { typeof(MenuKey), typeof(Device), typeof(bool), typeof(bool) });
            if (!Hooks.Patch(harmony, keyDown, typeof(ClassicMenuInput),
                postfix: nameof(KeyDown_Postfix))) return;

            var update = AccessTools.Method(typeof(MainMenuController), nameof(MainMenuController.UpdateController));
            harmony.Patch(update,
                prefix: new HarmonyMethod(typeof(ClassicMenuInput), nameof(RosterUpdate_Prefix)),
                finalizer: new HarmonyMethod(typeof(ClassicMenuInput), nameof(RosterUpdate_Finalizer)));
            Hooks.Patch(harmony, typeof(MainMenuController), nameof(MainMenuController.SetKeyHelp),
                typeof(ClassicMenuInput), prefix: nameof(SetKeyHelp_Prefix));
        }

        public static void RosterUpdate_Prefix(MainMenuController __instance, out bool __state)
        {
            __state = blockFormation;
            if (!__instance.IsOpne || __instance.stateMachine?.Current != MenuCommandId.Non) return;
            bool custom = CustomRoster;
            bool refreshHelp = rosterMenu == __instance.Pointer && rosterWasCustom != custom;
            rosterMenu = __instance.Pointer;
            rosterWasCustom = custom;
            if (refreshHelp)
            {
                // A profile can change while the roster stays open. Rebuild the native help page.
                var roster = __instance.mainManuView?.SubMenuParent?.transform.Find("status_info(Clone)");
                roster?.GetComponentInChildren<StatusWindowController>()?.SetKeyHelp();
            }
            blockFormation = custom;
        }

        public static Exception RosterUpdate_Finalizer(Exception __exception, bool __state)
        {
            blockFormation = __state;
            return __exception;
        }

        public static void KeyDown_Postfix(MenuKey key, ref bool __result)
        {
            // UpdateNone reads Right after updating the command rail. Confirming its Formation
            // entry still opens the regular screen through the command's own callback.
            if (blockFormation && __result && key != null && key.Pointer == MenuKey.Right.Pointer)
                __result = false;
        }

        public static void SetKeyHelp_Prefix(ref KeyHelpList __0)
        {
            if (!CustomRoster || __0 == null) return;
            var message = UiMessageConstants.MENU_KEY_HELP_FORMATION;
            for (int i = 0; i < __0.Count; i++)
            {
                var row = __0[i];
                if (row == null || row.MessageId != message) continue;
                var keys = row.Keys;
                if (keys == null || keys.Length != 1 || keys[0]?.Pointer != MenuKey.Right.Pointer) continue;

                var filtered = new KeyHelpList();
                for (int j = 0; j < __0.Count; j++)
                    if (j != i) filtered.Add(__0[j]);
                __0 = filtered;
                return;
            }
        }
    }
}
