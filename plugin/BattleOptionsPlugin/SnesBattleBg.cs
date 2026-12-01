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
        static Sprite original, replacement;
        static int frames, activeWidth;
        static bool formationHooked, formationReady;
        const float PartySpacing = 0.72f;

        // Stored once when the native formation is built. The game's animator and effects
        // then read the same transforms as the camera, gauges and targeting cursors.
        static readonly List<(BattleSpriteEntity Actor, Vector3 LocalOffset)> layout =
            new List<(BattleSpriteEntity, Vector3)>();

        internal static bool Showing => Enabled && renderer != null && replacement != null;

        internal static void Install(HarmonyLib.Harmony harmony)
        {
            formationHooked = Patching.Patch(harmony, Patching.Find(typeof(BattleController), "InitBattleFormation", 0), typeof(SnesBattleBg),
                postfix: nameof(FormationReady));
            var status = typeof(BattleStatusControl);
            Patching.Patch(harmony, Patching.Find(status, "CreateBattlePlayerData", 4), typeof(SnesBattleBg),
                postfix: nameof(PlayerCreated));
            Patching.Patch(harmony, Patching.Find(status, "CreateBattleEnemyData", 2), typeof(SnesBattleBg),
                postfix: nameof(EnemyCreated));
        }

        public static void FormationReady()
        {
            formationReady = true;
            if (Enabled) PrepareBackdrop(SnesArt.BattleArtFolder, VisibleStageWidth(), "formation setup");
        }

        public static void PlayerCreated(BattleSpriteEntity battleSpriteEntity)
        {
            if (Showing) PlaceActor(battleSpriteEntity);
        }

        public static void EnemyCreated(BattleSpriteEntity battleEnemyEntity)
        {
            if (Showing) PlaceActor(battleEnemyEntity);
        }

        static void PlaceFormation()
        {
            var battle = BattlePlugManager.Instance();
            var events = battle?.EventCommand;
            if (events == null) return;
            var players = battle.GetPlayerUnits();
            if (players != null)
                foreach (var player in players)
                    if (player?.ownedCharacterData is var character && character != null)
                        PlaceActor(events.GetPlayerEntity(character.Id));
            var enemies = battle.GetEnemyUnits();
            if (enemies != null)
                foreach (var enemy in enemies)
                    if (enemy != null) PlaceActor(events.GetEnemyEntity(enemy.UniqueId));
        }

        static void PlaceActor(BattleSpriteEntity actor)
        {
            if (actor == null) return;
            foreach (var entry in layout)
                if (entry.Actor == actor) return;
            var transform = actor.transform;
            var offset = new Vector3(transform.position.x * (PartySpacing - 1f), 0f, 0f);
            var localOffset = transform.parent == null ? offset : transform.parent.InverseTransformVector(offset);
            layout.Add((actor, localOffset));
            Translate(actor, localOffset);
        }

        // The animator keeps its path in the actor parent's coordinate space. Translate
        // the points already initialized by the game along with the root, preserving zero
        // fields which the game will initialize from that root when an animation starts.
        static void Translate(BattleSpriteEntity actor, Vector3 offset)
        {
            if (actor == null || offset == Vector3.zero) return;
            var transform = actor.transform;
            transform.localPosition += offset;
            var animator = actor.GetAnimator();
            if (animator == null) return;
            if (animator.startPos != Vector3.zero) animator.startPos += offset;
            if (animator.currentPos != Vector3.zero) animator.currentPos += offset;
            if (animator.goalPos != Vector3.zero) animator.goalPos += offset;
#if FF6_BUILD
            if (animator.defaultPos != Vector3.zero) animator.defaultPos += offset;
#endif
            if (animator.protectedPos != Vector3.zero) animator.protectedPos += offset;
            if (animator.basePos != Vector3.zero) animator.basePos += offset;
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
            if (!Enabled) { if (replacement != null) Off(); return; }
            int visibleWidth = VisibleStageWidth();
            if (renderer != null && renderer.sprite == replacement && activeWidth == visibleWidth) return;
            if (++frames % 10 != 1) return;
            if (BattlePlugManager.Instance()?.IsBattle() != true)
            {
                formationReady = false;
                if (replacement != null) Off();
                return;
            }
            if (formationHooked && !formationReady) return;
            PrepareBackdrop(folder, visibleWidth, "battle update");
        }

        static void PrepareBackdrop(string folder, int visibleWidth, string when)
        {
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
                PlaceFormation();
                Status = $"{sprite.name}: SNES picture staged in {tex.width}x{tex.height}, visible width {visibleWidth}; {layout.Count} actors placed at {when}";
                Kit.Info($"[snes background] {Status}");
            }
            catch (Exception e) { Status = $"error: {e.Message}"; Kit.Warn($"[snes background] {e}"); Off(); }
        }

        internal static void Off()
        {
            foreach (var (actor, offset) in layout) Translate(actor, -offset);
            layout.Clear();
            if (renderer != null && renderer.sprite == replacement) renderer.sprite = original;
            if (replacement != null) Object.Destroy(replacement);
            renderer = null;
            activeWidth = 0;
            original = replacement = null;
        }

        internal static string Describe() => $"SNES background: enabled {Enabled}, {Status}, 4:3 stage, fighter spacing {PartySpacing:0.00}, " +
            (Showing ? "shown" : "not shown") + $", native formation actors {layout.Count}";

        internal static string DescribeBodies()
        {
            var parts = new List<string>();
            foreach (var e in Object.FindObjectsOfType<BattleSpriteEntity>())
            {
                var r = e?.CharacterSR?.MeshRenderer;
                if (r == null) continue;
                var a = e.GetAnimator();
                parts.Add($"{e.gameObject.name} root {e.transform.position} local {e.transform.localPosition} parent {e.transform.parent?.name} " +
                          $"base {a?.basePos} start {a?.startPos} current {a?.currentPos} goal {a?.goalPos} " +
                          $"body {r.transform.position} bounds {r.bounds.min}-{r.bounds.max}");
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
                          $"image {cursor.image?.rectTransform?.position} local {cursor.image?.rectTransform?.localPosition} " +
                          $"constraint {constraint?.constraintActive} sources [{string.Join(", ", sources)}]");
                if (parts.Count >= 12) break;
            }
            parts.Add(EnemyInfo.DescribeTargetCursors());
            return string.Join(" | ", parts);
        }
    }
}
