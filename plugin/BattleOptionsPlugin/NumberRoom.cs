using System;
using System.Collections.Generic;
using HarmonyLib;
using PrKit;
using UnityEngine;
using UnityEngine.UI;
using DamageView = Last.Battle.ViewDamageEntity;

namespace BattleOptions
{
    // Room for numbers past the games' limits (Limits):
    //  * A damage number is drawn into its prefab's children, one digit each, and there are four or five (the game stops with
    //    an exception at the next digit): longer ones get copies of the last child. The number's one animation moves and
    //    fades the children by their names, so a copy does what the digit before it does, a digit's step further on.
    //  * An HP field holds four digits and an MP field three; a Text wraps what doesn't fit and hides it. A longer number
    //    is written smaller, so that it ends inside its field. Whatever fits stays as it is.
    static class NumberRoom
    {
        const int Least = 4, Most = 200;   // digits from which a field is looked at; fields waiting for their window

        internal static bool Wanted
        {
            set
            {
                if (value && !watching) watching = Watch();
                wanted = value;
            }
        }

        // a field's own size and wrapping, and what it was last fitted for (the battle writes its numbers every frame)
        sealed class Own { internal int Id, Font, Size, FittedSize; internal bool Shrunk; internal HorizontalWrapMode Wrap; internal string Shown; internal float Room; }

        sealed class Copy { internal Transform Digit, Before, BeforeThat; }
        static readonly List<Copy> copies = new();   // of the damage numbers on the screen

        static bool wanted, watching;
        static Harmony harmony;
        static Canvas.WillRenderCanvases beforeDrawing;
        static readonly Dictionary<IntPtr, Text> waiting = new();
        static readonly Dictionary<IntPtr, Own> fitted = new();
        static int grown, shrunk;
        static string last = "none";

        internal static void Apply(Harmony h)
        {
            harmony = h;
            Hooks.Patch(h, typeof(DamageView), "CreateDamagePrefab", typeof(NumberRoom), postfix: nameof(Digits_Postfix));
        }

        public static void Digits_Postfix(DamageView __instance)
        {
            try
            {
                int digits = LimitRules.Digits(__instance.damageValue_);
                if (digits <= 4) return;
                var slots = __instance.prefab != null ? __instance.prefab.transform : null;
                if (slots == null || slots.childCount < 2 || digits <= slots.childCount) return;
                while (slots.childCount < digits)
                {
                    int n = slots.childCount;
                    var copy = UnityEngine.Object.Instantiate(slots.GetChild(n - 1).gameObject, slots, false).transform;
                    copies.Add(new Copy { Digit = copy, Before = slots.GetChild(n - 1), BeforeThat = slots.GetChild(n - 2) });
                }
                LateUpdate();
                grown++;
            }
            catch (Exception e) { Hooks.WarnOnce("limits.digits", e); }
        }

        // every frame, after the animation: the copies follow
        internal static void LateUpdate()
        {
            for (int i = 0; i < copies.Count; i++)
            {
                var c = copies[i];
                if (c.Digit == null || c.Before == null || c.BeforeThat == null) { copies.RemoveAt(i--); continue; }
                Vector3 at = c.Before.localPosition, step = at - c.BeforeThat.localPosition;
                c.Digit.localPosition = new Vector3(at.x + step.x, at.y, at.z);
                c.Digit.localScale = c.Before.localScale;
                if (c.Digit.GetComponent<SpriteRenderer>() is { } face && c.Before.GetComponent<SpriteRenderer>() is { } model)
                {
                    face.color = model.color;
                    face.enabled = model.enabled;
                }
            }
        }

        // Before another font goes on a field, or comes off (RetroMenuFonts): the field's own size and wrapping, which that font
        // starts from. The number is fitted again in the new font, in the same frame.
        internal static void Release(Text text)
        {
            if (fitted.Count == 0 || !fitted.Remove(text.Pointer, out var own) || own.Id != text.GetInstanceID()) return;
            if (own.Shrunk)
            {
                if (text.fontSize == own.FittedSize) text.fontSize = own.Size;
                text.horizontalOverflow = own.Wrap;
            }
            waiting[text.Pointer] = text;
        }

        static int FontOf(Text text) => text.font is { } font ? font.GetInstanceID() : 0;

