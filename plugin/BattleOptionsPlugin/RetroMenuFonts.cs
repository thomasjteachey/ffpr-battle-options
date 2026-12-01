using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;
using HarmonyLib;
using PrKit;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // Apply a face to the existing labels. Font packs keep ownership in Current mode, and also
    // supply any strings that the selected face can't render (including script and icon glyphs).
    static class RetroMenuFonts
    {
        internal static IReadOnlyList<string> Names { get; } = new[]
        {
            "Current", "Jersey 15", "Tiny5", "FF6 SNES", "FF6 GBA",
            "FF4 SNES", "FF5 SNES", "FF1 NES", "FF2 NES", "FF3 NES", "Dawn of Souls", "Advance + DS",
        };
        static readonly Dictionary<MenuFont, Font> fonts = new Dictionary<MenuFont, Font>();
        static readonly Dictionary<(MenuFont, char), bool> coverage = new Dictionary<(MenuFont, char), bool>();
        static readonly Dictionary<Text, LabelStyle> originals = new();
        static readonly List<Text> removed = new List<Text>();
        static readonly Regex tags = new Regex("<[^>]+>");
        static Il2CppSystem.Collections.Generic.List<Text> labels;
        static Canvas.WillRenderCanvases beforeRender;
        static GameObject screen;
        static Transform screenRoot;
        static MenuFont current;
        static Font face;
        static AssetBundle bundle;
        static bool writingFont;
        static bool inNativeHook;
        static int hookCorrections;
        static bool fontHook, textHook, enableHook;

        readonly record struct TextFit(bool Enabled, int Min, int Max);
        readonly record struct LabelStyle(Font Font, TextFit OriginalFit, TextFit AppliedFit);

        internal static void Install(Harmony harmony)
        {
            fontHook = Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), nameof(Text.font)), typeof(RetroMenuFonts),
                postfix: nameof(FontChanged));
            textHook = Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), nameof(Text.text)), typeof(RetroMenuFonts),
                postfix: nameof(LabelChanged));
            enableHook = Hooks.Patch(harmony, AccessTools.Method(typeof(Text), "OnEnable"), typeof(RetroMenuFonts),
                postfix: nameof(LabelChanged));
            Kit.Info($"[menu font] native hooks: font {fontHook}, text {textHook}, enable {enableHook}");
        }

        static void FontChanged(Text __instance)
        {
            if (!writingFont) LabelChanged(__instance);
        }

        static void LabelChanged(Text __instance)
        {
            if (face == null || screenRoot == null || __instance == null) return;
            try
            {
                // A select animation or an enabled prefab can restyle a label after the canvas pass.
                if (__instance.transform.IsChildOf(screenRoot))
                {
                    inNativeHook = true;
                    try { Apply(__instance); }
                    finally { inNativeHook = false; }
                }
            }
            catch (Exception e) { Hooks.WarnOnce("menu font assignment", e); }
        }

        internal static void Select(GameObject root, MenuFont mode)
        {
            if (mode == MenuFont.Current || root == null) root = null;
            if (current == mode && (root == null ? ReferenceEquals(screen, null) : screen == root)) return;

            foreach (var item in originals)
                if (item.Key != null) Restore(item.Key, item.Value);
            originals.Clear();
            screen = root;
            screenRoot = root?.transform;
            current = mode;
            face = root == null ? null : Load(mode);

            if (face != null && beforeRender == null)
            {
                // Native menus can create, reuse and restyle labels on any action. Apply the face
                // after those updates and before Unity rebuilds the canvas for this render.
                Canvas.WillRenderCanvases callback = (Action)Refresh;
                Canvas.add_preWillRenderCanvases(callback);
                beforeRender = callback;
            }
            else if (face == null && beforeRender != null)
            {
                Canvas.remove_preWillRenderCanvases(beforeRender);
                beforeRender = null;
            }
        }

        static void Refresh()
        {
            if (screen == null || face == null) return;
            try
            {
                removed.Clear();
                foreach (var item in originals)
                    if (item.Key == null) removed.Add(item.Key);
                foreach (var text in removed) originals.Remove(text);

                labels ??= new Il2CppSystem.Collections.Generic.List<Text>();
                screen.GetComponentsInChildren(false, labels);
                for (int i = 0, count = labels.Count; i < count; i++)
                    Apply(labels[i]);
            }
            catch (Exception e) { Hooks.WarnOnce("menu font refresh", e); }
            finally { labels?.Clear(); }
        }

        static void Apply(Text text)
        {
            if (text == null) return;
            var value = text.text;
            if (string.IsNullOrWhiteSpace(value)) return;
            if (value.IndexOf('<') >= 0 && text.supportRichText) value = tags.Replace(value, "");
            var font = text.font;
            if (!CanRender(value))
            {
                if (originals.Remove(text, out var original)) Restore(text, original);
                return;
            }
            if (font == null || font == face) return;

            var fit = FitOf(text);
            // A native font write can leave our best-fit settings in place.
            var originalFit = originals.TryGetValue(text, out var previous) && fit == previous.AppliedFit
                ? previous.OriginalFit : fit;
            var appliedFit = originalFit;
            if (current >= MenuFont.Ff6Snes && !originalFit.Enabled)
            {
                // Pixel faces can be wider at the same point size. Keep labels within their rectangles.
                int size = text.fontSize;
                appliedFit = new TextFit(true, Mathf.Max(1, size / 2), size);
            }
            originals[text] = new LabelStyle(font, originalFit, appliedFit);
            SetFont(text, face);
            if (inNativeHook) hookCorrections++;
            if (fit != appliedFit) SetFit(text, appliedFit);
        }

        static TextFit FitOf(Text text) => new TextFit(text.resizeTextForBestFit, text.resizeTextMinSize, text.resizeTextMaxSize);

        static void SetFit(Text text, TextFit fit)
        {
            text.resizeTextMinSize = fit.Min;
            text.resizeTextMaxSize = fit.Max;
            text.resizeTextForBestFit = fit.Enabled;
        }

        static void Restore(Text text, LabelStyle original)
        {
            if (text.font == face) SetFont(text, original.Font);
            if (original.OriginalFit != original.AppliedFit && FitOf(text) == original.AppliedFit)
                SetFit(text, original.OriginalFit);
        }

        static void SetFont(Text text, Font font)
        {
            writingFont = true;
            try { text.font = font; }
            finally { writingFont = false; }
        }

        internal static Font NativeFont(Text source)
        {
            if (source == null) return Font.GetDefault();
            var font = source.font;
            return font == face && originals.TryGetValue(source, out var style) ? style.Font : font;
        }

        static bool CanRender(string value)
        {
            foreach (char ch in value)
            {
                if (char.IsWhiteSpace(ch)) continue;
                if (!coverage.TryGetValue((current, ch), out bool present))
                    coverage[(current, ch)] = present = !char.IsSurrogate(ch) && face.HasCharacter(ch);
                if (!present) return false;
            }
            return true;
        }

        static Font Load(MenuFont mode)
        {
            if (fonts.TryGetValue(mode, out var loaded)) return loaded;
            fonts[mode] = null;
            try
            {
                const string bundleName = "retro-fonts.bundle";
                if (bundle == null)
                {
                    var dir = Path.Combine(Paths.CachePath, "BattleOptions");
                    Directory.CreateDirectory(dir);
                    var path = Path.Combine(dir, bundleName);
                    using (var asset = typeof(RetroMenuFonts).Assembly.GetManifestResourceStream("BattleOptions.Fonts." + bundleName))
                    using (var output = File.Create(path)) asset.CopyTo(output);
                    bundle = AssetBundle.LoadFromFile(path);
                    if (bundle == null) throw new InvalidDataException("Unity could not open the bundled menu fonts");
                }
                var file = mode switch
                {
                    MenuFont.Snes => "Jersey15-Regular.ttf",
                    MenuFont.Gba => "Tiny5-Regular.ttf",
                    MenuFont.Ff6Snes => "tritoch-sans.ttf",
                    MenuFont.AdvanceEu => "finest-fantasy-facelift-euro-pixel.ttf",
                    MenuFont.Ff4Sfc => "troia-pixel.ttf",
                    MenuFont.Ff5Snes => "final-fantasy-v.ttf",
                    MenuFont.Ff1Nes => "coneria-pixel.ttf",
                    MenuFont.Ff2Nes => "palakia-pixel.ttf",
                    MenuFont.Ff3Famicom => "onion-pixel.ttf",
                    MenuFont.DawnOfSouls => "lifespring-euro-pixel.ttf",
                    MenuFont.AdvanceDs => "final-fantasy-advance-ds.ttf",
                    _ => null,
                };
                if (file == null) return null;
                var font = bundle.LoadAsset<Font>("assets/" + file.ToLowerInvariant());
                if (font == null || !font.HasCharacter('A')) throw new InvalidDataException($"Unity could not load {file}");
                font.name = $"Battle Options {mode}: {file}";
                font.hideFlags = HideFlags.HideAndDontSave;
                return fonts[mode] = font;
            }
            catch (Exception e)
            {
                Kit.Warn($"[menu font] {mode} could not load, keeping the active font: {e.Message}");
                return null;
            }
        }

        internal static string Status() => $"font {current}; face '{face?.name ?? "current"}'; {originals.Count} labels; " +
            $"font hooks {fontHook}/{textHook}/{enableHook}; immediate corrections {hookCorrections}";
    }
}
