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
    //  * A damage number is drawn into its prefab's children, one digit each, and there are four (the game stops with an
    //    exception at a fifth digit): longer ones get copies of the last child, a digit's step further on.
    //  * An HP or MP field holds four digits; a Text wraps what doesn't fit and hides it. A longer number is written
    //    smaller, so that it ends inside its field. Whatever fits stays as it is.
    static class NumberRoom
    {
        const int Least = 5, Most = 200;   // digits from which a field is looked at; fields waiting for their window

        internal static bool Wanted
        {
            set
            {
                if (value && !watching) watching = Watch();
                wanted = value;
            }
        }

        sealed class Own { internal Text Field; internal int Size; internal HorizontalWrapMode Wrap; }

        static bool wanted, watching;
        static Harmony harmony;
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
                    var end = slots.GetChild(slots.childCount - 1);
                    var step = end.localPosition - slots.GetChild(slots.childCount - 2).localPosition;
                    UnityEngine.Object.Instantiate(end.gameObject, slots, false).transform.localPosition = end.localPosition + step;
                }
                grown++;
            }
            catch (Exception e) { Hooks.WarnOnce("limits.digits", e); }
        }

        // the hook on every text only goes in once a cap on HP or MP is off
        static bool Watch() =>
            Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), "text"), typeof(NumberRoom), postfix: nameof(Text_Postfix));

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

        // every frame: a field has its size once its window is laid out
        internal static void Update()
        {
            if (waiting.Count == 0) return;
            foreach (var (at, text) in new List<KeyValuePair<IntPtr, Text>>(waiting))
            {
                if (text != null && !text.isActiveAndEnabled && waiting.Count <= Most) continue;
                waiting.Remove(at);
                if (text == null) fitted.Remove(at);
                else if (text.isActiveAndEnabled) Fit(at, text);
            }
        }

        static void Fit(IntPtr at, Text text)
        {
            if (fitted.TryGetValue(at, out var own))
            {
                text.fontSize = own.Size;
                text.horizontalOverflow = own.Wrap;
            }
            int digits = Run(text.text);
            float room = text.rectTransform.rect.width, need = text.preferredWidth;
            if (digits < Least || room <= 1 || need <= room + 0.5f || text.resizeTextForBestFit) return;
            if (own == null) fitted[at] = own = new Own { Field = text, Size = text.fontSize, Wrap = text.horizontalOverflow };
            if (own.Wrap == HorizontalWrapMode.Overflow) return;   // the game lets it stand out itself
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.fontSize = Math.Max(own.Size / 2, (int)(own.Size * room / need));
            shrunk++;
            last = $"{text.name} \"{text.text}\" {need:0} in {room:0}: size {own.Size} -> {text.fontSize}";
        }

        internal static string Describe() => $"numbers: {grown} grown, {shrunk} written smaller, last {last}";
    }
}
