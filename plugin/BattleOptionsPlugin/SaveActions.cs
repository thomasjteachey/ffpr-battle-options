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
        enum Step { Closed, Destination, ConfirmCopy, ConfirmDelete }

        static SaveWindowController window;
        static RectTransform layer;
        static RectTransform veil;
        static Button copyButton, deleteButton, previous, next, accept;
        static Text prompt, acceptLabel, status;
        static Font font;
        static Step step;
        static int source, destination, openedFrame;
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
                    ? $"save actions: selected {Selected}; {step}; {(step == Step.Closed ? status.text : prompt.text.Replace('\n', ' '))}"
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
                layer = null;
                window = __instance;
                step = Step.Closed;
            }
            if (layer == null) Build();
            if (layer == null) return;
            layer.gameObject.SetActive(true);
            bool available = ManualSaveSlots.HasSave(Selected);
            copyButton.interactable = deleteButton.interactable = available && step == Step.Closed;
            if (step == Step.Closed)
            {
                if (available && MenuKeys.Pressed(SaveKey.Left)) Begin(true);
                else if (available && MenuKeys.Pressed(SaveKey.Right)) Begin(false);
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
            status.text = "";
            layer.gameObject.SetActive(false);
        }

        static void Begin(bool copy)
        {
            if (step != Step.Closed || !OnSaveList || !ManualSaveSlots.HasSave(Selected)) return;
            status.text = "";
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
            acceptLabel.text = choosing ? "Continue" : step == Step.ConfirmDelete ? "Delete" : "Copy";
            accept.image.color = step == Step.ConfirmDelete ? new Color(.52f, .17f, .20f) : new Color(.14f, .32f, .59f);
            prompt.text = step switch
            {
                Step.Destination => $"Copy File {source} to\nFile {destination} ({(ManualSaveSlots.HasSave(destination) ? "occupied" : "empty")})",
                Step.ConfirmCopy => ManualSaveSlots.HasSave(destination)
                    ? $"Overwrite File {destination} with File {source}?"
                    : $"Copy File {source} to File {destination}?",
                _ => $"Permanently delete File {source}?"
            };
            veil.gameObject.SetActive(true);
        }

        static void Advance()
        {
            if (!OnSaveList || step == Step.Closed) return;
            if (step == Step.Destination)
            {
                step = Step.ConfirmCopy;
                openedFrame = Time.frameCount;
                Present();
                return;
            }

            bool deleting = step == Step.ConfirmDelete;
            try
            {
                if (deleting) ManualSaveSlots.Delete(source);
                else ManualSaveSlots.Copy(source, destination, overwrite: true);
                status.text = deleting ? $"File {source} deleted" : $"Copied to File {destination}";
                Kit.Info($"[save actions] {status.text}");
            }
            catch (Exception e)
            {
                status.text = deleting ? "Could not delete save" : "Could not copy save";
                Kit.Warn($"[save actions] {status.text}: {e.Message}");
            }
            Close();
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
            var top = new Vector2(.5f, 1);
            copyButton = AddButton(layer, "←  Copy Save", top, new Vector2(-128, -30), new Vector2(235, 48), () => Begin(true));
            deleteButton = AddButton(layer, "Delete Save  →", top, new Vector2(128, -30), new Vector2(235, 48), () => Begin(false));
            status = Label(Rect(layer, "Save action result", top, new Vector2(445, -30), new Vector2(380, 48)), "", 25);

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
            AddButton(dialog, "Cancel", center, new Vector2(-120, -70), new Vector2(200, 56), Close);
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
