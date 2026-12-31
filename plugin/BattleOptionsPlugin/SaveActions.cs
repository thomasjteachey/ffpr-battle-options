using System;
using HarmonyLib;
using Last.Defaine.Audio;
using Last.Management;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using SaveKey = Il2CppSystem.Input.Key;
using State = Last.UI.KeyInput.SaveWindowController.State;

namespace BattleOptions
{
    // Copy and Delete on the Save screen. The questions are the game's own: the window that asks before a file is
    // saved over (SavePopup) with our words and answers in it, so the frame, the file it shows, the hand, the grey hand left
    // in the list, the button bar and the sounds are the game's in every font and Interface Style. A copy's destination is
    // chosen in the list itself, with a grey hand on the file being copied.
    sealed class SaveActions : Feature
    {
        const string CopyPrompt = "MSG_EXTRA_OPTIONS_COPY_SAVE";
        const string DeletePrompt = "MSG_EXTRA_OPTIONS_DELETE_SAVE";
        enum Step { Closed, Destination, ConfirmCopy, ConfirmDelete, Failed }

        static SaveWindowController window;
        static Button copyButton, deleteButton;
        static string status = "";
        static Step step;
        static int source, destination;
        static int lastSelected = -1;
        static bool selectedHasSave, overwrite, promptsShown;
        static bool dressed;                 // the question's window has our words
        static bool listening;               // the list's Confirm and Back are ours (choosing a destination)
        static Il2CppSystem.Action listAction, listCancel;   // the game's own
        static Il2CppSystem.Action windowNo;
        static string windowNoText;
        static Last.UI.Cursor sourceHand;    // the grey hand on the file being copied
        static SaveWindowController failedWindow;

        internal static bool Asking => step is Step.ConfirmCopy or Step.ConfirmDelete or Step.Failed;
        static bool TurnedOn => Settings.SaveActions?.Value != false;
        // Erasing a file, or saving over one, opens on Cancel: one stray Right and the usual "save here" press can't do it.
        static bool Destructive => step == Step.ConfirmDelete || step == Step.ConfirmCopy && overwrite;
        static State Current => window?.stateMachine?.Current ?? State.None;
        static bool Shown => window != null && window.isActiveAndEnabled && Current != State.None;

        static int Selected
        {
            get
            {
                var list = window?.listController;
                int index = list?.selectCursor?.Index ?? -1;
                var slots = list?.DataList;
                return slots != null && index >= 0 && index < slots.Count ? slots[index]?.Id ?? 0 : 0;
            }
        }

        public override void Apply(Harmony harmony)
        {
            // from the press that asks until our words are in the window, the game reads no key
            MenuKeys.ApplyModal(harmony, () => Asking && !dressed);
            Hooks.Patch(harmony, typeof(SaveWindowController), nameof(SaveWindowController.UpdateController),
                typeof(SaveActions), postfix: nameof(Updated));
            // Copy and Delete are in the bar on the frame it opens, not one later (the other hints would shift to make room)
            Hooks.Patch(harmony, typeof(SaveWindowController), nameof(SaveWindowController.SetActive),
                typeof(SaveActions), postfix: nameof(Opened));
        }

        internal static void RegisterTests()
        {
            Harness.Register("saveactions", _ =>
            {
                if (!Shown) return "save actions: closed";
                string now = step switch
                {
                    Step.Closed => status,
                    Step.Destination => $"copying File {Number(source)}; grey hand {(sourceHand != null && sourceHand.gameObject.activeInHierarchy ? "shown" : "off")}",
                    _ => !dressed ? "opening" : Describe(window.savePopup)
                };
                bool left = !Asking && window.savePopup.gameObject.activeInHierarchy;
                return $"save actions: selected {Number(Selected)}; {step}{(left ? " but its window is still up" : "")}; {now}";
            }, "saveactions: inspect the field Save screen");
        }

        static string Describe(SavePopup popup)
        {
            int at = popup.selectCursor.Index;
            var list = window.listController.selectCursor;
            return $"{popup.ContentTitle} | {popup.Message}; on {popup.commandList[at].Text.text}; the list's hand is {(list != null && list.IsFocus ? "grey" : "white")}";
        }

