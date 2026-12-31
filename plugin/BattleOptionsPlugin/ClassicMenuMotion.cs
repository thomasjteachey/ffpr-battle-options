using System;
using System.Collections.Generic;
using System.IO;
using Last.UI;
using Serial.Template.UI.KeyInput;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // How each SNES game opens a submenu, recorded frame by frame in the original games (build/bo_menu_layouts/anim_status,
    // snes_status_anim.py). FF IV: the command window closes in around the chosen command (4 frames), that box rises into
    // the corner as the page's tab (4 frames) and the character's face appears in it as it lands; then the page wipes
    // down over the old screen, 32 SNES lines a frame (7 frames). The old screen is a snapshot of the menu taken as the
    // page opens (the game has already switched the party list off by then). FF V cuts through black (3 frames);
    // FF VI fades the new page in (about 12 frames). Input is never blocked: the curtain, the snapshot and the fade
    // take no raycasts and the page underneath is already live.
    static partial class ClassicMenuLayout
    {
        static RectTransform motionPanel, curtain, tabMotion;
        static PageTransition motionKind;
        static float motionFrames, motionAge; // SNES frames played, and frames since the page opened (holds included)
        static int motionTickFrame, motionStartFrame;
        const float MaxHold = 40f; // frames a transition may wait for the page's groups to settle
        static Vector2 tabTo, tabSize;
        static CanvasGroup motionGroup;
        static float motionAlpha;
        static Image tabPortrait;
        static Text tabTitle;

        // FF IV's frames: the box closes in (0-4), rises (4-8), the page wipes down (8-15)
        const float CloseFrames = 4f, RiseFrames = 4f, WipeFrames = 7f;
        const float RiseLines = 20f / 46f; // the closed box sits 20 SNES lines below the tab (a 46-line window)

        // the old screen: a snapshot taken as the page opens, with where its command window and command rows were
        static RenderTexture oldScreen, pendingScreen;
        static Camera oldCamera, pendingCamera;
        static bool oldOverlay, pendingOverlay;
        static Vector3 commandMin, commandMax, pendingMin, pendingMax;
        static bool haveCommand, pendingCommand;
        static readonly List<(string text, Vector3 world)> commandRows = new List<(string, Vector3)>(),
            pendingRows = new List<(string, Vector3)>();
        static RawImage oldLeft, oldBelow, closingList, faceGap;
        static UnityEngine.Rect boxFrom, rowAt;
        static bool haveRow;
        static Vector3 rowWorld;
        // the whole menu screen under a veil: FF V's dip through black, FF IV's fade through black (old screen first)
        static RectTransform veil;
        static Image veilBack, veilDim;
        static RawImage veilOld;
        static bool wipeTab; // FF IV: the page has a tab, so the command box travels into it and the page wipes down
        // the same old screen without the roster's faces: the chosen character's face leaves the list on the first frame
        static RenderTexture bareScreen, pendingBare;
        static readonly List<(string[] names, Vector3 min, Vector3 max)> rosterFaces = new List<(string[], Vector3, Vector3)>(),
            pendingFaces = new List<(string[], Vector3, Vector3)>();
        static Vector3 faceMin, faceMax;
        static bool faceLooked, haveFace;

        const float Frame = 1f / 60f;

        // test runs (bo motionclock on): a transition advances one frame per rendered frame, so per-frame shots line up
        // with the SNES recording however slow the headless frames are
        internal static bool FrameClock;
        // the clock counts rendered frames' time, at most one SNES frame a tick: a long frame (the hitch as a page
        // opens or closes) slows the motion down, as lag does on the SNES, instead of skipping its poses (two a tick
        // lost half of FF IV's closing command window to the page-open hitch, 2026-12-04)
        const float MaxStep = 1f;
        // test runs (bo motion <frame>): a transition stands still at that frame, for one shot per SNES frame
        internal static float PinFrame = -1f;

        internal static string DescribeMotion() =>
            motionPanel == null ? "no transition" : $"transition {motionKind} frame {(PinFrame >= 0 ? PinFrame : motionFrames):0.#}{(PinFrame >= 0 ? " (pinned)" : "")}{(arrangePending ? " (held: settling)" : "")}{(flightNote.Length > 0 ? "; " + flightNote : "")}";

        static void StartTransition(RectTransform panel, PageTransition kind)
        {
            EndTransition();
            if (kind == PageTransition.None || panel == null) return;
            motionPanel = panel;
            motionKind = kind;
            motionFrames = motionAge = 0f;
            motionTickFrame = motionStartFrame = Time.frameCount;
            flightNote = "";
            wipeTab = false;
            AdoptSnapshot(panel);
            if (kind != PageTransition.Wipe)
                TickTransition();
            else
            {
                var go = new GameObject("Battle Options · SNES transition");
                go.layer = panel.gameObject.layer;
                curtain = go.AddComponent<RectTransform>();
                curtain.SetParent(panel, false);
                curtain.SetAsLastSibling();
                go.AddComponent<LayoutElement>().ignoreLayout = true;
                var image = go.AddComponent<Image>();
                image.color = Color.black;
                image.raycastTarget = false;
                curtain.anchorMin = curtain.anchorMax = panel.pivot;
                TickTransition();
            }
        }

        static void TickTransition()
        {
            if (motionPanel == null) { if (curtain != null || motionGroup != null) EndTransition(); return; }
            // while the page's groups are still settling into their SNES places the motion waits where the page is
            // still covered (black, or the old screen before FF IV's wipe), never with the page half drawn
            if (Time.frameCount != motionTickFrame)
            {
                float step = FrameClock ? 1f : Mathf.Min(Time.unscaledDeltaTime / Frame, MaxStep);
                motionFrames += step;
                motionAge += step;
                motionTickFrame = Time.frameCount;
            }
            float hold = HoldFrame();
            if (!(motionKind == PageTransition.Wipe && wipeTab) && oldScreen == null && motionFrames < hold)
                motionFrames = hold; // nothing to fade out from: straight to black
            if (arrangePending && motionAge < MaxHold && motionFrames >= hold)
                motionFrames = hold;
            float frames = PinFrame >= 0 ? PinFrame : motionFrames;
            var area = motionPanel.rect;
            var full = UnityEngine.Rect.MinMaxRect(area.xMin - pageExtraOf(motionPanel) / 2f, area.yMin, area.xMax + pageExtraOf(motionPanel) / 2f, area.yMax);
            switch (motionKind)
            {
                case PageTransition.Wipe when FlightPage:
                    TickFlight(frames, full);
                    break;
                case PageTransition.Wipe when !wipeTab:
                case PageTransition.Cut:
                case PageTransition.Fade:
                {
                    // through black: the old screen darkens, black, then the page brightens (DipAt, measured per game)
                    EnsureVeil();
                    var (dark, old, end) = DipAt(frames);
                    old &= oldScreen != null;
                    if (veilBack != null) veilBack.enabled = old;
                    if (veilOld != null) veilOld.enabled = old;
                    if (veilDim != null) veilDim.color = new Color(0f, 0f, 0f, Mathf.Clamp01(dark));
                    if (curtain != null) SetCurtain(new UnityEngine.Rect(full.center, Vector2.zero), null);
                    if (frames >= end) EndTransition();
                    break;
                }
                case PageTransition.Wipe:
                {
                    DropVeil();
                    if (tabMotion != null)
                    {
                        var to = new UnityEngine.Rect(tabTo - tabSize / 2f, tabSize);
                        var closed = new UnityEngine.Rect(to.x, to.y - to.height * RiseLines, to.width, to.height);
                        boxFrom = BoxFrom();
                        var from = boxFrom.width > 0 ? boxFrom : closed;
                        var box = frames < CloseFrames ? Lerp(from, closed, frames / CloseFrames)
                                                       : Lerp(closed, to, (frames - CloseFrames) / RiseFrames);
                        tabMotion.anchoredPosition = box.center;
                        tabMotion.sizeDelta = box.size;
                        // closing, the box shows the command list sliding up with the chosen command; then its title
                        bool list = frames < CloseFrames && ShowClosingList(box, from, closed, frames / CloseFrames);
                        if (!list && closingList != null) closingList.enabled = false;
                        if (tabTitle != null) tabTitle.enabled = !list;
                        if (tabPortrait != null) tabPortrait.enabled = frames >= CloseFrames + RiseFrames;
                    }
                    float wipe = Mathf.Clamp01((frames - CloseFrames - RiseFrames) / WipeFrames);
                    float line = full.yMax - wipe * full.height;
                    if (curtain != null) SetCurtain(UnityEngine.Rect.MinMaxRect(full.xMin, full.yMin, full.xMax, line), null);
                    boxFrom = BoxFrom();
                    ShowOldScreen(full, line);
                    if (frames >= 1f) ShowFaceGap(line);
                    if (tabMotion != null && tabMotion.parent == motionPanel) tabMotion.SetAsLastSibling();
                    if (closingList != null) closingList.rectTransform.SetAsLastSibling();
                    if (frames >= CloseFrames + RiseFrames + WipeFrames + 1f) EndTransition();
                    break;
                }
            }
        }

        const float FadeFrames = 8f; // FF IV's fade out and back in, each (measured on Config)

        // where a transition may wait for the page to settle (see TickTransition)
        static float HoldFrame() => motionKind switch
        {
            PageTransition.Wipe => wipeTab ? CloseFrames + RiseFrames : FlightPage ? FlightHold : FadeFrames,
            PageTransition.Cut => 1f,
            PageTransition.Fade => 5f,
            _ => 0f,
        };

        // how dark the screen is at a frame, whether the old screen is still the one showing, and when it ends.
        // FF IV (Config): 8 frames out, 8 in. FF V: a third, black for three frames, a third. FF VI: out in 5, black 3,
        // in 4. (snes_page_anim.py, the screens' mean brightness frame by frame)
        static readonly float[] Ff6Dip = { 0f, .15f, .39f, .66f, .95f, 1f, 1f, .96f, .96f, .66f, .39f, .15f };
        static (float dark, bool old, float end) DipAt(float f) => motionKind switch
        {
            PageTransition.Cut => (f < 1f ? 2f / 3f : f < 4f ? 1f : 2f / 3f, f < 1f, 5f),
            PageTransition.Fade => (Ff6Dip[Mathf.Clamp((int)f, 0, Ff6Dip.Length - 1)], f < 5f, Ff6Dip.Length),
            _ => (f < FadeFrames ? f / FadeFrames : 1f - (f - FadeFrames) / FadeFrames, f < FadeFrames, 2f * FadeFrames),
        };

        // the command window on the old screen, in the page's space now (the page may have moved since the snapshot)
        static UnityEngine.Rect BoxFrom()
        {
            if (!haveCommand || motionPanel == null) return default;
            return PanelRect(commandMin, commandMax);
        }

        static UnityEngine.Rect PanelRect(Vector3 min, Vector3 max)
        {
            Vector2 a = motionPanel.InverseTransformPoint(min), b = motionPanel.InverseTransformPoint(max);
            return UnityEngine.Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        // a full-screen layer over every menu canvas: black under the old screen, the old screen, and a dimmer
        static void EnsureVeil()
        {
            if (veil != null || motionPanel == null) return;
            var canvas = motionPanel.GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas == null) return;
            var go = new GameObject("Battle Options · SNES veil");
            go.layer = canvas.gameObject.layer;
            veil = go.AddComponent<RectTransform>();
            veil.SetParent(canvas.transform, false);
            veil.anchorMin = Vector2.zero;
            veil.anchorMax = Vector2.one;
            veil.offsetMin = veil.offsetMax = Vector2.zero;
            var layer = go.AddComponent<Canvas>();
            layer.overrideSorting = true;
            layer.sortingOrder = 29000;
            veilBack = VeilPart<Image>("backdrop");
            veilBack.color = Color.black;
            veilBack.enabled = false;
            veilOld = VeilPart<RawImage>("old screen");
            veilOld.texture = oldScreen;
            veilOld.enabled = false;
            veilDim = VeilPart<Image>("dimmer");
            veilDim.color = Color.clear;
        }

        static T VeilPart<T>(string name) where T : Graphic
        {
            var go = new GameObject("Battle Options · " + name);
            go.layer = veil.gameObject.layer;
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(veil, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var part = go.AddComponent<T>();
            part.raycastTarget = false;
            return part;
        }

        static void DropVeil()
        {
            if (veil != null) { veil.gameObject.SetActive(false); UnityEngine.Object.Destroy(veil.gameObject); }
            veil = null;
            veilBack = veilDim = null;
            veilOld = null;
            DropFlight();
        }

        static float pageExtraOf(RectTransform panel) => panel == pagePanel ? pageExtra : 0f;

        static void SetCurtain(UnityEngine.Rect rect, RectTransform keepInFront)
        {
            curtain.anchoredPosition = rect.center;
            curtain.sizeDelta = new Vector2(Mathf.Max(0, rect.width), Mathf.Max(0, rect.height));
            curtain.SetAsLastSibling();
            // the travelling tab stays above the curtain
            if (keepInFront != null && keepInFront.parent == curtain.parent) keepInFront.SetAsLastSibling();
        }

        static void EndTransition()
        {
            if (curtain != null) { curtain.gameObject.SetActive(false); UnityEngine.Object.Destroy(curtain.gameObject); }
            curtain = null;
            if (motionGroup != null) motionGroup.alpha = motionAlpha > 0 ? motionAlpha : 1f;
            motionGroup = null;
            if (tabMotion != null) { tabMotion.anchoredPosition = tabTo; tabMotion.sizeDelta = tabSize; }
            tabMotion = null;
            if (tabTitle != null) tabTitle.enabled = true;
            if (tabPortrait != null) tabPortrait.enabled = true;
            Drop(ref oldLeft);
            Drop(ref oldBelow);
            Drop(ref closingList);
            Drop(ref faceGap);
            DropVeil();
            wipeTab = false;
            FreeSnapshot(ref oldScreen);
            FreeSnapshot(ref bareScreen);
            FreeSnapshot(ref newScreen);
            motionPanel = null;
        }

        static UnityEngine.Rect Lerp(UnityEngine.Rect a, UnityEngine.Rect b, float t)
        {
            t = Mathf.Clamp01(t);
            return UnityEngine.Rect.MinMaxRect(Mathf.Lerp(a.xMin, b.xMin, t), Mathf.Lerp(a.yMin, b.yMin, t),
                                               Mathf.Lerp(a.xMax, b.xMax, t), Mathf.Lerp(a.yMax, b.yMax, t));
        }

        static void Drop(ref RawImage image)
        {
            if (image != null) { image.gameObject.SetActive(false); UnityEngine.Object.Destroy(image.gameObject); }
            image = null;
        }

        static void FreeSnapshot(ref RenderTexture texture)
        {
            if (texture != null) { texture.Release(); UnityEngine.Object.Destroy(texture); }
            texture = null;
        }

        // FF IV only, and only from the party list: the menu as it was a frame ago. The game has switched the list off
        // for the page, so it is switched back on (and the page hidden) for this one render.
        internal static void SnapOldScreen(RectTransform roster, RectTransform page, bool faces)
        {
            FreeSnapshot(ref pendingScreen);
            FreeSnapshot(ref pendingBare);
            pendingRows.Clear();
            pendingFaces.Clear();
            pendingCommand = pendingRoster = false;
            var canvas = page.GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas == null) return;
            // the party window itself (FF IV flies it into the page's window)
            var partyWindow = Find(roster, "root/window");
            if (partyWindow != null && partyWindow.rect.width > 0)
            {
                pendingRosterMin = partyWindow.TransformPoint(partyWindow.rect.min);
                pendingRosterMax = partyWindow.TransformPoint(partyWindow.rect.max);
                pendingRoster = true;
            }
            bool rosterOn = roster.gameObject.activeSelf;
            var group = page.GetComponent<CanvasGroup>();
            bool added = group == null;
            if (added) group = page.gameObject.AddComponent<CanvasGroup>();
            float alpha = group.alpha;
            var hidden = new List<Image>();
            try
            {
                if (!rosterOn) roster.gameObject.SetActive(true);
                group.alpha = 0f;
                var commands = Find(camp?.mainManuView?.CommandMenuParent?.transform, "comand_menu(Clone)/base");
                if (commands != null && commands.gameObject.activeInHierarchy)
                {
                    // the window the player sees: the rail's own frames where the layout drew them, else the game's
                    var frames = commandRail?.Frames() ?? new List<RectTransform>();
                    if (frames.Count == 0) frames.Add(commands);
                    pendingMin = new Vector3(float.MaxValue, float.MaxValue);
                    pendingMax = new Vector3(float.MinValue, float.MinValue);
                    foreach (var frame in frames)
                        foreach (var corner in new[] { frame.rect.min, frame.rect.max })
                        {
                            var world = frame.TransformPoint(corner);
                            pendingMin = Vector3.Min(pendingMin, world);
                            pendingMax = Vector3.Max(pendingMax, world);
                        }
                    pendingCommand = true;
                    foreach (var text in commands.parent.GetComponentsInChildren<Text>(false))
                        if (text != null && !string.IsNullOrWhiteSpace(text.text))
                            pendingRows.Add((text.text.Trim(), text.transform.TransformPoint(GlyphCenter(text))));
                }
                foreach (var row in roster.GetComponentsInChildren<StatusWindowContentViewBase>(false))
                {
                    var names = new List<string>();
                    foreach (var text in row.GetComponentsInChildren<Text>(false))
                        if (text != null && !string.IsNullOrWhiteSpace(text.text)) names.Add(text.text.Trim());
                    foreach (var image in row.GetComponentsInChildren<Image>(false))
                        if (image != null && image.name == "chara_image" && image.enabled && image.sprite != null)
                        {
                            var r = image.rectTransform.rect;
                            pendingFaces.Add((names.ToArray(), image.transform.TransformPoint(r.min), image.transform.TransformPoint(r.max)));
                            hidden.Add(image);
                        }
                }
                pendingScreen = RenderMenu(canvas, out pendingCamera, out pendingOverlay);
                if (pendingScreen != null && faces && hidden.Count > 0)
                {
                    foreach (var image in hidden) image.enabled = false;
                    pendingBare = RenderMenu(canvas, out _, out _);
                }
            }
            catch (Exception e)
            {
                PrKit.Kit.Warn($"[interfaces] old screen: {e.Message}");
                FreeSnapshot(ref pendingScreen);
                FreeSnapshot(ref pendingBare);
            }
            finally
            {
                foreach (var image in hidden) if (image != null) image.enabled = true;
                group.alpha = alpha;
                if (added) UnityEngine.Object.Destroy(group);
                if (!rosterOn) roster.gameObject.SetActive(false);
            }
        }

        // where a text's letters are centred (rows are left-aligned in wide rects), in its own space
        static Vector2 GlyphCenter(Text text)
        {
            var r = text.rectTransform.rect;
            float width = Mathf.Min(text.preferredWidth, r.width);
            float x = text.alignment switch
            {
                TextAnchor.UpperLeft or TextAnchor.MiddleLeft or TextAnchor.LowerLeft => r.xMin + width / 2f,
                TextAnchor.UpperRight or TextAnchor.MiddleRight or TextAnchor.LowerRight => r.xMax - width / 2f,
                _ => r.center.x,
            };
            return new Vector2(x, r.center.y);
        }

        // one render of the menu canvas into a new texture (null when it cannot be drawn off screen)
        static RenderTexture RenderMenu(Canvas canvas, out Camera camera, out bool overlay)
        {
            Canvas.ForceUpdateCanvases();
            camera = null;
            overlay = false;
            if (canvas.renderMode == RenderMode.ScreenSpaceCamera && canvas.worldCamera != null)
            {
                var cam = canvas.worldCamera;
                var target = cam.targetTexture;
                var texture = new RenderTexture(target != null ? target.width : Screen.width, target != null ? target.height : Screen.height, 24);
                var flags = cam.clearFlags;
                var color = cam.backgroundColor;
                cam.targetTexture = texture;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.clear;
                try { cam.Render(); }
                finally { cam.targetTexture = target; cam.clearFlags = flags; cam.backgroundColor = color; }
                camera = cam;
                return texture;
            }
            if (canvas.renderMode != RenderMode.ScreenSpaceOverlay) return null;
            var temp = new GameObject("Battle Options · old screen camera");
            try
            {
                temp.transform.position = new Vector3(50000f, 50000f, -50000f);
                var cam = temp.AddComponent<Camera>();
                cam.enabled = false;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.clear;
                cam.orthographic = true;
                cam.nearClipPlane = .01f;
                cam.farClipPlane = 1000f;
                int mask = 0;
                foreach (var tr in canvas.GetComponentsInChildren<Transform>(true)) mask |= 1 << tr.gameObject.layer;
                cam.cullingMask = mask;
                var plane = canvas.planeDistance;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = cam;
                canvas.planeDistance = 100f;
                Canvas.ForceUpdateCanvases();
                var texture = new RenderTexture(Screen.width, Screen.height, 24);
                cam.targetTexture = texture;
                try { cam.Render(); }
                finally
                {
                    cam.targetTexture = null;
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    canvas.worldCamera = null;
                    canvas.planeDistance = plane;
                    Canvas.ForceUpdateCanvases();
                }
                overlay = true;
                return texture;
            }
            finally { UnityEngine.Object.Destroy(temp); }
        }

        // Test runs (bo record <frames> <sheet.png> [width]): every rendered frame of the menu canvas from now on, kept
        // small and written as one contact sheet (10 across, left to right, top to bottom) when the last one is in.
        // A harness shot takes several frames, so it cannot show what a panel does in its first frames; this can.
        static readonly List<RenderTexture> recorded = new List<RenderTexture>();
        static int recordLeft, recordWidth;
        static string recordPath, recordResult = "no recording";
        // each recorded frame's real time and the transition's SNES frame (<sheet>.txt): whether the motion keeps pace
        // with a 60 Hz SNES in wall-clock time, which a contact sheet alone can't show
        static readonly List<string> recordTimes = new List<string>();

        internal static string Record(int frames, string path, int width)
        {
            foreach (var old in recorded) { var o = old; FreeSnapshot(ref o); }
            recorded.Clear();
            recordTimes.Clear();
            recordLeft = Mathf.Clamp(frames, 1, 200);
            recordWidth = Mathf.Clamp(width, 80, 640);
            recordPath = path;
            recordResult = $"recording {recordLeft} frames";
            return recordResult;
        }

        internal static string RecordStatus() => recordResult;

        internal static void RecordFrame(GameObject menu)
        {
            if (recordLeft <= 0) return;
            try
            {
                var canvas = menu == null ? null : menu.GetComponentInParent<Canvas>()?.rootCanvas;
                var full = canvas == null ? null : RenderMenu(canvas, out _, out _);
                int height = full == null ? recordWidth * 5 / 8 : recordWidth * full.height / full.width;
                var small = new RenderTexture(recordWidth, height, 0);
                var was = RenderTexture.active;
                RenderTexture.active = small;
                GL.Clear(true, true, Color.black);
                RenderTexture.active = was;
                if (full != null)
                {
                    Graphics.Blit(full, small);
                    FreeSnapshot(ref full);
                }
                recorded.Add(small);
                recordTimes.Add($"{recorded.Count - 1,3} frame {Time.frameCount} t {Time.realtimeSinceStartup * 1000f:0} ms dt {Time.unscaledDeltaTime * 1000f:0.0} ms " +
                                (motionPanel == null ? "no transition" : $"{motionKind}{(wipeTab ? " tab" : "")} snes frame {motionFrames:0.##}{(arrangePending ? " held" : "")}") +
                                (closeLayer == null ? "" : "; " + DescribeClose()));
                if (--recordLeft > 0) return;
                File.WriteAllLines(recordPath + ".txt", recordTimes);
                int cols = Mathf.Min(10, recorded.Count), rows = (recorded.Count + cols - 1) / cols;
                var sheet = new Texture2D(cols * recordWidth, rows * height, TextureFormat.RGB24, false);
                was = RenderTexture.active;
                for (int i = 0; i < recorded.Count; i++)
                {
                    RenderTexture.active = recorded[i];
                    sheet.ReadPixels(new UnityEngine.Rect(0, 0, recordWidth, height), (i % cols) * recordWidth, (rows - 1 - i / cols) * height);
                }
                RenderTexture.active = was;
                sheet.Apply();
                byte[] png = ImageConversion.EncodeToPNG(sheet);
                UnityEngine.Object.Destroy(sheet);
                File.WriteAllBytes(recordPath, png);
                recordResult = $"recorded {recorded.Count} frames, {cols} across, {recordWidth}x{height} each: {recordPath}";
            }
            catch (Exception e)
            {
                recordLeft = 0;
                recordResult = $"recording failed: {e.GetType().Name}: {e.Message}";
            }
            if (recordLeft <= 0)
            {
                foreach (var old in recorded) { var o = old; FreeSnapshot(ref o); }
                recorded.Clear();
            }
        }

        static void AdoptSnapshot(RectTransform panel)
        {
            FreeSnapshot(ref oldScreen);
            FreeSnapshot(ref bareScreen);
            oldScreen = pendingScreen;
            pendingScreen = null;
            bareScreen = oldScreen != null ? pendingBare : null;
            if (oldScreen == null) FreeSnapshot(ref pendingBare);
            pendingBare = null;
            rosterFaces.Clear();
            rosterFaces.AddRange(pendingFaces);
            pendingFaces.Clear();
            faceLooked = haveFace = false;
            oldCamera = pendingCamera;
            oldOverlay = pendingOverlay;
            commandMin = pendingMin;
            commandMax = pendingMax;
            haveCommand = pendingCommand && oldScreen != null;
            rosterMin = pendingRosterMin;
            rosterMax = pendingRosterMax;
            haveRoster = pendingRoster && oldScreen != null;
            pendingRoster = false;
            commandRows.Clear();
            commandRows.AddRange(pendingRows);
            pendingRows.Clear();
            pendingCommand = false;
            boxFrom = default;
        }

        // where a page-space point was on the old screen, 0-1 across it
        static Vector2 OldUv(Vector2 local)
        {
            var world = motionPanel.TransformPoint(local);
            if (oldOverlay)
            {
                var screen = RectTransformUtility.WorldToScreenPoint(null, world);
                return new Vector2(screen.x / Mathf.Max(1, Screen.width), screen.y / Mathf.Max(1, Screen.height));
            }
            return oldCamera != null ? (Vector2)oldCamera.WorldToViewportPoint(world) : Vector2.zero;
        }

        // a piece of the old screen shown in a page-space rectangle (nothing when the rectangle is empty)
        static void ShowOld(ref RawImage image, UnityEngine.Rect rect, string name, Vector2 shift = default, RenderTexture from = null)
        {
            from ??= oldScreen;
            if (from == null || motionPanel == null || rect.width <= 0 || rect.height <= 0)
            {
                if (image != null) image.enabled = false;
                return;
            }
            if (image == null)
            {
                var go = new GameObject("Battle Options · " + name);
                go.layer = motionPanel.gameObject.layer;
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(motionPanel, false);
                go.AddComponent<LayoutElement>().ignoreLayout = true;
                rt.anchorMin = rt.anchorMax = motionPanel.pivot;
                image = go.AddComponent<RawImage>();
                image.texture = from;
                image.raycastTarget = false;
            }
            image.enabled = true;
            image.rectTransform.anchoredPosition = rect.center;
            image.rectTransform.sizeDelta = rect.size;
            Vector2 a = OldUv(rect.min - shift), b = OldUv(rect.max - shift);
            image.uvRect = UnityEngine.Rect.MinMaxRect(a.x, a.y, b.x, b.y);
            image.rectTransform.SetAsLastSibling();
        }

        // below the wipe line: the old screen, its command window gone (the box has left it: black, as on the SNES)
        static void ShowOldScreen(UnityEngine.Rect full, float line)
        {
            if (oldScreen == null) return;
            float split = haveCommand ? Mathf.Clamp(boxFrom.xMin, full.xMin, full.xMax) : full.xMax;
            ShowOld(ref oldLeft, UnityEngine.Rect.MinMaxRect(full.xMin, full.yMin, split, line), "old screen");
            float under = haveCommand ? Mathf.Min(line, boxFrom.yMin) : full.yMin;
            ShowOld(ref oldBelow, UnityEngine.Rect.MinMaxRect(split, full.yMin, full.xMax, under), "old screen below the commands");
        }

        // the chosen character's face, gone from the old party list (the face-free render shows through there)
        static void ShowFaceGap(float line)
        {
            if (!faceLooked)
            {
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
            }
            if (bareScreen == null || !haveFace) return;
            var faceAt = PanelRect(faceMin, faceMax);
            ShowOld(ref faceGap, UnityEngine.Rect.MinMaxRect(faceAt.xMin, faceAt.yMin, faceAt.xMax, Mathf.Min(faceAt.yMax, line)), "face gap", default, bareScreen);
        }

        // inside the closing box: the old command list, sliding up so the chosen command ends where the tab's title is
        static bool ShowClosingList(UnityEngine.Rect box, UnityEngine.Rect from, UnityEngine.Rect closed, float t)
        {
            if (oldScreen == null || !haveCommand || !haveRow) { if (closingList != null) closingList.enabled = false; return false; }
            Vector2 row = motionPanel.InverseTransformPoint(rowWorld);
            rowAt = new UnityEngine.Rect(row, Vector2.zero);
            float inset = Mathf.Min(12f, Mathf.Min(box.height, box.width) * .12f);
            var inner = UnityEngine.Rect.MinMaxRect(box.xMin + inset, box.yMin + inset, box.xMax - inset, box.yMax - inset);
            // the chosen command ends where the tab's title will be, so the swap to the title does not jump
            float titleX = closed.center.x;
            if (tabTitle != null)
            {
                var label = tabTitle.rectTransform;
                titleX += tabSize.x * ((label.anchorMin.x + label.anchorMax.x) / 2f - .5f) + (label.offsetMin.x + label.offsetMax.x) / 2f;
            }
            var slide = Vector2.Lerp(Vector2.zero, new Vector2(titleX - rowAt.center.x, closed.center.y - rowAt.center.y), Mathf.Clamp01(t));
            var list = UnityEngine.Rect.MinMaxRect(from.xMin + inset + slide.x, from.yMin + inset + slide.y, from.xMax - inset + slide.x, from.yMax - inset + slide.y);
            var shown = UnityEngine.Rect.MinMaxRect(Mathf.Max(inner.xMin, list.xMin), Mathf.Max(inner.yMin, list.yMin),
                                                    Mathf.Min(inner.xMax, list.xMax), Mathf.Min(inner.yMax, list.yMax));
            ShowOld(ref closingList, shown, "closing command list", slide);
            return closingList != null && closingList.enabled;
        }

        // a point of a node in the panel's space, measured from the panel's pivot (where the flight is anchored)
        static Vector2 Local(RectTransform panel, RectTransform node, Vector2 point)
        {
            Vector2 local = panel.InverseTransformPoint(node.TransformPoint(point));
            return local;
        }

        // An SNES tab drawn over the page's corner. With a portrait (FF IV's Status), the current character's menu face
        // sits at its left and follows L/R.
        static void AddTab(RectTransform panel, UnityEngine.Rect rect, string text, bool portrait)
        {
            var source = panel.GetComponentInChildren<Text>();
            var badge = AddFrame(panel, rect.center, rect.size, text + " tab", front: true);
            pageTab = badge;
            var label = new GameObject("Title");
            label.layer = badge.gameObject.layer;
            var labelRect = label.AddComponent<RectTransform>();
            labelRect.SetParent(badge, false);
            labelRect.anchorMin = new Vector2(portrait ? .42f : 0f, 0f);
            labelRect.anchorMax = Vector2.one;
            // inside the frame's border, so the title never touches it
            labelRect.offsetMin = new Vector2(portrait ? 0f : 14f, 0f);
            labelRect.offsetMax = new Vector2(-14f, 0f);
            var title = label.AddComponent<Text>();
            tabTitle = title;
            title.font = RetroMenuFonts.NativeFont(source);
            title.fontSize = 34;
            title.alignment = TextAnchor.MiddleCenter;
            title.horizontalOverflow = HorizontalWrapMode.Wrap;
            title.raycastTarget = false;
            title.color = Color.white;
            title.text = text;
            float room = rect.width * (portrait ? .58f : 1f) - 40f;
            FitTitle(title, room, 34);
            if (portrait)
            {
                var face = new GameObject("Portrait");
                face.layer = badge.gameObject.layer;
                var faceRect = face.AddComponent<RectTransform>();
                faceRect.SetParent(badge, false);
                faceRect.anchorMin = new Vector2(.06f, .16f);
                faceRect.anchorMax = new Vector2(.40f, .84f);
                faceRect.offsetMin = faceRect.offsetMax = Vector2.zero;
                tabPortrait = face.AddComponent<Image>();
                tabPortrait.preserveAspect = true;
                tabPortrait.raycastTarget = false;
                SyncPortrait();
            }
            // FF IV: the command window closes in around the chosen command and rises into this tab
            if (InterfaceThemes.Active?.Field.Transition == PageTransition.Wipe && motionPanel != null && motionKind == PageTransition.Wipe &&
                Time.frameCount == motionStartFrame)
            {
                wipeTab = true;
                motionFrames = 0f;
                DropVeil();
                tabMotion = badge;
                tabTo = badge.anchoredPosition;
                tabSize = badge.sizeDelta;
                haveRow = false;
                foreach (var (label2, world) in commandRows)
                    if (string.Equals(label2, text, StringComparison.OrdinalIgnoreCase) ||
                        (text.Length >= 4 && label2.StartsWith(text.Substring(0, 4), StringComparison.OrdinalIgnoreCase)))
                    {
                        rowWorld = world;
                        haveRow = true;
                        break;
                    }
                if (tabPortrait != null) tabPortrait.enabled = false;
                TickTransition();
            }
        }

        // FF IV's SNES menu portraits (tools/snes_ff4_portraits.py, one 32x32 cell per SNES class) by the PR's job id:
        // Dark Knight Cecil, Kain, young Rydia, Tellah, Edward, Rosa, Yang, Palom, Porom, Paladin Cecil, Cid, Rydia,
        // Edge, FuSoYa. Golbez has none on the SNES: his tab shows his PR sprite.
        static readonly Dictionary<int, int> Ff4PortraitOfJob = new Dictionary<int, int>
        {
            [6] = 0, [3] = 1, [7] = 2, [8] = 3, [9] = 4, [2] = 5, [11] = 6, [12] = 7, [13] = 8, [1] = 9, [10] = 10, [4] = 11,
            [5] = 12, [14] = 13,
        };
        static Sprite[] ff4Faces;
        static bool ff4FacesFailed;

        static Sprite SnesPortrait(string name)
        {
#if FF4_BUILD
            try
            {
                var owned = Last.Management.UserDataManager.Instance()?.OwnedCharacterList;
                if (owned == null) return null;
                foreach (var o in owned)
                    if (o != null && o.Name == name && Ff4PortraitOfJob.TryGetValue(o.JobId, out int cell)) return Ff4Face(cell);
            }
            catch (Exception e) { PrKit.Kit.Warn($"[interfaces] FF IV portrait: {e.Message}"); }
#endif
            return null;
        }

        static Sprite Ff4Face(int cell)
        {
            if (ff4Faces == null && !ff4FacesFailed)
            {
                ff4FacesFailed = true;
                using (var stream = typeof(ClassicMenuLayout).Assembly.GetManifestResourceStream("BattleOptions.Portraits.ff4_snes_portraits.png"))
                {
                    if (stream == null) return null;
                    var bytes = new MemoryStream();
                    stream.CopyTo(bytes);
                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, name = "FF IV SNES portraits" };
                    if (!ImageConversion.LoadImage(texture, bytes.ToArray())) return null;
                    texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    ff4Faces = new Sprite[texture.width / 32];
                    for (int i = 0; i < ff4Faces.Length; i++)
                    {
                        ff4Faces[i] = Sprite.Create(texture, new UnityEngine.Rect(32 * i, 0, 32, 32), new Vector2(.5f, .5f), 100f);
                        ff4Faces[i].hideFlags = HideFlags.DontUnloadUnusedAsset;
                    }
                }
                ff4FacesFailed = false;
            }
            return ff4Faces != null && cell < ff4Faces.Length ? ff4Faces[cell] : null;
        }

        // FF IV's SNES main menu shows each member's portrait, not a sprite: while a classic interface lays out the
        // roster, its rows' pictures take the SNES faces (Golbez keeps his sprite); RestoreRosterPortraits puts the
        // game's pictures back
        static readonly Dictionary<IntPtr, (Image Image, Sprite Sprite, bool Aspect)> snesRosterFaces = new();

        static void SyncRosterPortraits(Transform roster)
        {
#if FF4_BUILD
            if (roster == null) return;
            foreach (var row in roster.GetComponentsInChildren<StatusWindowContentViewBase>(true))
            {
                Image face = null;
                foreach (var image in row.GetComponentsInChildren<Image>(true))
                    if (image != null && image.name == "chara_image") { face = image; break; }
                if (face == null) continue;
                Sprite portrait = null;
                foreach (var text in row.GetComponentsInChildren<Text>(true))
                    if (text != null && !string.IsNullOrWhiteSpace(text.text) && (portrait = SnesPortrait(text.text.Trim())) != null) break;
                if (portrait == null || face.sprite == portrait) continue;
                if (!snesRosterFaces.ContainsKey(face.Pointer)) snesRosterFaces[face.Pointer] = (face, face.sprite, face.preserveAspect);
                face.sprite = portrait;
                face.preserveAspect = true;
            }
#endif
        }

        static void RestoreRosterPortraits()
        {
            foreach (var (image, sprite, aspect) in snesRosterFaces.Values)
            {
                if (image == null || ff4Faces == null || Array.IndexOf(ff4Faces, image.sprite) < 0) continue;
                image.sprite = sprite;
                image.preserveAspect = aspect;
            }
            snesRosterFaces.Clear();
        }

        static string PageCharacterName()
        {
            if (pagePanel == null) return null;
            foreach (var text in pagePanel.GetComponentsInChildren<Text>(false))
                if (text != null && text.name == "name" && !string.IsNullOrWhiteSpace(text.text))
                {
                    portraitName = text;
                    portraitOf = text.text;
                    return portraitOf.Trim();
                }
            return null;
        }

        // the party roster row's picture of this character (the menu keeps the roster while a page is open)
        static Image RosterFace(string name)
        {
            if (name == null || camp == null) return null;
            var roster = camp.mainManuView?.SubMenuParent?.transform.Find("status_info(Clone)");
            if (roster == null) return null;
            foreach (var row in roster.GetComponentsInChildren<StatusWindowContentViewBase>(true))
            {
                bool match = false;
                foreach (var text in row.GetComponentsInChildren<Text>(true))
                    if (text != null && text.text?.Trim() == name) { match = true; break; }
                if (!match) continue;
                foreach (var image in row.GetComponentsInChildren<Image>(true))
                    if (image != null && image.name == "chara_image" && image.sprite != null) return image;
            }
            return null;
        }

        // another character on the page (L/R): the face changes with the name, not at the next periodic look
        static Text portraitName;
        static string portraitOf;

        static bool PortraitTurned()
        {
            if (tabPortrait == null || portraitName == null || !portraitName.isActiveAndEnabled) return false;
            return portraitName.text != portraitOf;
        }

        // the face beside the page's character name: the SNES menu face where the game has them, else the roster's
        static void SyncPortrait()
        {
            if (tabPortrait == null || pagePanel == null || camp == null) return;
            string name = PageCharacterName();
            if (name == null) return;
            var sprite = SnesPortrait(name) ?? RosterFace(name)?.sprite;
            if (sprite == null) return;
            tabPortrait.sprite = sprite;
            tabPortrait.color = Color.white;
        }
    }
}
