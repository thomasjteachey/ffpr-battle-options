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
        internal static int Mode;
        internal static string Status = "off";
        static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        static SpriteRenderer renderer;
        static Sprite original, replacement;
        static int frames;
        static bool formationHooked, formationReady;
        const float PartySpacing = 0.72f;

        // Stored once when the native formation is built. The game's animator and effects
        // then read the same transforms as the camera, gauges and targeting cursors.
        static readonly List<(BattleSpriteEntity Actor, Vector3 LocalOffset)> layout =
            new List<(BattleSpriteEntity, Vector3)>();

        internal static bool Showing => Mode != Settings.BackgroundOff && renderer != null && replacement != null;

        internal static void Install(HarmonyLib.Harmony harmony)
        {
            formationHooked = Patching.Patch(harmony, Patching.Find(typeof(BattleController), "InitBattleFormation", 0), typeof(SnesBattleBg),
                postfix: nameof(FormationReady));
            if (!GameFeatures.HasSnesArt) return;
            var status = typeof(BattleStatusControl);
            Patching.Patch(harmony, Patching.Find(status, "CreateBattlePlayerData", 4), typeof(SnesBattleBg),
                postfix: nameof(PlayerCreated));
            Patching.Patch(harmony, Patching.Find(status, "CreateBattleEnemyData", 2), typeof(SnesBattleBg),
                postfix: nameof(EnemyCreated));
        }

        public static void FormationReady()
        {
            formationReady = true;
            if (Mode != Settings.BackgroundOff) PrepareBackdrop(SnesArt.BattleArtFolder, "formation setup");
        }

        public static void PlayerCreated(BattleSpriteEntity __0)
        {
            if (Showing) PlaceActor(__0);
        }

        public static void EnemyCreated(BattleSpriteEntity __0)
        {
            if (Showing) PlaceActor(__0);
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

        internal static void Update(string folder)
        {
            if (Mode == Settings.BackgroundOff) { if (replacement != null) Off(); return; }
            if (renderer != null && renderer.sprite == replacement) return;
            if (++frames % 10 != 1) return;
            if (BattlePlugManager.Instance()?.IsBattle() != true)
            {
                formationReady = false;
                if (replacement != null) Off();
                return;
            }
            if (formationHooked && !formationReady) return;
            PrepareBackdrop(folder, "battle update");
        }

        static void PrepareBackdrop(string folder, string when)
        {
            try
            {
                var bg = Object.FindObjectOfType<BattleBackgroundController>();
                var next = bg?.GetSpriteObj()?.GetComponentInChildren<SpriteRenderer>(true);
                if (next == null) { Off(); return; }
                if (next == renderer && next.sprite == replacement) return;
                Off();
                var sprite = next.sprite;
                if (sprite == null || !sprite.name.StartsWith($"BG_FF{(int)Game.Current}_", StringComparison.OrdinalIgnoreCase)) return;
                var name = sprite.name.ToLowerInvariant();
                var file = Path.Combine(folder, "g_" + name + ".png");
                if (!File.Exists(file)) { Status = $"no {Path.GetFileName(file)}"; return; }
                if (!textures.TryGetValue(file, out var tex) || tex == null)
                {
                    tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = Path.GetFileName(file) };
                    if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(file))) throw new InvalidDataException("bad background PNG");
                    tex.filterMode = FilterMode.Point;
                    tex.hideFlags = HideFlags.HideAndDontSave;
                    textures[file] = tex;
                }
                var rect = sprite.rect;
                if (GameFeatures.HasSnesArt && tex.height != 256) throw new InvalidDataException("bad background frame");
                var made = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                    new Vector2(0.5f, sprite.pivot.y / rect.height), sprite.pixelsPerUnit, 0, SpriteMeshType.FullRect);
                made.name = sprite.name;
                made.hideFlags = HideFlags.HideAndDontSave;
                renderer = next;
                original = sprite;
                replacement = made;
                next.sprite = made;
                if (GameFeatures.HasSnesArt) PlaceFormation();
                Status = $"{sprite.name}: {GameFeatures.ArtSystem} picture as supplied ({tex.width}x{tex.height}); {layout.Count} actors placed at {when}";
                Kit.Info($"[{GameFeatures.ArtSystem.ToLowerInvariant()} background] {Status}");
            }
            catch (Exception e) { Status = $"error: {e.Message}"; Kit.Warn($"[{GameFeatures.ArtSystem.ToLowerInvariant()} background] {e}"); Off(); }
        }

        internal static void Off()
        {
            foreach (var (actor, offset) in layout) Translate(actor, -offset);
            layout.Clear();
            if (renderer != null && renderer.sprite == replacement) renderer.sprite = original;
            if (replacement != null) ClearBattleTargets();
            if (replacement != null) Object.Destroy(replacement);
            renderer = null;
            original = replacement = null;
        }

        static void ClearBattleTargets()
        {
            var was = RenderTexture.active;
            int cleared = 0;
            try
            {
                foreach (var camera in Camera.allCameras)
                {
                    if (camera == null || (camera.name != "CameraBattle" && camera.name != "CameraBattlebackGround")) continue;
                    var target = camera.targetTexture;
                    if (target == null || !target.IsCreated()) continue;
                    RenderTexture.active = target;
                    GL.Clear(true, true, Color.clear);
                    cleared++;
                }
            }
            catch (Exception e) { Kit.Warn($"[snes background] cannot clear battle target: {e.Message}"); }
            finally { RenderTexture.active = was; }
            Kit.Info($"[snes background] cleared {cleared} battle targets on mode change");
        }

        internal static string Describe() => $"{GameFeatures.ArtSystem} background: mode {Mode}, {Status}, fighter spacing {(GameFeatures.HasSnesArt ? PartySpacing : 1f):0.00}, " +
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
