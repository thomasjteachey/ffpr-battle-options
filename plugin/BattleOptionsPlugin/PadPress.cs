using System;
using HarmonyLib;
using PrKit;
using UnityEngine;
using PadManager = Il2CppSystem.Input.InputSystemManager;

namespace BattleOptions
{
    // Test runs only: "bo padpress shortcut [frames]" is a gamepad press with the game's own timing. The harness's
    // "press" is down for one Time.frameCount; a real button is down (state 1) from one InputSystemManager.Update to the
    // next, held (2), then up (3), so a reader before that update sees "down" a frame later than one after it. This
    // writes those states behind the game's update; everything else reads them through the game's own checks.
    static class PadPress
    {
        static bool hooked;
        static int button = -1, step, hold;
        static string seen = "";

        internal static string Run(string[] args)
        {
            if (!TestRun.Running) return "error: a test run's command";
            if (args.Length < 2) return $"pad press: {(button < 0 ? "none" : "under way")}; {seen}";
            if (!Enum.TryParse<PadManager.InputActionType>(args[1], true, out var type)) return "error: buttons are " + string.Join(" ", Enum.GetNames(typeof(PadManager.InputActionType)));
            if (!hooked)
            {
                var harmony = new Harmony("battleoptions.padpress");
                if (!Hooks.Patch(harmony, typeof(PadManager), nameof(PadManager.Update), typeof(PadPress), postfix: nameof(Update_Postfix))) return "error: InputSystemManager.Update not hooked";
                hooked = true;
            }
            hold = args.Length > 2 && int.TryParse(args[2], out int frames) ? Math.Max(1, frames) : 6;
            step = 0;
            seen = "";
            button = (int)type;
            return $"pad press {type} for {hold} frames";
        }

        public static void Update_Postfix(PadManager __instance)
        {
            if (button < 0) return;
            int state = step == 0 ? 1 : step < hold ? 2 : step == hold ? 3 : 0;
            __instance.inputButtonStates[button] = state;
            seen += $"f{Time.frameCount}:{state} ";
            if (state == 0) button = -1;
            step++;
        }
    }
}
