using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;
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
        static readonly Dictionary<Text, (Font Font, bool BestFit, int Min, int Max)> originals = new();
        static readonly List<Text> removed = new List<Text>();
        static readonly Regex tags = new Regex("<[^>]+>");
        static GameObject screen;
        static MenuFont current;
        static Font face;
        static AssetBundle bundle;

        internal static void Refresh(GameObject root, MenuFont mode)
        {
            if (screen != root || current != mode)
            {
                foreach (var item in originals)
                    if (item.Key != null && item.Key.font == face) Restore(item.Key, item.Value);
                originals.Clear();
                screen = root;
                current = mode;
                face = mode == MenuFont.Current || root == null ? null : Load(mode);
            }
            if (face == null || root == null) return;

            removed.Clear();
            foreach (var item in originals)
                if (item.Key == null) removed.Add(item.Key);
            foreach (var text in removed) originals.Remove(text);

            foreach (var text in root.GetComponentsInChildren<Text>())
            {
                if (text == null || string.IsNullOrWhiteSpace(text.text)) continue;
                var oldFont = text.font;
                if (!CanRender(text.supportRichText ? tags.Replace(text.text, "") : text.text, mode))
                {
                    if (originals.Remove(text, out var original) && oldFont == face) Restore(text, original);
                }
                else if (oldFont != null && oldFont != face)
                {
                    originals[text] = (oldFont, text.resizeTextForBestFit, text.resizeTextMinSize, text.resizeTextMaxSize);
                    text.font = face;
                    if (mode >= MenuFont.Ff6Snes && !text.resizeTextForBestFit)
                    {
                        // A pixel face can be wider or taller at the same nominal point size.
                        // Keep one-line stats within the engine's original label rectangles.
                        text.resizeTextMinSize = Mathf.Max(1, text.fontSize / 2);
                        text.resizeTextMaxSize = text.fontSize;
                        text.resizeTextForBestFit = true;
                    }
                }
            }
        }

        static void Restore(Text text, (Font Font, bool BestFit, int Min, int Max) original)
        {
            text.font = original.Font;
            text.resizeTextForBestFit = original.BestFit;
            text.resizeTextMinSize = original.Min;
            text.resizeTextMaxSize = original.Max;
        }

        static bool CanRender(string value, MenuFont mode)
        {
            foreach (char ch in value)
            {
                if (char.IsWhiteSpace(ch)) continue;
                if (!coverage.TryGetValue((mode, ch), out bool present))
                    coverage[(mode, ch)] = present = !char.IsSurrogate(ch) && face.HasCharacter(ch);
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

        internal static string Status() => $"font {current}; face '{face?.name ?? "current"}'; {originals.Count} labels";
    }
}
