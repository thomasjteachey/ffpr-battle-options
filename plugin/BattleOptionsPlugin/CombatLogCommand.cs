using System;
using HarmonyLib;
using Last.Data.Master;
using PrKit;
using Controller = Last.UI.KeyInput.BattleCommandSelectController;
using Content = Last.UI.KeyInput.BattleCommandSelectContentController;
using MenuKey = Il2CppSystem.Input.Key;

namespace BattleOptions
{
    // Combat Log as a battle command: the last entry of the command window's Row page (the page the game's
    // Change state shows: Row in FF VI and V, Change in FF IV), or that page's only entry in a game without one.
    // FF I, II and III have one second page instead, their Extra state's: the log is its last entry.
    // The entry is a Command of our own (id CommandId, no ability), so the game draws it like Row; picking it
    // opens the log instead of anything the game would do with a command.
    sealed partial class CombatLog
    {
        const int CommandId = 7127;
        const string NameKey = "MSG_BATTLEOPTIONS_COMBAT_LOG";
        static Command command;
        static IntPtr listSource;
        static Il2CppSystem.Collections.Generic.List<Command> listWithLog;
        internal static string CommandNote = "not hooked";

#if PRKIT_PORTS
        // drawn by UpdateByState, one update per page
        const string DrawPage = nameof(Controller.UpdateByState);
        static readonly string[] pageUpdates = { nameof(Controller.ChangeUpdate), nameof(Controller.NormalUpdate), nameof(Controller.DefenceUpdate) };
        const string Clicked = "_SettingClick_b__41_0";
        static Il2CppSystem.Collections.Generic.IEnumerable<Command> PageOf(Controller c) => c.changeList;
        static void SetPage(Controller c, Il2CppSystem.Collections.Generic.IEnumerable<Command> list) => c.changeList = list;
#else
        const string DrawPage = nameof(Controller.ExtraInit);
        static readonly string[] pageUpdates = { nameof(Controller.ExtraUpdate), nameof(Controller.NormalUpdate) };
        const string Clicked = "_SettingClick_b__38_0";
        static Il2CppSystem.Collections.Generic.IEnumerable<Command> PageOf(Controller c) => c.extraList;
        static void SetPage(Controller c, Il2CppSystem.Collections.Generic.IEnumerable<Command> list) => c.extraList = list;
#endif

        static void ApplyCommand(Harmony harmony)
        {
            int hooked = 0;
            if (Hooks.Patch(harmony, AccessTools.Method(typeof(Controller), nameof(Controller.SetCommandData)),
                    typeof(CombatLog), postfix: nameof(AddToRowPage))) hooked++;
            if (Hooks.Patch(harmony, AccessTools.Method(typeof(Controller), DrawPage),
                    typeof(CombatLog), prefix: nameof(AddToRowPage))) hooked++;
            if (Hooks.Patch(harmony, AccessTools.Method(typeof(Controller), nameof(Controller.CommandEnableUpdate)),
                    typeof(CombatLog), postfix: nameof(EnableUpdate_Postfix))) hooked++;
            foreach (var update in pageUpdates)
                if (Hooks.Patch(harmony, AccessTools.Method(typeof(Controller), update), typeof(CombatLog), prefix: nameof(Update_Prefix)))
                    hooked++;
            if (Hooks.Patch(harmony, AccessTools.Method(typeof(Controller), Clicked), typeof(CombatLog),
                    prefix: nameof(Click_Prefix))) hooked++;
            foreach (var name in new[] { nameof(Content.SetCommandNameText), nameof(Content.UpdateView) })
                if (Hooks.Patch(harmony, AccessTools.Method(typeof(Content), name, new[] { typeof(Command) }), typeof(CombatLog),
                        postfix: nameof(Name_Postfix))) hooked++;
            CommandNote = $"{hooked} of {pageUpdates.Length + 6} hooks";
        }

        static bool IsLog(Command c) => c != null && c.Id == CommandId;

