using System;
using System.Collections.Generic;
using Last.Battle;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // Enemy Status Glow: a pulsing outline around an enemy under Haste, Stop, Slow, Protect, Shell or Reflect, in the
    // colours the game pulses a party member's sprite outline in for them (the user, 2026-12-11: "match the status glow
    // on player sprites (NOT the atb bar)", then "also add the rest of the party glows (like protect/shell/etc)" and
    // "ensure this is compatible with ff4 and ff5 as well"). The game does this only for the party
    // (BattleConditionFunction.CheckStartOverrideColorShader: Last/LastSpriteMaster's _OverrideColor1 over the sprite's
    // dark outline), so a monster has no picture for these statuses. Measured headless on the party sprites every frame
    // (`bo cond`, `bo outlines`): black to the colour and back, a linear triangle over 1.5 s on one clock for every
    // fighter; only these six statuses (the ef_ff0_stat* effects of condition.csv) touch the outline (Regen, Float,
    // Image, Reraise, Berserk, Poison and the rest leave it alone); with two, one colour holds (no cycling) and the order
    // is Glows' below. Measured in FF VI and FF IV (the same colours; FF IV has no Reflect glow); FF V from its decompile
    // (the same effect calls) and condition.csv (the same ef_ff0_* effects), as no FF V battle was reached headless
    // (`bo battle` stays in PreeMptiveMes in FF IV / V). The statuses come from the unit's running status functions
    // (BattleUnitDataInfo.BattleConditionFunction), the same in FF IV, V and VI. Brave New World's own until 0.26.31
    // (BnwPlugin/EnemyAura.cs, made 2026-11-28/29 at the user's asks: "make the enemies glow", "i'd probably rather
    // it be an outline", "it should be more dramatic like the character outlines"); the user, 2026-11-29: "should be
    // a new config for battle options; not specific to BNW".
    //
    // The outline: eight clones of the enemy's sprite object (a new bare MeshRenderer is never drawn; the game's Haste
    // afterimage clones too), just behind it, each a flat silhouette in the status colour (Unity's GUI/Text Shader:
    // the texture's alpha in one colour; the game's sprite shader drew its copies in the sprite's own colours) pushed
    // two of the sprite's own pixels out in one of eight directions, so only a rim shows. Separate objects, so the
    // game's own status effects, which rewrite the sprite's tint, never touch them. Pulses in and out with the party's
    // outline (gone where the party's goes black, the sprite's own outline). Gone when the status ends or the enemy is
    // KO'd or Clear (Vanish); hidden while the sprite is.
    class EnemyGlow : Feature
    {
        internal static string Now = "";   // test: what's lit now
        internal static int Lit;            // test: enemies outlined now

        const float Period = 1.5f;            // the party outline's pulse: black to full colour and back
        // the party outline's colours, first the one the game shows when a fighter has more than one (FF VI: Haste
        // over Stop, Protect and Stop; Stop over Shell; Slow over Reflect; Protect over Shell over Reflect; Slow + Stop
        // showed either, Stop is put first)
        static readonly (string Status, Color Color)[] Glows =
        {
            ("Heist", new Color(1f, 0f, 0f)),          // Haste: red
            ("Stop", new Color(1f, 0f, 1f)),           // magenta
            ("Slow", new Color(1f, 1f, 1f)),           // white
            ("Proteus", new Color(1f, 1f, 0f)),        // Protect: yellow
            ("Shell", new Color(0.35f, 1f, 0.35f)),    // green
            ("Reflex", new Color(0f, 0f, 1f)),         // Reflect: blue
        };
        static (Last.Defaine.ConditionType Type, string Status, Color Color)[] glows;
        static Last.Defaine.ConditionType clear;
        static bool hasClear;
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
        static bool inBattle;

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
                SampleOutlines(bm);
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
                    var want = Want(e, conditions);
                    var mesh = want != null ? ec.GetEnemyEntity(id)?.CharacterSR : null;
                    var src = mesh?.MeshRenderer;
                    if (want == null || src == null) { Remove(id); continue; }
                    if (!lit.TryGetValue(id, out var l) || l.Mesh == null || l.Mesh.Pointer != mesh.Pointer)
                    {
                        Remove(id);
                        l = Make(mesh, src);
                        if (l == null) continue;
                        lit[id] = l;
                    }
                    Place(l, src, want.Value.Color, pulse);
                    names.Add($"{id}:{want.Value.Status}");
                }
                foreach (var id in new List<int>(lit.Keys))
                    if (!seen.Contains(id)) Remove(id);
                Lit = lit.Count;
                Now = string.Join(" ", names);
            }
            catch (Exception e) { Hooks.WarnOnce("enemy-glow", e); }
        }

        // the status an enemy's outline shows now and its colour, or null: alive, not gone, not Clear
        static (string Status, Color Color)? Want(BattleUnitData e, BattleConditionController conditions)
        {
            var p = e.BattleUnitDataInfo?.Parameter;
            if (p == null || p.CurrentHP <= 0 || EnemyAtb.Gone(e, conditions)) return null;
            var fs = e.BattleUnitDataInfo.BattleConditionFunction;
            if (fs == null || fs.Count == 0) return null;
            if (glows == null)
            {
                var found = new List<(Last.Defaine.ConditionType, string, Color)>();
                foreach (var (name, c) in Glows)
                {
                    // FF IV's Reflect starts no effect (ReflexConditionFunction.Start is empty there; FF V's own
                    // ReflexConditionFunctionFF5 and FF VI's do), so its party never glows blue: neither do its enemies
                    if (name == "Reflex" && Game.Current == PrGame.FF4) continue;
                    if (Enum.TryParse(name, out Last.Defaine.ConditionType t)) found.Add((t, name, c));
                }
                glows = found.ToArray();
                hasClear = Enum.TryParse("Vanish", out clear);
                Kit.Info($"[enemy glow] {glows.Length} of {Glows.Length} statuses in this game");
            }
            var have = new HashSet<int>();
            foreach (var f in fs)
                if (f != null) have.Add((int)f.ConditionType);
            if (hasClear && have.Contains((int)clear)) return null;   // see-through: the outline would give it away
            foreach (var (t, name, c) in glows)
                if (have.Contains((int)t)) return (name, c);
            return null;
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

        // test: bo cond <p0..|e0..> +<ConditionType>|-<ConditionType> (name or number): the game's own add/remove,
        // the same in FF IV / V / VI (BattleConditionController.InterruptAddCondition)
        internal static string TestCond(string who, string change)
        {
            var bm = BattlePlugManager.Instance();
            if (bm == null || !bm.IsBattle()) return "no battle";
            var unit = TestUnit(bm, who);
            if (unit == null || change.Length < 2 || (change[0] != '+' && change[0] != '-')) return "error: bo cond <p0|e0> +<status>|-<status>";
            string name = change.Substring(1);
            if (!Enum.TryParse(name, true, out Last.Defaine.ConditionType type)) return $"error: no status '{name}'";
            var cc = bm.BattleConditionController;
            if (cc == null) return "error: no condition controller";
            if (change[0] == '+') cc.InterruptAddCondition(unit, type);
            else cc.InterruptRemoveCondition(unit, type);
            return $"{who} [{string.Join(" ", Statuses(unit))}]";
        }

        static BattleUnitData TestUnit(BattlePlugManager bm, string who)
        {
            if (who.Length < 2 || !int.TryParse(who.Substring(1), out int i)) return null;
            if (who[0] == 'p') { var p = bm.GetPlayerUnits(); return p != null && i < p.Length ? p[i] : null; }
            if (who[0] == 'e') { var e = bm.GetEnemyUnits(); return e != null && i < e.Count ? e[i] : null; }
            return null;
        }

        static List<string> Statuses(BattleUnitData unit)
        {
            var names = new List<string>();
            var fs = unit?.BattleUnitDataInfo?.BattleConditionFunction;
            if (fs != null)
                foreach (var f in fs)
                    if (f != null) names.Add(f.ConditionType.ToString());
            return names;
        }

        // test: bo outlines [start]: every frame from `start`, the party sprites' outline colour (Last/LastSpriteMaster's
        // _OverrideColor1 while _Override1 is on) and the enemy glows: how the game colours its party, to match
        static readonly System.Text.StringBuilder outlineLog = new System.Text.StringBuilder();
        static float outlineStart = -1f;
        internal static string Outlines(bool start)
        {
            if (start)
            {
                outlineLog.Clear();
                outlineStart = Time.unscaledTime;
                var bm = BattlePlugManager.Instance();
                if (bm == null || !bm.IsBattle()) return "no battle";
                var who = new List<string>();
                int k = 0;
                foreach (var p in bm.GetPlayerUnits()) who.Add($"p{k++} [{string.Join(" ", Statuses(p))}]");
                return "sampling " + string.Join(" ", who);
            }
            outlineStart = -1f;
            return outlineLog.ToString();
        }

        static void SampleOutlines(BattlePlugManager bm)
        {
            if (outlineStart < 0f || outlineLog.Length > 60000) return;
            outlineLog.Append($"t{Time.unscaledTime - outlineStart:0.000}");
            foreach (var p in bm.GetPlayerUnits())
            {
                var m = p?.BattleUnitDataInfo?.BattleSpriteEntity?.CharacterSR?.MeshRenderer?.sharedMaterial;
                if (m == null || !m.HasProperty("_OverrideColor1") || !m.HasProperty("_Override1")) { outlineLog.Append(" -"); continue; }
                var c = m.GetColor("_OverrideColor1");
                outlineLog.Append(m.GetFloat("_Override1") > 0.5f ? $" {c.r:0.00},{c.g:0.00},{c.b:0.00}" : " off");
            }
            outlineLog.Append($" | {Now};");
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
