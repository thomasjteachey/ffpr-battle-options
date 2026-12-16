#if FF6_BUILD
using System;
using System.Collections.Generic;
using Last.Battle;
using Last.Defaine;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // FFVI's BlinkConditionFunction skips enemies. Draw the same flashing sprite copy
    // on their side of the battle without running the player's condition logic on them.
    sealed class EnemyImage : Feature
    {
        const float Slide = 8f;
        const float MaxSlide = 24f;
        const float Behind = 0.01f;
        const float FlashInterval = 4f / 60f;

        sealed class Afterimage
        {
            internal readonly MeshRenderer Source, Renderer;
            internal readonly MeshFilter Filter;
            internal float Elapsed;
            internal bool Visible = true;
            internal int Frame;

            internal Afterimage(MeshRenderer source)
            {
                Source = source;
                var go = new GameObject("Enemy Image") { layer = source.gameObject.layer };
                go.transform.SetParent(source.transform.parent, false);
                Filter = go.AddComponent<MeshFilter>();
                Renderer = go.AddComponent<MeshRenderer>();
                Renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                Renderer.receiveShadows = false;
            }

            internal void Show(MeshFilter source)
            {
                var t = Source.transform;
                var copy = Renderer.transform;
                // Keep roughly half a sprite visible beside larger monsters, as on party sprites.
                float halfWidth = source.sharedMesh.bounds.extents.x * Mathf.Abs(t.localScale.x);
                float offset = Mathf.Clamp(halfWidth, Slide, MaxSlide);
                copy.localPosition = t.localPosition + new Vector3(-offset, 0f, Behind);
                copy.localRotation = t.localRotation;
                copy.localScale = t.localScale;
                Renderer.gameObject.layer = Source.gameObject.layer;
                Renderer.sortingLayerID = Source.sortingLayerID;
                Renderer.sortingOrder = Source.sortingOrder;
                Renderer.renderingLayerMask = Source.renderingLayerMask;
                if (Filter.sharedMesh != source.sharedMesh) Filter.sharedMesh = source.sharedMesh;
                if (Renderer.sharedMaterial != Source.sharedMaterial) Renderer.sharedMaterial = Source.sharedMaterial;
                Elapsed += Time.deltaTime;
                if (Elapsed >= FlashInterval)
                {
                    Elapsed -= FlashInterval;
                    Visible = !Visible;
                }
                Renderer.enabled = Visible;
                Frame = Time.frameCount;
            }
        }

        static readonly Dictionary<int, Afterimage> images = new();
        static readonly List<int> expired = new();

        public override void Update()
        {
            try
            {
                var battle = BattleLifecycle.Current;
                var events = battle?.EventCommand;
                var enemies = Settings.EnemyGlow.Value && events != null ? battle.GetEnemyUnits() : null;
                if (enemies != null)
                    foreach (var enemy in enemies)
                    {
                        if (enemy?.BattleUnitDataInfo?.Parameter?.CurrentHP > 0 &&
                            !EnemyAtb.Gone(enemy, battle.BattleConditionController) && HasImage(enemy))
                            Show(enemy.UniqueId, events.GetEnemyEntity(enemy.UniqueId));
                    }
                foreach (var item in images)
                    if (item.Value.Frame != Time.frameCount) expired.Add(item.Key);
                foreach (int id in expired) Remove(id);
                expired.Clear();
            }
            catch (Exception e) { Hooks.WarnOnce("enemy image", e); }
        }

        static bool HasImage(BattleUnitData enemy)
        {
            var conditions = enemy.BattleUnitDataInfo.Parameter.CurrentConditionList;
            if (conditions == null) return false;
            bool image = false;
            foreach (var condition in conditions)
            {
                if (condition == null) continue;
                if (condition.ConditionType == (int)ConditionType.Vanish) return false;
                if (condition.ConditionType == (int)ConditionType.Blink) image = true;
            }
            return image;
        }

        static void Show(int id, BattleSpriteEntity entity)
        {
            var renderer = entity?.CharacterSR?.MeshRenderer;
            if (renderer == null || !renderer.enabled || renderer.forceRenderingOff ||
                !renderer.gameObject.activeInHierarchy || EnemyAtb.Invisible(renderer)) return;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || renderer.sharedMaterial == null) return;
            if (!images.TryGetValue(id, out var copy) || copy.Renderer == null || copy.Source != renderer)
            {
                if (copy != null) Remove(id);
                images[id] = copy = new Afterimage(renderer);
            }
            copy.Show(filter);
        }

        static void Remove(int id)
        {
            var renderer = images[id].Renderer;
            if (renderer != null) Object.Destroy(renderer.gameObject);
            images.Remove(id);
        }

        internal static string Describe()
        {
            var copies = new List<string>();
            foreach (var (id, copy) in images)
                if (copy.Renderer != null)
                    copies.Add($"{id} {(copy.Renderer.enabled ? "visible" : "hidden")}");
            return $"enemy afterimages {copies.Count}: {string.Join(", ", copies)}";
        }
    }
}
#endif
