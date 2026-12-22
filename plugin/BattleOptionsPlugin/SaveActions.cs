using System;
using HarmonyLib;
using Last.Management;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using SaveKey = Il2CppSystem.Input.Key;

namespace BattleOptions
{
    sealed class SaveActions : Feature
    {
        const string CopyPrompt = "MSG_EXTRA_OPTIONS_COPY_SAVE";
        const string DeletePrompt = "MSG_EXTRA_OPTIONS_DELETE_SAVE";
        enum Step { Closed, Destination, ConfirmCopy, ConfirmDelete, Failed }

        static SaveWindowController window;
        static RectTransform layer;
        static RectTransform veil;
        static Button copyButton, deleteButton, previous, next, cancel, accept;
        static Text prompt, acceptLabel;
        static string status = "";
        static Font font;
        static Step step;
        static int source, destination, openedFrame;
        static int lastSelected = -1;
        static bool selectedHasSave, overwriteDestination;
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
        static bool OnSaveList => window != null && window.isActiveAndEnabled &&
            window.stateMachine?.Current == SaveWindowController.State.Select;

        public override void Apply(Harmony harmony)
        {
            MenuKeys.ApplyModal(harmony, () => step != Step.Closed && OnSaveList);
            Hooks.Patch(harmony, typeof(SaveWindowController), nameof(SaveWindowController.UpdateController),
                typeof(SaveActions), postfix: nameof(Updated));
        }

        internal static void RegisterTests()
        {
            Harness.Register("saveactions", _ =>
                OnSaveList && layer != null
                    ? $"save actions: selected {Selected}; {step}; {(step == Step.Closed ? status : prompt.text.Replace('\n', ' '))}"
                    : "save actions: closed", "saveactions: inspect the field Save screen");
        }

        public static void Updated(SaveWindowController __instance)
        {
            if (!__instance.isActiveAndEnabled ||
                __instance.stateMachine?.Current != SaveWindowController.State.Select) return;
            if (!ManualSaveSlots.CanEdit) return;
            if (window != __instance)
            {
                if (layer != null) UnityEngine.Object.Destroy(layer.gameObject);
                if (copyButton != null) UnityEngine.Object.Destroy(copyButton.gameObject);
                if (deleteButton != null) UnityEngine.Object.Destroy(deleteButton.gameObject);
                layer = null;
                copyButton = deleteButton = null;
                window = __instance;
                step = Step.Closed;
                lastSelected = -1;
            }
            if (layer == null) Build();
            if (layer == null) return;
            int selected = Selected;
            if (selected != lastSelected)
            {
                lastSelected = selected;
                selectedHasSave = ManualSaveSlots.HasSave(selected);
            }
            UpdatePrompts(selectedHasSave && step == Step.Closed);
            if (step == Step.Closed)
            {
                if (selectedHasSave && MenuKeys.Pressed(SaveKey.Left)) Begin(true);
                else if (selectedHasSave && MenuKeys.Pressed(SaveKey.Right)) Begin(false);
            }
            else if (Time.frameCount != openedFrame)
            {
                if (MenuKeys.Pressed(SaveKey.Cancel) || MenuKeys.Pressed(SaveKey.Menu)) Close();
                else if (MenuKeys.Pressed(SaveKey.Action)) Advance();
                else if (step == Step.Destination)
                {
                    if (MenuKeys.Pressed(SaveKey.Left)) Move(-1);
                    else if (MenuKeys.Pressed(SaveKey.Right)) Move(1);
                }
            }
        }

        public override void Update()
        {
            MenuKeys.UpdateModalRelease();
            if (layer == null || OnSaveList) return;
            if (step != Step.Closed) Close();
            lastSelected = -1;
            status = "";
            if (copyButton != null) copyButton.gameObject.SetActive(false);
            if (deleteButton != null) deleteButton.gameObject.SetActive(false);
        }

