using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HarmonyLib;
using Last.Battle;
using Last.Systems;
using PrKit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace BattleOptions
{
    sealed class CombatLog : Feature
    {
        const int Capacity = 120;
        const int PageSize = 6;
        static readonly List<string> entries = new List<string>(Capacity);
        static readonly Regex markup = new Regex("<[^>]*>");
        static bool open, stickHeld;
        static int page, revision, drawnRevision = -1;
        static GameObject panel, source;
        static RectTransform rect;
        static Image backing, back, frame;
        static Text title, body, footer;
        static Text fontSource;
        static bool styleDirty;
        static Sprite themedFrame;
        static int colorKey = -1;
        static int lastMessageFrame = -1;
        static string lastMessage;
        internal static bool Available { get; private set; }
        static bool CaptureEnabled => Settings.CombatLog?.Value == true;

        public override void Apply(Harmony harmony)
        {
            bool messages = false;
            var signature = new[] { typeof(string), typeof(bool) };
            foreach (var path in new[] { "Last.UI.KeyInput.", "Last.UI.Touch." })
            {
                var controller = AccessTools.TypeByName(path + "BattleCommandMessageController");
                if (controller == null) continue;
                foreach (var name in new[] { "SetMessage", "SetCommandMessage", "SetSystemMessage" })
                {
                    var method = controller.GetMethod(name, signature);
                    if (method != null)
                        messages |= Hooks.Patch(harmony, method, typeof(CombatLog), postfix: nameof(Message_Postfix));
                }
            }
            Available = DamagePopups.Observe(harmony, OnDamage).Success || messages;
            BattleLifecycle.Entered += _ => Reset();
            BattleLifecycle.Exited += outcome =>
            {
                if (entries.Count != 0 && outcome != BattleEndJugment.ResultType.None) Append(outcome.ToString());
                Close();
            };
            Settings.CombatLog.SettingChanged += (_, __) => Reset();
        }

        static void Reset()
        {
            Close();
            entries.Clear();
            revision++;
            lastMessageFrame = -1;
        }

        static void Append(string line)
        {
            if (entries.Count == Capacity) entries.RemoveAt(0);
            entries.Add(line);
            revision++;
        }

        static string Plain(string text) => string.IsNullOrWhiteSpace(text)
            ? "" : markup.Replace(text, "").Replace('\r', ' ').Replace('\n', ' ').Trim();

        public static void Message_Postfix(string __0)
        {
            if (!CaptureEnabled || BattleLifecycle.Current == null) return;
            string message = Plain(__0);
            if (message.Length == 0 || (lastMessageFrame == Time.frameCount && lastMessage == message)) return;
            lastMessageFrame = Time.frameCount;
            lastMessage = message;
            Append(message);
        }

        static void OnDamage(DamagePopup popup)
        {
            if (!CaptureEnabled || BattleLifecycle.Current == null || popup.Target == null) return;
            var enemy = popup.Target.TryCast<BattleEnemyData>();
            var key = enemy == null ? null : (enemy.MonsterMaster ?? enemy.GetMonster())?.MesIdName;
            string name = Plain(key == null ? popup.Target.GetOwnedCharacterData()?.Name : GameText.Get(key));
            if (name.Length == 0) return;
            var hit = popup.SourceHit;
            string pool = popup.Kind == DamagePopupKind.HpOrUnknown ? "HP" : "MP";
            string detail = popup.IsMiss ? "Miss"
                : hit == HitType.Zero ? "No effect"
#if FF5_BUILD || FF6_BUILD
                : (hit == HitType.HpAbs || hit == HitType.MpAbs) ? $"Absorbed {popup.Value} {pool}"
#endif
                : popup.IsRecovery ? $"Recovered {popup.Value} {pool}"
                : $"{popup.Value} {pool} damage" + (hit == HitType.Critical ? " (critical)" : "");
            Append($"{name}    {detail}");
        }

        public override void Update()
        {
            if (!CaptureEnabled) { Close(); return; }
            try
            {
                var keyboard = Keyboard.current;
                var pad = Gamepad.current;
                if (keyboard?.lKey.wasPressedThisFrame == true || pad?.rightStickButton.wasPressedThisFrame == true)
                    Toggle();
                if (!open) return;

                var menu = BattleWindowStyle.MenuRoot();
                if (menu == null || !menu.activeInHierarchy) { Close(); return; }
                var parent = menu.transform.parent?.TryCast<RectTransform>();
                if (parent == null) { Close(); return; }
                if (panel == null || source != menu || rect.parent != parent) Create(menu, parent);

                float stick = pad?.rightStick.ReadValue().y ?? 0f;
                bool older = keyboard?.pageUpKey.wasPressedThisFrame == true || (!stickHeld && stick > 0.65f);
                bool newer = keyboard?.pageDownKey.wasPressedThisFrame == true || (!stickHeld && stick < -0.65f);
                if (Math.Abs(stick) > 0.65f) stickHeld = true;
                else if (Math.Abs(stick) < 0.3f) stickHeld = false;
                if (older || newer) Move(older ? 1 : -1);
                Paint();
            }
            catch (Exception e)
            {
                Close();
                Hooks.WarnOnce("combat log window", e);
            }
        }

        static void Toggle()
        {
            if (open) { Close(); return; }
            open = CaptureEnabled;
            page = 0;
            stickHeld = false;
            drawnRevision = -1;
        }

        static void Close()
        {
            open = false;
            if (panel != null && panel.activeSelf) panel.SetActive(false);
        }

        static int LastPage => Math.Max(0, (entries.Count - 1) / PageSize);
        static void Move(int delta)
        {
            page = Math.Clamp(page + delta, 0, LastPage);
            drawnRevision = -1;
        }

        static void Create(GameObject menu, RectTransform parent)
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
            source = menu;
            panel = new GameObject("BattleOptions Combat Log") { layer = parent.gameObject.layer };
            rect = panel.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(0.16f, 0.43f);
            rect.anchorMax = new Vector2(0.84f, 0.91f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            panel.AddComponent<LayoutElement>().ignoreLayout = true;
            var backingRect = EnemyAtb.Part(rect, "Backing", new Color(0.03f, 0.04f, 0.10f), out backing);
            backingRect.offsetMin = new Vector2(4f, 4f);
            backingRect.offsetMax = new Vector2(-4f, -4f);
            EnemyAtb.Part(rect, "Fill", Color.clear, out back);
            EnemyAtb.Part(rect, "Frame", Color.clear, out frame);
            title = Label("Title", 0.81f, 0.95f, TextAnchor.MiddleLeft);
            body = Label("Entries", 0.19f, 0.78f, TextAnchor.UpperLeft);
            body.lineSpacing = 1.2f;
            footer = Label("Controls", 0.04f, 0.16f, TextAnchor.MiddleLeft);
            fontSource = null;
            styleDirty = true;
            drawnRevision = -1;
        }

        static Text Label(string name, float low, float high, TextAnchor anchor)
        {
            var labelRect = EnemyAtb.NewText(rect, name, anchor, out var label);
            labelRect.anchorMin = new Vector2(0.045f, low);
            labelRect.anchorMax = new Vector2(0.955f, high);
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.supportRichText = false;
            label.resizeTextForBestFit = true;
            return label;
        }

        static void Paint()
        {
            if (!panel.activeSelf) panel.SetActive(true);
            if (rect.GetSiblingIndex() != rect.parent.childCount - 1) rect.SetAsLastSibling();
            var sprite = BattleWindowStyle.ThemeFrame();
            if (styleDirty || themedFrame != sprite || colorKey != WindowColor.Key)
            {
                themedFrame = sprite;
                colorKey = WindowColor.Key;
                PanelFrame();
                styleDirty = false;
            }

            if (fontSource == null || fontSource.font == null)
            {
                foreach (var label in source.GetComponentsInChildren<Text>(true))
                {
                    if (label == null || label.font == null || label.fontSize < 24) continue;
                    fontSource = label;
                    if (label.gameObject.activeInHierarchy && !string.IsNullOrWhiteSpace(label.text)) break;
                }
            }
            SetFont(title, 1.28f);
            SetFont(body, 1.13f);
            SetFont(footer, 0.93f);
            if (drawnRevision == revision) return;
            drawnRevision = revision;
            title.text = "Combat Log";
            int end = Math.Max(0, entries.Count - page * PageSize);
            int start = Math.Max(0, end - PageSize);
            body.text = end == 0 ? "No combat entries yet." : string.Join("\n", entries.GetRange(start, end - start));
            footer.text = $"{LastPage + 1 - page}/{LastPage + 1}    PgUp/PgDn or right stick    ·    L or R3 to close";
        }

        static void SetFont(Text label, float size)
        {
            if (fontSource == null) return;
            int pixels = Math.Max(12, (int)(fontSource.fontSize * size));
            if (label.font != fontSource.font) label.font = fontSource.font;
            if (label.fontStyle != fontSource.fontStyle) label.fontStyle = fontSource.fontStyle;
            if (label.material != fontSource.material) label.material = fontSource.material;
            if (label.fontSize == pixels) return;
            label.fontSize = pixels;
            label.resizeTextMinSize = Math.Max(10, pixels / 2);
            label.resizeTextMaxSize = pixels;
        }

        static void PanelFrame()
        {
            backing.enabled = themedFrame == null;
            if (themedFrame != null)
            {
                Skin(frame, themedFrame, Image.Type.Sliced, Color.white);
                back.enabled = false;
                return;
            }

            Image nativeBorder = null, nativeFill = null;
            foreach (var image in source.GetComponentsInChildren<Image>(true))
            {
                if (image == null || image.sprite == null) continue;
                var native = BattleWindowStyle.NativeSprite(image) ?? image.sprite;
                if (native.name == "UI_Common_WindowFrame01") nativeBorder ??= image;
                if (native.name == "UI_Common_WindowFrame02" || native.name == "UI_Common_WindowFrame04") nativeFill ??= image;
                if (nativeBorder != null && nativeFill != null) break;
            }
            if (nativeBorder != null && nativeFill != null)
            {
                var fill = BattleWindowStyle.NativeSprite(nativeFill) ?? nativeFill.sprite;
                var tint = WindowColor.Custom ? WindowColor.Recolored(fill) : null;
                Skin(back, tint ?? fill, nativeFill.type, nativeFill.color);
                Skin(frame, nativeBorder.sprite, nativeBorder.type, nativeBorder.color);
                return;
            }

            Skin(back, null, Image.Type.Simple, WindowColor.Custom ? WindowColor.Chosen : new Color(0.04f, 0.06f, 0.18f, 0.98f));
            frame.enabled = false;
        }

        static void Skin(Image image, Sprite sprite, Image.Type type, Color color)
        {
            image.enabled = true;
            image.sprite = sprite;
            image.type = type;
            image.color = color;
            image.fillCenter = true;
        }

        internal static string Test(string action)
        {
            if (action == "toggle") Toggle();
            if (action == "older") Move(1);
            if (action == "newer") Move(-1);
            return $"combat log: entries {entries.Count}; open {open}; drawn {panel != null && panel.activeInHierarchy}; " +
                $"page {page + 1}/{LastPage + 1}; style {Settings.InterfaceStyle.Value}; font {(body != null ? body.font?.name : null)}; " +
                $"frame {(themedFrame != null ? "themed" : "default")}; latest {string.Join(" | ", entries.GetRange(Math.Max(0, entries.Count - 6), Math.Min(entries.Count, 6)))}";
        }
    }
}
