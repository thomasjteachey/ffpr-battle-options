using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.UI;
using PrKit;
using UnityEngine;
using UnityEngine.UI;
using KeyCamp = Last.UI.KeyInput.MainMenuController;
using ResultMenu = Last.UI.KeyInput.ResultMenuController;

namespace BattleOptions
{
    // The four classic menus share one palette and frame. The native controls keep input and values.
    class BattleWindowStyle : Feature
    {
        static readonly List<(Image Image, Sprite Sprite, Image.Type Type, Color Color, bool FillCenter)> changed =
            new List<(Image, Sprite, Image.Type, Color, bool)>();
        static Sprite frame, outline, background, coveredBackground;
        static InterfaceTheme theme;
        static int frames, colorKey;
        static GameObject styled;

        public override void Apply(Harmony harmony)
        {
            RetroMenuFonts.Install(harmony);
            Hooks.Patch(harmony, typeof(KeyCamp), nameof(KeyCamp.Show), typeof(BattleWindowStyle), postfix: nameof(CampShown));
            Hooks.Patch(harmony, typeof(KeyCamp), nameof(KeyCamp.ShowBySpecifiedCommandId), typeof(BattleWindowStyle), postfix: nameof(CampShown));
            Hooks.Patch(harmony, typeof(ResultMenu), nameof(ResultMenu.Show), typeof(BattleWindowStyle), postfix: nameof(ResultShown));
            Hooks.Patch(harmony, typeof(ResultMenu), nameof(ResultMenu.Close), typeof(BattleWindowStyle), prefix: nameof(ResultClosed));
        }

        static void CampShown(KeyCamp __instance)
        {
            try
            {
                // The opener knows the live controller. Style it before its first canvas render
                // without waiting for the periodic search to discover it.
                ClassicMenuLayout.TrackCamp(__instance);
                Plugin.Features?.Get<BattleWindowStyle>()?.Tick();
            }
            catch (Exception e) { Hooks.WarnOnce("camp opening style", e); }
        }

        static int treeSize;

        // the menu on screen now (battle, else the field menu), for the test recorder
        internal static GameObject MenuRoot() =>
            Last.Battle.BattlePlugManager.Instance()?.IsBattle() == true ? BattleUIManager.Instance?.keyMenuParent : ClassicMenuLayout.CampRoot();

        // test runs (bo shop <group>): a shop held open as a script's shop call holds it
        internal static int TestShopGroup = -1;
        internal static bool TestShopFirst;

        static void TickTestShop()
        {
#if FF5_BUILD || FF6_BUILD
            if (TestShopGroup < 0) return;
            try
            {
                int open = Last.Interpreter.Instructions.SystemCall.Current.OpenShopCommon(TestShopGroup, TestShopFirst);
                TestShopFirst = false;
                if (open == 0) TestShopGroup = -1;
            }
            catch (Exception e) { Hooks.WarnOnce("test shop", e); TestShopGroup = -1; }
#endif
        }

