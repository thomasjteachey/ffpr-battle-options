using System;
using System.Collections.Generic;
using System.IO;
using Last.Battle;
using Last.UI;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // The battle prefab holds its SpriteRenderer's sprite directly, so ArtSwap's asset lookup
    // does not reach it. This opt-in renderer replaces that sprite after the battle is created.
    // g_bg_ffX_XX.png is kept separate from party/enemy ArtSwap layers.
    static class SnesBattleBg
    {
        internal static bool Enabled;
        internal static string Status = "off";
        static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        static SpriteRenderer renderer;
        static Camera battleCamera;
        static Sprite original, replacement;
        static int frames, activeWidth;
        const float PartySpacing = 0.72f;
        static Camera.CameraCallback beforeBattle, afterBattle;
        static Canvas.WillRenderCanvases beforeCanvas;
        static readonly List<(Transform Transform, Vector3 Position)> shifted = new List<(Transform, Vector3)>();
        static readonly List<(RectTransform Transform, Vector3 Position)> shiftedCursors = new List<(RectTransform, Vector3)>();
        static int cursorFrame = -1, cursorCount;
        static BattleSpriteEntity[] actors = Array.Empty<BattleSpriteEntity>();
        static Last.UI.Cursor[] cursors = Array.Empty<Last.UI.Cursor>();
        static int actorSearchFrame = -1000, cursorSearchFrame = -1000;
        static int actorSearches, cursorSearches;

        internal static bool Showing => Enabled && renderer != null && renderer.sprite == replacement;

        // BattleSpriteEntity roots move only while CameraBattle renders. UI layout runs earlier,
        // after those transforms have been restored, so overlays need the same display offset.
        internal static Vector3 DisplayOffset(BattleSpriteEntity entity, Camera camera) =>
            Showing && entity != null && entity.CharacterSR?.MeshRenderer != null &&
            camera != null && camera.name == "CameraBattle"
                ? new Vector3(entity.transform.position.x * (PartySpacing - 1f), 0f, 0f)
                : Vector3.zero;

        static void HookCamera()
        {
            if (beforeBattle != null) return;
            beforeBattle = new Action<Camera>(OnPreCull);
            afterBattle = new Action<Camera>(OnPostRender);
            var cull = Camera.onPreCull;
            var post = Camera.onPostRender;
            Camera.onPreCull = cull == null ? beforeBattle : cull + beforeBattle;
            Camera.onPostRender = post == null ? afterBattle : post + afterBattle;
            beforeCanvas = new Action(OnWillRenderCanvases);
            Canvas.add_willRenderCanvases(beforeCanvas);
        }

        static void OnPreCull(Camera camera)
        {
            if (!Showing || camera == null) return;
            if (camera.name != "CameraBattle") return;
            battleCamera = camera;
            RestorePositions();
            // Finding all Unity objects on every camera render is costly on the Steam Deck.
            // Refresh periodically so reinforcements and newly opened cursors still appear.
            if (Time.frameCount - actorSearchFrame >= 30)
            {
                actors = Object.FindObjectsOfType<BattleSpriteEntity>();
                actorSearchFrame = Time.frameCount;
                actorSearches++;
            }
            foreach (var entity in actors)
            {
                if (entity == null || entity.CharacterSR?.MeshRenderer == null) continue;
                var t = entity.transform;
                var p = t.position;
                shifted.Add((t, p));
                t.position = new Vector3(p.x * PartySpacing, p.y, p.z);
            }
        }

        static void OnPostRender(Camera camera)
        {
            if (camera != null && camera.name == "CameraBattle") RestorePositions();
            else if (camera != null) RestoreCursors();
        }

        static void OnWillRenderCanvases()
        {
            if (!Showing) return;
            var ui = BattleUIManager.Instance;
            var camera = ui?.canvas?.rootCanvas?.worldCamera;
            if (camera == null) return;
            RestoreCursors();
            cursorFrame = Time.frameCount;
            cursorCount = 0;
            var target = EnemyInfo.Targeted();
            var targetCursor = EnemyInfo.ActiveSelector?.selectCursor;
            var targetEntity = target == null ? null : BattlePlugManager.Instance()?.EventCommand?.GetEnemyEntity(target.UniqueId);
            float targetDx = 0f;
            if (targetEntity != null && battleCamera != null)
            {
                var p = targetEntity.transform.position;
                float k = battleCamera.targetTexture == null ? 1f : Screen.width / (float)Math.Max(1, battleCamera.pixelWidth);
                targetDx = (battleCamera.WorldToScreenPoint(p + DisplayOffset(targetEntity, battleCamera)).x -
                            battleCamera.WorldToScreenPoint(p).x) * k;
            }
            if (Time.frameCount - cursorSearchFrame >= 30)
            {
                cursors = Object.FindObjectsOfType<Last.UI.Cursor>();
                cursorSearchFrame = Time.frameCount;
                cursorSearches++;
            }
            foreach (var cursor in cursors)
            {
                if (cursor == null || !cursor.gameObject.activeInHierarchy) continue;
                bool actor = cursor.name.StartsWith("battle_", StringComparison.OrdinalIgnoreCase);
                bool enemyTarget = targetDx != 0f && targetCursor != null && cursor.Pointer == targetCursor.Pointer;
                if (!actor && !enemyTarget) continue;
                var rt = cursor.Rect;
                if (rt == null) continue;
                var original = rt.position;
                var screen = camera.WorldToScreenPoint(original);
                if (screen.z <= 0f) continue;
                screen.x = actor ? Screen.width * 0.5f + (screen.x - Screen.width * 0.5f) * PartySpacing
                                 : screen.x + targetDx;
                shiftedCursors.Add((rt, original));
                rt.position = camera.ScreenToWorldPoint(screen);
                cursorCount++;
            }
        }

        static void RestoreCursors()
        {
            foreach (var (rt, p) in shiftedCursors) if (rt != null) rt.position = p;
            shiftedCursors.Clear();
        }

        static void RestorePositions()
        {
            foreach (var (t, p) in shifted) if (t != null) t.position = p;
            shifted.Clear();
        }

        // The PR backdrop compositor reveals more of its texture on ultrawide displays.
        // Trim only the sides of the staged picture; never rescale its pixels or height.
        static int VisibleStageWidth()
        {
            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 1.6f;
            return Mathf.Clamp(Mathf.RoundToInt(288f - 35f * (aspect - 1.6f)), 260, 288);
        }

        internal static void Update(string folder)
        {
            RestorePositions();
            RestoreCursors();
            if (!Enabled) { Off(); return; }
            HookCamera();
            int visibleWidth = VisibleStageWidth();
            if (++frames % 10 != 0 && renderer != null && renderer.sprite == replacement && activeWidth == visibleWidth) return;
            try
            {
                var bg = Object.FindObjectOfType<BattleBackgroundController>();
                var next = bg?.GetSpriteObj()?.GetComponentInChildren<SpriteRenderer>(true);
                if (next == null) { Off(); return; }
                if (next == renderer && next.sprite == replacement && activeWidth == visibleWidth) return;
                Off();
                var sprite = next.sprite;
                if (sprite == null || !sprite.name.StartsWith($"BG_FF{(int)Game.Current}_", StringComparison.OrdinalIgnoreCase)) return;
                var name = sprite.name.ToLowerInvariant();
                var file = Path.Combine(folder, "g_" + name + ".png");
                if (!File.Exists(file)) { Status = $"no {Path.GetFileName(file)}"; return; }
                string key = file + "#" + visibleWidth;
                if (!textures.TryGetValue(key, out var tex) || tex == null)
                {
                    tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = Path.GetFileName(file) };
                    if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(file))) throw new InvalidDataException("bad background PNG");
                    int left = (tex.width - visibleWidth) / 2, right = left + visibleWidth;
                    for (int y = 0; y < tex.height; y++)
                    {
                        for (int x = 112; x < left; x++) tex.SetPixel(x, y, Color.black);
                        for (int x = right; x < 400; x++) tex.SetPixel(x, y, Color.black);
                    }
                    tex.Apply(false, false);
                    tex.filterMode = FilterMode.Point;
                    tex.hideFlags = HideFlags.HideAndDontSave;
                    textures[key] = tex;
                }
                var rect = sprite.rect;
                var pivot = new Vector2(sprite.pivot.x / rect.width, sprite.pivot.y / rect.height);
                var made = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot,
                    sprite.pixelsPerUnit, 0, SpriteMeshType.FullRect);
                made.name = sprite.name;
                made.hideFlags = HideFlags.HideAndDontSave;
                renderer = next;
                activeWidth = visibleWidth;
                original = sprite;
                replacement = made;
                next.sprite = made;
                Status = $"{sprite.name}: SNES picture staged in {tex.width}x{tex.height}, visible width {visibleWidth}";
                Kit.Info($"[snes background] {Status}");
            }
            catch (Exception e) { Status = $"error: {e.Message}"; Kit.Warn($"[snes background] {e}"); Off(); }
        }

        internal static void Off()
        {
            RestorePositions();
            RestoreCursors();
            if (renderer != null && renderer.sprite == replacement) renderer.sprite = original;
            if (replacement != null) Object.Destroy(replacement);
            renderer = null;
            battleCamera = null;
            activeWidth = 0;
            actors = Array.Empty<BattleSpriteEntity>();
            cursors = Array.Empty<Last.UI.Cursor>();
            actorSearchFrame = cursorSearchFrame = -1000;
            actorSearches = cursorSearches = 0;
            original = replacement = null;
        }

        internal static string Describe() => $"SNES background: enabled {Enabled}, {Status}, 4:3 stage, fighter spacing {PartySpacing:0.00}, " +
            (Showing ? "shown" : "not shown") + $", battle cursors shifted {cursorCount} at frame {cursorFrame}, " +
            $"object searches actors {actorSearches}, cursors {cursorSearches}";

        internal static string DescribeBodies()
        {
            var parts = new List<string>();
            foreach (var e in Object.FindObjectsOfType<BattleSpriteEntity>())
            {
                var r = e?.CharacterSR?.MeshRenderer;
                if (r == null) continue;
                parts.Add($"{e.gameObject.name} root {e.transform.position} parent {e.transform.parent?.name} body {r.transform.position} bounds {r.bounds.min}-{r.bounds.max}");
                if (parts.Count >= 12) break;
            }
            return string.Join(" | ", parts);
        }

        internal static string DescribeCursors()
        {
            var parts = new List<string>();
            foreach (var cursor in Object.FindObjectsOfType<Last.UI.Cursor>())
            {
                if (cursor == null || !cursor.gameObject.activeInHierarchy) continue;
                var constraint = cursor.positionConstraint;
                var sources = new List<string>();
                if (constraint != null)
                    for (int i = 0; i < constraint.sourceCount; i++)
                    {
                        var source = constraint.GetSource(i).sourceTransform;
                        sources.Add(source == null ? "null" : $"{source.name} {source.position}");
                    }
                parts.Add($"{cursor.name} rect {cursor.Rect?.position} local {cursor.Rect?.anchoredPosition} " +
                          $"constraint {constraint?.constraintActive} sources [{string.Join(", ", sources)}]");
                if (parts.Count >= 12) break;
            }
            parts.Add(EnemyInfo.DescribeTargetCursors());
            return string.Join(" | ", parts);
        }
    }
}
