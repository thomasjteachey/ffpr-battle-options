using System;
using HarmonyLib;
using Last.Defaine.Audio;
using Last.Management;
using Last.UI;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // Retry Battle in the battle's pause menu: a line of its own above Return to Title Screen, which asks first as that one does.
    //
    // The menu's lines are a list its cursor walks over; what Confirm does goes by place in it (0 back to the battle, 1 the
    // controls, 2 the title). Ours stands third, and only while the game reads the menu's keys (BeforePauseKeys,
    // AfterPauseKeys): everything else that writes to the list by place, a new battle's set-up too, finds its own three.
    // Confirm on ours never reaches the game; for Confirm on the title the list stays as it was, with the cursor on its place.
    sealed partial class RetryBattle
    {
        sealed class PauseLine
        {
            public BattlePauseController Menu;
            public CommonCommandContentController Line;
            public UnityEngine.UI.VerticalLayoutGroup Rows;   // lays the lines out
            public float Gap;
            public Vector2 Size;
        }

        const int OurPlace = 2;
        static PauseLine pauseLine;
        static bool fromPause;    // the restart that runs was asked for in the pause menu
        static bool ours, title;  // while the keys are read: our line is in the list; the title has its own place back

        static bool HookPause(Harmony harmony) =>
            Hooks.Patch(harmony, typeof(BattlePauseController), "UpdateView", typeof(RetryBattle), prefix: nameof(BeforePauseOpens))
            && Hooks.Patch(harmony, typeof(BattlePauseController), "UpdateSelect", typeof(RetryBattle),
                prefix: nameof(BeforePauseKeys), postfix: nameof(AfterPauseKeys));

        // a battle of ours, being fought, stands paused
        static bool PauseOffered => start?.Controller != null && step == Step.None && Offered && Phase() == "Play" &&
                                    BattleUIManager.Instance?.IsPause() == true;

        // The menu opens: the cursor may still be on the place we gave the title, which its own list doesn't have.
        public static void BeforePauseOpens(BattlePauseController __instance)
        {
            if (!Hooks.IsA<BattlePauseController>(__instance)) return;
            try { TakeOut(__instance); }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.BeforePauseOpens", e); }
        }

        // every frame of the open menu
        public static bool BeforePauseKeys(BattlePauseController __instance)
        {
            if (!Hooks.IsA<BattlePauseController>(__instance)) return true;
            ours = title = false;
            try
            {
                if (fromPause && step != Step.None) return false;     // the picture goes dark: no more keys
                if (__instance.backToTitlePopup != null) return true; // a question is up
                var lines = __instance.view?.commandControllerList;
                var cursor = __instance.selectCommandCursor;
                if (!PauseOffered || cursor == null || lines?.Count != 3) { TakeOut(__instance); return true; }
                Show(__instance, lines[OurPlace]);
                bool confirm = __instance.isActivePauseMenu && MenuKeys.Pressed(Il2CppSystem.Input.Key.Action);
                if (confirm && cursor.Index == OurPlace)
                {
                    AudioManager.Instance?.PlaySe(SystemSeDefine.ChoiceId, 0f, 0f, 0f);
                    Ask(__instance);
                    return false;
                }
                if (confirm && cursor.Index == OurPlace + 1)
                {
                    cursor.Index = OurPlace;
                    title = true;
                    return true;
                }
                lines.Insert(OurPlace, pauseLine.Line);
                ours = true;
            }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.BeforePauseKeys", e); }
            return true;
        }

        public static void AfterPauseKeys(BattlePauseController __instance)
        {
            if (!ours && !title) return;
            try
            {
                if (ours) __instance.view.commandControllerList.RemoveAt(OurPlace);
                if (title) __instance.selectCommandCursor.Index = OurPlace + 1;
            }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.AfterPauseKeys", e); }
            ours = title = false;
        }

        static void Show(BattlePauseController menu, CommonCommandContentController last)
        {
            if (pauseLine?.Line == null || pauseLine.Menu.Pointer != menu.Pointer) pauseLine = MakeLine(menu, last);
            var line = pauseLine.Line;
            if (line.gameObject.activeSelf && line.Name == Words.RetryBattleName) return;
            Space(true);
            line.gameObject.SetActive(true);
            line.SetName(Words.RetryBattleName);
            line.SetEnable(true);
            line.SetFocus(false);
        }

        static void TakeOut(BattlePauseController menu)
        {
            var cursor = menu.selectCommandCursor;
            if (cursor != null && cursor.Index > OurPlace) cursor.Index = 0;
            if (pauseLine?.Line == null || !pauseLine.Line.gameObject.activeSelf) return;
            pauseLine.Line.gameObject.SetActive(false);
            Space(false);
        }

        // Three lines fill the window with a gap between them; four fill it without, as the battle's own command list does.
        // In FF I-III the column is only two lines high (three spill over it, centred), so for four it takes the window's room.
        static void Space(bool four)
        {
            var rows = pauseLine.Rows;
            if (rows == null) return;
            var column = rows.GetComponent<RectTransform>();
            column.sizeDelta = pauseLine.Size;
            rows.spacing = pauseLine.Gap;
            if (!four) return;
            float room = column.parent.GetComponent<RectTransform>().rect.height, line = pauseLine.Line.GetComponent<RectTransform>().rect.height;
            if (column.rect.height < room) column.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, room);
            rows.spacing = Mathf.Min(pauseLine.Gap, Mathf.Max(0, (room - 4 * line) / 3));
        }

        static PauseLine MakeLine(BattlePauseController menu, CommonCommandContentController title)
        {
            var copy = UnityEngine.Object.Instantiate(title.gameObject, title.transform.parent, false);
            copy.name = "retry_battle";
            foreach (var cursor in copy.GetComponentsInChildren<Last.UI.Cursor>(true)) UnityEngine.Object.Destroy(cursor.gameObject);
            copy.transform.SetSiblingIndex(title.transform.GetSiblingIndex());
            var rows = title.transform.parent.GetComponent<UnityEngine.UI.VerticalLayoutGroup>();
            return new PauseLine { Menu = menu, Line = copy.GetComponent<CommonCommandContentController>(), Rows = rows,
                Gap = rows?.spacing ?? 0, Size = rows?.GetComponent<RectTransform>().sizeDelta ?? Vector2.zero };
        }

        // the game's own question before the title, with our words and our answer to Yes
        static void Ask(BattlePauseController menu)
        {
            menu.OpenBackToTitlePopup();
            var question = menu.backToTitlePopup;
            if (question == null) return;
            question.Message = Words.RetryBattleAsk;
            question.OnPositiveAction = (Action)(() =>
            {
                try
                {
                    question.Close();
                    menu.backToTitlePopup = null;
                    if (step != Step.None || start == null) return;
                    fromPause = true;
                    Kit.Info($"[retry] battle {start.Party}: again, from the pause menu");
                    Go(Step.Dark);
                }
                catch (Exception e) { Hooks.WarnOnce("RetryBattle.Ask", e); }
            });
        }

        // The game's own way out of the pause (UpdateController puts the menu away and lets an event's countdown run), and the
        // sound it held back: the battle's effects end here, and its music ends with the battle.
        static void Unpause()
        {
            var ui = BattleUIManager.Instance;
            if (ui != null && ui.IsPause())
            {
                ui.Unpause(false);
                ui.UpdateController();
            }
            var audio = AudioManager.Instance;
            var held = audio?.suspendedInstances;
            if (held == null || held.Count == 0) return;
            audio.StopAllSuspendedSe(0);   // (takes the sounds off that list, and ResumeAll wants all three kinds on it)
            held[Last.Management.AudioType.SE] = new Il2CppSystem.Collections.Generic.List<int>();
            audio.ResumeAll();
        }

        static BattlePauseController PauseMenu()
        {
            var ui = BattleUIManager.Instance;
            return ui != null && ui.IsPause() && ui.pauseController != null && ui.pauseController.isActiveAndEnabled ? ui.pauseController : null;
        }

        // the pause menu's lines as they stand, the one under the cursor in brackets
        static string PauseLines()
        {
            var menu = PauseMenu();
            if (menu == null) return "";
            if (menu.backToTitlePopup != null) return $"; pause question '{menu.backToTitlePopup.Message.Replace("\n", "/")}', line {menu.backToTitlePopup.selectCursor?.Index}";
            var said = new System.Collections.Generic.List<string>();
            var lines = new System.Collections.Generic.List<CommonCommandContentController>();
            foreach (var line in menu.view.commandControllerList) lines.Add(line);
            if (pauseLine?.Line != null && pauseLine.Line.gameObject.activeInHierarchy) lines.Insert(OurPlace, pauseLine.Line);
            for (int i = 0; i < lines.Count; i++)
                said.Add(menu.selectCommandCursor.Index == i ? $"[{lines[i].CommandText?.text}]" : lines[i].CommandText?.text);
            return $"; pause menu: {string.Join(" | ", said)}" + (pauseLine?.Rows == null ? "" : $" (gap {pauseLine.Gap} now {pauseLine.Rows.spacing})");
        }
    }
}
