using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // FF IV's pages other than Status open by moving the old screen's windows (build/bo_menu_layouts/snes_page_anim.py,
    // anim_pages/ff4-*_sheet.png; frame 0 is the confirm press):
    //   Item:  everything but the command window is gone on frame 1. That window slides along the top to the left
    //          corner, 12 pixels a frame, losing a row a frame from the bottom until only "Item" is left (frame 8); it
    //          is the page's tab from frame 15. The page then wipes down, 32 lines a frame (16-22).
    //   Magic: the party window shrinks and travels to the top right as the caster's window, the command window to the
    //          top left as the box of spell kinds (1-25); the spell list rises from the bottom (13-25); the page's own
    //          text is there on frame 26.
    //   Equip: the party window closes in around the character and rises to the top as the equipment window (1-21)
    //          while the command window slides off to the right; the page's text is there on frame 26.
    // Config fades through black instead (ClassicMenuMotion). Here the windows fly over black on the veil: the party
    // window to the page's widest top window, the command window to the other top window (off to the right when there
    // is none), and the rest of the page rises as one block, drawn from a picture of the finished page.
    static partial class ClassicMenuLayout
    {
        const float FlightHold = 2f;      // where a flight waits for the page to settle: the old windows alone on black
        const float FlightLands = 24f, FlightEnd = 26f, RiseStart = 13f, RiseEnd = 25f;
        const float ItemSlideEnd = 15f, ItemRowsEnd = 8f, ItemWipeStart = 16f, ItemWipeFrames = 7f;
        const float PieceInset = 10f;     // a window's border, which its old text never crosses

        static Vector3 rosterMin, rosterMax, pendingRosterMin, pendingRosterMax;
        static bool haveRoster, pendingRoster;
        static RectTransform flightBack, commandPiece, rosterPiece, commandTarget, rosterTarget;
        static RawImage commandContent, rosterContent;
        static readonly List<(RawImage image, Vector3 min, Vector3 max)> risers = new List<(RawImage, Vector3, Vector3)>();
        static readonly List<RectTransform> riserWindows = new List<RectTransform>();
        static RenderTexture newScreen;
        static bool flightPlanned, flightShot;
        static string flightNote = "";

        // true when this FF IV page opens with a flight (it came from the party list, whose windows are the ones that fly)
        static bool FlightPage => motionKind == PageTransition.Wipe && !wipeTab && oldScreen != null && haveCommand &&
                                  screen != "Config" && screen != "Save";

        internal static string DescribeFlight() => flightNote;

        static UnityEngine.Rect VeilRect(Vector3 worldA, Vector3 worldB)
        {
            Vector2 a = veil.InverseTransformPoint(worldA), b = veil.InverseTransformPoint(worldB);
            return UnityEngine.Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        static UnityEngine.Rect VeilRect(RectTransform node) =>
            VeilRect(node.TransformPoint(node.rect.min), node.TransformPoint(node.rect.max));

        // where a point of the menu canvas is on a picture of it (the old screen, the new one), 0-1 across
        static Vector2 UvOfWorld(Vector3 world)
        {
            if (oldOverlay)
            {
                var point = RectTransformUtility.WorldToScreenPoint(null, world);
                return new Vector2(point.x / Mathf.Max(1, Screen.width), point.y / Mathf.Max(1, Screen.height));
            }
            return oldCamera != null ? (Vector2)oldCamera.WorldToViewportPoint(world) : Vector2.zero;
        }

        static void Place(RectTransform piece, UnityEngine.Rect rect)
        {
            piece.anchoredPosition = rect.center;
            piece.sizeDelta = new Vector2(Mathf.Max(0f, rect.width), Mathf.Max(0f, rect.height));
        }

        static RectTransform VeilChild(string name)
        {
            var go = new GameObject("Battle Options · " + name);
            go.layer = veil.gameObject.layer;
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(veil, false);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            return rect;
        }

        static RectTransform WindowPiece(string name)
        {
            var rect = VeilChild(name);
            BattleWindowStyle.DrawFrame(rect);
            return rect;
        }

        static RawImage PicturePiece(string name, Texture texture)
        {
            var image = VeilChild(name).gameObject.AddComponent<RawImage>();
            image.texture = texture;
            image.raycastTarget = false;
            image.enabled = false;
            return image;
        }

        // a rectangle of a picture of the menu, drawn at a veil rectangle (shift: how far the picture has moved)
        static void ShowPicture(RawImage image, UnityEngine.Rect rect, Vector2 shift)
        {
            if (image == null) return;
            if (rect.width <= 0.5f || rect.height <= 0.5f) { image.enabled = false; return; }
            image.enabled = true;
            Place(image.rectTransform, rect);
            Vector2 a = UvOfWorld(veil.TransformPoint(rect.min - shift)), b = UvOfWorld(veil.TransformPoint(rect.max - shift));
            image.uvRect = UnityEngine.Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }

        static UnityEngine.Rect Shrink(UnityEngine.Rect rect, float by) =>
            UnityEngine.Rect.MinMaxRect(rect.xMin + by, rect.yMin + by, rect.xMax - by, rect.yMax - by);

        static UnityEngine.Rect Overlap(UnityEngine.Rect a, UnityEngine.Rect b) =>
            UnityEngine.Rect.MinMaxRect(Mathf.Max(a.xMin, b.xMin), Mathf.Max(a.yMin, b.yMin), Mathf.Min(a.xMax, b.xMax), Mathf.Min(a.yMax, b.yMax));

        // a flying window: its frame at the box, and inside it the old window's text, moved by shift and cut at the border
        static void ShowWindow(RectTransform piece, RawImage content, UnityEngine.Rect box, UnityEngine.Rect from, Vector2 shift, bool on)
        {
            if (piece == null) return;
            piece.gameObject.SetActive(on);
            if (!on) { if (content != null) content.enabled = false; return; }
            Place(piece, box);
            var inside = Shrink(from, PieceInset);
            inside.position += shift;
            ShowPicture(content, Overlap(Shrink(box, PieceInset), inside), shift);
        }

        static void DropFlight()
        {
            // the pieces live on the veil and go with it
            flightBack = commandPiece = rosterPiece = commandTarget = rosterTarget = null;
            commandContent = rosterContent = null;
            risers.Clear();
            riserWindows.Clear();
            flightPlanned = flightShot = false;
        }

        // the chosen character's face on the old party list (its row is what the closing party window keeps)
        static bool FindFace()
        {
            if (faceLooked) return haveFace;
            faceLooked = true;
            string name = PageCharacterName();
            foreach (var (names, min, max) in rosterFaces)
                if (name != null && Array.IndexOf(names, name) >= 0)
                {
                    faceMin = min;
                    faceMax = max;
                    haveFace = true;
                    break;
                }
            return haveFace;
        }

        static bool Shown(Transform node, Transform root)
        {
            for (var at = node; at != null; at = at.parent)
            {
                var group = at.GetComponent<CanvasGroup>();
                if (group != null && group.alpha < .05f) return false;
                if (at == root) break;
            }
            return true;
        }

        // The page's windows, once it has settled: which the party window and the command window fly to, and the rest.
        static void PlanFlight(UnityEngine.Rect page, bool items)
        {
            flightPlanned = true;
            var windows = new List<(RectTransform node, UnityEngine.Rect rect)>();
            foreach (var image in motionPanel.GetComponentsInChildren<Image>(false))
            {
                if (image == null || !image.enabled || !BattleWindowStyle.IsBorderSprite(image.sprite)) continue;
                var node = image.rectTransform;
                var rect = VeilRect(node);
                if (rect.width < 60f || rect.height < 30f) continue;
                var seen = Overlap(rect, page);
                if (seen.width < rect.width * .5f || seen.height < rect.height * .5f) continue; // parked off screen
                if (!Shown(node, motionPanel)) continue;
                bool twice = false;
                foreach (var (_, other) in windows)
                    if (Mathf.Abs(other.xMin - rect.xMin) < 4f && Mathf.Abs(other.xMax - rect.xMax) < 4f &&
                        Mathf.Abs(other.yMin - rect.yMin) < 4f && Mathf.Abs(other.yMax - rect.yMax) < 4f) { twice = true; break; }
                if (!twice) windows.Add((node, rect));
            }
            float band = page.yMax - page.height * .14f;
            var top = windows.FindAll(w => w.rect.yMax >= band);
            if (items)
            {
                // the tab: the top row's left-most window
                foreach (var w in top)
                    if (commandTarget == null || w.rect.xMin < VeilRect(commandTarget).xMin) commandTarget = w.node;
            }
            else
            {
                foreach (var w in top)
                    if (rosterTarget == null || w.rect.width > VeilRect(rosterTarget).width) rosterTarget = w.node;
                foreach (var w in top)
                    if (w.node != rosterTarget && (commandTarget == null || w.rect.width < VeilRect(commandTarget).width)) commandTarget = w.node;
            }
            riserWindows.Clear();
            foreach (var w in windows)
                if (w.node != rosterTarget && w.node != commandTarget) riserWindows.Add(w.node);
            flightNote = $"flight {screen}: {windows.Count} windows, party -> {(rosterTarget == null ? "none" : rosterTarget.parent.name + "/" + rosterTarget.name)}, " +
                         $"commands -> {(commandTarget == null ? "off screen" : commandTarget.parent.name + "/" + commandTarget.name)}, {riserWindows.Count} rising";
        }

        // a picture of the finished page (the veil out of it), cut into the windows that rise
        static void ShootNewScreen()
        {
            flightShot = true;
            if (riserWindows.Count == 0) return;
            var canvas = motionPanel.GetComponentInParent<Canvas>()?.rootCanvas;
            var layer = veil.GetComponent<Canvas>();
            if (canvas == null || layer == null) return;
            try
            {
                layer.enabled = false;
                FreeSnapshot(ref newScreen);
                newScreen = RenderMenu(canvas, out _, out _);
            }
            catch (Exception e) { PrKit.Kit.Warn($"[interfaces] new screen: {e.Message}"); }
            finally { layer.enabled = true; }
            if (newScreen == null) return;
            foreach (var node in riserWindows)
            {
                if (node == null) continue;
                var image = PicturePiece("rising window", newScreen);
                image.rectTransform.SetAsFirstSibling();
                risers.Add((image, node.TransformPoint(node.rect.min), node.TransformPoint(node.rect.max)));
            }
            // order: black, the rising page, the party window, the command window in front
            if (flightBack != null) flightBack.SetAsFirstSibling();
            if (veilOld != null) veilOld.rectTransform.SetAsLastSibling();
        }

        static void TickFlight(float f, UnityEngine.Rect full)
        {
            EnsureVeil();
            if (veil == null) { EndTransition(); return; }
            bool items = screen == "Items";
            if (veilBack != null) veilBack.enabled = false;
            if (veilDim != null) veilDim.color = Color.clear;
            if (curtain != null) SetCurtain(new UnityEngine.Rect(full.center, Vector2.zero), null);
            // the menu's whole width (pages reach the screen's edges), the page's height (the key bar stays)
            var page = VeilRect(motionPanel.TransformPoint(full.min), motionPanel.TransformPoint(full.max));
            page.xMin = veil.rect.xMin;
            page.xMax = veil.rect.xMax;
            if (flightBack == null)
            {
                flightBack = VeilChild("flight backdrop");
                var black = flightBack.gameObject.AddComponent<Image>();
                black.color = Color.black;
                black.raycastTarget = false;
                if (haveRoster && !items)
                {
                    rosterPiece = WindowPiece("party window");
                    rosterContent = PicturePiece("party window text", oldScreen);
                }
                commandPiece = WindowPiece("command window");
                commandContent = PicturePiece("command window text", oldScreen);
                if (veilOld != null) veilOld.rectTransform.SetAsLastSibling();
            }
            // frame 0 is the old screen untouched
            if (veilOld != null) veilOld.enabled = f < 1f;
            if (!flightPlanned && f >= FlightHold && !(arrangePending && motionAge < MaxHold)) PlanFlight(page, items);
            var commandFrom = VeilRect(commandMin, commandMax);
            if (items)
            {
                float wipe = Mathf.Clamp01((f - ItemWipeStart) / ItemWipeFrames);
                float line = page.yMax - wipe * page.height;
                Place(flightBack, UnityEngine.Rect.MinMaxRect(page.xMin, page.yMin, page.xMax, line));
                var tab = commandTarget != null ? VeilRect(commandTarget)
                    : new UnityEngine.Rect(page.xMin, commandFrom.yMax - commandFrom.height / 8f, commandFrom.width, commandFrom.height / 8f);
                float slide = flightPlanned ? Mathf.Clamp01((f - FlightHold) / (ItemSlideEnd - FlightHold)) : 0f;
                float rows = Mathf.Clamp01((f - 1f) / (ItemRowsEnd - 1f));
                float left = Mathf.Lerp(commandFrom.xMin, tab.xMin, slide), topEdge = Mathf.Lerp(commandFrom.yMax, tab.yMax, slide);
                float width = Mathf.Lerp(commandFrom.width, tab.width, slide), height = Mathf.Lerp(commandFrom.height, tab.height, rows);
                var box = new UnityEngine.Rect(left, topEdge - height, width, height);
                // the list keeps its place in the box as rows fall off the bottom; from the corner on, the live tab shows
                ShowWindow(commandPiece, commandContent, box, commandFrom, new Vector2(box.xMin - commandFrom.xMin, box.yMax - commandFrom.yMax), f >= 1f && f < ItemWipeStart);
                if (f >= ItemWipeStart + ItemWipeFrames) EndTransition();
                return;
            }
            Place(flightBack, page);
            float u = flightPlanned ? Mathf.Clamp01((f - FlightHold) / (FlightLands - FlightHold)) : 0f;
            if (!flightShot && flightPlanned && f >= RiseStart - 1f) ShootNewScreen();
            // the rest of the page, rising as one block from under the page's bottom edge
            if (risers.Count > 0)
            {
                float highest = float.MinValue;
                var rects = new List<UnityEngine.Rect>();
                foreach (var (_, min, max) in risers)
                {
                    var rect = VeilRect(min, max);
                    rects.Add(rect);
                    highest = Mathf.Max(highest, rect.yMax);
                }
                float drop = (1f - Mathf.Clamp01((f - RiseStart) / (RiseEnd - RiseStart))) * (highest - page.yMin);
                for (int i = 0; i < risers.Count; i++)
                {
                    var shift = new Vector2(0f, -drop);
                    var at = rects[i];
                    at.position += shift;
                    if (f < RiseStart) risers[i].image.enabled = false;
                    else ShowPicture(risers[i].image, Overlap(at, page), shift);
                }
            }
            if (rosterPiece != null)
            {
                var from = VeilRect(rosterMin, rosterMax);
                // the party window's own node runs on under the command window: only the part the player saw flies
                if (commandFrom.xMin > from.xMin + 40f && commandFrom.xMin < from.xMax) from.xMax = commandFrom.xMin;
                bool flies = !flightPlanned || rosterTarget != null;
                var box = rosterTarget != null ? Lerp(from, VeilRect(rosterTarget), u) : from;
                // the text starts where it was and ends with the chosen character's row in the middle of the box
                float rowShift = box.yMax - from.yMax;
                if (FindFace())
                {
                    var face = VeilRect(faceMin, faceMax);
                    rowShift = Mathf.Lerp(rowShift, box.center.y - face.center.y, u);
                }
                ShowWindow(rosterPiece, rosterContent, box, from, new Vector2(box.xMin - from.xMin, rowShift), f >= 1f && flies);
            }
            {
                var to = commandTarget != null ? VeilRect(commandTarget)
                    : new UnityEngine.Rect(page.xMax + 8f, commandFrom.y, commandFrom.width, commandFrom.height);
                var box = Lerp(commandFrom, to, u);
                ShowWindow(commandPiece, commandContent, box, commandFrom, new Vector2(box.xMin - commandFrom.xMin, box.yMax - commandFrom.yMax), f >= 1f);
                // on its way to a window of the page it is empty, as the SNES box is (sliding off, it keeps its list)
                if (commandContent != null && flightPlanned && commandTarget != null) commandContent.enabled = false;
            }
            if (f >= FlightEnd) EndTransition();
        }
    }
}
