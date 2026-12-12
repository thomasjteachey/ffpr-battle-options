using System;
using System.Collections.Generic;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // Window Color (Config > Extra Options): the menu and message windows in a colour of the player's own, as the
    // SNES and GBA Final Fantasies offer (Config's Window colour, red/green/blue 0-31). Default keeps each Interface
    // Style's own colour. Under the SNES styles the frame sprites are drawn in the chosen colour (BattleWindowStyle
    // MakeSprites); under the remaster's own style its window fill sprites are recoloured copies (the frame stays the
    // game's), each pixel scaled channel by channel so the fill's brightest colour becomes the chosen one and its
    // gradient keeps its shape.
    static class WindowColor
    {
        internal const int Max = 31;   // the SNES's 5-bit colour channels
        // the remaster's own window top (#7773CB) in 5-bit steps: Custom starts there
        internal const int DefaultRed = 14, DefaultGreen = 14, DefaultBlue = 25;

        internal static bool Custom => Settings.WindowColor?.Value == true;
        static int R => Math.Clamp(Settings.WindowRed?.Value ?? DefaultRed, 0, Max);
        static int G => Math.Clamp(Settings.WindowGreen?.Value ?? DefaultGreen, 0, Max);
        static int B => Math.Clamp(Settings.WindowBlue?.Value ?? DefaultBlue, 0, Max);

        // changes whenever the windows' colour does (0: the style's own)
        internal static int Key => Custom ? 1 + (R << 10 | G << 5 | B) : 0;

        internal static Color Chosen => new Color32(Eight(R), Eight(G), Eight(B), 255);
        static byte Eight(int v) => (byte)Mathf.RoundToInt(v * 255f / Max);

        // A style's fill: its own top and bottom, else the chosen colour on top and, for a gradient,
        // the bottom as much darker as the style's own bottom is.
        internal static (Color Top, Color Bottom) Fill(FrameTheme style)
        {
            var top = FrameTheme.ColorOf(style.Top);
            var bottom = FrameTheme.ColorOf(style.Bottom);
            if (!Custom) return (top, bottom);
            var c = Chosen;
            if (style.Bands == 1 || style.Top == style.Bottom) return (c, c);
            float ratio = Mathf.Clamp01(Mathf.Max(bottom.r, bottom.g, bottom.b) / Mathf.Max(.01f, Mathf.Max(top.r, top.g, top.b)));
            return (c, new Color(c.r * ratio, c.g * ratio, c.b * ratio, 1f));
        }

        // --- the remaster's own windows ----------------------------------------------------------
        // native fill sprite -> its recoloured copy (repainted in place when the colour changes)
        sealed class Copy
        {
            public Sprite Sprite;
            public Color[] Native;
            public Color Reference;
        }

        static readonly Dictionary<IntPtr, Copy> copies = new Dictionary<IntPtr, Copy>();
        static int paintedKey;
        internal static string Note = "none made";

        // the recoloured copy of a native fill sprite, or null if its pixels can't be read
        internal static Sprite Recolored(Sprite native)
        {
            if (native == null) return null;
            if (copies.TryGetValue(native.Pointer, out var copy))
            {
                if (copy == null) return null;
                if (copy.Sprite != null) return copy.Sprite;
                copies.Remove(native.Pointer);
            }
            try
            {
                copy = Make(native);
                copies[native.Pointer] = copy;
                return copy?.Sprite;
            }
            catch (Exception e)
            {
                copies[native.Pointer] = null;
                Hooks.WarnOnce("window colour copy " + native.name, e);
                return null;
            }
        }

        internal static bool IsCopy(Sprite sprite)
        {
            if (sprite == null || copies.Count == 0) return false;
            foreach (var copy in copies.Values)
                if (copy?.Sprite != null && copy.Sprite.Pointer == sprite.Pointer) return true;
            return false;
        }

        // the colour changed: every copy repainted in place (the images showing them follow)
        internal static void Repaint()
        {
            if (paintedKey == Key) return;
            paintedKey = Key;
            foreach (var copy in copies.Values)
                if (copy?.Sprite != null) Paint(copy);
        }

        static Copy Make(Sprite native)
        {
            var source = native.texture;
            if (source == null) return null;
            if (native.packed && native.packingMode == SpritePackingMode.Tight)
            {
                Note = $"{native.name}: tightly packed, left as it is";
                return null;
            }
            var r = native.textureRect;
            int x = Mathf.RoundToInt(r.x), y = Mathf.RoundToInt(r.y), w = Mathf.RoundToInt(r.width), h = Mathf.RoundToInt(r.height);
            if (w <= 0 || h <= 0) return null;
            var pixels = Read(source, x, y, w, h);
            var copy = new Copy { Native = pixels, Reference = Reference(pixels, w, h) };
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = native.name + " (window colour)", filterMode = source.filterMode, wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            var rect = native.rect;
            var pivot = new Vector2(native.pivot.x / Mathf.Max(1f, rect.width), native.pivot.y / Mathf.Max(1f, rect.height));
            copy.Sprite = Sprite.Create(texture, new Rect(0, 0, w, h), pivot, native.pixelsPerUnit, 0, SpriteMeshType.FullRect, native.border);
            copy.Sprite.name = native.name + " (window colour)";
            copy.Sprite.hideFlags = HideFlags.HideAndDontSave;
            Paint(copy);
            Note = $"{native.name} {w}x{h} border {native.border} reference #{Hex(copy.Reference)}";
            Kit.Info($"[window colour] copy of {Note}");
            return copy;
        }

        static void Paint(Copy copy)
        {
            var c = Chosen;
            var n = copy.Reference;
            float kr = c.r / Mathf.Max(n.r, 1f / 255), kg = c.g / Mathf.Max(n.g, 1f / 255), kb = c.b / Mathf.Max(n.b, 1f / 255);
            var output = new Color[copy.Native.Length];
            for (int i = 0; i < output.Length; i++)
            {
                var p = copy.Native[i];
                output[i] = new Color(Mathf.Clamp01(p.r * kr), Mathf.Clamp01(p.g * kg), Mathf.Clamp01(p.b * kb), p.a);
            }
            var texture = copy.Sprite.texture;
            texture.SetPixels(output);
            texture.Apply(false, false);
        }

        // The fill's own main colour: the brightest well-covered pixel down its middle column (a rim at the
        // edges is left out by the column; a highlight row is left out by taking the brightest of the middle half).
        static Color Reference(Color[] pixels, int w, int h)
        {
            var best = new Color(0, 0, 0, 0);
            float bestValue = -1;
            int x = w / 2;
            for (int y = h / 4; y < Math.Max(h / 4 + 1, h - h / 4); y++)
            {
                var p = pixels[y * w + x];
                if (p.a < .5f) continue;
                float v = Mathf.Max(p.r, p.g, p.b);
                if (v > bestValue) { bestValue = v; best = p; }
            }
            if (bestValue < 0)
                foreach (var p in pixels)
                {
                    float v = Mathf.Max(p.r, p.g, p.b);
                    if (p.a >= .5f && v > bestValue) { bestValue = v; best = p; }
                }
            return bestValue <= 0 ? new Color(119 / 255f, 115 / 255f, 203 / 255f, 1f) : best;
        }

        // a region of a texture the game may not let us read: drawn into a render texture first
        static Color[] Read(Texture source, int x, int y, int w, int h)
        {
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var readable = new Texture2D(w, h, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                readable.ReadPixels(new Rect(x, y, w, h), 0, 0, false);
                readable.Apply(false, false);
                return readable.GetPixels();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(readable);
            }
        }

        // ColorUtility's own formatter throws under IL2CPP
        static string Hex(Color c) => $"{HexByte(c.r)}{HexByte(c.g)}{HexByte(c.b)}";
        static string HexByte(float v) => Mathf.RoundToInt(Mathf.Clamp01(v) * 255).ToString("X2");

        internal static string Status() =>
            $"window colour {(Custom ? $"custom {R}/{G}/{B} #{Hex(Chosen)}" : "default")}; " +
            $"{copies.Count} native fills seen; last {Note}";
    }
}
