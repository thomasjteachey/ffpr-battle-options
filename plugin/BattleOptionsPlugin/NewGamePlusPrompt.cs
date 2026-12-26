using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Last.Defaine;
using Last.Management;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;
using UnityEngine.UI;
using MenuKey = Il2CppSystem.Input.Key;
using UiText = UnityEngine.UI.Text;

namespace BattleOptions
{
    // The title's question when New Game is chosen and a finished file is there: a plain new game or New Game+ from one
    // of those files. The hand starts on the plain one, so the usual two presses still start the usual game. Left and
    // Right pick the file. Nothing is asked without a finished file.
    static class NewGamePlusPrompt
    {
        enum Row { NewGame, NewGamePlus, Cancel }

        static readonly Color Chosen = new Color(1f, 0.87f, 0.1f);   // the title's own yellow for its chosen line
        static bool open, passing;
        static readonly FreshKeys keys = new FreshKeys();   // the press that chose New Game doesn't also answer the question
        static int openedFrame, row, file;
        static List<SaveSlotData> files = new List<SaveSlotData>();
        static TitleWindowController title;
        static MethodBase command;
        static object[] commandArgs;
        static GameObject layer;
        static RectTransform window, fingerAnchor;
        static readonly List<UiText> labels = new List<UiText>();
        static Last.UI.Cursor finger;

        internal static void Apply(Harmony harmony)
        {
            MenuKeys.ApplyModal(harmony, () => open);
            Hooks.Patch(harmony, AccessTools.Method(typeof(TitleWindowController), nameof(TitleWindowController.SetCommand)),
                typeof(NewGamePlusPrompt), prefix: nameof(SetCommand_Prefix));
        }

        public static bool SetCommand_Prefix(TitleWindowController __instance, MethodBase __originalMethod, object[] __args)
        {
            try
            {
                if (__args.Length == 0 || __args[0] is not TitleCommandId id) return true;
                if (id != TitleCommandId.NewGame) { NewGamePlus.Cancelled(); return true; }
                if (passing) return true;
                if (open) return false;
                if (TestRun.Running && NewGamePlus.BeginTest()) return true;
                files = NewGamePlus.Wanted ? NewGamePlus.Finished() : new List<SaveSlotData>();
                if (files.Count == 0) { NewGamePlus.Begin(null); return true; }
                title = __instance;
                command = __originalMethod;
                commandArgs = __args.ToArray();
                row = file = 0;
                if (!Create()) { NewGamePlus.Begin(null); return true; }
                open = true;
                openedFrame = Time.frameCount;
                keys.Spend();
                return false;
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("new game+ question", e);
                Close();
                return true;
            }
        }

        internal static void Tick()
        {
            keys.Update();
            if (!open) return;
            try
            {
                MenuKeys.UpdateModalRelease();
                if (title == null || !title.gameObject.activeInHierarchy || layer == null) { Close(); return; }
                if (Time.frameCount != openedFrame)
                {
                    if (keys.Pressed(MenuKey.Cancel)) { Close(); return; }
                    if (keys.Pressed(MenuKey.Up)) Move(-1);
                    else if (keys.Pressed(MenuKey.Down)) Move(1);
                    else if (keys.Pressed(MenuKey.Left)) Turn(-1);
                    else if (keys.Pressed(MenuKey.Right)) Turn(1);
                    else if (keys.Pressed(MenuKey.Action)) { Choose(); return; }
                }
                Draw();
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("new game+ window", e);
                Close();
            }
        }

        static void Move(int by) => row = (row + by + 3) % 3;

        static void Turn(int by)
        {
            if (row == (int)Row.NewGamePlus) file = (file + by + files.Count) % files.Count;
        }

        static void Choose()
        {
            var picked = (Row)row;
            Close();
            if (picked == Row.Cancel) return;
            NewGamePlus.Begin(picked == Row.NewGamePlus ? files[file] : null);
            passing = true;
            try { command.Invoke(title, commandArgs); }
            finally { passing = false; }
        }

        static void Close()
        {
            if (layer != null) UnityEngine.Object.Destroy(layer);
            layer = null;
            finger = null;
            labels.Clear();
            if (!open) return;
            open = false;
            MenuKeys.ModalClosed();
        }

