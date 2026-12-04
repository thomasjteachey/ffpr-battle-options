#if FF6_BUILD
using System;
using System.Collections.Generic;
using Serial.Template.UI.KeyInput;
using UnityEngine;
using UnityEngine.UI;
using Ff6Row = Serial.FF6.UI.KeyInput.StatusWindowContentView;

namespace BattleOptions
{
    static class ClassicRosterRows
    {
        const float RightInset = 60f;
        const float MasteryGap = 10f;
        const float LevelGap = 20f;
        const float ElValueGap = 10f;
        static readonly List<Row> rows = new();
        static RectTransform frame;
        static Canvas.WillRenderCanvases renderEspers;

        internal static void Bind(RectTransform rosterFrame, IEnumerable<StatusWindowContentViewBase> rosterRows)
        {
            frame = rosterFrame;
            foreach (var row in rosterRows)
            {
                var view = row.TryCast<Ff6Row>();
                if (view != null) rows.Add(new Row(view));
            }
            if (renderEspers == null)
            {
                renderEspers = (Action)PlaceEspers;
                Canvas.add_willRenderCanvases(renderEspers);
            }
        }

        internal static void Refresh()
        {
            if (frame == null) return;
            float needed = float.NegativeInfinity;
            float available = float.PositiveInfinity;
            foreach (var row in rows)
            {
                if (!row.MeasureLevelGap(frame, out float gapNeeded, out float gapAvailable)) continue;
                needed = Mathf.Max(needed, gapNeeded);
                available = Mathf.Min(available, gapAvailable);
            }
            // Spend any room before the EXP value first to keep Lv aligned with HP and MP.
            float nextShift = Mathf.Min(Mathf.Max(0f, needed), available);
            float levelShift = Mathf.Max(0f, needed - nextShift);
            foreach (var row in rows) row.Fit(frame, levelShift, nextShift);
        }

        static void PlaceEspers()
        {
            if (frame == null) return;
            try
            {
                // Keep this callback after Unity's native rebuild, including on a return from Equip.
                foreach (var row in rows) row.PlaceEsper(frame);
            }
            catch (Exception e) { PrKit.Hooks.WarnOnce("esper name placement", e); }
        }

        internal static void Restore()
        {
            foreach (var row in rows) row.Restore();
            rows.Clear();
            frame = null;
        }

        static bool Visible(Text text) => text != null && text.isActiveAndEnabled && !string.IsNullOrWhiteSpace(text.text);

        static float InFrame(RectTransform frame, RectTransform rect, float x) =>
            frame.InverseTransformPoint(rect.TransformPoint(new Vector3(x, 0f))).x;

        static Vector2 TextSpan(RectTransform frame, Text text)
        {
            var transform = text.rectTransform;
            var rect = transform.rect;
            float width = text.preferredWidth;
            if (text.horizontalOverflow == HorizontalWrapMode.Wrap) width = Mathf.Min(width, rect.width);
            float left = text.alignment switch
            {
                TextAnchor.UpperRight or TextAnchor.MiddleRight or TextAnchor.LowerRight => rect.xMax - width,
                TextAnchor.UpperCenter or TextAnchor.MiddleCenter or TextAnchor.LowerCenter => rect.center.x - width / 2f,
                _ => rect.xMin,
            };
            return new Vector2(InFrame(frame, transform, left), InFrame(frame, transform, left + width));
        }

        sealed class Row
        {
            readonly Text level, nextLevel, nextExperience, esper;
            readonly Image mastery;
            readonly HorizontalPlacement levelPosition, levelLabelPosition, nextLevelPosition, esperPosition, masteryPosition;
            Transform el;
            Text elLabel, elValue;
            HorizontalPlacement elValuePosition;

            internal Row(Ff6Row view)
            {
                level = view.CurrentLevelText;
                nextLevel = view.fixedNextText;
                nextExperience = view.nextExpText;
                esper = view.magicStoneNameText;
                mastery = view.magicStoneMasterImage;
                levelPosition = new HorizontalPlacement(level?.rectTransform);
                levelLabelPosition = new HorizontalPlacement(view.fixedLevelText?.rectTransform);
                nextLevelPosition = new HorizontalPlacement(nextLevel?.rectTransform);
                esperPosition = new HorizontalPlacement(esper?.rectTransform);
                masteryPosition = new HorizontalPlacement(mastery?.rectTransform);
            }