        public static void Opened(SaveWindowController __instance, bool __0)
        {
            if (__0) Track(__instance, false);
        }

        public static void Updated(SaveWindowController __instance)
        {
            if (__instance.isActiveAndEnabled) Track(__instance, true);
        }

        static void Track(SaveWindowController __instance, bool keys)
        {
            if (!TurnedOn || !ManualSaveSlots.CanEdit || __instance == failedWindow)
            {
                if (window == __instance) Stop();
                return;
            }
            try
            {
                if (window != __instance)
                {
                    Discard();
                    window = __instance;
                }
                var state = Current;
                if (Asking)
                {
                    if (state == State.popup && !dressed) Dress();
                    if (state != State.Select) HidePrompts();   // with the game's own bar for it, not a frame before
                    if (state != State.Select || !dressed) return;
                    Undress();
                    step = Step.Closed;   // the window has gone some other way
                }
                if (state != State.Select) { HidePrompts(); listening = false; return; }

                int selected = Selected;
                if (selected != lastSelected)
                {
                    lastSelected = selected;
                    selectedHasSave = SaveFiles.HasSave(selected);
                }
                if (step == Step.Destination) { Listen(); ShowSource(); }
                UpdatePrompts();
                if (!keys || step != Step.Closed || !selectedHasSave) return;
                if (MenuKeys.Pressed(SaveKey.Left)) Begin(true);
                else if (MenuKeys.Pressed(SaveKey.Right)) Begin(false);
            }
            catch (Exception e)
            {
                // Off for this Save screen, which goes back to its list
                Hooks.WarnOnce("save actions", e);
                bool asking = Asking;
                Discard();
                failedWindow = __instance;
                if (asking) Leave(__instance);
            }
        }

        public override void Update()
        {
            MenuKeys.UpdateModalRelease();
            if (window == null || Shown) return;
            Stop();
            lastSelected = -1;
            status = "";
        }

        // Nothing asked and nothing chosen any more, as when the Save screen closes
        static void Stop()
        {
            HidePrompts();
            Undress();
            Unlisten();
            step = Step.Closed;
        }

        // Everything built for the last Save screen goes, so the next one starts clean.
        static void Discard()
        {
            try { Stop(); } catch (Exception e) { Hooks.WarnOnce("save actions stop", e); }
            step = Step.Closed;
            dressed = listening = promptsShown = false;
            if (copyButton != null) UnityEngine.Object.Destroy(copyButton.gameObject);
            if (deleteButton != null) UnityEngine.Object.Destroy(deleteButton.gameObject);
            if (sourceHand != null) UnityEngine.Object.Destroy(sourceHand.gameObject);
            copyButton = deleteButton = null;
            sourceHand = null;
            lastSelected = -1;
        }

        static void Sound(int id) => AudioManager.Instance?.PlaySe(id, 0f, 0f, 0f);

        // the number the player sees (More Save Files' slots have ids of their own)
        static int Number(int slot) => MoreSaves.FileNumber(slot);

        // --- the button bar --------------------------------------------------------------------------------------------

        static void HidePrompts()
        {
            if (!promptsShown) return;
            promptsShown = false;
            if (copyButton != null) copyButton.gameObject.SetActive(false);
            if (deleteButton != null) deleteButton.gameObject.SetActive(false);
        }

        static void UpdatePrompts()
        {
            if (copyButton == null || deleteButton == null)
            {
                var template = window.parentController?.KeyHelp?.GetComponentInChildren<KeyIconController>();
                if (template == null) return;
                if (deleteButton == null)
                    deleteButton = AddPrompt(template, DeletePrompt, "Delete", SaveKey.Right, () => Begin(false));
                if (copyButton == null)
                    copyButton = AddPrompt(template, CopyPrompt, "Copy", SaveKey.Left, () => Begin(true));
            }
            bool choosing = step == Step.Destination;
            ShowPrompt(copyButton, "Copy", !choosing && selectedHasSave);
            ShowPrompt(deleteButton, "Delete", !choosing && selectedHasSave);
            promptsShown = true;
        }