        internal void Tick()
        {
            TickTestShop();
            var selected = InterfaceThemes.Active;
            // Window Color: the remaster's own windows recoloured, an interface style's drawn in the colour
            bool recolor = selected == null && WindowColor.Custom;
            bool enabled = selected != null || recolor;
            var font = Settings.RetroMenuFont.Value;
            bool refresh = ++frames % 12 == 1;
            if (theme != selected)
            {
                ClassicMenuLayout.Reset();
                Restore();
                ReleaseSprites();
                theme = selected;
                refresh = true;
            }
            if (colorKey != WindowColor.Key)
            {
                colorKey = WindowColor.Key;
                // the sprites are repainted where they are: every image showing them (and the frames the
                // layout drew) follows
                if (frame != null) PaintSprites();
                WindowColor.Repaint();
                refresh = true;
            }
            bool active = selected != null || font != MenuFont.Current;
            var battle = (active || recolor) && Last.Battle.BattlePlugManager.Instance()?.IsBattle() == true
                ? BattleUIManager.Instance?.keyMenuParent : null;
            var field = (active || recolor) && battle == null ? ClassicMenuLayout.CampRoot() : null;
            ClassicMenuLayout.Refresh(active ? battle : null, active ? field : null, theme);
            var parent = battle ?? field;
            // the dialogue windows (field and battle messages, their choices) wear the font style, and the
            // interface style's frame too
            var dialogue = active || recolor ? TalkRoots() : null;
            RetroMenuFonts.Select(active ? parent : null, active ? dialogue : null, font);
            var talk = enabled ? dialogue : null;
            // a shop (its own scene: neither the field menu nor a message) wears the same windows
            var shop = enabled ? ShopRoot() : null;
            if (!enabled || (parent == null && talk.Count == 0 && shop == null))
            {
                if (changed.Count != 0) Restore();
                return;
            }
            if (parent != styled) { Restore(); styled = parent; refresh = true; }
            // a window the game has just created gets its SNES frame on its first frame, not at the next refresh
            int size = parent == null ? 0 : ClassicMenuLayout.TreeSize(parent.transform);
            foreach (var root in talk) size += ClassicMenuLayout.TreeSize(root.transform);
            if (shop != null) size += ClassicMenuLayout.TreeSize(shop.transform);
            if (size != treeSize) { treeSize = size; refresh = true; }
            if (!refresh) return;
            if (theme != null && frame == null) MakeSprites();
            var images = new List<Image>();
            if (parent != null) images.AddRange(parent.GetComponentsInChildren<Image>(true));
            int menuImages = images.Count;
            foreach (var root in talk) images.AddRange(root.GetComponentsInChildren<Image>(true));
            talkImages = images.Count - menuImages;
            if (shop != null) images.AddRange(shop.GetComponentsInChildren<Image>(true));
            shopImages = shop == null ? 0 : images.Count - menuImages - talkImages;
            var borders = new HashSet<Transform>();
            var fills = new HashSet<Transform>();
            foreach (var image in images)
            {
                if (image == null || image.sprite == null || !image.enabled) continue;
                var sprite = image.sprite;
                if (sprite == frame || sprite == outline || sprite.name == "UI_Common_WindowFrame01")
                    borders.Add(image.transform.parent);
                else if (sprite == background || sprite == coveredBackground || IsNativeFill(sprite) || WindowColor.IsCopy(sprite))
                    fills.Add(image.transform.parent);
            }
            foreach (var image in images)
            {
                if (image == null || image.sprite == null || !image.enabled) continue;
                var sprite = image.sprite;
                Sprite replacement;
                if (theme == null)
                {
                    // the remaster's own frame stays; its fill takes the colour
                    if (!IsNativeFill(sprite) || (replacement = WindowColor.Recolored(sprite)) == null) continue;
                    changed.Add((image, sprite, image.type, image.color, image.fillCenter));
                    image.sprite = replacement;
                    continue;
                }
                if (sprite.name == "UI_Common_WindowFrame01")
                    replacement = fills.Contains(image.transform.parent) ? frame : outline;
                else if (IsNativeFill(sprite))
                    replacement = borders.Contains(image.transform.parent) ? coveredBackground : background;
                else continue;

                changed.Add((image, sprite, image.type, image.color, image.fillCenter));
                image.sprite = replacement;
                image.type = replacement == frame || replacement == outline ? Image.Type.Sliced : Image.Type.Simple;
                image.color = Color.white;
                image.fillCenter = true;
            }
        }

        // The game's message windows: the field's and the battle's, with the choice lists that open beside them.
        // They exist from the scene's start (off until a line shows), so they are framed before the first line.
        // The victory screen (the keyboard/gamepad result menu) is framed the same way while it is open.
        static readonly List<GameObject> talkRoots = new List<GameObject>();
        static int talkImages;
        static ResultMenu result;

        static void ResultShown(ResultMenu __instance) => result = __instance;
        static void ResultClosed() => result = null;

        internal static GameObject ResultRoot()
        {
            try
            {
                var go = result == null ? null : result.gameObject;
                return go != null && go.activeInHierarchy ? go : null;
            }
            catch { result = null; return null; }
        }

        // The open shop's windows (Buy/Sell/Equip lists, the party, gil): ShopUIManager's key-input controller
        static int shopImages;