            internal bool MeasureLevelGap(RectTransform frame, out float needed, out float available)
            {
                needed = available = 0f;
                if (!Visible(level) || !Visible(nextLevel) || !Visible(nextExperience)) return false;

                // Brave New World lays out EL relative to the level number on every SetData.
                // Leave those child transforms with BNW and move the level column as a unit.
                var container = level.transform.Find("BnwEl");
                if (container != el)
                {
                    elValuePosition?.Restore();
                    el = container;
                    elLabel = el?.Find("Label")?.GetComponent<Text>();
                    elValue = el?.Find("Value")?.GetComponent<Text>();
                    elValuePosition = elValue == null ? null : new HorizontalPlacement(elValue.rectTransform);
                }
                float right = TextSpan(frame, level).y;
                if (Visible(elLabel) && Visible(elValue))
                {
                    // BNW spaces EL and its number by the widths it measured on its last SetData: the first one
                    // runs before the menu font is swapped in, a later one (choosing Abilities) after, and the
                    // level column moved between the two. The number goes exactly BNW's gap after "EL" as drawn.
                    float labelRight = TextSpan(frame, elLabel).y;
                    float valueLeft = TextSpan(frame, elValue).x - elValuePosition.AppliedShift(frame);
                    float gap = Mathf.Max(ElValueGap, ElGap(frame));
                    elValuePosition.SetShift(frame, labelRight + gap - valueLeft);
                    right = Mathf.Max(right, labelRight);
                }
                else elValuePosition?.Restore();
                if (Visible(elValue)) right = Mathf.Max(right, TextSpan(frame, elValue).y);
                right -= levelPosition.AppliedShift(frame);
                var next = TextSpan(frame, nextLevel) - Vector2.one * nextLevelPosition.AppliedShift(frame);
                needed = right + LevelGap - next.x;
                available = TextSpan(frame, nextExperience).x - LevelGap - next.y;
                return true;
            }

            // BNW's space between "EL" and its number: half its 0.8 em gap after the level, in the level's own units
            float ElGap(RectTransform frame) =>
                frame.InverseTransformVector(level.rectTransform.TransformVector(new Vector3(level.fontSize * .4f, 0f))).x;

            internal void Fit(RectTransform frame, float levelShift, float nextShift)
            {
                levelPosition.SetShift(frame, -levelShift);
                levelLabelPosition.SetShift(frame, -levelShift);
                nextLevelPosition.SetShift(frame, nextShift);
            }

            internal void PlaceEsper(RectTransform frame)
            {
                if (!Visible(esper))
                {
                    esperPosition.Restore();
                    masteryPosition.Restore();
                    return;
                }

                float right = frame.rect.xMax - RightInset;
                if (mastery != null && mastery.isActiveAndEnabled)
                {
                    var icon = mastery.rectTransform;
                    var rect = icon.rect;
                    float nativeRight = InFrame(frame, icon, rect.xMax) - masteryPosition.AppliedShift(frame);
                    masteryPosition.SetShift(frame, right - nativeRight);
                    right = InFrame(frame, icon, rect.xMin) - MasteryGap;
                }
                else masteryPosition.Restore();

                float nativeNameRight = TextSpan(frame, esper).y - esperPosition.AppliedShift(frame);
                esperPosition.SetShift(frame, right - nativeNameRight);
            }

            internal void Restore()
            {
                levelPosition.Restore();
                levelLabelPosition.Restore();
                nextLevelPosition.Restore();
                esperPosition.Restore();
                masteryPosition.Restore();
                elValuePosition?.Restore();
            }
        }

        // Native menu refreshes can write new positions while the window is open.
        sealed class HorizontalPlacement
        {
            const float Tolerance = .01f;
            readonly RectTransform rect;
            float original, applied;
            bool placed;

            internal HorizontalPlacement(RectTransform rect) => this.rect = rect;

            bool Owns(float x) => placed && Mathf.Abs(x - applied) < Tolerance;

            internal float AppliedShift(RectTransform frame)
            {
                if (rect == null || !Owns(rect.anchoredPosition.x)) return 0f;
                return frame.InverseTransformVector(rect.parent.TransformVector(new Vector3(applied - original, 0f))).x;
            }

            internal void SetShift(RectTransform frame, float shift)
            {
                if (rect == null) return;
                if (Mathf.Abs(shift) < Tolerance)
                {
                    Restore();
                    return;
                }
                var pos = rect.anchoredPosition;
                if (!Owns(pos.x)) original = pos.x;
                applied = original + rect.parent.InverseTransformVector(frame.TransformVector(new Vector3(shift, 0f))).x;
                if (Mathf.Abs(pos.x - applied) >= Tolerance) rect.anchoredPosition = new Vector2(applied, pos.y);
                placed = true;
            }

            internal void Restore()
            {
                if (placed && rect != null)
                {
                    var pos = rect.anchoredPosition;
                    if (Owns(pos.x)) rect.anchoredPosition = new Vector2(original, pos.y);
                }
                placed = false;
            }
        }
    }
}
#endif