        static Command LogCommand()
        {
            if (command != null) return command;
            if (!GameText.Set(NameKey, Words.CombatLogName)) return null;
            command = new Command { Id = CommandId, MesIdName = NameKey, MesIdDescription = NameKey };
            return command;
        }

        // the page's list (the controller's changeList or extraList, which the game reads directly), with the log after
        // the game's entries: set when a character's commands are set and again before a page is drawn
        public static void AddToRowPage(Controller __instance)
        {
            try
            {
                if (__instance == null || !CaptureEnabled) return;
                var current = PageOf(__instance);
                IntPtr source = current?.Pointer ?? IntPtr.Zero;
                if (listWithLog != null && source == listWithLog.Pointer) return;
                var log = LogCommand();
                if (log == null) return;
                var list = current != null
                    ? new Il2CppSystem.Collections.Generic.List<Command>(current)
                    : new Il2CppSystem.Collections.Generic.List<Command>();
                for (int i = list.Count - 1; i >= 0; i--)
                    if (IsLog(list[i])) list.RemoveAt(i);
                list.Add(log);
                listSource = source;
                listWithLog = list;
                SetPage(__instance, list.Cast<Il2CppSystem.Collections.Generic.IEnumerable<Command>>());
            }
            catch (Exception e) { Hooks.WarnOnce("combat log command list", e); }
        }

        // the game names a command through its own tables, which don't have ours
        public static void Name_Postfix(Content __instance, Command command)
        {
            try
            {
                if (IsLog(command) && __instance?.view != null) __instance.view.SetCommandNameText(Words.CombatLogName);
            }
            catch (Exception e) { Hooks.WarnOnce("combat log command name", e); }
        }

        // the game greys a command it can't use; the log can always open
        public static void EnableUpdate_Postfix(Controller __instance)
        {
            try
            {
                var contents = __instance?.contentList;
                for (int i = 0; contents != null && i < contents.Count; i++)
                    if (IsLog(contents[i]?.TargetCommand) && !contents[i].IsEnable) contents[i].SetCommandEnable(true);
            }
            catch (Exception e) { Hooks.WarnOnce("combat log command enable", e); }
        }

        // Action on the log's entry opens the log; the game doesn't see that press
        public static bool Update_Prefix(Controller __instance)
        {
            try
            {
                if (open || !MenuKeys.Pressed(MenuKey.Action) || !IsLog(Focused(__instance))) return true;
                MenuKeys.Take(MenuKey.Action);
                Toggle();
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("combat log command", e); return true; }
        }

        public static bool Click_Prefix(Controller __instance, int index)
        {
            try
            {
                var contents = __instance?.contentList;
                if (contents == null || index < 0 || index >= contents.Count || !IsLog(contents[index]?.TargetCommand)) return true;
                if (!open) Toggle();
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("combat log command click", e); return true; }
        }

        static Command Focused(Controller controller)
        {
            var contents = controller?.contentList;
            int index = controller?.selectCursor?.Index ?? -1;
            return contents != null && index >= 0 && index < contents.Count ? contents[index]?.TargetCommand : null;
        }

        // tests: the Row page's entries and the one under the cursor
        static string DescribeCommands()
        {
            var controller = UnityEngine.Object.FindObjectOfType<Controller>();
            if (controller == null) return "command window: none";
            var names = new System.Collections.Generic.List<string>();
            var contents = controller.contentList;
            for (int i = 0; contents != null && i < contents.Count; i++)
            {
                var c = contents[i];
                if (c == null || !c.gameObject.activeInHierarchy) continue;
                names.Add($"{c.TargetCommand?.Id}:{GameText.Get(c.TargetCommand?.MesIdName) ?? c.TargetCommand?.MesIdName}{(c.IsEnable ? "" : " (off)")}");
            }
            return $"command window: state {controller.stateMachine?.Current}; cursor {controller.selectCursor?.Index}; " +
                   $"focused {Focused(controller)?.Id}; entries [{string.Join(", ", names)}]; {CommandNote}; " +
                   $"log command {(command != null ? "made" : "not made")}; row list ours {PageOf(controller)?.Pointer == listWithLog?.Pointer}";
        }
    }
}
