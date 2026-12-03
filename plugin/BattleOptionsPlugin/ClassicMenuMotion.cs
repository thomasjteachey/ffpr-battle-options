using System;
using System.Collections.Generic;
using System.IO;
using Last.UI;
using Serial.Template.UI.KeyInput;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // How each SNES game opens a submenu, measured frame by frame in the original games (build/bo_menu_layouts/anim):
    // FF IV slides the chosen command up into the page's tab while the page's windows wipe down from the top (9 frames),
    // and on its Status page the character's face lifts off the party list and flies into the tab;
    // FF V cuts through black (3 frames); FF VI fades the new page in (about 12 frames). Input is never blocked:
    // the curtain and the fade take no raycasts and the page underneath is already live.
    static partial class ClassicMenuLayout
    {
        static RectTransform motionPanel, curtain, tabMotion;
        static PageTransition motionKind;
        static float motionStart, motionBegin;
        const float MaxHold = 40f; // frames a transition may wait for the page's groups to settle
        static Vector2 tabFrom, tabTo;
        static CanvasGroup motionGroup;
        static float motionAlpha;
        static Image tabPortrait;
        static RectTransform faceFlight;
        static Vector2 faceFrom, faceTo, faceFromSize, faceToSize;
        const float FlightStart = 2f, FlightFrames = 9f;

        const float Frame = 1f / 60f;

        static void StartTransition(RectTransform panel, PageTransition kind)
        {
            EndTransition();
            if (kind == PageTransition.None || panel == null) return;
            motionPanel = panel;
            motionKind = kind;
            motionStart = motionBegin = Time.unscaledTime;
            if (kind == PageTransition.Fade)
            {
                motionGroup = panel.GetComponent<CanvasGroup>();
                if (motionGroup == null) motionGroup = panel.gameObject.AddComponent<CanvasGroup>();
                motionAlpha = motionGroup.alpha;
                motionGroup.alpha = 0f;
            }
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
            // the closed state holds while the page's groups are still settling into their SNES places
            if (arrangePending && (Time.unscaledTime - motionBegin) / Frame < MaxHold) motionStart = Time.unscaledTime;
            float frames = (Time.unscaledTime - motionStart) / Frame;
            var area = motionPanel.rect;
            var full = UnityEngine.Rect.MinMaxRect(area.xMin - pageExtraOf(motionPanel) / 2f, area.yMin, area.xMax + pageExtraOf(motionPanel) / 2f, area.yMax);
            switch (motionKind)
            {
                case PageTransition.Wipe:
                {
                    // the tab travels first (6 frames), then the windows wipe down (9 frames)
                    if (tabMotion != null)
                    {
                        float t = Mathf.Clamp01(frames / 6f);
                        tabMotion.anchoredPosition = Vector2.Lerp(tabFrom, tabTo, t);
                        if (tabPortrait != null) tabPortrait.enabled = faceFlight == null && frames >= 6f;
                    }
                    if (faceFlight != null)
                    {
                        float t = Mathf.Clamp01((frames - FlightStart) / FlightFrames);
                        t = t * t * (3f - 2f * t);
                        faceFlight.anchoredPosition = Vector2.Lerp(faceFrom, faceTo, t);
                        faceFlight.sizeDelta = Vector2.Lerp(faceFromSize, faceToSize, t);
                        if (t >= 1f) EndFlight();
                    }
                    float wipe = Mathf.Clamp01((frames - 4f) / 9f);
                    if (curtain != null)
                    {
                        float line = full.yMax - wipe * full.height;
                        SetCurtain(UnityEngine.Rect.MinMaxRect(full.xMin, full.yMin, full.xMax, line), tabMotion);
                    }
                    if (faceFlight != null) faceFlight.SetAsLastSibling();
                    if (frames >= 16f && faceFlight == null) EndTransition();
                    break;
                }
                case PageTransition.Cut:
                    if (curtain != null) SetCurtain(full, null);
                    if (frames >= 3f) EndTransition();
                    break;
                case PageTransition.Fade:
                    if (motionGroup != null) motionGroup.alpha = Mathf.Clamp01(frames / 12f) * motionAlpha;
                    if (frames >= 12f) EndTransition();
                    break;
            }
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
            if (tabMotion != null) tabMotion.anchoredPosition = tabTo;
            tabMotion = null;
            EndFlight();
            if (tabPortrait != null) tabPortrait.enabled = true;
            motionPanel = null;
        }

        static void EndFlight()
        {
            if (faceFlight != null) { faceFlight.gameObject.SetActive(false); UnityEngine.Object.Destroy(faceFlight.gameObject); }
            faceFlight = null;
            if (tabPortrait != null) tabPortrait.enabled = true;
        }

        // The face flies from where the party list showed it (the chosen row's picture, kept by the menu while the
        // page is open) to the tab's portrait. Without a row to start from it rises from the page's left.
        static void StartFlight(RectTransform panel, RectTransform face, string name)
        {
            EndFlight();
            if (tabPortrait == null || tabPortrait.sprite == null) return;
            var go = new GameObject("Battle Options · portrait flight");
            go.layer = panel.gameObject.layer;
            faceFlight = go.AddComponent<RectTransform>();
            faceFlight.SetParent(panel, false);
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            faceFlight.anchorMin = faceFlight.anchorMax = panel.pivot;
            var image = go.AddComponent<Image>();
            image.sprite = tabPortrait.sprite;
            image.preserveAspect = true;
            image.raycastTarget = false;
            faceTo = Local(panel, face, face.rect.center);
            faceToSize = Local(panel, face, face.rect.max) - Local(panel, face, face.rect.min);
            var row = RosterFace(name);
            if (row != null)
            {
                var r = row.rectTransform;
                faceFrom = Local(panel, r, r.rect.center);
                faceFromSize = Local(panel, r, r.rect.max) - Local(panel, r, r.rect.min);
            }
            else
            {
                var area = panel.rect;
                faceFrom = new Vector2(area.xMin + area.width * .12f, area.center.y);
                faceFromSize = faceToSize * 2f;
            }
            faceFlight.anchoredPosition = faceFrom;
            faceFlight.sizeDelta = faceFromSize;
            faceFlight.SetAsLastSibling();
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
            title.font = RetroMenuFonts.NativeFont(source);
            title.fontSize = 34;
            title.alignment = TextAnchor.MiddleCenter;
            title.horizontalOverflow = HorizontalWrapMode.Wrap;
            title.raycastTarget = false;
            title.color = Color.white;
            title.text = text;
            float room = rect.width * (portrait ? .58f : 1f) - 40f;
            while (title.fontSize > 18 && title.preferredWidth > room) title.fontSize -= 2;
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
            // FF IV: the tab rises from the command list's place on the right, and the face flies into it
            if (InterfaceThemes.Active?.Field.Transition == PageTransition.Wipe && motionPanel != null)
            {
                if (tabPortrait != null)
                {
                    var faceRect = tabPortrait.rectTransform;
                    StartFlight(panel, faceRect, PageCharacterName());
                    tabPortrait.enabled = false;
                }
                tabMotion = badge;
                tabTo = badge.anchoredPosition;
                tabFrom = new Vector2(tabTo.x, tabTo.y - rect.height * 2.5f);
                badge.anchoredPosition = tabFrom;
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

        static string PageCharacterName()
        {
            if (pagePanel == null) return null;
            foreach (var text in pagePanel.GetComponentsInChildren<Text>(false))
                if (text != null && text.name == "name" && !string.IsNullOrWhiteSpace(text.text)) return text.text.Trim();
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
            if (faceFlight != null) faceFlight.GetComponent<Image>().sprite = sprite;
        }
    }
}