        static void UpdatePrompts(bool available)
        {
            if (copyButton == null || deleteButton == null)
            {
                var template = window.parentController?.KeyHelp?.GetComponentInChildren<KeyIconController>();
                if (template == null) return;
                if (deleteButton == null)
                    deleteButton = AddPrompt(template, DeletePrompt, "Delete Save", SaveKey.Right, () => Begin(false));
                if (copyButton == null)
                    copyButton = AddPrompt(template, CopyPrompt, "Copy Save", SaveKey.Left, () => Begin(true));
            }
            ShowPrompt(copyButton, "Copy Save", available);
            ShowPrompt(deleteButton, "Delete Save", available);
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

        static void Begin(bool copy)
        {
            if (step != Step.Closed || !OnSaveList || !ManualSaveSlots.HasSave(Selected)) return;
            status = "";
            source = destination = Selected;
            step = copy ? Step.Destination : Step.ConfirmDelete;
            openedFrame = Time.frameCount;
            if (copy) Move(1);
            else Present();
        }

        static void Move(int direction)
        {
            if (step != Step.Destination) return;
            do
            {
                int count = SaveSlotManager.SaveMaxSlotCount;
                destination = (destination - 1 + count + direction) % count + 1;
            } while (destination == source);
            Present();
        }

        static void Present()
        {
            bool choosing = step == Step.Destination;
            previous.gameObject.SetActive(choosing);
            next.gameObject.SetActive(choosing);
            cancel.gameObject.SetActive(step != Step.Failed);
            acceptLabel.text = step switch
            {
                Step.Destination => "Continue",
                Step.ConfirmDelete => "Delete",
                Step.Failed => "OK",
                _ => "Copy"
            };
            accept.GetComponent<RectTransform>().anchoredPosition = new Vector2(step == Step.Failed ? 0 : 120, -70);
            accept.image.color = step == Step.ConfirmDelete ? new Color(.52f, .17f, .20f) : new Color(.14f, .32f, .59f);
            prompt.text = step switch
            {
                Step.Destination => $"Copy File {source} to\nFile {destination} ({(ManualSaveSlots.HasSave(destination) ? "occupied" : "empty")})",
                Step.ConfirmCopy => overwriteDestination
                    ? $"Overwrite File {destination} with File {source}?"
                    : $"Copy File {source} to File {destination}?",
                Step.Failed => status,
                _ => $"Permanently delete File {source}?"
            };
            veil.gameObject.SetActive(true);
        }

        static void Advance()
        {
            if (!OnSaveList || step == Step.Closed) return;
            if (step == Step.Failed) { Close(); return; }
            if (step == Step.Destination)
            {
                overwriteDestination = ManualSaveSlots.HasSave(destination);
                step = Step.ConfirmCopy;
                openedFrame = Time.frameCount;
                Present();
                return;
            }

            bool deleting = step == Step.ConfirmDelete;
            try
            {
                if (deleting) ManualSaveSlots.Delete(source);
                else ManualSaveSlots.Copy(source, destination, overwriteDestination);
                status = deleting ? $"File {source} deleted" : $"Copied to File {destination}";
                Kit.Info($"[save actions] {status}");
            }
            catch (Exception e)
            {
                status = deleting ? "Could not delete save" : "Could not copy save";
                Kit.Warn($"[save actions] {status}: {e.Message}");
                step = Step.Failed;
                Present();
                return;
            }
            Close();
            lastSelected = -1;
            window.listController.UpdateView();
        }

        static void Close()
        {
            step = Step.Closed;
            veil.gameObject.SetActive(false);
            MenuKeys.ModalClosed();
        }

        static void Build()
        {
            var canvas = window.GetComponentInParent<Canvas>()?.rootCanvas;
            var sample = window.GetComponentInChildren<Text>();
            if (canvas == null || sample?.font == null) return;
            font = sample.font;

            layer = Rect(canvas.transform, "Extra Options Save Actions", new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
            layer.anchorMin = Vector2.zero;
            layer.anchorMax = Vector2.one;
            var overlay = layer.gameObject.AddComponent<Canvas>();
            overlay.overrideSorting = true;
            overlay.sortingOrder = 31000;
            layer.gameObject.AddComponent<GraphicRaycaster>();
            var center = new Vector2(.5f, .5f);
            veil = Rect(layer, "Save action confirmation", center, Vector2.zero, Vector2.zero);
            veil.anchorMin = Vector2.zero;
            veil.anchorMax = Vector2.one;
            Panel(veil, new Color(0, 0, 0, .70f));
            var border = Rect(veil, "Dialog frame", center, Vector2.zero, new Vector2(760, 270));
            Panel(border, new Color(.65f, .73f, .85f));
            var dialog = Rect(border, "Dialog", center, Vector2.zero, new Vector2(748, 258));
            Panel(dialog, new Color(.055f, .10f, .21f));
            prompt = Label(Rect(dialog, "Save action prompt", center, new Vector2(0, 48), new Vector2(620, 125)), "", 34);
            previous = AddButton(dialog, "←", center, new Vector2(-315, 25), new Vector2(65, 56), () => Move(-1));
            next = AddButton(dialog, "→", center, new Vector2(315, 25), new Vector2(65, 56), () => Move(1));
            cancel = AddButton(dialog, "Cancel", center, new Vector2(-120, -70), new Vector2(200, 56), Close);
            accept = AddButton(dialog, "Continue", center, new Vector2(120, -70), new Vector2(200, 56), Advance);
            acceptLabel = accept.GetComponentInChildren<Text>();
            veil.gameObject.SetActive(false);
        }

        static RectTransform Rect(Transform parent, string name, Vector2 anchor, Vector2 position, Vector2 size)
        {
            var gameObject = new GameObject(name);
            gameObject.layer = parent.gameObject.layer;
            var rect = gameObject.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = anchor;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            return rect;
        }

        static Image Panel(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        static Text Label(RectTransform rect, string value, int size)
        {
            var label = rect.gameObject.AddComponent<Text>();
            label.font = font;
            label.fontSize = size;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = Color.white;
            label.raycastTarget = false;
            label.text = value;
            return label;
        }

        static Button AddButton(Transform parent, string value, Vector2 anchor, Vector2 position, Vector2 size, Action action)
        {
            var rect = Rect(parent, value, anchor, position, size);
            var image = Panel(rect, new Color(.14f, .32f, .59f));
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener((UnityAction)(() => action()));
            Label(Rect(rect, "Label", new Vector2(.5f, .5f), Vector2.zero, size), value, 28);
            return button;
        }
    }
}