        // the hook on every text only goes in once a cap on HP or MP is off
        static bool Watch()
        {
            if (!Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), "text"), typeof(NumberRoom), postfix: nameof(Text_Postfix))) return false;
            Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), "font"), typeof(NumberRoom), postfix: nameof(Font_Postfix));
            beforeDrawing = (Action)FitWaiting;
            Canvas.add_willRenderCanvases(beforeDrawing);
            return true;
        }

        // the longest run of digits in a text that is only numbers (" 12000/12345"), else 0
        static int Run(string s)
        {
            if (s == null || s.Length < Least || s.Length > 24) return 0;
            int most = 0, run = 0;
            foreach (char c in s)
            {
                if (c is >= '0' and <= '9') { most = Math.Max(most, ++run); continue; }
                if (c != ' ' && c != '/' && c != ',') return 0;
                run = 0;
            }
            return most;
        }

        public static void Text_Postfix(Text __instance, string __0)
        {
            try
            {
                if (!wanted && fitted.Count == 0) return;
                if (Run(__0) >= Least || (fitted.Count > 0 && fitted.ContainsKey(__instance.Pointer))) waiting[__instance.Pointer] = __instance;
            }
            catch (Exception e) { Hooks.WarnOnce("limits.text", e); }
        }

        // (the game's own font choice in its Config)
        public static void Font_Postfix(Text __instance)
        {
            try
            {
                if (fitted.Count > 0 && fitted.ContainsKey(__instance.Pointer)) waiting[__instance.Pointer] = __instance;
            }
            catch (Exception e) { Hooks.WarnOnce("limits.font", e); }
        }

        // Every frame, once Unity has laid the windows out and before it draws them: a field has its size by then, and the
        // first picture of a window already shows the number as it stays.
        static void FitWaiting()
        {
            if (waiting.Count == 0) return;
            try
            {
                foreach (var (at, text) in new List<KeyValuePair<IntPtr, Text>>(waiting))
                {
                    if (text != null && !text.isActiveAndEnabled && waiting.Count <= Most) continue;
                    waiting.Remove(at);
                    if (text == null) fitted.Remove(at);
                    else if (text.isActiveAndEnabled) Fit(at, text);
                }
            }
            catch (Exception e) { Hooks.WarnOnce("limits.fit", e); }
        }

        static void Fit(IntPtr at, Text text)
        {
            string shown = text.text;
            float room = text.rectTransform.rect.width;
            if (room <= 1) return;
            int id = text.GetInstanceID();
            if (!fitted.TryGetValue(at, out var own) || own.Id != id)   // (a new field can stand where a destroyed one did)
                fitted[at] = own = new Own { Id = id, Size = text.fontSize, Wrap = text.horizontalOverflow };
            else if (own.Shown == shown && own.Room == room && own.FittedSize == text.fontSize && own.Font == FontOf(text)) return;
            else
            {
                if (text.fontSize == own.FittedSize) text.fontSize = own.Size;
                else own.Size = text.fontSize;                          // the game or an interface style resized it
                if (own.Shrunk) text.horizontalOverflow = own.Wrap;
                own.Shrunk = false;
            }
            float need = text.preferredWidth;
            // (a field that may stand out by itself is left alone)
            if (Run(shown) >= Least && need > room + 0.5f && own.Wrap == HorizontalWrapMode.Wrap && !text.resizeTextForBestFit)
            {
                text.horizontalOverflow = HorizontalWrapMode.Overflow;
                int least = own.Size / 2, size = Math.Max(least, (int)(own.Size * room / need));
                text.fontSize = size;
                // (letters are drawn in whole pixels, so a smaller size isn't always narrower by as much)
                while (size > least && text.preferredWidth > room + 0.5f) text.fontSize = --size;
                own.Shrunk = true;
                shrunk++;
                last = $"{text.name} \"{shown}\" {need:0} in {room:0}: size {own.Size} -> {text.fontSize}";
            }
            (own.Shown, own.Room, own.FittedSize, own.Font) = (shown, room, text.fontSize, FontOf(text));
            text.Rebuild(CanvasUpdate.PreRender);   // its letters in this frame's picture, not the next one's
        }

        internal static void CountAgain() => grown = 0;   // (tests: before the next number)

        // (tests) every number on the screen of so many digits: its field, its drawn width and the font and size it is drawn in
        internal static string Fields(int least)
        {
            var rows = new List<string>();
            int seen = 0, over = 0;
            foreach (var text in UnityEngine.Object.FindObjectsOfType<Text>())
            {
                if (text == null || !text.isActiveAndEnabled || Run(text.text) < least) continue;
                seen++;
                float room = text.rectTransform.rect.width, left = float.MaxValue, right = float.MinValue;
                var letters = text.cachedTextGenerator;
                var corners = letters.GetVerticesArray();
                // (Unity leaves the letters that don't fit out, or puts them on a second line; its own fit is right to a pixel)
                int drawn = 0;
                for (int i = 0; i + 3 < corners.Length; i += 4)
                    if (corners[i + 1].position.x > corners[i].position.x)
                    {
                        drawn++;
                        left = Math.Min(left, corners[i].position.x);
                        right = Math.Max(right, corners[i + 1].position.x);
                    }
                float width = drawn == 0 ? 0 : (right - left) / text.pixelsPerUnit;
                int digits = 0;
                foreach (char c in text.text) if (c is not (' ' or '\n')) digits++;
                bool bad = width > room + 1.1f / text.pixelsPerUnit || drawn < digits || letters.lineCount > 1;
                if (bad) over++;
                rows.Add($"{(bad ? "OUT OF ROOM " : "")}{text.transform.parent?.name}/{text.name} \"{text.text}\" {width:0.#} in {room:0.#}, {drawn} of {digits} letters, {letters.lineCount} line(s), " +
                         $"{text.font?.name} {(text.resizeTextForBestFit ? $"{text.resizeTextMinSize}-{text.resizeTextMaxSize}: {letters.fontSizeUsedForBestFit}" : text.fontSize.ToString())}, {text.horizontalOverflow}");
            }
            return $"{seen} numbers of {least} digits or more, {over} out of room: {string.Join("; ", rows)}";
        }

        internal static string Describe() => $"numbers: {grown} grown, {shrunk} written smaller, last {last}";
    }
}