        internal static GameObject ShopRoot()
        {
            try
            {
                var manager = Last.Management.ShopUIManager.Instance;
                if (manager == null || !manager.IsOpen) return null;
                var go = manager.controller == null ? null : manager.controller.gameObject;
                return go != null && go.activeInHierarchy ? go : null;
            }
            catch (Exception e) { Hooks.WarnOnce("shop windows", e); return null; }
        }

        internal static string ShopStatus()
        {
            var root = ShopRoot();
            if (root == null) return "shop: none open";
            var names = new Dictionary<string, int>();
            foreach (var image in root.GetComponentsInChildren<Image>(true))
                if (image != null && image.sprite != null && image.enabled)
                    names[image.sprite.name] = names.TryGetValue(image.sprite.name, out var n) ? n + 1 : 1;
            var list = new List<string>();
            foreach (var pair in names) list.Add($"{pair.Key} x{pair.Value}");
            return $"shop: {root.name}, styled images {shopImages}; {string.Join(", ", list)}";
        }

        static List<GameObject> TalkRoots()
        {
            talkRoots.Clear();
            try
            {
                var manager = Last.Message.MessageWindowManager.Instance;
                var victory = ResultRoot();
                if (manager == null) { if (victory != null) talkRoots.Add(victory); return talkRoots; }
                // (not BattleParentObject: that is the whole battle and menu UI, thousands of images)
                foreach (var root in new[] { manager.FieldParentObject, manager.battleWindowController?.gameObject, manager.SelectedParent, manager.MultipleParent, victory })
                {
                    if (root == null) continue;
                    bool held = false;
                    foreach (var other in talkRoots)
                        if (other == root || root.transform.IsChildOf(other.transform)) { held = true; break; }
                    if (!held) talkRoots.Add(root);
                }
            }
            catch (Exception e) { Hooks.WarnOnce("dialogue windows", e); }
            return talkRoots;
        }

        internal static List<GameObject> TalkRootsForTest() => new List<GameObject>(TalkRoots());

        // test runs (bo talk): the dialogue roots and every window-like sprite under them
        internal static string TalkStatus()
        {
            var parts = new List<string>();
            foreach (var root in TalkRoots())
            {
                var names = new Dictionary<string, int>();
                foreach (var image in root.GetComponentsInChildren<Image>(true))
                    if (image != null && image.sprite != null)
                        names[image.sprite.name] = names.TryGetValue(image.sprite.name, out var n) ? n + 1 : 1;
                var list = new List<string>();
                foreach (var pair in names) list.Add($"{pair.Key} x{pair.Value}");
                parts.Add($"{root.name} ({(root.activeInHierarchy ? "on" : "off")}): {string.Join(", ", list)}");
            }
            return $"dialogue roots {parts.Count}, images {talkImages}; line measures {RetroMenuFonts.Measures}: {RetroMenuFonts.LastMeasure}; {string.Join(" | ", parts)}";
        }

        static void Restore()
        {
            foreach (var item in changed)
            {
                if (item.Image == null) continue;
                item.Image.sprite = item.Sprite;
                item.Image.type = item.Type;
                item.Image.color = item.Color;
                item.Image.fillCenter = item.FillCenter;
            }
            changed.Clear();
            styled = null;
        }

        // the game's own sprite of an image this style may have replaced
        internal static Sprite NativeSprite(Image image)
        {
            foreach (var item in changed)
                if (item.Image == image) return item.Sprite;
            return image.sprite;
        }

        // 03 is the popups' fill (the Items page's Sort list, FF V's Magic side window)
        static bool IsNativeFill(Sprite sprite) => sprite.name == "UI_Common_WindowFrame02" || sprite.name == "UI_Common_WindowFrame03" ||
            sprite.name == "UI_Common_WindowFrame04";

        // One of this mod's window sprites, an earlier style's too, in another mod's window (it copied the message window's).
        internal static bool IsOwnSprite(Sprite sprite) => sprite != null && sprite.name.StartsWith("Battle Options ", StringComparison.Ordinal);

