using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PrKit;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // Pixel Perfect and CRT in the menus (the user, 2026-12-31: "pixel perfect should do what it says"): every pixel of a
    // menu's pixel art and of the console fonts is a whole number of the filter's cells and lies on them.
    //
    // PixelCrt's menu pass averages the menu under each cell (n screen pixels). The game draws a 32 pixel party portrait at
    // 3.33 screen pixels a pixel on the Steam Deck (5 on a 1080p screen) and the 8 pixel fonts at 1.7 to 2.4, over cells of
    // 2 (3): the cells fell across the art's pixels, so outlines came out in two widths with grey seams. What already lies on
    // the cells goes through that pass unchanged.
    //
    // Only what is drawn changes, in the picture's or the text's own mesh: its rectangle, font size and best fit stay the
    // game's, so no layout, and nothing else that sizes labels, ever sees it.
    //  * a picture is scaled about its own anchor (a character's feet) to the nearest whole number of cells a pixel, then moved onto them;
    //  * a text is laid out again by our own generator at the nearest size whose pixels are whole cells, and each line is
    //    moved onto them. One that would not fit its place at that size stays as the game draws it.
    //  * a shadow or an outline (Unity's effects, copies of the letters 1 or 2 units away) is whole cells away, one at least.
    // Smooth art (drawn finer than the cells) and the game's own faces have no pixels to line up and stay as they are.
    static class PixelMenus
    {
        // the faces' pixels an em (Fonts/README.md): the console fonts are 8x8 tiles
        static int PixelsAnEm(MenuFont face) => face switch
        {
            MenuFont.Ff4Sfc or MenuFont.Ff6Snes or MenuFont.Ff5Snes or MenuFont.Ff1Nes or MenuFont.Ff2Nes or MenuFont.Ff3Famicom => 8,
            MenuFont.AdvanceEu or MenuFont.DawnOfSouls => 7,
            MenuFont.AdvanceDs => 10,
            _ => 0,
        };

        // where a graphic was when its mesh was made: screen pixels a unit, and its origin on screen
        struct Place { public float X, Y, Sx, Sy; }

        sealed class Seen { public Graphic Graphic; public Transform At; public Vector3 World, Scale; public Place Place; public int Grid; public string Did; public bool Whole; public float Row, Phase, Shift; }
        static readonly Dictionary<IntPtr, Seen> seen = new();
        static readonly List<IntPtr> gone = new();
        static readonly List<TextGenerator> generators = new();
        static Canvas.WillRenderCanvases watch;
        static int depth, grid = 1;          // grid: counts up when the cells change, so every mesh is made again
        static int cell;                     // screen pixels a cell; 0: off
        static float originX, originY;
        static bool textHook, imageHook, shadowHook;
        internal static int Remade;
        static readonly System.Diagnostics.Stopwatch clock = new();
        static double spent;                 // test: ms in BeforeDrawing over frames
        static int frames;
        internal static bool Off;            // test: `bo pixelmenus off`

        internal static void Apply(Harmony h)
        {
            imageHook = Hooks.Patch(h, typeof(Image), "OnPopulateMesh", typeof(PixelMenus), postfix: nameof(Image_Postfix), args: new[] { typeof(VertexHelper) });
            textHook = Hooks.Patch(h, typeof(Text), "OnPopulateMesh", typeof(PixelMenus), postfix: nameof(Text_Postfix), args: new[] { typeof(VertexHelper) });
            shadowHook = Hooks.Patch(h, typeof(Shadow), "ApplyShadowZeroAlloc", typeof(PixelMenus), prefix: nameof(Shadow_Prefix));
            watch = (Action)BeforeDrawing;
            Canvas.add_willRenderCanvases(watch);   // after Unity has laid the canvases out, before it draws them
        }

        // The cells' size and corner, the menu pass's own.
        static void ReadGrid()
        {
            int n = 0;
            float x = 0, y = 0;
            if (!Off && !PixelCrt.MenuCells(out n, out x, out y)) n = 0;
            // (only where they stand against the screen's pixels matters)
            if (n > 0) { x -= Mathf.Floor(x / n) * n; y -= Mathf.Floor(y / n) * n; }
            if (n == cell && (n == 0 || x == originX && y == originY)) return;
            cell = n;
            originX = x;
            originY = y;
            grid++;
        }

        // Every frame: what has moved, or stands on other cells than before, is drawn again in this same frame.
        static void BeforeDrawing()
        {
            try
            {
                clock.Restart();
                ReadGrid();
                if (seen.Count == 0) return;
                foreach (var (key, s) in seen.ToArray())
                {
                    // (one that is hidden makes its mesh again when it is shown, and is back here then)
                    if (s.Graphic == null || s.At == null || !s.Graphic.isActiveAndEnabled) { gone.Add(key); continue; }
                    if (s.Grid == grid)
                    {
                        if (cell == 0) continue;
                        Vector3 world = s.At.position, scale = s.At.lossyScale;
                        if (world == s.World && scale == s.Scale) continue;
                        if (!Find(s.Graphic, out var place)) continue;
                        s.World = world;
                        s.Scale = scale;
                        if (Same(place, s.Place)) continue;
                    }
                    s.Graphic.SetVerticesDirty();
                    s.Graphic.Rebuild(CanvasUpdate.PreRender);
                    Remade++;
                    if (s.Grid != grid) s.Grid = grid;
                }
                foreach (var key in gone) seen.Remove(key);
                gone.Clear();
                spent += clock.Elapsed.TotalMilliseconds;
                frames++;
            }
            catch (Exception e) { Hooks.WarnOnce("pixel menus", e); }
        }

        // the same distance from the cells, at the same size
        static bool Same(Place a, Place b) => Math.Abs(a.Sx - b.Sx) < 1e-4f && Math.Abs(a.Sy - b.Sy) < 1e-4f &&
            Math.Abs(Off0(a.X - b.X)) < .02f && Math.Abs(Off0(a.Y - b.Y)) < .02f;

        // how far from a whole number of cells, -n/2 to n/2
        static float Off0(float v) => FromCell(v, cell);
        static float FromCell(float v, int n) => v - Mathf.Round(v / n) * n;

        // where the graphic's origin is on screen and how many screen pixels its units are; false when it is turned or unseen
        static bool Find(Graphic graphic, out Place place)
        {
            place = default;
            var canvas = graphic.canvas;
            if (canvas == null) return false;
            canvas = canvas.rootCanvas;
            var t = graphic.transform;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector3 o = t.TransformPoint(Vector3.zero), x = t.TransformPoint(new Vector3(1000, 0, 0)), y = t.TransformPoint(new Vector3(0, 1000, 0));
            if (camera != null)
            {
                // of the picture the camera draws into, stretched over the screen
                o = camera.WorldToViewportPoint(o); x = camera.WorldToViewportPoint(x); y = camera.WorldToViewportPoint(y);
                var size = new Vector3(Screen.width, Screen.height, 0);
                o = Vector3.Scale(o, size); x = Vector3.Scale(x, size); y = Vector3.Scale(y, size);
            }
            if (Math.Abs(x.y - o.y) > .5f || Math.Abs(y.x - o.x) > .5f) return false;
            place = new Place { X = o.x, Y = o.y, Sx = (x.x - o.x) / 1000f, Sy = (y.y - o.y) / 1000f };
            return Math.Abs(place.Sx) > 1e-3f && Math.Abs(place.Sy) > 1e-3f;
        }

        static void Note(Graphic graphic, Place place, string did, bool whole = false)
        {
            if (!seen.TryGetValue(graphic.Pointer, out var s) || s.Graphic == null) seen[graphic.Pointer] = s = new Seen { Graphic = graphic, At = graphic.transform };
            s.Place = place;
            s.World = s.At.position;
            s.Scale = s.At.lossyScale;
            s.Grid = grid;
            s.Did = did;
            s.Whole = whole;
        }

        // the whole number of cells nearest to a pixel drawn at size screen pixels; 0: finer than the cells, not pixel art here
        static int Cells(float size, int n) => size < .7f * n ? 0 : Math.Max(1, Mathf.RoundToInt(size / n));

        // ---- pictures

        // Art the game stores enlarged: texture pixels a pixel of the art. Measured on the six games' own UI bundles, where
        // these are the same; what isn't here is drawn a texture pixel a pixel.
        static int Stored(Sprite sprite)
        {
            string name = sprite.name;
            if (name == null || !name.StartsWith("UI_", StringComparison.Ordinal)) return 1;
            if (name.StartsWith("UI_Common_Cursor0", StringComparison.Ordinal)) return 5;
            return name.StartsWith("UI_Common_ScrollArrow01", StringComparison.Ordinal) || name.StartsWith("UI_Common_ShopStatusArrow0", StringComparison.Ordinal) ||
                   name.StartsWith("UI_Common_ClearIcon01", StringComparison.Ordinal) || name.StartsWith("UI_Common_SoundIcon02", StringComparison.Ordinal) ||
                   name.StartsWith("UI_FF6_AttributeIcon0", StringComparison.Ordinal) ? 3 : 1;
        }

        // The NES party in the menus' boxes (FF I and III: the battle sprites, 16x24, where the remaster's are 32x32 of smaller
        // detail) at half the size the game draws them, 5 units a pixel in the main menu (the user, 2026-12-31): with the filter
        // off too. FF II's boxes hold NES faces, which are half that size already.
        const float NesUnits = 2.5f, NesMiddle = 12f;   // units a pixel; a character's middle, in its pixels above the feet
        static bool NesParty(Sprite sprite)
        {
            if (Game.Current is not (PrGame.FF1 or PrGame.FF3)) return false;
            string name = sprite.texture?.name;             // the pack's file (ArtSwap)
            return name != null && name.StartsWith("b_bc_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        }

        // with the filter off: whole screen pixels
        static void Halve(Image image, VertexHelper mesh)
        {
            try
            {
                var sprite = image.overrideSprite;
                if (sprite == null || image.type != Image.Type.Simple || !NesParty(sprite) || !Find(image, out var place)) return;
                Draw(image, mesh, sprite, place, 1, 0, 0);
            }
            catch (Exception e) { Hooks.WarnOnce("nes portrait", e); }
        }

        // A window's frame: its lines are whole cells wide already (3 units each), its edges are put on them.
        static void Frame(Image image, VertexHelper mesh, Place place)
        {
            if (image.sprite.texture == null || image.sprite.texture.filterMode != FilterMode.Point) return;
            UIVertex v = default;
            for (int i = mesh.currentVertCount - 1; i >= 0; i--)
            {
                mesh.PopulateUIVertex(ref v, i);
                var at = v.position;
                at.x -= Off0(place.X + at.x * place.Sx - originX) / place.Sx;
                at.y -= Off0(place.Y + at.y * place.Sy - originY) / place.Sy;
                v.position = at;
                mesh.SetUIVertex(v, i);
            }
            Note(image, place, "frame -> on the cells");
        }

        public static void Image_Postfix(Image __instance, VertexHelper toFill)
        {
            if (cell == 0 && !PixelCrt.MenuCells(out _, out _, out _)) { Watch(__instance); Halve(__instance, toFill); return; }
            try
            {
                ReadGrid();
                if (!Hooks.IsA<Image>(__instance)) return;
                if (cell == 0) { Halve(__instance, toFill); return; }
                var sprite = __instance.overrideSprite;
                if (sprite == null || __instance.type is not (Image.Type.Simple or Image.Type.Sliced) || !Find(__instance, out var place)) return;
                if (__instance.type == Image.Type.Sliced) { Frame(__instance, toFill, place); return; }
                Draw(__instance, toFill, sprite, place, cell, originX, originY);
            }
            catch (Exception e) { Hooks.WarnOnce("pixel menus picture", e); }
        }

        // The picture at a whole number of cells (n screen pixels, from x0, y0) a pixel of the art, on the cells.
        static void Draw(Image image, VertexHelper mesh, Sprite sprite, Place place, int n, float x0, float y0)
        {
            int count = mesh.currentVertCount;
            if (count < 4) return;
            var box = image.GetPixelAdjustedRect();
            var art = sprite.rect;
            // screen pixels a pixel of the art (preserveAspect draws it smaller than its rectangle)
            float w = box.width, h = box.height;
            if (image.preserveAspect && art.width > 0 && art.height > 0)
            {
                float fit = Math.Min(w / art.width, h / art.height);
                w = art.width * fit;
                h = art.height * fit;
            }
            int stored = Stored(sprite);
            float px = w * Math.Abs(place.Sx) / art.width * stored, py = h * Math.Abs(place.Sy) / art.height * stored;
            int cx = Cells(px, n), cy = Cells(py, n);
            if (cx == 0 || cy == 0) { Note(image, place, $"finer than the cells ({px:0.##}x{py:0.##})"); return; }
            if (Math.Abs(px - py) > .02f * Math.Max(px, py)) { Note(image, place, $"stretched ({px:0.##}x{py:0.##})"); return; }
            cx = cy = Math.Min(cx, cy);
            float half = NesUnits * Math.Abs(place.Sy);
            bool nes = NesParty(sprite) && py > half + .01f;
            if (nes) cx = cy = Math.Max(1, (int)Math.Floor(half / n + .5f));
            float fx = cx * n / px, fy = cy * n / py;

            UIVertex v = default;
            Vector2 low = new Vector2(float.MaxValue, float.MaxValue), high = -low;
            for (int i = 0; i < count; i++)
            {
                mesh.PopulateUIVertex(ref v, i);
                low = Vector2.Min(low, v.position);
                high = Vector2.Max(high, v.position);
            }
            // about the art's own anchor: a character's feet stay where the game has them
            var pivot = new Vector2(sprite.pivot.x / art.width, sprite.pivot.y / art.height);
            Vector2 mid = box.min + Vector2.Scale(box.size, new Vector2(.5f, .5f));
            mid += Vector2.Scale(new Vector2(w, h), pivot - new Vector2(.5f, .5f));
            if (nes) mid.y += NesMiddle * h / art.height;       // smaller about its own middle: it stays in the middle of its box
            // the drawn part's corner is a corner of an art pixel: put it on a cell's
            float dx = -FromCell(place.X + (mid.x + (low.x - mid.x) * fx) * place.Sx - x0, n) / place.Sx;
            float dy = -FromCell(place.Y + (mid.y + (low.y - mid.y) * fy) * place.Sy - y0, n) / place.Sy;
            for (int i = 0; i < count; i++)
            {
                mesh.PopulateUIVertex(ref v, i);
                v.position = new Vector3(mid.x + (v.position.x - mid.x) * fx + dx, mid.y + (v.position.y - mid.y) * fy + dy, v.position.z);
                mesh.SetUIVertex(v, i);
            }
            Note(image, place, $"{px:0.##}x{py:0.##} -> {cx * n}x{cy * n}", true);
        }

        // ---- text

        // The font size (in the label's units) at which a pixel of the chosen face is a whole number of cells: the nearest to
        // `size`, or the next one below it. 0: the filter is off, the face has no pixels, or there is none below.
        // By the canvas and not the label itself, so a window that is still opening gets the size it ends up with.
        static float canvasScale;
        internal static int WholeSize(Text text, int size, bool below)
        {
            ReadGrid();
            int em = PixelsAnEm(RetroMenuFonts.Choice);
            if (cell == 0 || em == 0 || text == null || size <= 0) return 0;
            var canvas = text.canvas;
            if (canvas != null)
            {
                canvas = canvas.rootCanvas;
                float scale = Math.Abs(canvas.transform.lossyScale.y);
                var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                if (camera != null)
                {
                    var t = canvas.transform;
                    scale = Math.Abs(camera.WorldToViewportPoint(t.TransformPoint(new Vector3(0, 1000, 0))).y -
                                     camera.WorldToViewportPoint(t.TransformPoint(Vector3.zero)).y) * Screen.height / 1000f;
                }
                if (scale > 1e-3f) canvasScale = scale;
            }
            if (canvasScale <= 0) return 0;
            float cells = size * canvasScale / em / cell;
            int whole = below ? Mathf.FloorToInt(cells + .02f) : Math.Max(1, Mathf.RoundToInt(cells));
            return whole <= 0 ? 0 : Mathf.CeilToInt(whole * cell * em / canvasScale - .02f);
        }

        public static void Text_Postfix(Text __instance, VertexHelper toFill)
        {
            if (cell == 0 && !PixelCrt.MenuCells(out _, out _, out _)) { Watch(__instance); return; }
            if (depth >= 3) return;
            bool held = false;
            try
            {
                ReadGrid();
                if (cell == 0 || !Hooks.IsA<Text>(__instance)) return;
                int em = PixelsAnEm(RetroMenuFonts.Choice);
                string says = __instance.text;
                if (em == 0 || !RetroMenuFonts.IsFace(__instance.font) || string.IsNullOrWhiteSpace(says) || !Find(__instance, out var place)) return;
                if (HasIcons(__instance)) { Note(__instance, place, "icons in the line"); return; }

                var room = __instance.rectTransform.rect.size;
                var settings = __instance.GetGenerationSettings(room);
                float ppu = __instance.pixelsPerUnit;                       // the generator's pixels a unit
                float zoom = Math.Abs(place.Sy) / ppu;                       // screen pixels a generator pixel
                var game = __instance.cachedTextGenerator;
                int size = settings.fontSize;
                if (settings.resizeTextForBestFit)
                {
                    // (the size best fit came to is in the generator's pixels)
                    int best = game.fontSizeUsedForBestFit;
                    if (best > 0) size = Mathf.RoundToInt(best / Math.Max(.01f, settings.scaleFactor));
                }
                float pixel = size * settings.scaleFactor * zoom / em;       // screen pixels a pixel of the face
                int cells = Math.Max(1, Mathf.RoundToInt(pixel / cell));
                float raster = cells * cell * em / zoom;                     // the size the letters are drawn at
                if (Math.Abs(raster - Mathf.Round(raster)) > .02f) { Note(__instance, place, $"no whole size ({raster:0.##})"); return; }

                settings.fontSize = Mathf.RoundToInt(raster);
                settings.scaleFactor = 1f;
                settings.resizeTextForBestFit = false;
                // lines the game's size left alone may touch the box's edge at this one: they are measured below instead
                settings.verticalOverflow = VerticalWrapMode.Overflow;
                int lines = game.lineCount;
                if (lines <= 1) settings.horizontalOverflow = HorizontalWrapMode.Overflow;
                settings.generationExtents = room * ppu;

                while (generators.Count <= depth) generators.Add(new TextGenerator());
                var made = generators[depth++];
                held = true;
                made.Invalidate();
                bool was = __instance.m_DisableFontTextureRebuiltCallback;   // as Unity's own method does while it lays the text out
                __instance.m_DisableFontTextureRebuiltCallback = true;
                bool done;
                try { done = made.Populate(says, settings); }
                finally { __instance.m_DisableFontTextureRebuiltCallback = was; }
                if (!done) { Note(__instance, place, "not laid out"); return; }
                bool larger = cells * cell > pixel + .01f;
                if (made.lineCount != lines || larger && made.rectExtents.width > 0 && Wide(made) > Math.Max(room.x * ppu, Wide(game)) + 1f)
                {
                    Note(__instance, place, $"no room at {pixel:0.##} -> {cells * cell}");
                    return;
                }

                var verts = made.GetVerticesArray();
                int count = verts?.Length / 4 * 4 ?? 0;
                if (count == 0) return;
                toFill.Clear();
                float unit = 1f / ppu, sx = place.Sx * unit, sy = place.Sy * unit;
                float dx = 0, dy = 0, edge = Edge(__instance.font, em) * zoom;
                bool set = false;
                float row = place.Y + __instance.rectTransform.rect.center.y * place.Sy, phase = 0, shift = 0;
                for (int q = 0; q + 3 < count; q += 4)
                {
                    float left = verts[q].position.x, bottom = verts[q].position.y, right = left, top = bottom;
                    for (int i = 1; i < 4; i++)
                    {
                        var p = verts[q + i].position;
                        left = Math.Min(left, p.x); right = Math.Max(right, p.x);
                        bottom = Math.Min(bottom, p.y); top = Math.Max(top, p.y);
                    }
                    if (right - left < .01f || top - bottom < .01f) continue;   // a space, a tag
                    // one shift a line; a letter that is off by a real part of a cell with it starts a new one
                    float offX = Off0(place.X + left * sx + edge + dx - originX), offY = Off0(place.Y + bottom * sy + edge + dy - originY);
                    if (!set || Math.Abs(offX) > .25f * cell) dx -= offX;
                    if (!set) { phase = offY; dy = -offY + Together(__instance, row, offY); }
                    else if (Math.Abs(offY) > .25f * cell) dy -= offY;
                    if (!set) shift = dy;
                    set = true;
                    int first = toFill.currentVertCount;
                    for (int i = 0; i < 4; i++)
                    {
                        var v = verts[q + i];
                        v.position = new Vector3(v.position.x * unit + dx / place.Sx, v.position.y * unit + dy / place.Sy, v.position.z * unit);
                        toFill.AddVert(v);
                    }
                    toFill.AddTriangle(first, first + 1, first + 2);
                    toFill.AddTriangle(first + 2, first + 3, first);
                }
                Note(__instance, place, $"{pixel:0.##} -> {cells * cell}", true);
                var mine = seen[__instance.Pointer];
                mine.Row = row;
                mine.Phase = phase;
                mine.Shift = shift;
            }
            catch (Exception e) { Hooks.WarnOnce("pixel menus text", e); }
            finally { if (held) depth--; }
        }

        // Labels of one row stand a fraction of a pixel apart, and the nearest cell can be the one above for one and the one
        // below for the next: a label goes the way the row's others went. -> what to add to its own shift
        static float Together(Text text, float row, float phase)
        {
            foreach (var s in seen.Values)
            {
                if (s.Row == 0 || !s.Whole || s.Grid != grid || Math.Abs(s.Row - row) > 3f * cell) continue;
                float apart = Off0(phase - s.Phase);
                if (Math.Abs(apart) > .5f * cell) continue;
                if (s.Graphic == null || s.Graphic.Pointer == text.Pointer || s.At == null || s.At.position != s.World) continue;
                float shift = s.Shift - apart;                      // lands beside the other
                return Math.Abs(shift) <= cell ? shift + phase : 0;
            }
            return 0;
        }

        // the copy's distance, of a text or picture this pass has put on the cells
        public static void Shadow_Prefix(Shadow __instance, ref float x, ref float y)
        {
            if (cell == 0) return;
            try
            {
                var graphic = __instance.graphic;
                if (graphic == null || !seen.TryGetValue(graphic.Pointer, out var s) || !s.Whole) return;
                x = Step(x, s.Place.Sx);
                y = Step(y, s.Place.Sy);
            }
            catch (Exception e) { Hooks.WarnOnce("pixel menus shadow", e); }
        }

        static float Step(float distance, float scale)
        {
            float px = Math.Abs(distance * scale);
            return px < .1f ? 0f : Math.Sign(distance) * Math.Max(1, Mathf.RoundToInt(px / cell)) * cell / Math.Abs(scale);
        }

        // A letter's quad is a little larger than the letter on every side (Unity's margin in its font texture, in the
        // generator's pixels). Measured on an H drawn large: its own width is whole pixels of the face.
        static readonly Dictionary<IntPtr, float> edges = new();
        static float Edge(Font font, int em)
        {
            if (edges.TryGetValue(font.Pointer, out float edge)) return edge;
            const int big = 20;
            var one = new TextGenerator();
            var settings = new TextGenerationSettings
            {
                font = font, fontSize = big * em, scaleFactor = 1f, color = Color.white, lineSpacing = 1f, generationExtents = new Vector2(1000, 1000),
                horizontalOverflow = HorizontalWrapMode.Overflow, verticalOverflow = VerticalWrapMode.Overflow, textAnchor = TextAnchor.LowerLeft,
            };
            if (!one.Populate("H", settings)) return 0f;
            var v = one.GetVerticesArray();
            if (v == null || v.Length < 4) return 0f;
            float wide = Math.Abs(v[1].position.x - v[0].position.x), tall = Math.Abs(v[2].position.y - v[1].position.y);
            edge = (wide - Mathf.Floor(wide / big) * big) * .5f;
            Kit.Info($"[pixel menus] '{font.name}': an H at {big} a pixel is drawn {wide:0.##}x{tall:0.##}, a margin of {edge:0.##}");
            return edges[font.Pointer] = edge;
        }

        // the widest line's width
        static float Wide(TextGenerator made)
        {
            var letters = made.GetCharactersArray();
            var lines = made.GetLinesArray();
            if (letters == null || letters.Length == 0) return 0;
            float wide = 0;
            for (int i = 0, n = Math.Max(1, lines?.Length ?? 0); i < n; i++)
            {
                int first = i == 0 ? 0 : lines[i].startCharIdx, last = (i + 1 < n ? lines[i + 1].startCharIdx : letters.Length) - 1;
                if (first >= letters.Length || last < first) continue;
                wide = Math.Max(wide, letters[last].cursorPos.x + letters[last].charWidth - letters[first].cursorPos.x);
            }
            return wide;
        }

        // the kit's icons inside a line stand on the game's own layout of it (TextIcons)
        static bool HasIcons(Text text)
        {
            var t = text.transform;
            for (int i = t.childCount - 1; i >= 0; i--)
                if (t.GetChild(i).name == "kit text icon") return true;
            return false;
        }

        // with the filter off nothing changes, but what is on screen has to follow when it is turned on
        static void Watch(Graphic graphic)
        {
            if (graphic == null || seen.ContainsKey(graphic.Pointer)) return;
            seen[graphic.Pointer] = new Seen { Graphic = graphic, At = graphic.transform, Grid = grid };
        }

        // ---- test

        static bool Shown(Graphic g) => g != null && g.isActiveAndEnabled && g.canvas != null && g.canvas.isActiveAndEnabled && g.color.a > .01f &&
            !g.canvasRenderer.cull && g.canvasRenderer.GetInheritedAlpha() > .01f;

        internal static string Report(string[] args)
        {
            if (args.Length > 1 && args[1] is "on" or "off") { Off = args[1] == "off"; return $"pixel menus {(Off ? "off" : "on")}"; }
            var lines = new List<string>();
            foreach (var g in UnityEngine.Object.FindObjectsOfType<Graphic>())
            {
                if (!Shown(g)) continue;
                var text = g.TryCast<Text>();
                var image = g.TryCast<Image>();
                if (text != null ? string.IsNullOrWhiteSpace(text.text) : image?.sprite == null) continue;
                bool found = Find(g, out var p);
                string did = seen.TryGetValue(g.Pointer, out var s) && s.Did != null ? s.Did : "untouched";
                string what = text != null
                    ? $"text '{text.text.Replace("\n", "|")}' {text.font?.name} {text.fontSize}{(text.resizeTextForBestFit ? $" fit {text.cachedTextGenerator.fontSizeUsedForBestFit}" : "")} ppu {text.pixelsPerUnit:0.###}"
                    : $"image {image.type} '{image.sprite.name}' {image.sprite.rect.width}x{image.sprite.rect.height} {image.sprite.texture?.filterMode} in {image.rectTransform.rect.width:0.#}x{image.rectTransform.rect.height:0.#}" +
                      (image.type == Image.Type.Simple ? "" : $" border {image.sprite.border} ppu {image.pixelsPerUnit:0.##}");
                string effects = string.Join(" ", g.GetComponents<Shadow>().Select(e => $"{e.GetIl2CppType().Name} {e.effectDistance.x:0.##},{e.effectDistance.y:0.##}"));
                lines.Add($"{did}: {g.name} {what} scale {p.Sx:0.####}{(found ? "" : " turned")}{(effects == "" ? "" : " " + effects)} {g.canvas.rootCanvas.name}");
            }
            var made = lines.Count(l => l.Contains("->") && !l.StartsWith("no "));
            foreach (var l in lines.OrderBy(l => l)) Kit.Info("[pixel menus] " + l);
            return $"pixel menus: hooks {textHook}/{imageHook}/{shadowHook}, cells of {cell} from ({originX},{originY}), {made} of {lines.Count} on whole cells, {seen.Count} watched, {Remade} made again, {spent / Math.Max(1, frames):0.000} ms a frame";
        }
    }
}