        static bool Create()
        {
            var canvas = title.GetComponentInParent<Canvas>()?.rootCanvas;
            var sample = title.GetComponentsInChildren<UiText>(true).FirstOrDefault(t => t != null && t.font != null && !string.IsNullOrWhiteSpace(t.text));
            if (canvas == null || sample == null) return false;
            layer = MissablesWindow.Layer(canvas.transform, "Extra Options New Game+", 30000);
            var root = layer.GetComponent<RectTransform>();
            EnemyAtb.Part(root, "Shade", new Color(0f, 0f, 0f, 0.6f), out var shade);
            shade.raycastTarget = true;
            float height = root.rect.height > 0f ? root.rect.height : 1080f, size = Mathf.Round(height * 36f / 1080f), line = size * 1.6f;
            float wide = size * 27f, tall = line * 6.6f;
            window = MissablesWindow.Box(root, "Window", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            window.sizeDelta = new Vector2(wide, tall);
            var backingRect = EnemyAtb.Part(window, "Backing", new Color(0.03f, 0.04f, 0.10f), out var backing);
            backingRect.offsetMin = new Vector2(4f, 4f);
            backingRect.offsetMax = new Vector2(-4f, -4f);
            EnemyAtb.Part(window, "Fill", Color.clear, out var back);
            EnemyAtb.Part(window, "Frame", Color.clear, out var frame);
            var theme = BattleWindowStyle.ThemeFrame();
            CombatLog.PanelFrame(title.gameObject, theme, backing, back, frame);
            if (theme == null && !frame.enabled)
            {
                // the title has none of the games' windows to borrow a frame from: a plain light edge
                backing.enabled = false;
                frame.enabled = true;
                frame.color = new Color(0.86f, 0.89f, 0.96f);
                frame.transform.SetSiblingIndex(back.transform.GetSiblingIndex());
                back.rectTransform.offsetMin = new Vector2(4f, 4f);
                back.rectTransform.offsetMax = new Vector2(-4f, -4f);
            }
            labels.Clear();
            for (int i = 0; i < 4; i++)
            {
                var rect = EnemyAtb.NewText(window, i < 3 ? ((Row)i).ToString() : "What carries over", i < 3 ? TextAnchor.MiddleLeft : TextAnchor.UpperLeft, out var label);
                rect.anchorMin = new Vector2(0f, 1f);
                rect.anchorMax = Vector2.one;
                float y = i < 3 ? line * (0.5f + i) : line * 3.8f;
                rect.offsetMin = new Vector2(i < 3 ? size * 3f : size, -(y + (i < 3 ? line : line * 2.5f)));
                rect.offsetMax = new Vector2(-size, -y);
                label.font = sample.font;
                label.fontStyle = sample.fontStyle;
                label.fontSize = Mathf.RoundToInt(i < 3 ? size : size * 0.8f);
                label.supportRichText = false;
                label.horizontalOverflow = i < 3 ? HorizontalWrapMode.Overflow : HorizontalWrapMode.Wrap;
                if (i == 3) label.color = new Color(0.78f, 0.84f, 0.94f);
                labels.Add(label);
            }
            fingerAnchor = MissablesWindow.Box(window, "Hand", Vector2.zero, Vector2.zero);
            Draw();
            return true;
        }

        static void Draw()
        {
            string which = NewGamePlus.Describe(files[file]);
            bool several = files.Count > 1 && row == (int)Row.NewGamePlus;
            Write(0, Words.NewGamePlain);
            Write(1, $"{Words.NewGamePlusName}   {(several ? "< " : "")}{which}{(several ? " >" : "")}");
            Write(2, Words.NewGameCancel);
            Write(3, row == (int)Row.NewGamePlus ? Words.NewGamePlusCarries : row == (int)Row.NewGame ? Words.NewGamePlainHelp : "");
            for (int i = 0; i < 3; i++) labels[i].color = i == row ? Chosen : Color.white;
            MissablesWindow.PointAt(ref finger, fingerAnchor, labels[row].rectTransform);
            fingerAnchor.anchoredPosition -= new Vector2(labels[row].fontSize * 0.4f, 0f);
        }

        static void Write(int at, string text) { if (labels[at].text != text) labels[at].text = text; }

        internal static string Describe() => open
            ? $"question open: {(Row)row}, files {string.Join(" / ", files.Select(NewGamePlus.Describe))}, on {file + 1}; [{string.Join(" | ", labels.Select(l => l.text))}]"
            : "question closed";

        internal static string TestTitle(bool choose)
        {
            var window = UnityEngine.Object.FindObjectOfType<TitleWindowController>();
            if (window == null) return "error: no title window";
            if (!choose)
            {
                // what "Press any button" does, for a run without a keyboard
                var machine = window.stateMachine;
                var change = AccessTools.GetDeclaredMethods(machine.GetType()).First(m => m.Name == "Change" && m.GetParameters().Length >= 1);
                var state = AccessTools.Method(typeof(TitleWindowController), nameof(TitleWindowController.SetCommand)).GetParameters()[1].ParameterType;
                change.Invoke(machine, change.GetParameters().Select((p, i) => i == 0 ? Enum.Parse(state, "Select") : p.HasDefaultValue ? p.DefaultValue : null).ToArray());
                return "title menu";
            }
            var set = AccessTools.Method(typeof(TitleWindowController), nameof(TitleWindowController.SetCommand));
            set.Invoke(window, new[] { TitleCommandId.NewGame, Enum.Parse(set.GetParameters()[1].ParameterType, "Select"), false, (object)true });
            return Describe();
        }

        internal static string Test(string key)
        {
            if (!open) return Describe();
            if (key == "up") Move(-1);
            else if (key == "down") Move(1);
            else if (key == "left") Turn(-1);
            else if (key == "right") Turn(1);
            else if (key == "ok") Choose();
            else Close();
            return Describe();
        }
    }
}