        // the game's sprite that one of this mod's stands for (null: none seen yet)
        internal static Sprite GamesOwn(Sprite sprite)
        {
            if (!IsOwnSprite(sprite)) return sprite;
            bool border = sprite.name.StartsWith("Battle Options window", StringComparison.Ordinal);
            foreach (var item in changed)
                if (item.Sprite != null && (border ? item.Sprite.name == "UI_Common_WindowFrame01" : IsNativeFill(item.Sprite))) return item.Sprite;
            return null;
        }

        internal static bool IsWindowSprite(Sprite sprite) => sprite != null &&
            (sprite == frame || sprite == outline || sprite == background || sprite == coveredBackground ||
             sprite.name == "UI_Common_WindowFrame01" || IsNativeFill(sprite) || WindowColor.IsCopy(sprite));

        // a window's border (one per window: its fill is a second image)
        internal static bool IsBorderSprite(Sprite sprite) => sprite != null &&
            (sprite == frame || sprite == outline || sprite.name == "UI_Common_WindowFrame01");

        // the interface style's window sprite (null under the remaster's own style)
        internal static Sprite ThemeFrame()
        {
            if (theme == null) return null;
            if (frame == null) MakeSprites();
            return frame;
        }

        internal static void DrawFrame(RectTransform parent)
        {
            if (frame == null) MakeSprites();
            var go = new GameObject("Window frame");
            go.layer = parent.gameObject.layer;
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var image = go.AddComponent<Image>();
            image.sprite = frame;
            image.type = Image.Type.Sliced;
            // The frame is decoration. Cursor and touch hit tests remain on the native panels.
            image.raycastTarget = false;
        }

        const int SpriteWidth = 96, SpriteHeight = 160;

        static void MakeSprites()
        {
            int slice = Slice(theme.Frame);
            var border = new Vector4(slice, slice, slice, slice);
            frame = Create("Battle Options window", SpriteWidth, SpriteHeight, border);
            outline = Create("Battle Options window rim", SpriteWidth, SpriteHeight, border);
            background = Create("Battle Options blue window fill", 1, SpriteHeight, Vector4.zero);
            coveredBackground = Create("Battle Options covered window fill", 1, 1, Vector4.zero);
            coveredBackground.texture.SetPixels(new[] { Color.clear });
            coveredBackground.texture.Apply(false, false);
            PaintSprites();
        }

        static int Slice(FrameTheme style)
        {
            int radius = style.Radius, rim = style.Thickness;
            return style.Edge == FrameEdge.Pixel ? rim + Mathf.CeilToInt(rim / 3f) + 1 : Mathf.Max(radius, rim) + 1;
        }

        // the theme's frame in its colours, or Window Color's, into the sprites' own textures
        static void PaintSprites()
        {
            const int width = SpriteWidth, height = SpriteHeight;
            var style = theme.Frame;
            bool pixelEdge = style.Edge == FrameEdge.Pixel;
            int radius = style.Radius, rim = style.Thickness;
            float pixel = rim / 3f;
            var (top, bottom) = WindowColor.Fill(style);
            var highlight = FrameTheme.ColorOf(style.Highlight);
            var shadow = FrameTheme.ColorOf(style.Shadow);
            var allPixels = new Color[width * height];
            var rimPixels = new Color[allPixels.Length];
            var backgroundPixels = new Color[height];
            for (int y = 0; y < height; y++)
            {
                float t = Mathf.Clamp01((y - rim) / (height - 2f * rim - 1));
                t = style.Bands == 1 ? .65f : Mathf.Round(t * style.Bands) / style.Bands;
                var fill = Color.Lerp(bottom, top, Mathf.Pow(t, 1.48f));
                backgroundPixels[y] = fill;
                for (int x = 0; x < width; x++)
                {
                    int index = y * width + x;
                    if (pixelEdge)
                    {
                        int horizontal = Mathf.FloorToInt(Mathf.Min(x, width - x - 1) / pixel);
                        int vertical = Mathf.FloorToInt(Mathf.Min(y, height - y - 1) / pixel);
                        int band = Mathf.Min(horizontal, vertical);
                        if (horizontal == 0 && vertical == 0) continue;
                        if (band >= 3 && (horizontal != 3 || vertical != 3)) allPixels[index] = fill;
                        else rimPixels[index] = allPixels[index] = band == 1 && horizontal != vertical ? highlight : shadow;
                        continue;
                    }
                    float cx = x + .5f - width / 2f;
                    float cy = y + .5f - height / 2f;
                    float dx = Mathf.Abs(cx) - (width / 2f - radius);
                    float dy = Mathf.Abs(cy) - (height / 2f - radius);
                    var curve = new Vector2(Mathf.Max(0, dx), Mathf.Max(0, dy));
                    float distance = radius - (curve.magnitude + Mathf.Min(0, Mathf.Max(dx, dy)));
                    if (distance < 0) continue;
                    if (distance >= rim)
                    {
                        allPixels[index] = fill;
                        continue;
                    }
                    // Keep the highlight flowing around the corner instead of ending it at a diagonal seam.
                    var normal = curve.sqrMagnitude > 0 ? curve.normalized : dx > dy ? Vector2.right : Vector2.up;
                    float light = Mathf.Clamp01(.40f - .48f * normal.x * Mathf.Sign(cx) + .64f * normal.y * Mathf.Sign(cy));
                    rimPixels[index] = allPixels[index] = Bevel(distance * 14f / rim, light, highlight, shadow);
                }
            }
            // The fill and rim share a texture so the fill stays inside the corner profile.
            Fill(frame, allPixels);
            Fill(outline, rimPixels);
            Fill(background, backgroundPixels);
        }

