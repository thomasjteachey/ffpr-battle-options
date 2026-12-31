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
        static readonly Dictionary<Text, (string Full, string Short)> shortened = new();
        // Stat names a pixel face can make too wide for their column. The game's best fit would draw them at
        // about half size beside full-size numbers. A name that would come out visibly smaller (under 95% of
        // its size) gives way to the first short form that fits; a hair too wide is drawn just small enough.
        static readonly Dictionary<string, string[]> shortForms = new()
        {
            ["Magic Defense"] = new[] { "Mag.Def", "M.Def" },
            ["Magic Evasion"] = new[] { "Mag.Eva", "M.Eva" },
            ["Strength"] = new[] { "Str." },
            ["Stamina"] = new[] { "Stam.", "Sta." },
            ["Agility"] = new[] { "Agi." },
            ["Evasion"] = new[] { "Eva." },
            ["Defense"] = new[] { "Def." },
        };
        static readonly SortedDictionary<string, float> fitRatios = new();
        static readonly List<Text> removed = new List<Text>();
        static readonly Regex tags = new Regex("<[^>]+>");
        static Il2CppSystem.Collections.Generic.List<Text> labels;
        static Canvas.WillRenderCanvases beforeRender;
        // the open menu (battle or field) and the dialogue windows: every label under them wears the face
        static readonly List<GameObject> screens = new List<GameObject>();
        static readonly List<GameObject> nextScreens = new List<GameObject>();
        static MenuFont current;
        static Font face;
        // the face in use (PixelMenus.cs)
        internal static MenuFont Choice => face == null ? MenuFont.Current : current;
        internal static bool IsFace(Font font) => face != null && font != null && font.Pointer == face.Pointer;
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
        // OriginalSize/AppliedSize: a dialogue label drawn smaller in a face wider than the game's (0: size untouched)
        readonly record struct LabelStyle(Font Font, TextFit OriginalFit, TextFit AppliedFit, int OriginalSize = 0, int AppliedSize = 0);
        // screens[talkFrom..] are dialogue windows
        static int talkFrom, nextTalkFrom;
        // per native font: the size a dialogue label is drawn at in the face, as a part of its own size
        static readonly Dictionary<Font, float> widthRatios = new();

        internal static void Install(Harmony harmony)
        {
            fontHook = Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), nameof(Text.font)), typeof(RetroMenuFonts),
                prefix: nameof(FontChanging));
            textHook = Hooks.Patch(harmony, AccessTools.PropertySetter(typeof(Text), nameof(Text.text)), typeof(RetroMenuFonts),
                postfix: nameof(LabelChanged));
            enableHook = Hooks.Patch(harmony, AccessTools.Method(typeof(Text), "OnEnable"), typeof(RetroMenuFonts),
                postfix: nameof(LabelChanged));
            int breaks = 0;
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(Last.Management.MessageWindowUtility)))
                if (method.Name == nameof(Last.Management.MessageWindowUtility.ConvertLineTextList) &&
                    Hooks.Patch(harmony, method, typeof(RetroMenuFonts), prefix: nameof(LineBreaks_Prefix), postfix: nameof(LineBreaks_Postfix)))
                    breaks++;
            Kit.Info($"[menu font] native hooks: font {fontHook}, text {textHook}, enable {enableHook}, line breaks {breaks}");
        }

        // The game breaks a message into lines itself (MessageWindowUtility.ConvertLineTextList: a TextGenerator with a
        // message window label's own settings, the label drawn without wrapping) and pages the lines. It measures with
        // the label as it stands then, which isn't the face at the size it is drawn at: the game's font, or best fit
        // growing to its largest size. Lines then broke too late and ran out of the window (a tester's FF V, 2026-12-17:
        // "...save the" over the right edge) or too early. For the measure the label takes the face at the size its
        // window's text is drawn at (FitTalk's), without best fit, and gets its own settings back after.
        static Text measured;
        static Font measuredFont;
        static int measuredSize;
        static bool measuredFit;
        internal static int Measures;
        internal static string LastMeasure = "";

        public static void LineBreaks_Prefix(string message, Text targetText)
        {
            measured = null;
            if (face == null || targetText == null || string.IsNullOrEmpty(message)) return;
            try
            {
                if (!CanRender(message.IndexOf('<') >= 0 ? tags.Replace(message, "") : message)) return;
                Text drawn = null;
                try { drawn = targetText.GetComponentInParent<Last.Message.MessageWindowController>()?.view?.MessageText; }
                catch (Exception) { drawn = null; }
                if (drawn == null) drawn = targetText;
                var (native, nativeSize) = NativeOf(drawn);
                if (native == null) (native, nativeSize) = NativeOf(targetText);
                if (native == null || nativeSize <= 0) return;
                float ratio = WidthRatio(native);
                int size = ratio < 1f ? Mathf.Max(1, Mathf.RoundToInt(nativeSize * ratio)) : nativeSize;
                size = FitCells(drawn, native, nativeSize, size);
                measured = targetText;
                measuredFont = targetText.font;
                measuredSize = targetText.fontSize;
                measuredFit = targetText.resizeTextForBestFit;
                if (targetText.font != face) SetFont(targetText, face);
                targetText.fontSize = size;
                targetText.resizeTextForBestFit = false;
                Measures++;
                LastMeasure = $"'{targetText.name}' measured in '{face.name}' at {size} (drawn '{drawn.name}', game's '{native.name}' {nativeSize}; " +
                              $"label had '{measuredFont?.name}' {measuredSize}{(measuredFit ? " best fit" : "")})";
            }
            catch (Exception e) { Hooks.WarnOnce("menu font line breaks", e); LineBreaks_Postfix(); }
        }

        public static void LineBreaks_Postfix()
        {
            var text = measured;
            measured = null;
            if (text == null) return;
            try
            {
                if (text.font != measuredFont) SetFont(text, measuredFont);
                text.fontSize = measuredSize;
                text.resizeTextForBestFit = measuredFit;
            }
            catch (Exception e) { Hooks.WarnOnce("menu font line breaks back", e); }
        }

        // a dialogue label's game font and size (before the face and FitTalk's size), or (null, 0) if unknown
        static (Font Font, int Size) NativeOf(Text label)
        {
            if (originals.TryGetValue(label, out var style))
            {
                int size = label.fontSize;
                return (style.Font, style.AppliedSize != 0 && size == style.AppliedSize ? style.OriginalSize : size);
            }
            return label.font == null || label.font == face ? (null, 0) : (label.font, label.fontSize);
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
            if (face == null || __instance == null || writingFont) return;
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
            nextTalkFrom = 0;
            if (mode != MenuFont.Current)
            {
                if (menu != null) nextScreens.Add(menu);
                nextTalkFrom = nextScreens.Count;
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
            talkFrom = nextTalkFrom;
            if (current == mode && (face != null) == (mode != MenuFont.Current)) return;

            foreach (var item in originals)
                if (item.Key != null) Restore(item.Key, item.Value);
            originals.Clear();
            foreach (var item in shortened)
                if (item.Key != null && item.Key.text == item.Value.Short) SetText(item.Key, item.Value.Full);
            shortened.Clear();
            current = mode;
            face = mode == MenuFont.Current ? null : Load(mode);
            widthRatios.Clear();
            pageFits.Clear();
            pageLines.Clear();
            plates.Clear();
            sweepPending = face != null;

            if (face != null && beforeRender == null)
            {
                // Native menus can create, reuse and restyle labels on any action. Apply the face
                // after those updates and before Unity rebuilds the canvas for this render.
                Canvas.WillRenderCanvases callback = (Action)Refresh;
                Canvas.add_preWillRenderCanvases(callback);
                beforeRender = callback;
            }
            // kept registered under Current (Refresh does nothing then): once removed, a callback added again
            // never ran, and a face chosen after Current reached only labels whose text changed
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
                    removed.Clear();
                    foreach (var item in shortened)
                        if (item.Key == null) removed.Add(item.Key);
                    foreach (var text in removed) shortened.Remove(text);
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
                for (int s = 0; s < screens.Count; s++)
                {
                    var screen = screens[s];
                    if (screen == null) continue;
                    bool talk = s >= talkFrom;
                    screen.GetComponentsInChildren(false, labels);
                    for (int i = 0, count = labels.Count; i < count; i++)
                    {
                        Apply(labels[i]);
                        if (talk) FitTalk(labels[i]);
                    }
                }
            }
            catch (Exception e) { Hooks.WarnOnce("menu font refresh", e); }
            finally { labels?.Clear(); }
        }

        // labels another feature sizes itself (the Combat Log copies the face and the menu's drawn size): no face or fit here
        internal static readonly HashSet<IntPtr> OwnSized = new();

        static void Apply(Text text)
        {
            if (text == null || OwnSized.Contains(text.Pointer) || !TryGetLabel(text, out var value)) return;
            var font = text.font;
            if (!CanRender(value))
            {
                if (originals.Remove(text, out var original)) Restore(text, original);
                return;
            }
            if (font == face) { Shorten(text, value); return; }
            if (font == null) return;

            SetOverride(text, font);
            if (inNativeHook) hookCorrections++;
            Shorten(text, value);
        }

        static void Shorten(Text text, string value)
        {
            if (!shortForms.TryGetValue(value, out var forms)) return;
            float ratio = FitRatio(text, value);
            fitRatios[value] = ratio;
            if (ratio >= 1f) return;
            if (ratio < .95f && forms.Length > 0)
            {
                string pick = forms[forms.Length - 1];
                foreach (var form in forms)
                    if (FitRatio(text, form) >= 1f) { pick = form; break; }
                shortened[text] = (value, pick);
                SetText(text, pick);
                ratio = FitRatio(text, pick);
                if (ratio >= 1f) return;
            }
            // just small enough: best fit pinned to one size (Restore puts the game's fit back)
            if (!originals.TryGetValue(text, out var style)) return;
            int full = FullSize(text);
            int size = Mathf.Max(1, Mathf.FloorToInt(full * ratio));
            var fit = new TextFit(true, size, size);
            if (FitOf(text) == fit) return;
            originals[text] = style with { AppliedFit = fit };
            SetFit(text, fit);
        }

        static int FullSize(Text text)
        {
            // the label's own size: SetOverride's best fit tops out there; a pinned size is below it
            if (originals.TryGetValue(text, out var style) && style.OriginalFit.Enabled) return Mathf.Max(text.fontSize, style.OriginalFit.Max);
            return text.fontSize;
        }

        // the room the label has over the width of value in the face at the label's full size, on one line
        static float FitRatio(Text text, string value)
        {
            float room = text.rectTransform.rect.width;
            if (room <= 0) return 1f;
            var settings = text.GetGenerationSettings(Vector2.zero);
            settings.fontSize = FullSize(text);
            settings.resizeTextForBestFit = false;
            settings.horizontalOverflow = HorizontalWrapMode.Overflow;
            float width = text.cachedTextGeneratorForLayout.GetPreferredWidth(value, settings) / text.pixelsPerUnit;
            return width <= 0 ? 1f : room / width;
        }

        static void SetText(Text text, string value)
        {
            bool was = writingFont;
            writingFont = true;
            try { text.text = value; }
            finally { writingFont = was; }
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
            if (text.font != face) WideNumbers.Release(text);
            var fit = FitOf(text);
            // A native font write can leave our best-fit settings in place.
            bool had = originals.TryGetValue(text, out var previous);
            var originalFit = had && fit == previous.AppliedFit ? previous.OriginalFit : fit;
            // a dialogue label already drawn smaller keeps its own size on record
            bool sized = had && previous.AppliedSize != 0 && text.fontSize == previous.AppliedSize;
            var appliedFit = originalFit;
            if (current >= MenuFont.Ff6Snes && !originalFit.Enabled)
            {
                // Pixel faces can be wider at the same point size. Keep labels within their rectangles.
                int size = text.fontSize;
                appliedFit = new TextFit(true, Mathf.Max(1, size / 2), size);
            }
            else if (current >= MenuFont.Ff6Snes && originalFit.Min > originalFit.Max / 2)
            {
                // The game's own best fit can be pinned to one size (FF VI's learning % in the Magic list: 32-32 in a
                // 43 px row). A taller face doesn't fit that size and best fit then draws nothing: let it come down.
                appliedFit = originalFit with { Min = Mathf.Max(1, originalFit.Max / 2) };
            }
            originals[text] = new LabelStyle(native, originalFit, appliedFit,
                sized ? previous.OriginalSize : 0, sized ? previous.AppliedSize : 0);
            if (text.font != face) SetFont(text, face);
            if (fit != appliedFit) SetFit(text, appliedFit);
        }

        // The game breaks dialogue into lines for its own font and lays the window out for them: lines in a
        // wider face ran out of the window (FF III's NES letters), and best fit shrank a full window's text so
        // the size jumped from message to message. Dialogue in a face is drawn at one size, as wide as the game's
        // Classic font (which fits its windows), and never resized: best fit stays as the game set it.
        static int talkCalls, talkNotFace, talkNoRecord;
        static void FitTalk(Text text)
        {
            talkCalls++;
            if (text == null || text.font != face) { talkNotFace++; return; }
            if (!originals.TryGetValue(text, out var style))
            {
                // the face got here without a record (after the choice went through Current, the game copies a
                // window's font across): the game's own font and size are its native ones
                talkNoRecord++;
                Font main = null;
                // (a call, not inline: a game without these members fails when the method is compiled)
                try { main = MainFont(); } catch (Exception e) { Hooks.WarnOnce("menu font main", e); }
                if (main == null) return;
                var fit = FitOf(text);
                originals[text] = style = new LabelStyle(main, fit with { Enabled = false }, fit);
            }
            int size = text.fontSize;
            int native = style.AppliedSize != 0 && size == style.AppliedSize ? style.OriginalSize : size;
            float ratio = WidthRatio(style.Font);
            int fitted = ratio < 1f ? Mathf.Max(1, Mathf.RoundToInt(native * ratio)) : native;
            fitted = FitCells(text, style.Font, native, fitted);
            // never best fit: that is what shrank a full window's text
            var want = style.OriginalFit with { Enabled = false };
            if (size == fitted && FitOf(text) == want && style.AppliedFit == want
                && style.AppliedSize == (fitted == native ? 0 : fitted)) return;

            if (size != fitted) text.fontSize = fitted;
            if (FitOf(text) != want) SetFit(text, want);
            originals[text] = style with
            {
                AppliedFit = want,
                OriginalSize = fitted == native ? 0 : native,
                AppliedSize = fitted == native ? 0 : fitted,
            };
        }

        // Dialogue labels truncate: a line that runs past the label's bottom isn't drawn. The faces' lines are
        // taller than the game's fonts at the same size (FF VI's SNES face at 31 is 52.5 px a line against
        // SE-ALPSTN's 46.5 px at 40), so a page could lose lines: the 50 px battle message banner drew nothing
        // (and the game, measuring with the same label, then paged the message a word at a time), and the
        // 207 px field window lost the 4th line of a full page. The size comes down until the lines the game
        // fits on a page (as many of its own font's lines as the label holds, no more than its window's
        // lines per page) fit the label. The label's height doesn't follow its text (the field window is 207 px
        // for one line or four), so the size can't feed back into the room.
        static readonly Dictionary<(Font, int, int, int, int, int), int> pageFits = new Dictionary<(Font, int, int, int, int, int), int>();
        static readonly Dictionary<IntPtr, (int Lines, int Frame)> pageLines = new Dictionary<IntPtr, (int Lines, int Frame)>();

        // Pixel Perfect and CRT draw a pixel of the face as whole cells of the filter (PixelMenus), up to a quarter larger than
        // the size asked for. The game broke the lines for the smaller letters and they ran over the window's right edge (the
        // user's Deck, 2026-12-31). Dialogue is given the size it will be drawn at, before its lines are measured: the nearest
        // whole one, or the next below when a full page of the nearest doesn't fit the window.
        // Not a speaker's name plate: the plate follows its label's size, and the name came out smaller at each new message.
        static int FitCells(Text text, Font native, int nativeSize, int fitted)
        {
            if (IsPlate(text)) return FitPage(text, native, nativeSize, fitted);
            int whole = PixelMenus.WholeSize(text, fitted, false);
            if (whole > 0 && FitPage(text, native, nativeSize, whole) == whole) return whole;
            int page = FitPage(text, native, nativeSize, fitted);
            whole = PixelMenus.WholeSize(text, page, true);
            return whole > 0 ? whole : page;
        }

        static int FitPage(Text text, Font native, int nativeSize, int fitted)
        {
            if (native == null || face == null || fitted <= 1 || text.verticalOverflow != VerticalWrapMode.Truncate) return fitted;
            float room = text.rectTransform.rect.height;
            if (room <= 0f) return fitted;
            int perPage = PageLines(text);
            // The game gives a dialogue label in a face a line spacing of 1 (FF VI's Classic Font Style) or 1.06 (the
            // default one). A larger value is the game font's own spacing, left on the label from before the face
            // went on (1.46 on FF VI's first field message after a load under Classic), which the game replaces at
            // the next message: measured with it, that one message came out smaller than the rest. One size a window.
            float spacing = Mathf.Min(text.lineSpacing, MaxFaceSpacing);
            var key = (native, nativeSize, fitted, Mathf.RoundToInt(room * 2f), perPage, Mathf.RoundToInt(spacing * 100f));
            if (pageFits.TryGetValue(key, out int done)) return done;
            int result = fitted;
            try
            {
                int lines = 0;
                while (lines < 12 && LinesHeight(text, native, nativeSize, lines + 1, spacing) <= room + .5f) lines++;
                // outside a message window (or before it is found) only a one-line label is fitted: the lines a
                // page holds aren't known, and the room alone overstates them (FF VI's Classic font fits 5 of its
                // lines in the 4-line field window)
                if (perPage > 0 && lines > perPage) lines = perPage;
                else if (perPage <= 0 && lines > 1) lines = 0;
                if (lines > 0)
                {
                    while (result > 1 && LinesHeight(text, face, result, lines, spacing) > room + .5f) result--;
                    if (result != fitted)
                        Kit.Info($"[menu font] dialogue page: '{face.name}' at {result}, not {fitted}: {lines} line(s) (page {perPage}, spacing {spacing:0.##}) in " +
                            $"{room:0.#} px ('{native.name}' {nativeSize}: {LinesHeight(text, native, nativeSize, lines, spacing):0.#} px)");
                }
            }
            catch (Exception e) { Hooks.WarnOnce("menu font line height", e); result = fitted; }
            return pageFits[key] = result;
        }

        // is this the label a message window writes the speaker's name into? (Lines are measured before their window is shown,
        // when a label's window isn't found: such a label is taken for the words, and looked up again.)
        static readonly Dictionary<IntPtr, bool> plates = new();
        static bool IsPlate(Text text)
        {
            if (plates.TryGetValue(text.Pointer, out bool known)) return known;
            try
            {
                var name = text.GetComponentInParent<Last.Message.MessageWindowController>()?.view?.SpekerText;
                if (name == null) return false;
                if (plates.Count > 512) plates.Clear();
                return plates[text.Pointer] = name.Pointer == text.Pointer;
            }
            catch (Exception e) { Hooks.WarnOnce("menu font name plate", e); return false; }
        }

        // the lines a page of the label's message window holds (0: not in one, or not found yet: a window that is
        // still inactive isn't found, so a miss is looked up again half a second later)
        static int PageLines(Text text)
        {
            var at = text.Pointer;
            int frame = Time.frameCount;
            if (pageLines.TryGetValue(at, out var known) && (known.Lines > 0 || frame - known.Frame < 30)) return known.Lines;
            int lines = 0;
            try
            {
                var window = text.GetComponentInParent<Last.Message.MessageWindowController>();
                if (window != null) lines = window.NewLineCount;
            }
            catch (Exception e) { Hooks.WarnOnce("menu font page lines", e); }
            if (pageLines.Count > 512) pageLines.Clear();
            pageLines[at] = (lines, frame);
            return lines;
        }

        const float MaxFaceSpacing = 1.06f;

        static float LinesHeight(Text text, Font font, int size, int lines, float spacing)
        {
            var settings = text.GetGenerationSettings(new Vector2(100000f, 0f));
            settings.font = font;
            settings.fontSize = size;
            settings.lineSpacing = spacing;
            settings.resizeTextForBestFit = false;
            settings.horizontalOverflow = HorizontalWrapMode.Overflow;
            settings.verticalOverflow = VerticalWrapMode.Overflow;
            string sample = "Ag";
            for (int i = 1; i < lines; i++) sample += "\nAg";
            float ppu = text.pixelsPerUnit;
            return text.cachedTextGeneratorForLayout.GetPreferredHeight(sample, settings) / (ppu > 0f ? ppu : 1f);
        }

        // average advance over English text, the Classic font (or the label's own) against the face, at one size
        const string WidthSample = "This is Mobliz. Nothing exciting ever happens here... "
            + "The quick brown fox jumps over the lazy dog! THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG? 0123456789";

        static float WidthRatio(Font native)
        {
            if (native == null || face == null) return 1f;
            if (widthRatios.TryGetValue(native, out float ratio)) return ratio;
            ratio = 1f;
            try
            {
                var classic = ClassicFont();
                float own = Advance(native), wide = Advance(face);
                float reference = classic != null ? Advance(classic) : 0f;
                if (reference <= 0f) reference = own;
                if (reference > 0f && wide > reference) ratio = reference / wide;
                Kit.Info($"[menu font] dialogue: '{face.name}' at {ratio:0.00} of the size (as wide as '{classic?.name}' " +
                    $"{(reference > 0f ? wide / reference : 0f):0.00}x; label's own '{native.name}')");
            }
            catch (Exception e) { Hooks.WarnOnce("menu font width", e); }
            return widthRatios[native] = ratio;
        }

        static Font MainFont()
        {
            // the font chosen in the game's Config (GetMainFontInstance and GetFontType give the Japanese one)
            try
            {
                var config = Last.Management.SystemConfig.Instance();
                return config == null ? null : Last.Management.FontManager.Instance?.GetFont(config.FontType)?.FontInstance;
            }
            catch (Exception e) { Hooks.WarnOnce("menu font main", e); return null; }
        }

        // the game's Classic font (Config > Font Style, FontType Font08), loaded or not
        // (FF VI only: in the other games which FontType is Classic hasn't been checked; they measure the label's own)
        static Font ClassicFont()
        {
#if FF6_BUILD
            try { return Last.Management.FontManager.Instance?.GetFont(Last.Management.FontManager.FontType.Font08)?.FontInstance; }
            catch (Exception e) { Hooks.WarnOnce("menu font classic", e); return null; }
#else
            return null;
#endif
        }

        static float Advance(Font font)
        {
            const int size = 32;
            font.RequestCharactersInTexture(WidthSample, size, FontStyle.Normal);
            float total = 0f;
            foreach (char ch in WidthSample)
                // the raw field: the advance getter calls a Math.Round overload the game doesn't ship
#pragma warning disable CS0618
                if (font.GetCharacterInfo(ch, out var info, size, FontStyle.Normal)) total += info.width;
#pragma warning restore CS0618
            return total;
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
            if (text.font == face) WideNumbers.Release(text);
            if (text.font == face) SetFont(text, original.Font);
            if (original.AppliedSize != 0 && text.fontSize == original.AppliedSize) text.fontSize = original.OriginalSize;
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
            $"font hooks {fontHook}/{textHook}/{enableHook}; immediate corrections {hookCorrections}; talk {TalkSizes()}; shortened {ShortenedNames()}; fit {FitRatios()}";

        // test runs: each dialogue label's face, size and best fit, and the width ratios found
        static string TalkSizes()
        {
            var parts = new List<string>();
            try
            {
                var found = new Il2CppSystem.Collections.Generic.List<Text>();
                for (int s = talkFrom; s < screens.Count; s++)
                {
                    if (screens[s] == null) continue;
                    screens[s].GetComponentsInChildren(false, found);
                    foreach (var text in found)
                        if (TryGetLabel(text, out var value))
                            parts.Add($"'{(value.Length > 12 ? value.Substring(0, 12) : value)}' {(text.font == face ? "face" : text.font?.name)} " +
                                $"size {text.fontSize} fit {text.resizeTextForBestFit}/{text.resizeTextMaxSize}");
                }
            }
            catch (Exception e) { parts.Add(e.GetType().Name); }
            var ratios = new List<string>();
            foreach (var item in widthRatios) ratios.Add($"{(item.Key == null ? "(gone)" : item.Key.name)} {item.Value:0.00}");
            return $"from {talkFrom} of {screens.Count} (fits {talkCalls}, not face {talkNotFace}, no record {talkNoRecord}, frame {Time.frameCount}): {string.Join(", ", parts)}; ratios [{string.Join(", ", ratios)}]";
        }

        static string FitRatios()
        {
            var parts = new List<string>();
            foreach (var item in fitRatios) parts.Add($"{item.Key} {item.Value:0.00}");
            return parts.Count == 0 ? "none" : string.Join(", ", parts);
        }

        static string ShortenedNames()
        {
            var names = new SortedSet<string>();
            foreach (var item in shortened)
                if (item.Key != null && item.Key.text == item.Value.Short) names.Add($"{item.Value.Full}->{item.Value.Short}");
            return names.Count == 0 ? "none" : string.Join(", ", names);
        }
    }
}