        static void ShowPrompt(Button button, string label, bool available)
        {
            if (button == null) return;
            button.gameObject.SetActive(true);
            button.interactable = available;
            button.GetComponent<CanvasGroup>().alpha = available ? 1f : .45f;
            // Key help can redraw its icons when the input device changes.
            var text = button.GetComponent<KeyIconController>().view?.KeyText;
            if (text != null && text.text != label)
            {
                text.text = label;
                text.gameObject.SetActive(true);
            }
        }

        static Button AddPrompt(KeyIconController template, string id, string label, SaveKey key, Action action)
        {
            if (!GameText.Set(id, label)) return null;
            var icon = UnityEngine.Object.Instantiate(template, template.transform.parent, false);
            icon.name = label + " key help";
            icon.transform.SetAsFirstSibling();
            icon.Initialize(false);
            icon.SetIconData(KeyHelpIconManager.CreateIconData(id, false, new[] { key }));
            var button = icon.gameObject.AddComponent<Button>();
            var hitArea = icon.gameObject.AddComponent<Image>();
            hitArea.color = Color.clear;
            button.targetGraphic = hitArea;
            button.transition = Selectable.Transition.None;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener((UnityAction)(() => action()));
            icon.gameObject.AddComponent<CanvasGroup>();
            return button;
        }

        // --- choosing --------------------------------------------------------------------------------------------------

        static void Begin(bool copy)
        {
            if (step != Step.Closed || Current != State.Select || !SaveFiles.HasSave(Selected)) return;
            status = "";
            source = destination = Selected;
            Sound(SystemSeDefine.ChoiceId);
            if (!copy) { Ask(Step.ConfirmDelete); return; }
            step = Step.Destination;
            Listen();
            MoreSaves.GoTo(window.listController, Offered());
            ShowSource();
        }

        // A copy is first offered the next empty file, or the next file when all are taken.
        static int Offered()
        {
            int count = MoreSaves.FileCount;
            int After(int by) => MoreSaves.SlotOf((Number(source) - 1 + by) % count + 1);
            for (int by = 1; by < count; by++)
                if (!SaveFiles.HasSave(After(by))) return After(by);
            return After(1);
        }

        // The list's Confirm and Back, which the game sets each time it comes back to the list
        static void Listen()
        {
            if (listening) return;
            var list = window.listController;
            listAction = list.OnKeyAction;
            listCancel = list.OnKeyCancel;
            list.OnKeyAction = (Action)Chosen;
            list.OnKeyCancel = (Action)Unchosen;
            listening = true;
        }

        static void Unlisten()
        {
            if (sourceHand != null) sourceHand.gameObject.SetActive(false);
            var list = window?.listController;
            if (listening && list != null)
            {
                list.OnKeyAction = listAction;
                list.OnKeyCancel = listCancel;
            }
            listening = false;
        }

        static void Chosen()
        {
            try
            {
                if (step != Step.Destination) return;
                destination = Selected;
                if (destination == source || !MoreSaves.IsFile(destination)) { Sound(SystemSeDefine.BeepId); return; }
                Sound(SystemSeDefine.ChoiceId);
                overwrite = SaveFiles.HasSave(destination);
                Ask(Step.ConfirmCopy);
            }
            catch (Exception e) { Hooks.WarnOnce("save actions choose", e); }
        }

        // Back: the hand on the file it was on (the game plays the sound)
        static void Unchosen()
        {
            try
            {
                Unlisten();
                step = Step.Closed;
                MoreSaves.GoTo(window.listController, source);
            }
            catch (Exception e) { Hooks.WarnOnce("save actions back", e); }
        }

        // The file being copied keeps a grey hand, as every menu a choice was made in does.
        static void ShowSource()
        {
            var list = window.listController;
            var rows = list.contentList;
            int row = -1;
            for (int i = 0; i < list.DataList.Count && i < rows.Count; i++) if (list.DataList[i]?.Id == source) { row = i; break; }
            var at = row < 0 || row == list.selectCursor.Index ? null : rows[row].view?.focusCursorParent;
            if (at == null)
            {
                if (sourceHand != null) sourceHand.gameObject.SetActive(false);
                return;
            }
            if (sourceHand == null)
            {
                sourceHand = Last.UI.Cursor.Genelate(at, false);
                if (sourceHand == null) return;
            }
            if (sourceHand.gameObject.activeSelf && sourceHand.transform.parent == at.transform) return;
            sourceHand.gameObject.SetActive(true);
            sourceHand.SetSource(at);
            sourceHand.SetParent(at, true);
            sourceHand.SetFocus(true);
        }