        static void Fill(Sprite sprite, Color[] pixels)
        {
            sprite.texture.SetPixels(pixels);
            sprite.texture.Apply(false, false);
        }

        static Color Bevel(float distance, float light, Color highlight, Color shadow)
        {
            return distance switch
            {
                < 1.5f => Color.Lerp(new Color32(16, 17, 34, 255), new Color32(149, 151, 175, 255), light),
                < 5.0f => Color.Lerp(shadow, highlight, light),
                < 8.0f => Color.Lerp(Color.Lerp(shadow, highlight, .13f), Color.Lerp(shadow, highlight, .75f), light),
                < 11.0f => Color.Lerp(new Color32(112, 118, 127, 255), new Color32(115, 131, 153, 255), light),
                _ => Color.Lerp(new Color32(40, 45, 64, 255), new Color32(63, 75, 112, 255), light),
            };
        }

        static void ReleaseSprites()
        {
            if (frame == null) return;
            // (another mod may have taken the message window's sprite, ours by then, for a window of its own: it would turn white)
            foreach (var sprite in GuestWindows.Any ? Array.Empty<Sprite>() : new[] { frame, outline, background, coveredBackground })
            {
                if (sprite == null) continue;
                UnityEngine.Object.Destroy(sprite.texture);
                UnityEngine.Object.Destroy(sprite);
            }
            frame = outline = background = coveredBackground = null;
        }

        // (readable: Window Color repaints it)
        static Sprite Create(string name, int width, int height, Vector4 border)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
              hideFlags = HideFlags.HideAndDontSave };
            var sprite = Sprite.Create(texture, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f),
                                       100f, 0, SpriteMeshType.FullRect, border);
            sprite.name = name;
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        internal static string Status()
        {
            var ui = BattleUIManager.Instance;
            var labels = new List<string>();
            bool commands = false;
            if (ui?.keyMenuParent != null)
                foreach (var text in ui.keyMenuParent.GetComponentsInChildren<Text>(true))
                {
                    if (text == null || !text.gameObject.activeInHierarchy || string.IsNullOrWhiteSpace(text.text)) continue;
                    if (text.text.Trim() == "Attack" || text.text.Trim() == "Magitek") commands = true;
                    var value = text.text.Replace("\n", " ");
                    if (value.Length > 20) value = value.Substring(0, 20);
                    if (labels.Count < 16) labels.Add(value);
                }
            return $"SNES battle UI {(theme != null ? "on" : "off")}; {changed.Count} window images styled; " +
                   $"commands visible {commands}; victory screen {(ResultRoot() == null ? "closed" : "framed " + talkRoots.Contains(ResultRoot()))}; {ClassicMenuLayout.Status()};{RetroMenuFonts.Status()}; " +
                   $"interface {theme?.Id ?? InterfaceThemes.DefaultId}; {WindowColor.Status()}; labels {string.Join(" / ", labels)}";
        }

    }
}
