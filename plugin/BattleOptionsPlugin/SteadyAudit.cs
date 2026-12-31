using System;
using System.Collections.Generic;
using System.Linq;
using PrKit;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // Test runs (bo steady <frames>, then bo steady): nothing on screen readjusts itself (the user, 2026-12-30: "the text
    // should be the correct size and in the correct place from the get-go"). Every drawn frame, each visible text's letters
    // are measured where they are drawn, with their size and face, and each picture's rectangle and sprite. A text that says
    // the same as the frame before and is drawn elsewhere, at another size or in another face has readjusted, and so has a
    // picture. What the player moves (a list that scrolls, the hand) is in the report too, as one shift of many: the reader
    // tells them apart.
    static class SteadyAudit
    {
        readonly record struct Look(string Says, Vector2 At, Vector2 Size, float Letters, string Face, Vector2 Page);
        static readonly Dictionary<int, (Look Look, int Frame)> seen = new();
        static readonly Dictionary<int, (int First, int Last, int Times, string What)> moved = new();   // by object, what it did first
        static Canvas.WillRenderCanvases watch;
        static readonly Dictionary<int, (Look Look, Graphic Graphic)> drawn = new();   // the frame being drawn
        static int until, last, started, texts;

        internal static string Run(int count)
        {
            if (count <= 0) return Report();
            seen.Clear();
            moved.Clear();
            drawn.Clear();
            texts = 0;
            started = Time.frameCount;
            until = started + count;
            if (watch == null)
            {
                watch = (Action)Frame;
                Canvas.add_willRenderCanvases(watch);   // after Unity has laid the canvases out
            }
            return $"steady: watching {count} frames";
        }

        static string Report()
        {
            Commit();
            if (Time.frameCount <= until) return $"steady: watching, {until - Time.frameCount} frames left";
            var lines = moved.Values.OrderBy(m => m.First).GroupBy(m => (m.First, m.Last, m.Times, m.What.Split(':')[0]))
                .Select(g => $"+{g.Key.First - started}{(g.Key.Times > 1 ? $"..{g.Key.Last - started} {g.Key.Times} times" : "")} {g.Count()}x {g.First().What}").ToList();
            return $"steady: {texts} texts looked at in {last - started} frames, {lines.Count} readjustments" +
                   (lines.Count == 0 ? "" : "\n" + string.Join("\n", lines.Take(60)));
        }

        static void Frame()
        {
            int frame = Time.frameCount;
            if (frame != last) Commit();
            if (frame > until) return;
            last = frame;
            drawn.Clear();   // the canvases can be laid out more than once in a frame (a forced update): the last is what is drawn
            try
            {
                foreach (var text in UnityEngine.Object.FindObjectsOfType<Text>()) if (Drawn(text)) drawn[text.GetInstanceID()] = (LookOf(text), text);
                foreach (var image in UnityEngine.Object.FindObjectsOfType<Image>())
                    if (Drawn(image) && image.sprite != null && !Moving(image)) drawn[image.GetInstanceID()] = (LookOf(image), image);
            }
            catch (Exception e) { Hooks.WarnOnce("steady", e); }
        }

        static void Commit()
        {
            foreach (var (id, (look, graphic)) in drawn)
            {
                if (look.Letters > 0f) texts++;
                if (graphic != null) See(id, last, look, graphic);
            }
            drawn.Clear();
        }

        // the hand, the arrows that bob, and gauges as they fill
        static bool Moving(Image image) => image.sprite.name.Contains("Cursor") || image.sprite.name.Contains("Arrow") || image.name.Contains("Fill") && image.transform.parent?.name.Contains("gauge") == true;

        static bool Drawn(Graphic graphic) => graphic != null && graphic.isActiveAndEnabled && graphic.canvas != null && graphic.canvas.isActiveAndEnabled &&
            graphic.color.a > .01f && !graphic.canvasRenderer.cull && graphic.canvasRenderer.GetInheritedAlpha() > .01f;

        static Vector2 Of(Graphic graphic, Vector3 at) => graphic.canvas.rootCanvas.transform.InverseTransformPoint(graphic.transform.TransformPoint(at));

        static Look LookOf(Text text)
        {
            if (string.IsNullOrWhiteSpace(text.text)) return new Look("", default, default, 0, "", default);
            var made = text.cachedTextGenerator;
            float ppu = Mathf.Max(.01f, text.pixelsPerUnit);
            var letters = made.GetCharactersArray();
            Vector2 first = default, end = default;
            int count = Mathf.Min(letters?.Length ?? 0, text.text.Length);
            if (count > 0)
            {
                first = letters[0].cursorPos / ppu;
                end = (letters[count - 1].cursorPos + new Vector2(letters[count - 1].charWidth, 0f)) / ppu;
            }
            Vector2 from = Of(text, first), to = Of(text, end);
            return new Look(text.text, from, to - from, made.fontSizeUsedForBestFit / ppu, text.font?.name ?? "", Page(text));
        }

        static Look LookOf(Image image)
        {
            var rect = image.rectTransform.rect;
            Vector2 low = Of(image, rect.min), high = Of(image, rect.max);
            return new Look("", low, high - low, 0f, image.sprite.name, Page(image));
        }

        // where the list it is in stands: what scrolls with it hasn't readjusted
        static Vector2 Page(Graphic graphic)
        {
            var scroll = graphic.GetComponentInParent<ScrollRect>();
            return scroll == null || scroll.content == null ? default : scroll.content.anchoredPosition;
        }

        static void See(int id, int frame, Look now, Graphic graphic)
        {
            bool known = seen.TryGetValue(id, out var before) && before.Frame == frame - 1;
            seen[id] = (now, frame);
            if (!known || before.Look.Says != now.Says || (before.Look.Page - now.Page).sqrMagnitude > .01f) return;
            var was = before.Look;
            var shift = now.At - was.At;
            var grown = now.Size - was.Size;
            var what = new List<string>();
            if (shift.sqrMagnitude > .3f) what.Add($"moved {shift.x:0.#},{shift.y:0.#}");
            if (grown.sqrMagnitude > .3f) what.Add($"size {was.Size.x:0.#}x{was.Size.y:0.#} to {now.Size.x:0.#}x{now.Size.y:0.#}");
            if (Mathf.Abs(now.Letters - was.Letters) > .3f) what.Add($"letters {was.Letters:0.#} to {now.Letters:0.#}");
            if (now.Face != was.Face) what.Add($"{(graphic.TryCast<Text>() == null ? "picture" : "face")} {was.Face} to {now.Face}");
            if (what.Count == 0) return;
            var parent = graphic.transform.parent;
            moved[id] = moved.TryGetValue(id, out var sofar) ? (sofar.First, frame, sofar.Times + 1, sofar.What)
                : (frame, frame, 1, $"{string.Join(", ", what)}: {parent?.parent?.name}/{parent?.name}/{graphic.name} '{now.Says.Replace('\n', ' ')}'");
        }
    }
}