        // --- the questions -----------------------------------------------------------------------------------------------

        static void Ask(Step question)
        {
            step = question;
            dressed = false;
            var list = window.listController;
            list.SetFocus(true);   // its hand turns grey
            // the game shows the list's chosen file in the window, and expects one that holds a save
            list.CurrentSlotData = SaveSlotManager.Instance().GetTargetSaveSlotData(Pictured);
            MenuKeys.ModalClosed();   // the press that asked doesn't also answer
            window.isReset = false;
            window.nextState = State.popup;
        }

        // the file the window shows: the one that would be lost, or the one an empty file gets
        static int Pictured => step == Step.ConfirmCopy && overwrite ? destination : source;

        static void Dress()
        {
            var popup = window.savePopup;
            if (windowNoText == null)
            {
                windowNo = popup.OnNegativeAction;
                windowNoText = popup.commandList[1].Text.text;
            }
            bool failed = step == Step.Failed;
            if (!failed)
            {
                popup.SetDataName(Pictured);
                popup.SetData(SaveSlotManager.Instance().GetTargetSaveSlotData(Pictured));
            }
            popup.SetEnableSaveContent(!failed);
            popup.ContentTitle = step switch
            {
                Step.ConfirmDelete => "Delete Save",
                Step.ConfirmCopy => $"Copy File {Number(source)} to File {Number(destination)}",
                _ => destination == source ? "Delete Save" : "Copy Save"
            };
            popup.Message = step switch
            {
                Step.ConfirmDelete => "Permanently delete this file?",
                Step.ConfirmCopy => overwrite ? "Overwrite this file?" : $"Copy this file to File {Number(destination)}?",
                _ => status
            };
            popup.SetEnablePositiveCommand(!failed);
            popup.SetPositiveCommand(step == Step.ConfirmDelete ? "Delete" : "Copy", (Action)Answer);
            popup.SetNegativeCommand(failed ? "Close" : "Cancel", (Action)Back);
            popup.selectCursor.Index = failed || Destructive ? 1 : 0;
            popup.SetCommandSelectCursor();
            popup.UpdateFocus();
            dressed = true;
        }

        // The window as the game left it: it writes everything but its No again whenever it asks.
        static void Undress()
        {
            var popup = window?.savePopup;
            if (windowNoText != null && popup != null)
            {
                popup.SetNegativeCommand(windowNoText, windowNo);
                popup.SetEnablePositiveCommand(true);
                popup.SetEnableSaveContent(true);
            }
            windowNoText = null;
            windowNo = null;
            dressed = false;
        }

        // back to the list, with the hand where it is, as the game's own No does it
        static void Leave(SaveWindowController to)
        {
            to.parentController.SetKeyHelpParent();
            to.SetPopupActive(false);
            to.isReset = false;
            to.nextState = State.Select;
        }

        static void Back()
        {
            try
            {
                bool choosing = step == Step.ConfirmCopy;
                Undress();
                listening = false;
                step = choosing ? Step.Destination : Step.Closed;
            }
            catch (Exception e) { Hooks.WarnOnce("save actions back", e); }
            Leave(window);
        }

        static void Answer()
        {
            if (!dressed || step is not (Step.ConfirmDelete or Step.ConfirmCopy)) return;
            bool deleting = step == Step.ConfirmDelete;
            try
            {
                if (deleting) SaveFiles.Delete(source);
                else SaveFiles.Copy(source, destination, overwrite);
                status = deleting ? $"File {Number(source)} deleted" : $"Copied to File {Number(destination)}";
                Kit.Info($"[save actions] {status}");
            }
            catch (Exception e)
            {
                status = deleting ? "Could not delete this file." : "Could not copy this file.";
                Kit.Warn($"[save actions] {status}: {e.Message}");
                step = Step.Failed;
                Dress();
                return;
            }
            Undress();
            Unlisten();
            step = Step.Closed;
            lastSelected = -1;
            Leave(window);
        }
    }
}
