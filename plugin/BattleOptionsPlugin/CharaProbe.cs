using System;
using System.Collections.Generic;
using System.Text;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // Test runs: what draws a walking field character, frame by frame. A field character is two SpriteRenderers,
    // VisualInstanceBody and VisualInstanceHead (shader Last/Sprites/FieldCharaEntityShader splits them). The user
    // (2026-12-03, Deck): walking down, Mog's lower half disappears. `bo chara N` logs the next N frames of every
    // party member's walk: the frame the game picked, the one the SNES walk cycle shows, each renderer's sprite and
    // the shader values that changed; `bo chara` prints the log.
    static class CharaProbe
    {
        internal static int Frames;
        static int frame = -1;
        static readonly StringBuilder log = new StringBuilder();
        static readonly Dictionary<IntPtr, string> lastProps = new Dictionary<IntPtr, string>();

        internal static string Start(int n)
        {
            Frames = n;
            log.Clear();
            lastProps.Clear();
            return $"chara: logging {n} frames";
        }

        // Test runs: every visible party-sheet sprite, where it sits and what its shader is given (the CRT Filter's
        // world map: the leader's rows doubled at the top and bottom), plus the cameras drawing into textures.
        internal static string WorldSprites()
        {
            var sb = new StringBuilder("wmsprite:");
            foreach (var cam in Camera.allCameras)
            {
                if (cam == null) continue;
                var t = cam.targetTexture;
                sb.Append($"\n cam {cam.name} -> {(t == null ? "screen" : $"{t.name} {t.width}x{t.height}")} ortho {cam.orthographic} size {cam.orthographicSize:0.####} fov {cam.fieldOfView:0.###}" +
                          $" pos {cam.transform.position} rot {cam.transform.eulerAngles} pixels {cam.pixelWidth}x{cam.pixelHeight}");
            }
            Camera bird = null;
            foreach (var cam in Camera.allCameras)
                if (cam != null && cam.targetTexture != null && cam.name == "CameraBirdView") bird = cam;
            foreach (var r in Object.FindObjectsOfType<SpriteRenderer>())
            {
                if (r == null || r.sprite == null || r.sprite.texture == null || !r.isVisible) continue;
                if (bird == null ? !r.sprite.texture.name.StartsWith("f_mo_", StringComparison.Ordinal) : (bird.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                if (bird != null)
                {
                    var c = bird.WorldToViewportPoint(r.bounds.center);
                    if (c.z <= 0 || c.x < 0.3f || c.x > 0.7f || c.y < 0.2f || c.y > 0.8f) continue;   // near the middle: the party
                }
                var tr = r.transform;
                var b = r.bounds;
                sb.Append($"\n {r.gameObject.name} ({(tr.parent == null ? "-" : tr.parent.name)}) layer {r.gameObject.layer} {SpriteText(r.sprite)} ppu {r.sprite.pixelsPerUnit:0.###}" +
                          $" pos {tr.position.x:0.####},{tr.position.y:0.####},{tr.position.z:0.####} scale {tr.lossyScale.x:0.####},{tr.lossyScale.y:0.####},{tr.lossyScale.z:0.####}" +
                          $" rot {tr.eulerAngles} bounds {b.min} - {b.max} shader {r.sharedMaterial?.shader?.name}{Props(r)}");
                foreach (var cam in Camera.allCameras)
                {
                    if (cam == null || cam.targetTexture == null || (cam.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                    var sbnd = r.sprite.bounds;
                    Vector3 lo = cam.WorldToScreenPoint(tr.TransformPoint(sbnd.min)), hi = cam.WorldToScreenPoint(tr.TransformPoint(sbnd.max));
                    sb.Append($"\n   on {cam.name}: ({lo.x:0.##},{lo.y:0.##}) - ({hi.x:0.##},{hi.y:0.##}), {Math.Abs(hi.x - lo.x) / Math.Max(1f, r.sprite.textureRect.width):0.####} x " +
                              $"{Math.Abs(hi.y - lo.y) / Math.Max(1f, r.sprite.textureRect.height):0.####} px a sprite pixel");
                }
            }
            return sb.ToString();
        }

        internal static string Dump() => log.Length == 0 ? "chara: nothing logged" : "chara:" + log.ToString();

        static string SpriteText(Sprite s)
        {
            if (s == null) return "none";
            var r = s.textureRect;
            return $"{s.name} tex {(s.texture == null ? "-" : s.texture.name)} rect {r.x:0},{r.y:0} {r.width:0}x{r.height:0} pivot {s.pivot.x:0.#},{s.pivot.y:0.#}";
        }

        static string Props(Renderer r)
        {
            var sb = new StringBuilder();
            try
            {
                var m = r.sharedMaterial;
                var sh = m == null ? null : m.shader;
                if (sh == null) return "no shader";
                var block = new MaterialPropertyBlock();
                r.GetPropertyBlock(block);
                int n = sh.GetPropertyCount();
                for (int i = 0; i < n; i++)
                {
                    string name = sh.GetPropertyName(i);
                    var type = sh.GetPropertyType(i);
                    string v;
                    if (type == UnityEngine.Rendering.ShaderPropertyType.Float || type == UnityEngine.Rendering.ShaderPropertyType.Range)
                        v = $"{m.GetFloat(name):0.####}/{block.GetFloat(name):0.####}";
                    else if (type == UnityEngine.Rendering.ShaderPropertyType.Vector)
                    {
                        Vector4 a = m.GetVector(name), b = block.GetVector(name);
                        v = $"({a.x:0.####},{a.y:0.####},{a.z:0.####},{a.w:0.####})/({b.x:0.####},{b.y:0.####},{b.z:0.####},{b.w:0.####})";
                    }
                    else if (type == UnityEngine.Rendering.ShaderPropertyType.Color)
                    {
                        Color a = m.GetColor(name), b = block.GetColor(name);
                        v = $"({a.r:0.##},{a.g:0.##},{a.b:0.##},{a.a:0.##})/({b.r:0.##},{b.g:0.##},{b.b:0.##},{b.a:0.##})";
                    }
                    else
                    {
                        var t = m.GetTexture(name);
                        v = t == null ? "-" : t.name;
                    }
                    sb.Append($" {name}={v}");
                }
            }
            catch (Exception e) { sb.Append($" props: {e.GetType().Name} {e.Message}"); }
            return sb.ToString();
        }

        // after the walk cycle's own pick: picked = the frame the game had chosen, before the cycle changed it
        internal static void Note(SpriteAnimLastFieldEntity e, string key, float t, Sprite picked)
        {
            try
            {
                var main = e.SpriteRenderer;
                if (main == null || main.sprite == null || main.sprite.texture == null) return;
                if (!main.sprite.texture.name.StartsWith("f_mo_ff6_p", StringComparison.Ordinal)) return;   // party sheets
                if (Time.frameCount != frame)
                {
                    frame = Time.frameCount;
                    if (--Frames < 0) return;
                }
                var parent = main.transform.parent;
                log.Append($"\n f{frame} {main.sprite.texture.name} {key} t {t:0.###} game {(picked == null ? "-" : picked.name)} -> {main.sprite.name} (cycle sets {main.gameObject.name})");
                if (parent == null) return;
                foreach (var r in parent.GetComponentsInChildren<SpriteRenderer>(true))
                {
                    if (r == null) continue;
                    string props = Props(r);
                    lastProps.TryGetValue(r.Pointer, out var before);
                    lastProps[r.Pointer] = props;
                    log.Append($"\n   {r.gameObject.name} on {r.enabled && r.gameObject.activeInHierarchy} {SpriteText(r.sprite)} flip {r.flipX}" +
                               $" color a {r.color.a:0.##}{(props == before ? " props same" : " props" + props)}");
                }
            }
            catch (Exception ex) { Hooks.WarnOnce("chara probe", ex); }
        }
    }
}
