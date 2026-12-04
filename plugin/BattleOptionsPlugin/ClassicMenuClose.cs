using System;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // FF IV's Status closes on the SNES (build/bo_menu_layouts/anim_pages/ff4-status-close_sheet.png, snes_page_anim.py
    // ff4 status-close down down down a a b; frame 0 is the cancel press):
    //   0-5    the page stays
    //   6-11   it wipes up from the bottom, 32 lines a frame, over the main menu; the command window's place is black
    //   13     the character's face leaves the tab
    //   14-19  the tab drops into the command window's place and grows down to its size; its title moves down onto the
    //          Status row
    //   20     the face is back in the party list
    //   29-32  the command list appears around Status
    //   33     the cursor; the menu is the player's again
    // The PR closes the page at once (the main menu, cursor and all, two frames after the press), so the page is drawn
    // from one picture taken as it closes, over the live menu, and the motion counts from that frame (CloseLag).
    static partial class ClassicMenuLayout
    {
        const float CloseLag = 3f;                       // SNES frames the PR has already used when the page goes
        const float CloseWipeFrom = 5f, CloseWipeTo = 12f, CloseFaceOff = 13f, CloseGrowFrom = 13f, CloseGrowTo = 19f,
                    CloseFaceBack = 20f, CloseListFrom = 28f, CloseListTo = 32f, CloseEnd = 33f;

        static RectTransform pageTab;                    // the open page's tab (AddTab)
        static RectTransform closeLayer, closeBox;
        static RawImage closePage, closeList;
        static Image closeBlack, closeFace;
        static Text closeTitle;
        static RenderTexture closeShot, closeMenu;
        static Camera closeCamera, closeMenuCamera;
        static bool closeOverlay, closeMenuOverlay;
        static Vector3 closePageMin, closePageMax, closeTabMin, closeTabMax, closeTitleAt;
        static float closeFrames;
        static int closeTickFrame;
        static string closeName, closeTitleText;
        static Image closeRosterFace;
        static CanvasGroup closeCommands;               // the live command window (its cursor too), hidden until the end
        static float closeCommandsAlpha;
        static int closeTitleSize;

        internal static string DescribeClose() =>
            closeLayer == null ? "no close" : $"close snes frame {closeFrames + CloseLag:0.##}";

        // Before the page's layout is undone: a picture of the page as the player last saw it. The game has switched
        // the page off by now, so it is switched back on (and the menu under it hidden) for this one render.
        static void SnapClosingPage(RectTransform page)
        {
            EndClose();
            if (page == null || pageTab == null || tabPortrait == null || tabTitle == null) return;
            bool on = page.gameObject.activeSelf;
            var roster = camp?.mainManuView?.SubMenuParent?.transform.Find("status_info(Clone)");
            var commands = camp?.mainManuView?.CommandMenuParent;
            CanvasGroup rosterGroup = null, commandGroup = null;
            float rosterAlpha = 1f, commandAlpha = 1f;
            try
            {
                closeName = PageCharacterName();
                closeTitleText = tabTitle.text;
                closeTabMin = pageTab.TransformPoint(pageTab.rect.min);
                closeTabMax = pageTab.TransformPoint(pageTab.rect.max);
                var title = tabTitle.rectTransform;
                closeTitleAt = title.TransformPoint(GlyphCenter(tabTitle));
                var area = page.rect;
                float extra = pageExtraOf(page) / 2f;
                closePageMin = page.TransformPoint(new Vector3(area.xMin - extra, area.yMin));
                closePageMax = page.TransformPoint(new Vector3(area.xMax + extra, area.yMax));
                if (!on) page.gameObject.SetActive(true);
                var canvas = page.GetComponentInParent<Canvas>()?.rootCanvas;
                if (canvas == null) return;
                rosterGroup = Hush(roster, out rosterAlpha);
                commandGroup = Hush(commands?.transform, out commandAlpha);
                closeShot = RenderMenu(canvas, out closeCamera, out closeOverlay);
                if (closeShot != null) BuildClose(canvas, tabTitle, tabPortrait.sprite);
            }
            catch (Exception e)
            {
                PrKit.Kit.Warn($"[interfaces] closing page: {e.Message}");
                EndClose();
            }
            finally
            {
                Unhush(rosterGroup, rosterAlpha);
                Unhush(commandGroup, commandAlpha);
                if (!on && page != null) page.gameObject.SetActive(false);
            }
        }

        static CanvasGroup Hush(Transform node, out float alpha)
        {
            alpha = 1f;
            if (node == null) return null;
            var group = node.GetComponent<CanvasGroup>();
            if (group == null) { group = node.gameObject.AddComponent<CanvasGroup>(); alpha = -1f; }
            else alpha = group.alpha;
            group.alpha = 0f;
            return group;
        }

        static void Unhush(CanvasGroup group, float alpha)
        {
            if (group == null) return;
            group.alpha = alpha < 0f ? 1f : alpha;
            if (alpha < 0f) UnityEngine.Object.Destroy(group); // (at the frame's end)
        }

        // over every menu canvas: the page above the wipe line, black where the command window was, and the tab
        static void BuildClose(Canvas canvas, Text titleFrom, Sprite face)
        {
            var go = new GameObject("Battle Options · SNES page close");
            go.layer = canvas.gameObject.layer;
            closeLayer = go.AddComponent<RectTransform>();
            closeLayer.SetParent(canvas.transform, false);
            closeLayer.anchorMin = Vector2.zero;
            closeLayer.anchorMax = Vector2.one;
            closeLayer.offsetMin = closeLayer.offsetMax = Vector2.zero;
            var layer = go.AddComponent<Canvas>();
            layer.overrideSorting = true;
            layer.sortingOrder = 29000;
            closePage = ClosePart<RawImage>("closing page");
            closePage.texture = closeShot;
            closeBlack = ClosePart<Image>("command window gap");
            closeBlack.color = Color.black;
            closeBlack.enabled = false;
            closeBox = AddFrame(closeLayer, Vector2.zero, Vector2.zero, "closing tab", front: true, restore: false);
            var label = new GameObject("Title");
            label.layer = go.layer;
            var labelRect = label.AddComponent<RectTransform>();
            labelRect.SetParent(closeLayer, false);
            labelRect.anchorMin = labelRect.anchorMax = new Vector2(.5f, .5f);
            closeTitle = label.AddComponent<Text>();
            closeTitle.font = titleFrom.font;
            closeTitle.fontSize = closeTitleSize = titleFrom.fontSize;
            closeTitle.fontStyle = titleFrom.fontStyle;
            closeTitle.color = titleFrom.color;
            closeTitle.alignment = TextAnchor.MiddleCenter;
            closeTitle.horizontalOverflow = HorizontalWrapMode.Overflow;
            closeTitle.verticalOverflow = VerticalWrapMode.Overflow;
            closeTitle.raycastTarget = false;
            closeTitle.text = closeTitleText;
            var faceGo = new GameObject("Portrait");
            faceGo.layer = go.layer;
            var faceRect = faceGo.AddComponent<RectTransform>();
            faceRect.SetParent(closeBox, false);
            faceRect.anchorMin = new Vector2(.06f, .16f);
            faceRect.anchorMax = new Vector2(.40f, .84f);
            faceRect.offsetMin = faceRect.offsetMax = Vector2.zero;
            closeFace = faceGo.AddComponent<Image>();
            closeFace.preserveAspect = true;
            closeFace.raycastTarget = false;
            closeFace.sprite = face;
            closeFace.enabled = face != null;
            closeList = ClosePart<RawImage>("returning command list");
            closeList.enabled = false;
            closeFrames = 0f;
            closeTickFrame = Time.frameCount;
        }

        static T ClosePart<T>(string name) where T : Graphic
        {
            var go = new GameObject("Battle Options · " + name);
            go.layer = closeLayer.gameObject.layer;
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(closeLayer, false);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            var part = go.AddComponent<T>();
            part.raycastTarget = false;
            return part;
        }

        // once the main menu is laid out again (TryCamp: the roster's layout has just been applied)
        static void StartClose()
        {
            if (closeLayer == null) return;
            closeCommands = Hush(camp?.mainManuView?.CommandMenuParent?.transform, out closeCommandsAlpha);
            closeRosterFace = RosterFace(closeName);
            if (closeRosterFace != null && !closeRosterFace.enabled) closeRosterFace = null;
            TickClose();
        }

        static void TickClose()
        {
            if (closeLayer == null) return;
            if (Time.frameCount != closeTickFrame)
            {
                closeFrames += FrameClock ? 1f : Mathf.Min(Time.unscaledDeltaTime / Frame, MaxStep);
                closeTickFrame = Time.frameCount;
            }
            float f = (PinFrame >= 0 ? PinFrame - CloseLag : closeFrames) + CloseLag;
            if (f >= CloseEnd || commandRail == null) { EndClose(); return; }

            var page = LayerRect(closePageMin, closePageMax);
            var tab = LayerRect(closeTabMin, closeTabMax);
            var window = CommandWindow(out bool haveWindow);
            if (!haveWindow) window = tab;
            bool haveRow = CommandRowAt(closeTitleText, out var rowWorld, out var rowText);

            // the page above the wipe line
            float wipe = Mathf.Clamp01((f - CloseWipeFrom) / (CloseWipeTo - CloseWipeFrom));
            float line = page.yMin + wipe * page.height;
            PlaceImage(closePage, UnityEngine.Rect.MinMaxRect(page.xMin, line, page.xMax, page.yMax), closeShot, closeCamera, closeOverlay);

            // the tab, then the command window it becomes
            var box = Lerp(tab, window, (f - CloseGrowFrom) / (CloseGrowTo - CloseGrowFrom));
            closeBox.anchoredPosition = box.center;
            closeBox.sizeDelta = box.size;
            closeFace.enabled = f < CloseFaceOff && closeFace.sprite != null;
            Vector2 titleFrom = closeLayer.InverseTransformPoint(closeTitleAt);
            Vector2 titleTo = haveRow ? (Vector2)closeLayer.InverseTransformPoint(rowWorld) : titleFrom;
            float drop = Mathf.Clamp01((f - CloseGrowFrom) / (CloseGrowTo - CloseGrowFrom));
            closeTitle.rectTransform.anchoredPosition = Vector2.Lerp(titleFrom, titleTo, drop);
            // the title lands as the command row itself (the tab's lettering is larger than the list's)
            if (haveRow) closeTitle.fontSize = Mathf.RoundToInt(Mathf.Lerp(closeTitleSize, rowText.fontSize, drop));
            closeTitle.rectTransform.sizeDelta = new Vector2(Mathf.Max(box.width, 200f), 60f);

            // black where the command window was, below the page and the box
            var gap = UnityEngine.Rect.MinMaxRect(window.xMin, window.yMin, window.xMax, Mathf.Min(line, box.yMin));
            closeBlack.enabled = haveWindow && gap.width > 0 && gap.height > 0;
            if (closeBlack.enabled) Place(closeBlack.rectTransform, gap);

            // the chosen character's face is out of the party list until the tab has become the command window
            if (closeRosterFace != null) closeRosterFace.enabled = f >= CloseFaceBack;

            // the command list appears around the Status row, from a picture of the menu as it now is
            if (f >= CloseListFrom && haveWindow)
            {
                if (closeMenu == null)
                {
                    var canvas = closeLayer.parent?.GetComponentInParent<Canvas>()?.rootCanvas;
                    closeLayer.gameObject.SetActive(false);
                    float hidden = closeCommands != null ? closeCommands.alpha : 1f;
                    if (closeCommands != null) closeCommands.alpha = closeCommandsAlpha < 0f ? 1f : closeCommandsAlpha;
                    try { if (canvas != null) closeMenu = RenderMenu(canvas, out closeMenuCamera, out closeMenuOverlay); }
                    finally
                    {
                        closeLayer.gameObject.SetActive(true);
                        if (closeCommands != null) closeCommands.alpha = hidden;
                    }
                }
                float t = Mathf.Clamp01((f - CloseListFrom) / (CloseListTo - CloseListFrom));
                float inset = Mathf.Min(12f, window.height * .05f);
                float rowY = closeLayer.InverseTransformPoint(rowWorld).y;
                var shown = UnityEngine.Rect.MinMaxRect(window.xMin + inset,
                    Mathf.Lerp(rowY, window.yMin + inset, t), window.xMax - inset, Mathf.Lerp(rowY, window.yMax - inset, t));
                if (closeMenu != null && shown.height > 0) PlaceImage(closeList, shown, closeMenu, closeMenuCamera, closeMenuOverlay);
                else closeList.enabled = false;
            }
            else closeList.enabled = false;
        }

        static UnityEngine.Rect LayerRect(Vector3 min, Vector3 max)
        {
            Vector2 a = closeLayer.InverseTransformPoint(min), b = closeLayer.InverseTransformPoint(max);
            return UnityEngine.Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        // the main menu's command window as the layout draws it, in the close layer's space
        static UnityEngine.Rect CommandWindow(out bool found)
        {
            found = false;
            var frames = commandRail?.Frames();
            if (frames == null || frames.Count == 0) return default;
            Vector3 min = new Vector3(float.MaxValue, float.MaxValue), max = new Vector3(float.MinValue, float.MinValue);
            foreach (var frame in frames)
            {
                if (frame == null || frame.rect.width <= 0) continue;
                foreach (var corner in new[] { frame.rect.min, frame.rect.max })
                {
                    var world = frame.TransformPoint(corner);
                    min = Vector3.Min(min, world);
                    max = Vector3.Max(max, world);
                }
                found = true;
            }
            return found ? LayerRect(min, max) : default;
        }

        static bool CommandRowAt(string label, out Vector3 world, out Text row)
        {
            world = default;
            row = null;
            var commands = Find(camp?.mainManuView?.CommandMenuParent?.transform, "comand_menu(Clone)/base");
            if (commands == null || string.IsNullOrEmpty(label)) return false;
            foreach (var text in commands.parent.GetComponentsInChildren<Text>(false))
                if (text != null && !string.IsNullOrWhiteSpace(text.text) &&
                    (string.Equals(text.text.Trim(), label, StringComparison.OrdinalIgnoreCase) ||
                     (label.Length >= 4 && text.text.Trim().StartsWith(label.Substring(0, 4), StringComparison.OrdinalIgnoreCase))))
                {
                    world = text.transform.TransformPoint(GlyphCenter(text));
                    row = text;
                    return true;
                }
            return false;
        }

        // a piece of a full-screen picture shown at the same place on screen
        static void PlaceImage(RawImage image, UnityEngine.Rect at, RenderTexture from, Camera camera, bool overlay)
        {
            if (from == null || at.width <= 0 || at.height <= 0) { image.enabled = false; return; }
            image.enabled = true;
            image.texture = from;
            Place(image.rectTransform, at);
            Vector2 a = ScreenUv(closeLayer.TransformPoint(at.min), camera, overlay), b = ScreenUv(closeLayer.TransformPoint(at.max), camera, overlay);
            image.uvRect = UnityEngine.Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }

        static Vector2 ScreenUv(Vector3 world, Camera camera, bool overlay)
        {
            if (overlay)
            {
                var screen = RectTransformUtility.WorldToScreenPoint(null, world);
                return new Vector2(screen.x / Mathf.Max(1, Screen.width), screen.y / Mathf.Max(1, Screen.height));
            }
            return camera != null ? (Vector2)camera.WorldToViewportPoint(world) : Vector2.zero;
        }

        static void EndClose()
        {
            if (closeRosterFace != null) closeRosterFace.enabled = true;
            closeRosterFace = null;
            Unhush(closeCommands, closeCommandsAlpha);
            closeCommands = null;
            if (closeLayer != null) { closeLayer.gameObject.SetActive(false); UnityEngine.Object.Destroy(closeLayer.gameObject); }
            closeLayer = closeBox = null;
            closePage = closeList = null;
            closeBlack = closeFace = null;
            closeTitle = null;
            FreeSnapshot(ref closeShot);
            FreeSnapshot(ref closeMenu);
        }
    }
}
