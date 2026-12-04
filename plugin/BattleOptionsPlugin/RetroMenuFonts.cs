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
        // The bundled faces offered after the game's own font choices, in menu order: only fonts
        // taken from the referenced releases (Snes = Jersey 15 and Gba = Tiny5 are no longer offered).
        // FF V's English menu letters are FF VI's and FF II's are FF I's, so those pairs share a face.
        internal static IReadOnlyList<(MenuFont Font, string Name)> Choices { get; } = new[]
        {
            (MenuFont.Ff4Sfc, "FF4 SNES"), (MenuFont.Ff6Snes, "FF5 + FF6 SNES"),
            (MenuFont.DawnOfSouls, "Dawn of Souls"), (MenuFont.AdvanceEu, "FF6 GBA"), (MenuFont.AdvanceDs, "Advance + DS"),
            (MenuFont.Ff1Nes, "FF1 + FF2 NES"), (MenuFont.Ff3Famicom, "FF3 NES"),
        };

        // A saved face that now shares another's choice.
        internal static MenuFont Merged(MenuFont font) => font switch
        {
            MenuFont.Ff5Snes => MenuFont.Ff6Snes,
            MenuFont.Ff2Nes => MenuFont.Ff1Nes,
            _ => font,
        };

        internal static int ChoiceOf(MenuFont font)
        {
            for (int i = 0; i < Choices.Count; i++) if (Choices[i].Font == font) return i;
            return -1;
        }
        static readonly Dictionary<MenuFont, Font> fonts = new Dictionary<MenuFont, Font>();
        static readonly Dictionary<(MenuFont, char), bool> coverage = new Dictionary<(MenuFont, char), bool>();
        static readonly Dictionary<Text, LabelStyle> originals = new();
        static readonly List<Text> removed = new List<Text>();
        static readonly Regex tags = new Regex("<[^>]+>");
        static Il2CppSystem.Collections.Generic.List<Text> labels;
        static Canvas.WillRenderCanvases beforeRender;
        // the open menu (battle or field) and the dialogue windows: every label under them wears the face
        static readonly List<GameObject> screens = new List<GameObject>();
        static readonly List<GameObject> nextScreens = new List<GameObject>();
        static MenuFont current;
        static Font face;
        // the face labels are drawn in now (null: the game's own), for sizing a label before it is swapped in
        internal static Font Face => face;
        static AssetBundle bundle;
        static bool writingFont;
        static bool inNativeHook;
        static int hookCorrections;
        static int preventedFontWrites;
        static bool fontHook, textHook, enableHook;
        static int auditUntil, auditFrame, auditFrames, auditLabelsChecked, auditWrong, auditFallbacks, auditStartWrites;
        static Canvas.WillRenderCanvases auditCallback;
        static Il2CppSystem.Collections.Generic.List<Text> auditLabels;
        static readonly HashSet<string> auditNotes = new();

        readonly record struct TextFit(bool Enabled, int Min, int Max);
        readonly record struct LabelStyle(Font Font, TextFit OriginalFit, TextFit AppliedFit);

        internal static void Install(Harmony harmony)
        {
            fontHook = Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), nameof(Text.font)), typeof(RetroMenuFonts),
                prefix: nameof(FontChanging));
            textHook = Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), nameof(Text.text)), typeof(RetroMenuFonts),
                postfix: nameof(LabelChanged));
            enableHook = Hooks.Patch(harmony, AccessTools.Method(typeof(Text), "OnEnable"), typeof(RetroMenuFonts),
                postfix: nameof(LabelChanged));
            Kit.Info($"[menu font] native hooks: font {fontHook}, text {textHook}, enable {enableHook}");
        }

        internal static string Audit(int frames)
        {
            if (frames <= 0)
                return $"font frames {auditFrames}; labels checked {auditLabelsChecked}; wrong meshes {auditWrong}; " +
                    $"fallbacks {auditFallbacks}; native writes prevented {preventedFontWrites - auditStartWrites}";
            auditFrame = auditFrames = auditLabelsChecked = auditWrong = auditFallbacks = 0;
            auditStartWrites = preventedFontWrites;
            auditUntil = Time.frameCount + frames;
            auditNotes.Clear();
            if (auditCallback == null)
            {
                // Register after Unity has initialized its canvas rebuild callbacks.
                auditCallback = (Action)AuditFrame;
                Canvas.add_willRenderCanvases(auditCallback);
            }
            return $"font audit armed at {Time.frameCount} for {frames} frames";
        }

        static void AuditFrame()
        {
            int frame = Time.frameCount;
            if (frame > auditUntil || frame == auditFrame) return;
            auditFrame = frame;
            auditFrames++;
            if (screens.Count == 0 || face == null)
            {
                if (auditNotes.Add("root-missing")) Kit.Info($"font audit frame {frame} root missing");
                return;
            }
            try
            {
                auditLabels ??= new Il2CppSystem.Collections.Generic.List<Text>();
                foreach (var screen in screens)
                {
                    if (screen == null) continue;
                    screen.GetComponentsInChildren(false, auditLabels);
                    for (int i = 0, count = auditLabels.Count; i < count; i++)
                        AuditLabel(auditLabels[i]);
                }
            }
            catch (Exception e) { Hooks.WarnOnce("font audit", e); }
            finally { auditLabels?.Clear(); }
        }

        static void AuditLabel(Text label)
        {
            if (label == null || !label.isActiveAndEnabled || label.canvas == null || !label.canvas.isActiveAndEnabled
                || label.canvasRenderer.cull || label.canvasRenderer.GetInheritedAlpha() <= .01f) return;
            var generator = label.cachedTextGenerator;
            var value = generator.m_LastString;
            if (string.IsNullOrWhiteSpace(value)) return;
            var plain = value.IndexOf('<') >= 0 && label.supportRichText ? tags.Replace(value, "") : value;
            var actual = generator.m_LastSettings.font;
            bool eligible = CanRender(plain);
            auditLabelsChecked++;
            if (eligible && actual != face)
            {
                auditWrong++;
                AuditNote("wrong mesh", label, plain, actual);
            }
            if (!eligible)
            {
                auditFallbacks++;
                AuditNote("fallback", label, plain, actual);
            }
        }

        static void AuditNote(string reason, Text text, string value, Font actual)
        {
            var root = text.transform.root;
            var key = $"{reason} {root.name}/{text.name} '{value.Replace('\n', ' ')}' rendered '{actual?.name}' has '{text.font?.name}'";
            if (auditNotes.Add(key) && auditNotes.Count <= 65) Kit.Info($"font audit frame {auditFrame}: {key}");
        }

        static bool FontChanging(Text __instance, Font __0)
        {
            if (writingFont || face == null || __instance == null || __0 == null || __0 == face)
                return true;
            try
            {
                if (!TryGetLabel(__instance, out var value) || !CanRender(value))
                    return true;

                // Native setters dirty the canvas. Keep the selected face in the component while
                // Equip and Abilities refresh their labels, so a rebuild cannot see the native face.
                SetOverride(__instance, __0);
                preventedFontWrites++;
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("menu font assignment", e); return true; }
        }

        static void LabelChanged(Text __instance)
        {
            if (face == null || __instance == null) return;
            try
            {
                // A select animation or an enabled prefab can restyle a label after the canvas pass.
                inNativeHook = true;
                try { Apply(__instance); }
                finally { inNativeHook = false; }
            }
            catch (Exception e) { Hooks.WarnOnce("menu font assignment", e); }
        }

        // The face is every label's: menus, dialogue, key hints, map names, shops, the title. menu: the open menu
        // (or null); talk: the dialogue windows (field and battle messages, their choices, the victory screen).
        // Those two are gone over every frame; any other label gets the face when its text or font is set or it is
        // enabled (a prefab the game shows), and the labels already on screen from one sweep of the whole scene
        // when the face changes (a sweep takes ~30 ms: too slow to repeat).
        internal static void Select(GameObject menu, IReadOnlyList<GameObject> talk, MenuFont mode)
        {
            mode = Merged(mode);
            if (ChoiceOf(mode) < 0) mode = MenuFont.Current;   // Current, or a face no longer offered
            nextScreens.Clear();
            if (mode != MenuFont.Current)
            {
                if (menu != null) nextScreens.Add(menu);
                if (talk != null)
                    foreach (var root in talk)
                    {
                        if (root == null) continue;
                        bool held = false;
                        foreach (var other in nextScreens)
                            if (root == other || root.transform.IsChildOf(other.transform)) { held = true; break; }
                        if (!held) nextScreens.Add(root);
                    }
            }
            if (!SameScreens())
            {
                screens.Clear();
                screens.AddRange(nextScreens);
            }
            if (current == mode && (face != null) == (mode != MenuFont.Current)) return;

            foreach (var item in originals)
                if (item.Key != null) Restore(item.Key, item.Value);
            originals.Clear();
            current = mode;
            face = mode == MenuFont.Current ? null : Load(mode);
            sweepPending = face != null;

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

        static bool SameScreens()
        {
            if (nextScreens.Count != screens.Count) return false;
            for (int i = 0; i < screens.Count; i++)
                if (screens[i] != nextScreens[i]) return false;
            return true;
        }

        static bool sweepPending;
        static int swept, purgeAt;
        static double sweepMs, sweepMaxMs;

        static void Refresh()
        {
            if (face == null) return;
            try
            {
                if (Time.frameCount >= purgeAt)
                {
                    // labels the game has destroyed since (a scene's worth at a time)
                    purgeAt = Time.frameCount + 300;
                    removed.Clear();
                    foreach (var item in originals)
                        if (item.Key == null) removed.Add(item.Key);
                    foreach (var text in removed) originals.Remove(text);
                }
                if (sweepPending)
                {
                    sweepPending = false;
                    // every active label in the scene (key hints, map names, shops, the title, ...)
                    long start = System.Diagnostics.Stopwatch.GetTimestamp();
                    var all = UnityEngine.Object.FindObjectsOfType<Text>();
                    swept = all.Length;
                    for (int i = 0; i < all.Length; i++) Apply(all[i]);
                    double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    sweepMs = ms;
                    if (ms > sweepMaxMs) sweepMaxMs = ms;
                }

                labels ??= new Il2CppSystem.Collections.Generic.List<Text>();
                foreach (var screen in screens)
                {
                    if (screen == null) continue;
                    screen.GetComponentsInChildren(false, labels);
                    for (int i = 0, count = labels.Count; i < count; i++)
                        Apply(labels[i]);
                }
            }
            catch (Exception e) { Hooks.WarnOnce("menu font refresh", e); }
            finally { labels?.Clear(); }
        }

        static void Apply(Text text)
        {
            if (text == null || !TryGetLabel(text, out var value)) return;
            var font = text.font;
            if (!CanRender(value))
            {
                if (originals.Remove(text, out var original)) Restore(text, original);
                return;
            }
            if (font == null || font == face) return;

            SetOverride(text, font);
            if (inNativeHook) hookCorrections++;
        }

        static bool TryGetLabel(Text text, out string value)
        {
            value = text.text;
            if (string.IsNullOrWhiteSpace(value)) return false;
            if (value.IndexOf('<') >= 0 && text.supportRichText) value = tags.Replace(value, "");
            return true;
        }

        static void SetOverride(Text text, Font native)
        {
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
            originals[text] = new LabelStyle(native, originalFit, appliedFit);
            if (text.font != face) SetFont(text, face);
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
                    MenuFont.Ff6Snes => "ff6-snes-menu.ttf",
                    MenuFont.AdvanceEu => "finest-fantasy-facelift-euro-pixel.ttf",
                    MenuFont.Ff4Sfc => "ff4-snes-menu.ttf",
                    MenuFont.Ff1Nes => "ff1-nes-menu.ttf",
                    MenuFont.Ff3Famicom => "ff3-nes-menu.ttf",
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

        internal static string Status() => $"font {current}; face '{face?.name ?? "current"}'; {screens.Count} roots; {originals.Count} labels; {swept} in the last sweep ({sweepMs:0.00} ms, max {sweepMaxMs:0.00}); " +
            $"font hooks {fontHook}/{textHook}/{enableHook}; immediate corrections {hookCorrections}";
    }
}
