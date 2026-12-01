using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using KeyCamp = Last.UI.KeyInput.MainMenuController;

namespace BattleOptions
{
    static class MenuOpenAudit
    {
        static Canvas.WillRenderCanvases observe;
        static int end, frame;
        static bool themed;
        static int native, custom, first;
        static KeyCamp camp;
        static Transform panel;
        static readonly List<string> notes = new();

        internal static string Start()
        {
            end = Time.frameCount + 180;
            frame = -1;
            native = custom = first = 0;
            panel = null;
            camp = null;
            notes.Clear();
            if (observe == null)
            {
                observe = (Action)Observe;
                Canvas.add_willRenderCanvases(observe);
            }
            return $"opening audit armed at frame {Time.frameCount}";
        }

        internal static string Report() =>
            $"opening first {first}; native frames {native}; themed frames {custom}; {string.Join(", ", notes)}";

        static void Observe()
        {
            if (Time.frameCount > end) return;
            if (camp == null) camp = UnityEngine.Object.FindObjectOfType<KeyCamp>();
            var parent = camp?.mainManuView?.SubMenuParent;
            if (parent == null) return;
            if (panel == null) panel = parent.transform.Find("status_info(Clone)/root/window");
            if (panel == null || !panel.gameObject.activeInHierarchy) return;
            var styled = panel.Find("Battle Options · Party roster");
            var image = styled == null ? null : styled.GetComponentInChildren<Image>();
            bool isThemed = Visible(image);
            if (!isThemed && !Visible(panel.Find("window")?.GetComponentInChildren<Image>())) return;
            int now = Time.frameCount;
            if (first == 0) first = now;
            if (frame == now)
            {
                if (isThemed == themed) return;
                if (themed) custom--; else native--;
            }
            if (notes.Count == 0 || isThemed != themed)
                notes.Add($"{now}:{(isThemed ? "theme" : "native")}, open {camp.IsOpne}");
            themed = isThemed;
            frame = now;
            if (isThemed) custom++; else native++;
        }

        static bool Visible(Image image) => image != null && image.isActiveAndEnabled && image.color.a > .01f &&
            !image.canvasRenderer.cull && image.canvasRenderer.GetInheritedAlpha() > .01f;
    }
}
