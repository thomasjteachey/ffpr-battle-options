using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PrKit;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // Windows another mod draws over the game's main menu.
    //
    // A mod that isn't built on the kit draws its window on a screen canvas of its own, at places worked out for the remaster's own
    // menu. The SNES interface styles lay that menu out anew, and the window then covers it. Only under those styles (in the
    // remaster's own menu it is left as its mod draws it), such a window gets a place of its own:
    //   - the menu's right-hand column makes room under the gil;
    //   - a message across the screen, and any window on the menu's other pages, stays at its mod's place, whole on the screen;
    //   - it wears the menu's window, and a text too wide for its own box is brought down to it.
    // Nothing of the other mod is changed for good: it goes on placing its window and this puts the pictures where they belong
    // before each frame is drawn. What covers the whole screen (a scene, a film, a curtain) is left alone.
    //
    // A window can also have a Plan here: its parts laid out anew for a small place, by their names. The first is the
    // Restoration Project's moon in FF IV's The After Years.
    static class GuestWindows
    {
        sealed class Guest
        {
            public Canvas Canvas;
            public Plan Plan;
            public bool Game;       // the game's own canvas after all
            public bool Judged;
            public Box Drawn;       // where the mod itself puts it, in screen pixels
            public int SeenAt = -1; // the last frame it was drawn
            public float Room;      // what it took of the menu's column
            public bool InMenu;     // last seen over the menu
            public int Layer = -1;  // its canvas's own layer while the menu's camera draws it
        }

        // the mod's own place of a part this moved, and the place it was given
        struct Moved { public Vector3 Position, Scale, ToPosition, ToScale; }

        static readonly Dictionary<int, Guest> guests = new();
        static readonly Dictionary<int, Moved> moved = new();
        static readonly HashSet<int> hidden = new();
        static readonly Dictionary<int, (Sprite Sprite, Image.Type Type, float Unit)> dressed = new();
        static readonly Dictionary<int, Font> lettered = new();   // the texts given the menu's letters, and their own
        static readonly List<int> gone = new();
        static int nextScan, openedAt = -1;
        static string did = "nothing";
        internal static bool Plans = true;   // test runs: bo guests plans off

        internal static bool Any => guests.Count != 0;

        // ---- the canvases ----

        static void Scan(bool now)
        {
            if (!now && Time.frameCount < nextScan) return;
            nextScan = Time.frameCount + 15;
            gone.Clear();
            foreach (var pair in guests) if (pair.Value.Canvas == null) gone.Add(pair.Key);
            foreach (int id in gone) guests.Remove(id);
            foreach (var canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
            {
                if (canvas == null || canvas.renderMode != RenderMode.ScreenSpaceOverlay || !canvas.isRootCanvas) continue;
                int id = canvas.GetInstanceID();
                if (guests.ContainsKey(id)) continue;
                guests[id] = new Guest { Canvas = canvas, Plan = Plan.All.FirstOrDefault(p => p.Name == canvas.name) };
            }
        }

        // a canvas with a script of the game's on it is the game's
        static bool IsGames(Guest guest)
        {
            if (guest.Judged) return guest.Game;
            var parts = guest.Canvas.GetComponentsInChildren<MonoBehaviour>(true);
            if (parts.Length == 0) return true;   // nothing on it yet
            guest.Judged = true;
            foreach (var part in parts)
                if (part != null && part.GetIl2CppType().Assembly.GetName().Name == "Assembly-CSharp") { guest.Game = true; break; }
            return guest.Game;
        }

        // ---- every frame, before the canvases are drawn ----

        // how much of the menu's column the windows need, in the menu's own units (0: none)
        internal static float Room(float columnWidth, float columnHeight)
        {
            Scan(true);
            float room = 0f;
            foreach (var plan in Plan.All)
                if (Plans && plan.Expected()) room = Math.Max(room, plan.Height);
            foreach (var guest in guests.Values)
            {
                // a window that was there the last time: its room is kept while the menu opens
                if (!Look(guest) && !(guest.Room > 0f && (openedAt < 0 || Time.frameCount - openedAt < 60))) { guest.Room = 0f; continue; }
                if (guest.SeenAt == Time.frameCount)
                    guest.Room = Plans && guest.Plan != null ? guest.Plan.Height
                        : !GuestRules.Suits(guest.Drawn, columnWidth * Math.Min(Screen.width / 1920f, Screen.height / 1080f)) ? 0f
                        : GuestRules.RoomFor(guest.Drawn, columnWidth, columnHeight * .3f);
                room = Math.Max(room, guest.Room);
            }
            return room;
        }

        static bool touched;
        static float closedAt = -10f;

        // no interface style: whatever this changed goes back to what the other mod gave it
        internal static void LeaveAlone()
        {
            openedAt = -1;
            if (!touched) return;
            touched = false;
            foreach (var guest in guests.Values)
            {
                if (guest.Canvas == null || guest.Game) continue;
                var root = guest.Canvas.transform;
                for (int i = 0; i < root.childCount; i++)
                {
                    var child = root.GetChild(i);
                    if (!moved.ContainsKey(child.GetInstanceID())) continue;
                    var own = OwnPlace(child);
                    child.localPosition = own.Position;
                    child.localScale = own.Scale;
                }
                Release(guest);
                WithMenu(guest, null);
                Hide(guest, false);
                Dress(guest, 1f);
                foreach (var text in guest.Canvas.GetComponentsInChildren<Text>(true))
                {
                    if (!lettered.Remove(text.GetInstanceID(), out var font)) continue;
                    if (font != null) text.font = font;
                    var shade = text.GetComponent<Shadow>();
                    if (shade != null) shade.enabled = false;
                }
            }
            did = "left as their mods draw them";
        }

        // main: the main menu's page (its commands), not one of its submenus; shown: the menu's own windows are on the screen
        // (it opens a moment after the game calls it open, and another mod's window would stand over the field alone)
        internal static void Tick(GameObject menu, bool main, bool shown, Box slot, float unit)
        {
            if (menu == null) openedAt = -1; else if (openedAt < 0) openedAt = Time.frameCount;
            Scan(menu != null);
            if (guests.Count == 0) return;
            touched = true;
            if (menu != null) closedAt = Time.unscaledTime;
            var screen = new Box(0f, 0f, Screen.width, Screen.height);
            foreach (var guest in guests.Values)
            {
                if (guest.Canvas == null || !Look(guest)) continue;
                if (menu == null)
                {
                    // the menu closed (or isn't up yet) and the mod hasn't noticed: its window would jump into a corner of the field
                    if ((guest.InMenu && Time.unscaledTime - closedAt < .5f) || (Plans && guest.Plan != null && guest.Plan.OfMenu(guest.Canvas)))
                    { Hide(guest, true); did = $"{guest.Canvas.name} gone with the menu"; continue; }
                    guest.InMenu = false;
                    WithMenu(guest, null);
                    Hide(guest, false);
                    Put(guest, guest.Drawn, "left alone");
                    Dress(guest, unit);
                    continue;
                }
                guest.InMenu = true;
                if (!shown || (guest.Plan != null && !main)) { Hide(guest, true); did = $"{guest.Canvas.name} hidden with the main page"; continue; }
                Hide(guest, false);
                WithMenu(guest, menuCanvas);
                if (!slot.Empty && Plans && guest.Plan != null && slot.H >= guest.Plan.Height * unit * .98f)
                {
                    Release(guest);
                    guest.Plan.Arrange(new PlanPage(guest.Canvas, slot, unit));
                    Dress(guest, unit);
                    did = $"{guest.Canvas.name} by its plan in {slot}";
                    continue;
                }
                bool fits = !slot.Empty && slot.H >= 60f * unit && GuestRules.Suits(guest.Drawn, slot.W);
                Put(guest, fits ? GuestRules.Into(guest.Drawn, slot) : GuestRules.OnScreen(guest.Drawn, screen), fits ? "in its place" : "on the screen");
                Dress(guest, unit);
            }
        }

        // whether it draws a window now, and where the mod puts it
        static bool Look(Guest guest)
        {
            if (guest.Canvas == null || !guest.Canvas.isActiveAndEnabled || IsGames(guest)) return false;
            Box all = default, back = default;
            foreach (var graphic in guest.Canvas.GetComponentsInChildren<Graphic>())
            {
                if (graphic == null || !graphic.isActiveAndEnabled || graphic.color.a <= .01f) continue;
                var box = Own(guest.Canvas, graphic.rectTransform);
                if (box.Empty) continue;
                if (Hooks.IsA<Text>(graphic)) continue;   // its box, not its letters, belongs to the window
                all = all.With(box);
                if (box.W * box.H > back.W * back.H) back = box;
            }
            // a window: one picture lies under the rest. Loose labels and icons (a clock, a counter) stay where they are
            if (all.Empty || !back.Holds(all, 4f) || GuestRules.FillsScreen(all, new Box(0f, 0f, Screen.width, Screen.height))) return false;
            guest.Drawn = back;
            guest.SeenAt = Time.frameCount;
            return true;
        }

        // a part's rectangle where the mod itself put it, in screen pixels
        static Box Own(Canvas canvas, RectTransform part)
        {
            Transform top = part;
            while (top.parent != null && top.parent != canvas.transform) top = top.parent;
            var r = part.rect;
            Vector3 a = part.TransformPoint(new Vector3(r.xMin, r.yMin)), b = part.TransformPoint(new Vector3(r.xMax, r.yMax));
            if (moved.ContainsKey(top.GetInstanceID()))
            {
                var m = OwnPlace(top);
                a = Back(canvas, top, m, a);
                b = Back(canvas, top, m, b);
            }
            a = ToPixel(canvas, canvas.transform.InverseTransformPoint(a));
            b = ToPixel(canvas, canvas.transform.InverseTransformPoint(b));
            return new Box(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Abs(b.x - a.x), Math.Abs(b.y - a.y));
        }

        // between a screen canvas's own units (from its middle) and the screen's pixels, whether it or a camera draws it
        static Vector3 ToPixel(Canvas canvas, Vector3 local) =>
            new Vector3(local.x * canvas.scaleFactor + Screen.width / 2f, local.y * canvas.scaleFactor + Screen.height / 2f);
        static Vector3 FromPixel(Canvas canvas, float x, float y) =>
            new Vector3((x - Screen.width / 2f) / canvas.scaleFactor, (y - Screen.height / 2f) / canvas.scaleFactor);

        // Over the menu, the menu's camera draws the window as well: it fades in and out with the menu and gets the display filter.
        // (only where that camera's picture is as large as the screen, for which the mod worked out its places)
        static void WithMenu(Guest guest, Canvas menu)
        {
            var canvas = guest.Canvas;
            var camera = menu == null || menu.renderMode != RenderMode.ScreenSpaceCamera ? null : menu.worldCamera;
            if (camera != null && (Math.Abs(camera.pixelWidth - Screen.width) > 1 || Math.Abs(camera.pixelHeight - Screen.height) > 1)) camera = null;
            if (camera == null)
            {
                if (guest.Layer < 0) return;
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.worldCamera = null;
                canvas.gameObject.layer = guest.Layer;
                guest.Layer = -1;
                return;
            }
            if (guest.Layer >= 0 && canvas.worldCamera == camera) return;
            if (guest.Layer < 0) guest.Layer = canvas.gameObject.layer;
            canvas.gameObject.layer = menu.gameObject.layer;
            canvas.worldCamera = camera;
            canvas.planeDistance = menu.planeDistance;
            canvas.sortingLayerID = menu.sortingLayerID;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
        }

        // The mod's own place of a part. It may set the position again and never the scale (or the reverse), so each is the mod's
        // new word only when it isn't what this gave the part last.
        static Moved OwnPlace(Transform part)
        {
            if (!moved.TryGetValue(part.GetInstanceID(), out var m)) return new Moved { Position = part.localPosition, Scale = part.localScale };
            if (!Near(part.localPosition, m.ToPosition, .01f)) m.Position = part.localPosition;
            if (!Near(part.localScale, m.ToScale, 1e-6f)) m.Scale = part.localScale;
            return m;
        }

        static bool Near(Vector3 a, Vector3 b, float squared) => (a - b).sqrMagnitude < squared;

        static Vector3 Back(Canvas canvas, Transform top, Moved m, Vector3 at)
        {
            var local = top.InverseTransformPoint(at);
            return canvas.transform.TransformPoint(m.Position + top.localRotation * Vector3.Scale(m.Scale, local));
        }

        // the whole window moved and scaled from where the mod put it to a place on the screen
        static void Put(Guest guest, Box to, string how)
        {
            var from = guest.Drawn;
            float scale = to.W / from.W;
            bool stays = Math.Abs(scale - 1f) < 1e-3f && Math.Abs(to.X - from.X) < .5f && Math.Abs(to.Y - from.Y) < .5f;
            did = $"{guest.Canvas.name} {how}: {from} -> {to}";
            var root = guest.Canvas.transform;
            Vector3 a = FromPixel(guest.Canvas, from.X, from.Y), b = FromPixel(guest.Canvas, to.X, to.Y);
            for (int i = 0; i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                int id = child.GetInstanceID();
                if (stays && !moved.ContainsKey(id)) continue;
                var m = OwnPlace(child);
                float fit = stays ? 1f : TextFit(child, m.Scale);
                m.ToPosition = b + (m.Position - a) * scale;
                m.ToPosition.z = m.Position.z;
                m.ToScale = m.Scale * (scale * fit);
                if (!Near(child.localPosition, m.ToPosition, .01f)) child.localPosition = m.ToPosition;
                if (!Near(child.localScale, m.ToScale, 1e-6f)) child.localScale = m.ToScale;
                if (stays) moved.Remove(id); else moved[id] = m;
            }
        }

        // no longer moved as a whole: a plan places the parts itself
        static void Release(Guest guest)
        {
            if (moved.Count == 0) return;
            var root = guest.Canvas.transform;
            for (int i = 0; i < root.childCount; i++) moved.Remove(root.GetChild(i).GetInstanceID());
        }

        // a one-line text wider than its own box (a face wider than the one the mod planned for) comes down to it
        static float TextFit(Transform child, Vector3 own)
        {
            var text = child.GetComponent<Text>();
            if (text == null || text.horizontalOverflow != HorizontalWrapMode.Overflow) return 1f;
            float room = text.rectTransform.rect.width, width = text.preferredWidth;
            return room <= 0f || width <= room ? 1f : room / width;
        }

        // unseen without a word to the mod: its own switches and colours stay as they are
        internal static void Show(Graphic graphic, bool on)
        {
            if (graphic == null) return;
            if (on) { if (hidden.Remove(graphic.GetInstanceID())) graphic.canvasRenderer.SetAlpha(1f); }
            else { hidden.Add(graphic.GetInstanceID()); if (graphic.canvasRenderer.GetAlpha() != 0f) graphic.canvasRenderer.SetAlpha(0f); }
        }

        static void Hide(Guest guest, bool hide)
        {
            if (!hide && hidden.Count == 0) return;
            foreach (var graphic in guest.Canvas.GetComponentsInChildren<Graphic>(true)) Show(graphic, !hide);
        }

        // ---- the window's look ----

        // A frame made of the game's window sprites wears the interface style's window, with a rim as thick as the menu's.
        static void Dress(Guest guest, float unit)
        {
            var frame = BattleWindowStyle.ThemeFrame();
            foreach (var image in guest.Canvas.GetComponentsInChildren<Image>(frame == null))
            {
                if (image == null || image.sprite == null) continue;
                int id = image.GetInstanceID();
                bool known = dressed.TryGetValue(id, out var own);
                if (frame == null)
                {
                    if (!known) continue;
                    if (own.Sprite != null) image.sprite = own.Sprite;
                    image.type = own.Type; image.pixelsPerUnitMultiplier = own.Unit;
                    dressed.Remove(id);
                    continue;
                }
                if (known && image.sprite == frame) { Rim(guest.Canvas, image, unit); continue; }
                if (!Windows(image.sprite)) continue;
                // the frame's second picture (its rim, over the whole of the first) is part of the style's one
                var under = image.transform.parent == null ? null : image.transform.parent.GetComponent<Image>();
                // (a mod that copied the message window's sprite under a style holds one of this mod's: the game's own is looked up)
                if (!known) dressed[id] = (BattleWindowStyle.GamesOwn(image.sprite), image.type, image.pixelsPerUnitMultiplier);
                if (under != null && Windows(under.sprite)) { Show(image, false); continue; }
                image.sprite = frame;
                image.type = Image.Type.Sliced;
                Rim(guest.Canvas, image, unit);
            }
        }

        static bool Windows(Sprite sprite) => BattleWindowStyle.IsWindowSprite(sprite) || BattleWindowStyle.IsOwnSprite(sprite);

        internal static void Rim(Canvas canvas, Image image, float unit)
        {
            float want = canvas.scaleFactor * Mathf.Abs(image.transform.lossyScale.x / Mathf.Max(1e-4f, canvas.transform.lossyScale.x)) / Mathf.Max(.1f, unit);
            if (Math.Abs(image.pixelsPerUnitMultiplier - want) > .01f) image.pixelsPerUnitMultiplier = want;
        }

        // ---- measures ----

        // a rectangle of the game's menu in screen pixels
        internal static Box OnScreen(RectTransform rect)
        {
            var r = rect.rect;
            Vector3 a = Pixel(rect, new Vector3(r.xMin, r.yMin)), b = Pixel(rect, new Vector3(r.xMax, r.yMax));
            return new Box(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Abs(b.x - a.x), Math.Abs(b.y - a.y));
        }

        static Canvas menuCanvas;
        static Vector3 Pixel(RectTransform rect, Vector3 local)
        {
            if (menuCanvas == null || !rect.IsChildOf(menuCanvas.transform)) menuCanvas = rect.GetComponentInParent<Canvas>()?.rootCanvas;
            var world = rect.TransformPoint(local);
            var camera = menuCanvas == null || menuCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : menuCanvas.worldCamera;
            if (camera == null) return world;
            var at = camera.WorldToViewportPoint(world);
            return new Vector3(at.x * Screen.width, at.y * Screen.height);
        }

        internal static string Describe()
        {
            var parts = new List<string>();
            foreach (var guest in guests.Values)
            {
                if (guest.Canvas == null) continue;
                bool shown = Look(guest);
                string look = "";
                foreach (var image in guest.Canvas.GetComponentsInChildren<Image>())
                    look += $"{image.name}={(image.sprite == null ? "null" : image.sprite.name)}{(dressed.TryGetValue(image.GetInstanceID(), out var own) ? $" (own {(own.Sprite == null ? "?" : own.Sprite.name)})" : "")} ";
                parts.Add($"{guest.Canvas.name} (order {guest.Canvas.sortingOrder}{(guest.Layer >= 0 ? ", drawn with the menu" : "")}{(guest.Game ? ", the game's" : "")}{(guest.Plan != null ? ", planned" : "")}{(shown ? $", drawn at {guest.Drawn}" : "")}) {look}");
            }
            return $"guests {parts.Count}; last: {did}; expected {string.Join(", ", Plan.All.Where(p => p.Expected()).Select(p => p.Name))}; {string.Join(" | ", parts)}";
        }

        // ---- plans ----

        // A window laid out anew. Its parts are found by name; the mod still chooses what is on, the pictures and the words.
        abstract class Plan
        {
            internal static readonly Plan[] All = { new AfterYearsMoon() };
            internal abstract string Name { get; }          // the canvas's
            internal abstract float Height { get; }     // the room it takes, in the menu's units (1080 to the screen)
            internal abstract bool Expected();          // the mod is about to draw it: the room is there from the menu's first frame
            internal abstract bool OfMenu(Canvas canvas);   // what it draws now belongs to the main menu, not to the field
            internal abstract void Arrange(PlanPage page);

            // a question to the other mod's own code, by names; no answer (another version of it) is a no
            protected static bool Ask(string assembly, string type, string method)
            {
                try
                {
                    var mod = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name.StartsWith(assembly, StringComparison.Ordinal));
                    var asked = mod?.GetTypes().FirstOrDefault(t => t.Name == type)
                        ?.GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                    return asked?.Invoke(null, null) is true;
                }
                catch (Exception e) { Hooks.WarnOnce("guest window question " + method, e); return false; }
            }
        }

        // where a plan puts the parts: pixels of the screen, y down from the top of its place
        sealed class PlanPage
        {
            readonly Canvas canvas;
            readonly Box place;
            internal readonly float Unit;
            internal PlanPage(Canvas canvas, Box place, float unit) { this.canvas = canvas; this.place = place; Unit = unit; }
            internal float Width => place.W;
            internal float Height => place.H;

            internal T Part<T>(string name) where T : Graphic
            {
                var node = canvas.transform.Find(name);
                return node == null ? null : node.GetComponent<T>();
            }

            internal static bool On(Graphic part) => part != null && part.gameObject.activeSelf;

            internal void Put(Graphic part, float x, float y, float w, float h)
            {
                if (part == null) return;
                var rect = part.rectTransform;
                float f = Mathf.Max(1e-4f, canvas.scaleFactor);
                var corner = new Vector2(0f, 1f);
                if (rect.anchorMin != corner) rect.anchorMin = corner;
                if (rect.anchorMax != corner) rect.anchorMax = corner;
                if (rect.pivot != corner) rect.pivot = corner;
                var at = new Vector2(Mathf.Round(place.X + x), Mathf.Round(place.Top - y) - Screen.height) / f;
                var size = new Vector2(Mathf.Round(w), Mathf.Round(h)) / f;
                if (rect.anchoredPosition != at) rect.anchoredPosition = at;
                if (rect.sizeDelta != size) rect.sizeDelta = size;
                if (rect.localScale != Vector3.one) rect.localScale = Vector3.one;
                Show(part, true);
            }

            // the window itself, filling the place
            internal void Window(Image part)
            {
                if (part == null) return;
                Put(part, 0f, 0f, place.W, place.H);
                Rim(canvas, part, Unit);
                foreach (var image in part.GetComponentsInChildren<Image>()) if (image != part) Rim(canvas, image, Unit);
            }

            // a line in the menu's own letters, as large as its labels, smaller only when it wouldn't fit
            internal void Line(Text part, float x, float y, float w, float h)
            {
                if (part == null) return;
                Put(part, x, y, w, h);
                var like = ClassicMenuLayout.CommandLabel();
                if (like == null || like.font == null) return;
                lettered.TryAdd(part.GetInstanceID(), part.font);
                if (part.font != like.font) part.font = like.font;
                float f = Mathf.Max(1e-4f, canvas.scaleFactor);
                int drawn = like.resizeTextForBestFit ? like.cachedTextGenerator.fontSizeUsedForBestFit : 0;
                float scale = drawn > 0 ? drawn / Mathf.Max(1e-4f, like.pixelsPerUnit) : like.fontSize;
                int size = Mathf.Max(1, Mathf.RoundToInt(scale * Unit / f));
                if (part.fontSize != size) part.fontSize = size;
                float width = part.preferredWidth * f;
                if (width > w) part.fontSize = Mathf.Max(1, Mathf.FloorToInt(size * w / width));
                var shade = like.GetComponent<Shadow>();
                if (shade == null || !shade.enabled) return;
                var own = part.GetComponent<Shadow>();
                if (own == null) own = part.gameObject.AddComponent<Shadow>();
                own.enabled = true;
                own.effectColor = shade.effectColor;
                own.effectDistance = shade.effectDistance * (Unit / f);
            }
        }

        // The Restoration Project, FF IV: The After Years' moon (1.5.17: canvas FF4_LuneTay). The PSP's window of 160 x 94 with "Phase"
        // and "Effect" labels, four command icons and an arrow under each that changes becomes the moon, its name, and only the
        // commands the moon changes, each beside its arrow.
        sealed class AfterYearsMoon : Plan
        {
            internal override string Name => "FF4_LuneTay";
            const float Rim = 18f, Side = 24f, Line = 10f, Icon = 16f, Moon = 24f;   // the rim in the menu's units; the rest in the pictures' own pixels
            internal override float Height => 2f * Rim + 3f * (Line + Icon);

            int askedAt = -1000;
            bool expected;
            internal override bool Expected()
            {
#if FF4_BUILD
                if (Time.frameCount - askedAt < 30 && Time.frameCount >= askedAt) return expected;
                askedAt = Time.frameCount;
                return expected = Ask("FF4ContenuGBA", "LuneTayJeu", "PartieTay");
#else
                return false;
#endif
            }

            internal override bool OfMenu(Canvas canvas)
            {
                var frame = canvas.transform.Find("menu_cadre");
                return frame != null && frame.gameObject.activeSelf;
            }

            internal override void Arrange(PlanPage page)
            {
                float dot = Mathf.Max(1f, Mathf.Round(3f * page.Unit));   // a pixel of the mod's pictures on the screen
                float rim = Rim * page.Unit, side = Side * page.Unit, inner = page.Height - 2f * rim;
                page.Window(page.Part<Image>("menu_cadre"));
                Show(page.Part<Text>("menu_phase"), false);
                Show(page.Part<Text>("menu_effet"), false);
                // the moon's picture is 32 across, 24 of them the moon
                float moon = Moon * dot, edge = 4f * dot;
                page.Put(page.Part<RawImage>("menu_lune"), side - edge, rim + (inner - moon) / 2f - edge, 32f * dot, 32f * dot);
                float left = side + moon + 5f * dot, room = page.Width - side - left;
                float line = inner * Line / (Line + Icon);
                page.Line(page.Part<Text>("menu_nom"), left, rim, room, line);
                var on = new List<(RawImage Icon, RawImage Arrow)>();
                for (int i = 0; i < 4; i++)
                {
                    var icon = page.Part<RawImage>("menu_icone_" + i);
                    var arrow = page.Part<RawImage>("menu_marque_" + i);
                    if (PlanPage.On(arrow)) on.Add((icon, arrow));
                    else Show(icon, false);
                }
                if (on.Count == 0) return;
                float gap = 5f, wide = on.Count * 32f + (on.Count - 1) * gap;
                float size = Mathf.Min(dot, room / wide);
                float x = left, y = rim + line + (inner - line - Icon * size) / 2f;
                foreach (var (icon, arrow) in on)
                {
                    page.Put(icon, x, y, Icon * size, Icon * size);
                    page.Put(arrow, x + Icon * size, y, Icon * size, Icon * size);
                    x += (32f + gap) * size;
                }
            }
        }
    }
}
