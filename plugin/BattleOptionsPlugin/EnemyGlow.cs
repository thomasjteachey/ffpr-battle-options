using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Last.Battle;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // Enemy Status Glow: a pulsing outline around an enemy under Haste, Stop or Slow, in the colours the game pulses a
    // party member's sprite outline in for them (the user, 2026-12-11: "match the status glow on player sprites (NOT
    // the atb bar)"). Measured headless on FF VI's party sprites (Last/LastSpriteMaster's _OverrideColor1, every
    // frame): Haste black to pure red, Stop black to magenta, Slow black to white, a linear triangle over 1.5 s on one
    // clock for every fighter; with two of them the outline shows Haste over Stop over Slow. The game does this only for
    // the party (BattleConditionFunction.CheckStartOverrideColorShader), so a monster has no picture for these statuses. Brave New World's own until 0.26.31
    // (BnwPlugin/EnemyAura.cs, made 2026-11-28/29 at the user's asks: "make the enemies glow", "i'd probably rather
    // it be an outline", "it should be more dramatic like the character outlines"); the user, 2026-11-29: "should be
    // a new config for battle options; not specific to BNW".
    //
    // The outline: eight clones of the enemy's sprite object (a new bare MeshRenderer is never drawn; the game's Haste
    // afterimage clones too), just behind it, each a flat silhouette in the status colour (Unity's GUI/Text Shader:
    // the texture's alpha in one colour; the game's sprite shader drew its copies in the sprite's own colours) pushed
    // two of the sprite's own pixels out in one of eight directions, so only a rim shows. Separate objects, so the
    // game's own Slow / Haste / Stop effect, which rewrites the sprite's tint every frame, never touches them. Pulses
    // in and out with the party's outline (gone where the party's goes black, the sprite's own outline). Gone when the status ends or the enemy is KO'd or
    // (FF6) Clear; hidden while the sprite is.
    class EnemyGlow : Feature
    {
        internal static string Now = "";   // test: what's lit now
        internal static int Lit;            // test: enemies outlined now

        const float Period = 1.5f;            // the party outline's pulse: black to full colour and back
        // the party outline's colours, in the order the game picks one when a fighter has more than one
        internal static readonly Color HasteGlow = new Color(1f, 0f, 0f);
        internal static readonly Color StopGlow = new Color(1f, 0f, 1f);
        internal static readonly Color SlowGlow = new Color(1f, 1f, 1f);
        const float Thickness = 2f;           // the outline, in the sprite's own pixels
        // just farther from the camera than the sprite: the battle's sprites share sorting order 0 and draw by depth,
        // so the copies draw after the backdrop and before the sprite (one sorting order lower drew them under it)
        const float Behind = 0.05f;
        const string Alpha = "_Alpha";
        const string CopyName = "BattleOptionsGlow";

        static readonly Vector2[] Dirs =
        {
            new Vector2(1, 0), new Vector2(-1, 0), new Vector2(0, 1), new Vector2(0, -1),
            new Vector2(0.7071f, 0.7071f), new Vector2(-0.7071f, 0.7071f), new Vector2(0.7071f, -0.7071f), new Vector2(-0.7071f, -0.7071f),
        };

        sealed class Copy { internal GameObject Go; internal MeshFilter Filter; internal MeshRenderer Renderer; }
        sealed class Outline
        {
            internal EntityMeshRenderer Mesh;
            internal Material Mat;
            internal readonly List<Copy> Copies = new List<Copy>();
        }
        static readonly Dictionary<int, Outline> lit = new Dictionary<int, Outline>();   // enemy UniqueId -> its outline
        static Shader textShader;
        static bool inBattle, clearBroken;

        public override void Update()
        {
            try
            {
                var bm = BattlePlugManager.Instance();
                bool now = bm != null && bm.IsBattle();
                if (!now)
                {
                    if (inBattle) RemoveAll();   // with the battle's sprites
                    inBattle = false;
                    Lit = 0;
                    return;
                }
                inBattle = true;
                if (!Settings.EnemyGlow.Value)
                {
                    if (lit.Count > 0) RemoveAll();
                    Lit = 0;
                    Now = "";
                    return;
                }
                var ec = bm.EventCommand;
                var enemies = bm.GetEnemyUnits();
                if (ec == null || enemies == null) return;
                float pulse = Mathf.PingPong(Time.unscaledTime * 2f / Period, 1f);   // linear, like the party's
                var conditions = bm.BattleConditionController;
                var seen = new HashSet<int>();
                var names = new List<string>();
                foreach (var e in enemies)
                {
                    if (e == null) continue;
                    int id = e.UniqueId;
                    seen.Add(id);
                    var color = Want(e, conditions);
                    var mesh = color != null ? ec.GetEnemyEntity(id)?.CharacterSR : null;
                    var src = mesh?.MeshRenderer;
                    if (color == null || src == null) { Remove(id); continue; }
                    if (!lit.TryGetValue(id, out var l) || l.Mesh == null || l.Mesh.Pointer != mesh.Pointer)
                    {
                        Remove(id);
                        l = Make(mesh, src);
                        if (l == null) continue;
                        lit[id] = l;
                    }
                    Place(l, src, color.Value, pulse);
                    var c = color.Value;
                    names.Add($"{id}:{(c == StopGlow ? "Stop" : c == SlowGlow ? "Slow" : "Haste")}");
                }
                foreach (var id in new List<int>(lit.Keys))
                    if (!seen.Contains(id)) Remove(id);
                Lit = lit.Count;
                Now = string.Join(" ", names);
            }
            catch (Exception e) { Hooks.WarnOnce("enemy-glow", e); }
        }

        // the colour an enemy's outline is now, or null: alive, not gone, not Clear, under Stop / Slow / Haste
        static Color? Want(BattleUnitData e, BattleConditionController conditions)
        {
            var p = e.BattleUnitDataInfo?.Parameter;
            if (p == null || p.CurrentHP <= 0 || EnemyAtb.Gone(e, conditions)) return null;
            // the gauge's colour says which of the three the enemy has (Stop over Slow over Haste); Haste and Slow
            // never stand together, so only Haste + Stop needs a second look to put Haste first as the party's does
            var tint = EnemyAtb.SafeTint(e);
            if (tint == null || Clear(e)) return null;
            if (tint == EnemyAtb.HasteTint) return HasteGlow;
            if (tint == EnemyAtb.SlowTint) return SlowGlow;
            return EnemyAtb.HasHaste(e) ? HasteGlow : StopGlow;
        }

        // FF6's Clear (ConditionType 604, no name in the enum): the sprite is see-through, the outline would give it away
        static bool Clear(BattleUnitData e)
        {
            if (clearBroken || Game.Current != PrGame.FF6) return false;
            try { return HasClear(e); }
            catch (Exception x)
            {
                clearBroken = true;
                Kit.Info($"[enemy glow] no Clear check ({x.GetType().Name})");
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool HasClear(BattleUnitData e)
        {
#if FF6_BUILD
            var have = e.BattleUnitDataInfo?.GetConfirmedConditionType();
            return have != null && have.Contains((Last.Defaine.ConditionType)604);
#else
            return false;
#endif
        }

        static Outline Make(EntityMeshRenderer mesh, MeshRenderer src)
        {
            var mat = mesh.material;   // the sprite's own instance (its atlas and texture)
            if (mat == null) return null;
            if (textShader == null) textShader = Shader.Find("GUI/Text Shader");
            if (textShader == null)
            {
                Hooks.NoteOnce("enemy-glow-shader", () => "[enemy glow] GUI/Text Shader not found: no outlines");
                return null;
            }
            var l = new Outline { Mesh = mesh, Mat = new Material(textShader) { name = CopyName, renderQueue = mat.renderQueue } };
            foreach (var _ in Dirs)
            {
                // a clone of the sprite's own object, its children (effects) left out
                var go = Object.Instantiate(src.gameObject, src.transform.parent);
                go.name = CopyName;
                for (int k = go.transform.childCount - 1; k >= 0; k--) Object.Destroy(go.transform.GetChild(k).gameObject);
                var f = go.GetComponent<MeshFilter>();
                var r = go.GetComponent<MeshRenderer>();
                if (f == null || r == null) { Object.Destroy(go); continue; }
                r.sharedMaterial = l.Mat;
                r.renderingLayerMask = src.renderingLayerMask;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                l.Copies.Add(new Copy { Go = go, Filter = f, Renderer = r });
            }
            int count = l.Copies.Count;
            Hooks.NoteOnce("enemy-glow", () => $"[enemy glow] outline: {count} copies, sorting {src.sortingLayerName}/{src.sortingOrder}, layer {src.gameObject.layer}");
            return l;
        }

        // each frame: the copies follow the sprite (its mesh, texture, place, shown or not) and pulse
        static void Place(Outline l, MeshRenderer src, Color color, float pulse)
        {
            var srcFilter = src.GetComponent<MeshFilter>();
            var srcMat = l.Mesh.material;
            bool shown = src.enabled && src.gameObject.activeInHierarchy && srcFilter != null && srcFilter.sharedMesh != null;
            float alpha = srcMat != null && srcMat.HasProperty(Alpha) ? srcMat.GetFloat(Alpha) : 1f;
            if (srcMat != null)
            {
                if (l.Mat.mainTexture != srcMat.mainTexture) l.Mat.mainTexture = srcMat.mainTexture;
                l.Mat.mainTextureScale = srcMat.mainTextureScale;
                l.Mat.mainTextureOffset = srcMat.mainTextureOffset;
            }
            l.Mat.color = new Color(color.r, color.g, color.b, pulse * alpha);
            // one of the sprite's pixels in world units, from its texture size and its drawn size
            var sprite = l.Mesh.Sprite;
            var size = src.bounds.size;
            float px = sprite != null && sprite.rect.height > 0 ? size.y / sprite.rect.height : size.y / 64f;
            var pos = src.transform.position;
            for (int i = 0; i < l.Copies.Count; i++)
            {
                var c = l.Copies[i];
                if (c.Go == null) continue;
                if (c.Renderer.enabled != shown) c.Renderer.enabled = shown;
                if (!shown) continue;
                if (c.Filter.sharedMesh != srcFilter.sharedMesh) c.Filter.sharedMesh = srcFilter.sharedMesh;
                if (c.Renderer.sortingLayerID != src.sortingLayerID) c.Renderer.sortingLayerID = src.sortingLayerID;
                if (c.Renderer.sortingOrder != src.sortingOrder) c.Renderer.sortingOrder = src.sortingOrder;
                var d = Dirs[i] * (px * Thickness);
                var ct = c.Go.transform;
                ct.localRotation = src.transform.localRotation;
                ct.localScale = src.transform.localScale;
                ct.position = pos + new Vector3(d.x, d.y, Behind);
            }
        }

        static void RemoveAll()
        {
            foreach (var id in new List<int>(lit.Keys)) Remove(id);
        }

        static void Remove(int id)
        {
            if (!lit.TryGetValue(id, out var l)) return;
            lit.Remove(id);
            try
            {
                foreach (var c in l.Copies)
                    if (c.Go != null) Object.Destroy(c.Go);   // Unity's null: gone with the sprite
                if (l.Mat != null) Object.Destroy(l.Mat);
            }
            catch (Exception e) { Hooks.WarnOnce("enemy-glow.remove", e); }
        }
    }
}
