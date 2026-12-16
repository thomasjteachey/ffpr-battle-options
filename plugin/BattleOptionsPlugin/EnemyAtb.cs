using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Last.Battle;
using Last.Management;
using Last.UI;
using PrKit;
using UnityEngine;
using UiImage = UnityEngine.UI.Image;
using UiText = UnityEngine.UI.Text;

namespace BattleOptions
{
    // Enemy ATB: each enemy's ATB gauge, under its sprite. The gauge is the game's own number
    // (BattleProgressATB.gaugeStatusDictionary, full at MaxATBGauge); the sprite is the enemy's entity
    // (BattlePlugManager.EventCommand.GetEnemyEntity(UniqueId).CharacterSR.MeshRenderer), projected by
    // the camera that draws it (with HD-2D too). Hidden while the battle is paused or its menus are
    // hidden, and for enemies that are gone (fled, removed, or dead once their death animation starts).
    //
    // Drawn as uGUI Images in the battle UI's own canvas, just before the battle menus
    // (BattleUIManager.keyMenuParent), so every menu window draws over them. Up to 0.2.1 they were
    // IMGUI (OnGUI), which Unity paints after every canvas, so the gauges showed through the menus
    // (the user, 2026-11-20: "the enemy atb gauge doesn't bleed through menus"). The look is
    // unchanged: a light frame, a dark back and the character gauge's own fill (its sprite and
    // colour, CastBars.GaugeImage), a plain yellow until a character's gauge has been seen.
    //
    // Enemy HP (0.3.0): each enemy's HP as a number just above its gauge (where the gauge would be,
    // with Enemy ATB off), in the battle menus' own font. Like the gauge, a KO'd enemy's number keeps
    // its last value until the death animation starts, then goes. Enemy MP (0.4.0): the same, its MP
    // in light blue on the HP's line, after it (or alone); not for an enemy with no MP at all. Both
    // current only, no "/max" (0.4.0).
    // The root here also holds
    // EnemyInfo's panel (weaknesses, steal/drop).
    class EnemyAtb : Feature
    {
        internal static int Shown;               // gauges shown this frame (test)
        internal static int HpShown;             // HP numbers shown this frame (test)
        internal static int MpShown;             // MP numbers shown this frame (test)
        internal static int ImageShown;          // Image labels shown this frame (test)
        internal static string Art = "plain";    // the fill's look (test)
        internal static string Where = "none";   // where the gauges sit in the battle UI (test, log)

        static bool ShowGauge => GameFeatures.HasAtb && Settings.EnemyAtb?.Value == true;

        static bool ShowImage => Game.Current == PrGame.FF6 && Settings.EnemyStatus.Value;

        static readonly List<(int Id, Rect Rect, float Amount, int Hp, int MaxHp, int Mp, int MaxMp, string Image)> none = new();

        // the HP / MP numbers change when the damage popups show, and tick there (EnemyHpTicker.cs)
        public override void Apply(HarmonyLib.Harmony harmony)
        {
            EnemyHpTicker.Apply(harmony);
            BattleLifecycle.Entered += _ => ResetBattle();
            BattleLifecycle.Exited += _ => ResetBattle();
        }

        public override void Update()
        {
            Shown = 0;
            HpShown = 0;
            LivesShown = 0;
            MpShown = 0;
            ImageShown = 0;
            var bm = BattleLifecycle.Current;
            if (bm == null)
            {
                Hide();
                return;
            }
            WatchActions(bm);
            bool marks = ShowGauge || Settings.EnemyHp.Value || Settings.EnemyMp.Value || ShowImage;
            if (!marks && !EnemyInfo.Wanted) { Hide(); return; }
            var ui = BattleUIManager.Instance;
            if (ui == null || Hidden(ui) != null || !Ready(ui)) { Hide(); return; }
            if (!root.activeSelf) root.SetActive(true);
            Place(marks ? Layout(out _) : none);
        }

        static void ResetBattle()
        {
            down.Clear();
            lastAmount.Clear();
            lastHp.Clear();
            lastMp.Clear();
            dyingAt.Clear();
            koAt.Clear();
            EnemyHpTicker.Clear();
            lives.Clear();
            livesAt.Clear();
            hadLives.Clear();
            tints.Clear();
            lastAction = -100f;
        }

        // Why the battle UI isn't showing now (paused, its menus hidden, faded out), or null.
        internal static string Hidden(BattleUIManager ui)
        {
            if (ui == null) return "no battle UI";
            if (ui.IsPause() || ui.isHideMenu) return "battle paused or its menus hidden";
            if (ui.canvasGroup != null && ui.canvasGroup.alpha < 0.05f) return "battle UI faded out";
            if (Decided()) return "battle over";   // the result windows aren't drawn above the gauges
            return null;
        }

        // Won, lost or fled: the game has judged the battle, though monsters an event ends it on may still stand
        static bool Decided()
        {
            try
            {
                var judge = BattlePlugManager.Instance()?.BattleEndJugment;
                return judge != null && judge.GetEndJugment() != BattleEndJugment.ResultType.None;
            }
            catch (Exception e) { Hooks.WarnOnce("EnemyAtb.Decided", e); return false; }
        }

        // Where each enemy's gauge goes this frame (screen rect, top-left origin), how full it is
        // (-1: no gauge known), its HP and MP; why: what hid them all, if nothing is listed.
        internal static List<(int Id, Rect Rect, float Amount, int Hp, int MaxHp, int Mp, int MaxMp, string Image)> Layout(out string why)
        {
            var list = new List<(int, Rect, float, int, int, int, int, string)>();
            why = null;
            var bm = BattlePlugManager.Instance();
            if (bm == null || !bm.IsBattle()) { why = "no battle"; return list; }
            var ui = BattleUIManager.Instance;
            why = Hidden(ui);
            if (why != null) return list;
            var progress = GameFeatures.HasAtb ? bm.BattleProgress?.TryCast<BattleProgressATB>() : null;
            var gauges = progress?.gaugeStatusDictionary;
            var enemies = bm.GetEnemyUnits();
            var events = bm.EventCommand;
            if (enemies == null || events == null) { why = "no enemies"; return list; }
            float max = gauges != null && BattleProgressATB.MaxATBGauge > 0f ? BattleProgressATB.MaxATBGauge : 100f;
            float s = Screen.height / 720f;
            var conditions = bm.BattleConditionController;
            foreach (var enemy in enemies)
            {
                if (enemy == null) continue;
                var p = enemy.BattleUnitDataInfo?.Parameter;
                if (p == null || Gone(enemy, conditions)) continue;
                int id = enemy.UniqueId;
                var entity = events.GetEnemyEntity(id);
                var body = entity?.CharacterSR?.MeshRenderer;
                if (body == null || !body.enabled || !body.gameObject.activeInHierarchy || Invisible(body)) continue;
                int maxHp = 0;
                try { maxHp = p.ConfirmedMaxHp(); } catch (Exception) { }
                int maxMp = 0;
                try { maxMp = p.ConfirmedMaxMp(); } catch (Exception) { }
                float amount;
                int hp, mp;
                string image = null;
                if (KnockedOut(enemy, p.CurrentHP, conditions))
                {
                    // the gauge as it was when the blow landed, until the death animation starts; the
                    // HP holds until the killing popup shows, ticks to 0, and shows 0 while it dies
                    if (!lastHp.ContainsKey(id)) continue;   // never seen alive
                    if (!koAt.ContainsKey(id)) koAt[id] = Time.unscaledTime;
                    bool dying = Dying(id, entity);
                    if (dying)
                    {
                        if (!dyingAt.TryGetValue(id, out var at)) dyingAt[id] = at = Time.unscaledTime;
                        if (Time.unscaledTime - at > DeathLabelSeconds) continue;
                        amount = -1f;   // the gauge goes as the death animation starts (2026-11-20)
                    }
                    else if (!lastAmount.TryGetValue(id, out amount)) amount = -1f;
                    (hp, mp) = EnemyHpTicker.Values(enemy, p.CurrentHP, maxHp, p.CurrentMP, maxMp, dying);
                }
                else
                {
                    down.Remove(id);   // alive (again: revived)
                    dyingAt.Remove(id);
                    koAt.Remove(id);
                    lastHp[id] = p.CurrentHP;
                    lastMp[id] = p.CurrentMP;
                    (hp, mp) = EnemyHpTicker.Values(enemy, p.CurrentHP, maxHp, p.CurrentMP, maxMp, false);
                    if (ShowImage) image = EnemyInfo.ActiveImage(enemy);
                    Lives(enemy, id);
                    if (gauges != null && gauges.ContainsKey(enemy)) amount = lastAmount[id] = Mathf.Clamp01(gauges[enemy] / max);
                    else amount = -1f;
                }
                if (GameFeatures.HasAtb) tints[id] = SafeTint(enemy);
                var cam = CameraFor(body.gameObject.layer);
                if (cam == null) continue;
                var b = body.bounds;
                Vector3 left = cam.WorldToScreenPoint(new Vector3(b.min.x, b.min.y, b.center.z));
                Vector3 right = cam.WorldToScreenPoint(new Vector3(b.max.x, b.min.y, b.center.z));
                if (left.z < 0f) continue;
                float k = cam.targetTexture == null ? 1f : Screen.width / (float)Math.Max(1, cam.pixelWidth);
                float cx = (left.x + right.x) / 2f * k;
                float bottom = left.y * k;
                // CRT Filter: the battle drawn at its own whole-pixel scale (PixelCrt.cs)
                if (cam.targetTexture != null && PixelCrt.BattlePixelToScreen((left.x + right.x) / 2f, left.y, out var sx, out var sy, out var crtScale))
                {
                    cx = sx;
                    bottom = sy;
                    k = crtScale;
                }
                float w = Mathf.Clamp(Mathf.Abs(right.x - left.x) * k * 0.6f, 44f * s, 110f * s);
                float h = Mathf.Max(4f, 7f * s);
                float y = Screen.height - bottom + 3f * s;
                list.Add((id, new Rect(cx - w / 2f, y, w, h), amount, hp, maxHp, mp, maxMp, image));
            }
            if (list.Count == 0) why = "no enemy shown";
            else Separate(list);
            return list;
        }

        // Enemies whose sprites end at about the same height had their gauges and numbers drawn over
        // each other: Number 128 and its blade (the user's Deck screenshot, 2026-11-29: "hp and mp values
        // overlapping on boss"). Each one's footprint (gauge, and its numbers above at their widest: the
        // max's digits, so it doesn't shift as they tick) is kept clear of those placed before it: the
        // biggest sprite's stays where it is, a smaller one moves down below it, or above it when below
        // would reach the menus.
        internal static int Moved;   // gauges moved this frame (test)

        static void Separate(List<(int Id, Rect Rect, float Amount, int Hp, int MaxHp, int Mp, int MaxMp, string Image)> list)
        {
            Moved = 0;
            if (list.Count < 2) return;
            bool hpOn = Settings.EnemyHp.Value, mpOn = Settings.EnemyMp.Value;
            float lineH = Screen.height * 0.03f;            // the numbers' line (LineHeight(0.03f), in screen pixels)
            float charW = lineH * 0.6f;                     // a digit's width, with some room
            float gap = Mathf.Max(2f, 3f * Screen.height / 720f);
            float bottom = Screen.height * 0.74f;          // the menus' top
            var order = new List<int>();
            for (int i = 0; i < list.Count; i++) order.Add(i);
            order.Sort((a, b) => list[b].Rect.width.CompareTo(list[a].Rect.width));
            var placed = new List<Rect>();
            foreach (int i in order)
            {
                var e = list[i];
                if (!ShowGauge && !hpOn && !mpOn && e.Image == null) continue;
                int chars = 0;
                if (hpOn) chars += Digits(Math.Max(e.Hp, e.MaxHp)) + LivesChars(e.Id);
                if (mpOn && (e.MaxMp > 0 || e.Mp > 0)) chars += (chars > 0 ? 2 : 0) + Digits(Math.Max(e.Mp, e.MaxMp));
                if (e.Image != null) chars += (chars > 0 ? 2 : 0) + e.Image.Length;
                float textW = chars * charW, above = chars > 0 ? lineH : 0f;
                Rect Foot(Rect r)
                {
                    float x0 = Mathf.Min(r.xMin, r.center.x - textW / 2f), x1 = Mathf.Max(r.xMax, r.center.x + textW / 2f);
                    return Rect.MinMaxRect(x0 - gap, r.yMin - above - gap, x1 + gap, r.yMax + gap);
                }
                var rect = e.Rect;
                for (int tries = 0; tries < 8; tries++)
                {
                    var foot = Foot(rect);
                    int hit = placed.FindIndex(p => p.Overlaps(foot));
                    if (hit < 0) break;
                    var other = placed[hit];
                    float down = other.yMax - foot.yMin;   // just below the other's footprint
                    float up = foot.yMax - other.yMin;     // just above it
                    rect.y += rect.yMax + down <= bottom ? down : -up;
                }
                if (rect.y != e.Rect.y) { e.Rect = rect; list[i] = e; Moved++; }
                placed.Add(Foot(rect));
            }
        }

        static int Digits(int n) => Math.Max(1, Math.Abs(n).ToString().Length);

        // Each enemy's sprite as Unity draws it: renderer, material, shader properties, transform
        // (test: bo bodies; finding how a formation's hidden monsters are hidden)
        internal static string DescribeBodies()
        {
            var bm = BattlePlugManager.Instance();
            if (bm == null || !bm.IsBattle()) return "no battle";
            var parts = new List<string>();
            foreach (var e in bm.GetEnemyUnits())
            {
                if (e == null) continue;
                var entity = bm.EventCommand?.GetEnemyEntity(e.UniqueId);
                var sr = entity?.CharacterSR;
                var body = sr?.MeshRenderer;
                if (body == null) { parts.Add($"enemy {e.UniqueId} no body"); continue; }
                var s = new System.Text.StringBuilder();
                s.Append($"enemy {e.UniqueId} go {entity.gameObject.activeInHierarchy} renderer {body.enabled} visible {body.isVisible} " +
                         $"forceOff {body.forceRenderingOff} layer {body.gameObject.layer} order {body.sortingOrder} " +
                         $"pos {body.transform.position} scale {body.transform.lossyScale} bounds {body.bounds.size} " +
                         $"sprite {(sr.Sprite != null ? sr.Sprite.name : "null")} mesh {body.GetComponent<MeshFilter>()?.sharedMesh?.vertexCount}");
#if FF6_BUILD
                try { s.Append($" fade {entity.fadeAlpha} {entity.currentFadeStatus}"); } catch (Exception x) { s.Append($" fade {x.GetType().Name}"); }
#endif
                var m = body.sharedMaterial;
                if (m == null) s.Append(" material null");
                else
                {
                    s.Append($" material '{m.name}' shader '{m.shader?.name}' queue {m.renderQueue} keywords [{string.Join(",", m.shaderKeywords)}]");
                    var sh = m.shader;
                    int n = sh != null ? sh.GetPropertyCount() : 0;
                    for (int i = 0; i < n; i++)
                    {
                        string pn = sh.GetPropertyName(i);
                        var t = sh.GetPropertyType(i);
                        if (t == UnityEngine.Rendering.ShaderPropertyType.Color) s.Append($" {pn}={m.GetColor(pn)}");
                        else if (t == UnityEngine.Rendering.ShaderPropertyType.Float || t == UnityEngine.Rendering.ShaderPropertyType.Range) s.Append($" {pn}={m.GetFloat(pn)}");
                    }
                }
                parts.Add(s.ToString());
            }
            return string.Join(" | ", parts);
        }

        // A sprite drawn as nothing though its renderer stays enabled. Formations keep hidden monsters
        // that way: the Opera House's Ultros is four copies (monster party 475), one shown at a time
        // (the user, 2026-11-29: "ultros has 4 hp bars?"). `bo bodies` there: the hidden three are fully
        // dissolved (Last/LastSpriteMaster with IS_DISSOVLE, _IsDissovle 1, _Alpha 0; the shown one
        // _Alpha 1), their tint untouched. BattleSpriteEntity.Hide hides the other way: _TintColorWeight
        // 1 and _TintColor's alpha 0 (decompiled tools/decomp/enemy_hidden). A monster's dissolve-in
        // entrance or death fizzle passes through these too (a gauge from its first visible frame).
        // sharedMaterial: the game's own renderer.material instance once it has set these, so no copy
        // is made here. Mid-fade sprites (alpha above 0) keep theirs.
        static bool Invisible(MeshRenderer body)
        {
            try
            {
                var m = body.sharedMaterial;
                if (m == null) return false;
                if (m.HasProperty(TintWeight) && m.HasProperty(Tint) &&
                    m.GetFloat(TintWeight) > 0.5f && m.GetColor(Tint).a <= 0.01f) return true;
                return m.IsKeywordEnabled(DissolveKeyword) && m.HasProperty(Dissolve) && m.HasProperty(DissolveAlpha) &&
                       m.GetFloat(Dissolve) > 0.5f && m.GetFloat(DissolveAlpha) <= 0.01f;
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("enemy gauge hidden check", e);
                return false;
            }
        }
        const string Tint = "_TintColor", TintWeight = "_TintColorWeight",
                     DissolveKeyword = "IS_DISSOVLE", Dissolve = "_IsDissovle", DissolveAlpha = "_Alpha";

        // Out of the fight though still listed: fled or removed (BattleUtility.IsEscape, IsRemove), or
        // taken out of the battle (withdrawal: one status, SortId 628). The user, 2026-11-18: bars
        // stayed up after a monster fled or died.
        internal static bool Gone(BattleUnitData unit, Last.Battle.BattleConditionController conditions)
        {
            try
            {
                if (unit.IsRemove || BattleUtility.IsEscape(unit)) return true;
                if (conditions == null) return false;
                FindConditionChecks(conditions.GetType());
                return CallCondition(withdrawal, conditions, unit);
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("enemy gauge gone check", e);
                return false;
            }
        }

        // KO'd: no HP, or the game's "combat ineffective" check. Both are set when the blow is worked
        // out, at the start of the action that lands it, long before the monster dies on screen.
        // Not a monster with HP that a battle script made "combat ineffective" on purpose (ConditionType
        // CombatIneffective, 669, condition 81): FF VI's Ifrit and Shiva carry it the whole fight (sc_b_2009:
        // the win check skips them, their scripts end it), so the check said KO'd at full HP and they had
        // no gauge or HP (the user, 2026-11-29, BNW: "why aren't ATB bars and HP numbers showing up for
        // ifrit and shiva").
        static bool KnockedOut(BattleUnitData unit, int hp, Last.Battle.BattleConditionController conditions)
        {
            if (hp <= 0) return true;
            try
            {
                if (conditions == null) return false;
                FindConditionChecks(conditions.GetType());
                return CallCondition(ineffective, conditions, unit) && !ScriptedIneffective(unit);
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("enemy gauge KO check", e);
                return false;
            }
        }

        // CombatIneffective by name (FF IV / V may number it otherwise, or lack it: then nothing is)
        static int scriptedType = int.MinValue;

        static bool ScriptedIneffective(BattleUnitData unit)
        {
            if (scriptedType == int.MinValue)
                scriptedType = Enum.TryParse("CombatIneffective", out Last.Defaine.ConditionType t) ? (int)t : -1;
            if (scriptedType < 0) return false;
            var list = unit?.BattleUnitDataInfo?.Parameter?.CurrentConditionList;
            if (list == null) return false;
            foreach (var c in list)
                if (c != null && c.ConditionType == scriptedType) return true;
            return false;
        }

        // A KO'd enemy's gauge goes when its death animation starts (the fizzle), not when the blow
        // is worked out (the user, 2026-11-20: "removed when the monster starts its dying/fizzle
        // animation, not at the start of the command that killed them"). The game starts it in
        // UnableFightConditionFunction.ExecuteUnableFight: AnimStateController.SetIsDown(true) puts
        // the enemy's animator in DownStart, then Down (tools/decomp/enemy_down). Once seen it stays
        // gone until the enemy lives again. If no death animation has begun a second after the last
        // action ended (a death the game shows another way), it goes then.
        static readonly HashSet<int> down = new HashSet<int>();
        static readonly Dictionary<int, float> lastAmount = new Dictionary<int, float>();
        static readonly Dictionary<int, int> lastHp = new Dictionary<int, int>();
        static readonly Dictionary<int, int> lastMp = new Dictionary<int, int>();
        // a dying enemy's HP number (0) stays this long after its death animation starts, or until its
        // sprite has faded out, whichever is first
        static readonly Dictionary<int, float> dyingAt = new Dictionary<int, float>();
        static readonly Dictionary<int, float> koAt = new Dictionary<int, float>();   // when its KO was first seen
        // A KO with no action playing and no death animation counts as dying only this long after it was seen:
        // Fire Dance KOs its targets up to ~4 s before its action plays and its popups show (PC, 2026-11-29), and
        // the number must wait for them (the user: "the numbers tick down TWICE ... once before the combat number")
        const float KoGraceSeconds = 6f;
        const float DeathLabelSeconds = 1.5f;

        // Stop, Slow and Haste on an enemy's gauge: red, yellow, green, as Brave New World colours the
        // party's bars (the user, 2026-11-28: hasted or slowed enemies gave no clue). The ConditionType
        // names are looked up by name, so a game without one just skips it (FF IV / V / VI share them).
        static readonly Dictionary<int, Color?> tints = new Dictionary<int, Color?>();
        internal static readonly Color StopTint = new Color(213 / 255f, 41 / 255f, 41 / 255f);
        internal static readonly Color SlowTint = new Color(1f, 222 / 255f, 0f);
        internal static readonly Color HasteTint = new Color(41 / 255f, 213 / 255f, 41 / 255f);
        static (Last.Defaine.ConditionType Type, Color Tint)[] tintTypes;
        static bool tintBroken;

        // StatusTint's body names FF6's BattleUnitDataInfo.GetConfirmedConditionType: in a game whose interop
        // lacks it (the same DLL runs in FF IV / V) it fails as it compiles, which only a caller can catch
        internal static Color? SafeTint(BattleUnitData unit)
        {
            if (tintBroken) return null;
            try { return StatusTint(unit); }
            catch (Exception e)
            {
                tintBroken = true;
                Kit.Info($"[enemy atb] no status colours in this game ({e.GetType().Name})");
                return null;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static Color? StatusTint(BattleUnitData unit)
        {
#if !FF6_BUILD
            return null;
#else
            if (tintTypes == null)
            {
                var found = new List<(Last.Defaine.ConditionType, Color)>();
                foreach (var (name, c) in new[] { ("Stop", StopTint), ("Slow", SlowTint), ("Heist", HasteTint) })
                    if (Enum.TryParse(name, out Last.Defaine.ConditionType t)) found.Add((t, c));
                tintTypes = found.ToArray();
                Kit.Info($"[enemy atb] status colours for {found.Count} of 3 statuses (Stop, Slow, Haste)");
            }
            try
            {
                var have = unit?.BattleUnitDataInfo?.GetConfirmedConditionType();
                if (have == null) return null;
                foreach (var (t, c) in tintTypes)
                    if (have.Contains(t)) return c;
            }
            catch (Exception e) { Hooks.WarnOnce("enemy-atb-tint", e); }
            return null;
#endif
        }
        static float lastAction = -100f;

        static bool Dying(int id, BattleSpriteEntity entity)
        {
            if (down.Contains(id)) return true;
            if (InDeathAnimation(entity)) { down.Add(id); return true; }
            return Time.unscaledTime - lastAction > 1f &&
                   (!koAt.TryGetValue(id, out var ko) || Time.unscaledTime - ko > KoGraceSeconds);
        }

        static void WatchActions(BattlePlugManager bm)
        {
            try
            {
                var ex = bm.BattleActExection;
                bool now = ex != null && ex.GetStatingAct();
                if (now) lastAction = Time.unscaledTime;
                EnemyHpTicker.Acting(now);
            }
            catch (Exception e) { Hooks.WarnOnce("enemy gauge action check", e); }
        }

        static bool animatorFailed;

        static bool InDeathAnimation(BattleSpriteEntity entity)
        {
            if (animatorFailed || entity == null) return false;
            try { return AnimatorDown(entity); }
            catch (Exception e)
            {
                animatorFailed = true;
                Hooks.WarnOnce("enemy gauge death animation", e);
                return false;
            }
        }

        // The animator's states by name: the games number them each their own way.
        static bool statesKnown;
        static BattleAnimatorBase.SpriteEntityState downStart, downState;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool AnimatorDown(BattleSpriteEntity entity)
        {
            if (!statesKnown)
            {
                var t = typeof(BattleAnimatorBase.SpriteEntityState);
                downStart = (BattleAnimatorBase.SpriteEntityState)Enum.Parse(t, "DownStart");
                downState = (BattleAnimatorBase.SpriteEntityState)Enum.Parse(t, "Down");
                statesKnown = true;
            }
            var anim = entity.GetAnimator();
            if (anim == null) return false;
            var state = anim.GetState();
            return state == downStart || state == downState;
        }

        // These helpers exist in current FF6 but not in the older FF4/FF5 builds. Resolve them at
        // runtime so the shared checks above still work there without a MissingMethodException.
        // HP, IsRemove, escape state and sprite visibility remain the fallback when neither exists.
        static Type conditionType;
        static MethodInfo ineffective, withdrawal;

        static void FindConditionChecks(Type type)
        {
            if (conditionType == type) return;
            conditionType = type;
            ineffective = Patching.Find(type, "IsCombatIneffectiveCondition", 1);
            withdrawal = Patching.Find(type, "IsWithdrawalCondition", 1);
        }

        static bool CallCondition(MethodInfo method, object target, BattleUnitData unit)
        {
            if (method == null) return false;
            try { return method.Invoke(target, new object[] { unit }) is bool value && value; }
            catch (Exception e)
            {
                Hooks.WarnOnce("enemy gauge " + method.Name, e);
                return false;
            }
        }

        // Each enemy: HP, KO'd, its animator's state, death animation seen, gauge listed; then whether
        // an action is playing and where the gauges sit (test: bo enemies).
        internal static string Describe()
        {
            var bm = BattlePlugManager.Instance();
            if (bm == null || !bm.IsBattle()) return "no battle";
            var listed = new HashSet<int>();
            var shownHp = new Dictionary<int, int>();
            var layout = Layout(out var why);
            foreach (var l in layout) { listed.Add(l.Id); shownHp[l.Id] = l.Hp; }
            var conditions = bm.BattleConditionController;
            var parts = new List<string>();
            foreach (var e in bm.GetEnemyUnits())
            {
                if (e == null) continue;
                var p = e.BattleUnitDataInfo?.Parameter;
                var entity = bm.EventCommand?.GetEnemyEntity(e.UniqueId);
                string anim;
                try { anim = entity?.GetAnimator()?.GetState().ToString() ?? "none"; }
                catch (Exception ex) { anim = ex.GetType().Name; }
                bool ko = p != null && KnockedOut(e, p.CurrentHP, conditions);
                var body = entity?.CharacterSR?.MeshRenderer;
                var conds = new List<string>();
                try
                {
                    var list = p?.CurrentConditionList;
                    if (list != null) foreach (var c in list) if (c != null) conds.Add($"{c.Id}:{c.ConditionType}");
                }
                catch (Exception ex) { conds.Add(ex.GetType().Name); }
                parts.Add($"enemy {e.UniqueId} hp {p?.CurrentHP} ko {ko} gone {Gone(e, conditions)} " +
                          $"hidden {(body == null ? "no body" : Invisible(body).ToString())} anim {anim} " +
                          $"down {down.Contains(e.UniqueId)} gauge {listed.Contains(e.UniqueId)} conds [{string.Join(" ", conds)}] " +
                          $"shown hp {(shownHp.TryGetValue(e.UniqueId, out var sh) ? sh.ToString() : "none")}");
            }
            parts.Add(EnemyHpTicker.Describe());
            parts.Add($"acting {Time.unscaledTime - lastAction < 0.1f} shown {Shown} hp shown {HpShown} mp shown {MpShown} moved {Moved}" + (why != null ? $" ({why})" : "") +
                      $" root {(root != null ? $"{root.activeSelf} [{rootRect.GetSiblingIndex()}]" : "none")} in {Where}");
            return string.Join(" | ", parts);
        }

        static int cameraFrame = -1;
        static Camera[] cameras = Array.Empty<Camera>();

        static Camera CameraFor(int layer)
        {
            if (Time.frameCount != cameraFrame)
            {
                cameraFrame = Time.frameCount;
                cameras = Camera.allCameras;
            }
            Camera best = null;
            foreach (var c in cameras)
            {
                if (c == null || !c.isActiveAndEnabled || (c.cullingMask & (1 << layer)) == 0) continue;
                // the screen's own cameras before ones that draw into a texture, then the one drawn last
                if (best == null || (best.targetTexture != null && c.targetTexture == null) ||
                    ((best.targetTexture == null) == (c.targetTexture == null) && c.depth > best.depth)) best = c;
            }
            return best;
        }

        // ---- the gauges, in the battle UI ----

        static readonly Color Back = new Color(0f, 0f, 0f, 0.6f);
        static readonly Color Edge = new Color(0.86f, 0.89f, 0.97f, 0.85f);
        static readonly Color Fill = new Color(0.97f, 0.9f, 0.45f, 1f);

        sealed class Gauge
        {
            internal GameObject Go;
            internal RectTransform Rect, Edge, Back, Fill, Label;
            internal UiImage FillImage;
            internal UiText LabelText;
            internal string LabelValue;
        }

        static GameObject root;            // full size, just before the menus; holds the gauges
        static RectTransform rootRect;
        internal static RectTransform Root => root != null && root.activeSelf ? rootRect : null;   // shown, for EnemyInfo
        static readonly List<Gauge> pool = new List<Gauge>();

        static void Hide()
        {
            if (root != null && root.activeSelf) root.SetActive(false);   // Unity's null: gone with the battle UI
        }

        // The root's gauges and HP / MP numbers for this frame's list (the root is shown).
        static void Place(List<(int Id, Rect Rect, float Amount, int Hp, int MaxHp, int Mp, int MaxMp, string Image)> list)
        {
            var ui = BattleUIManager.Instance;
            var canvas = ui != null && ui.canvas != null ? ui.canvas.rootCanvas : null;
            var cam = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            TakeArt();
            float s = Screen.height / 720f;
            bool atb = ShowGauge, hpOn = Settings.EnemyHp.Value, mpOn = Settings.EnemyMp.Value;
            float labelH = LineHeight(0.03f);
            int used = 0;
            foreach (var (id, r, amount, hp, _, mp, maxMp, image) in list)
            {
                bool gauge = atb && amount >= 0f;
                bool mpLine = mpOn && (maxMp > 0 || mp > 0);
                bool showLabel = hpOn || mpLine || image != null;
                if (!gauge && !showLabel) continue;
                // the screen rect (top-left origin) in the root's own space (y up)
                if (!Local(new Vector2(r.xMin, Screen.height - r.yMin), cam, out var topLeft) ||
                    !Local(new Vector2(r.xMax, Screen.height - r.yMax), cam, out var bottomRight)) continue;
                float w = bottomRight.x - topLeft.x, h = topLeft.y - bottomRight.y;
                if (w <= 0f || h <= 0f) continue;
                float o = Mathf.Max(1f, Mathf.Round(s)) * w / r.width;   // the frame: a screen pixel or so
                var g = used < pool.Count ? pool[used] : NewGauge();
                used++;
                g.Rect.anchoredPosition = topLeft;
                g.Rect.sizeDelta = new Vector2(w, h);
                g.Edge.offsetMin = new Vector2(-o, -o);
                g.Edge.offsetMax = new Vector2(o, o);
                SetActive(g.Edge, gauge);
                SetActive(g.Back, gauge);
                SetActive(g.Fill, gauge);
                if (gauge)
                {
                    g.Fill.anchorMax = new Vector2(amount, 1f);
                    if (g.FillImage.enabled != amount > 0f) g.FillImage.enabled = amount > 0f;
                    var fill = tints.TryGetValue(id, out var t) && t != null ? t.Value : art != null ? artColor : Fill;
                    if (g.FillImage.color != fill) g.FillImage.color = fill;
                    Shown++;
                }
                SetActive(g.Label, showLabel);
                if (showLabel)
                {
                    // just above the gauge, or where the gauge would be
                    g.Label.anchoredPosition = new Vector2(0f, gauge ? o + labelH * 0.05f : -h);
                    g.Label.sizeDelta = new Vector2(Mathf.Max(w * 2f, labelH * (image != null ? 16f : 8f)), labelH);
                    int size = Mathf.Max(8, Mathf.RoundToInt(labelH * 0.9f));
                    if (g.LabelText.fontSize != size) g.LabelText.fontSize = size;
                    // one line: HP in red, then MP in light blue. Current values only, no "/max"
                    // (the user, 2026-11-29: "i don't want my hp or mp to show the max values anymore
                    // for the enemies", "so then you can put the hp and mp on one row")
                    string text = hpOn ? $"<color={HpColor}>{hp}</color>" + LivesText(id) : null;
                    if (mpLine) text = (text != null ? text + "  " : "") + $"<color={MpColor}>{mp}</color>";
                    if (image != null) text = (text != null ? text + "  " : "") + $"<color=#F2D26B>{image}</color>";
                    if (g.LabelValue != text) g.LabelText.text = g.LabelValue = text;
                    if (hpOn) HpShown++;
                    if (hpOn && lives.ContainsKey(id)) LivesShown++;
                    if (mpLine) MpShown++;
                    if (image != null) ImageShown++;
                }
                if (!g.Go.activeSelf) g.Go.SetActive(true);
            }
            for (int i = used; i < pool.Count; i++)
                if (pool[i].Go.activeSelf) pool[i].Go.SetActive(false);
        }

        const string HpColor = "#FF7A7A";   // red: the HP (the user, 2026-11-29: "make the hp red")
        const string MpColor = "#9CD3FF";   // light blue: the MP
        const string LivesColor = "#FFD86B";   // gold: lives left

        // Lives left (the user, 2026-12-14: "a way to see lives ... when show hp is on (like for example the yeti in
        // bnw)"): a monster whose script brings it back when its HP runs out shows "x2" after its HP, counting the
        // life it is on. The number comes from whichever installed mod runs such scripts (PrKit EnemyLives); with
        // none, nothing shows. Once a monster has shown more than one life it keeps the count, down to "x1".
        static readonly Dictionary<int, int> lives = new Dictionary<int, int>();
        static readonly Dictionary<int, float> livesAt = new Dictionary<int, float>();
        static readonly HashSet<int> hadLives = new HashSet<int>();
        const float LivesSeconds = 0.25f;   // asked again this often (the answer runs its script ahead)
        internal static int LivesShown;      // test: lives counts drawn this frame

        static void Lives(BattleUnitData enemy, int id)
        {
            if (!Settings.EnemyHp.Value) return;
            float now = Time.unscaledTime;
            if (livesAt.TryGetValue(id, out var at) && now - at < LivesSeconds) return;
            livesAt[id] = now;
            int n = EnemyLives.Left(enemy.TryCast<BattleEnemyData>());
            if (n > 1) hadLives.Add(id);
            int was = lives.TryGetValue(id, out int w) ? w : 0;
            if (n > 1 || n == 1 && hadLives.Contains(id)) lives[id] = n;
            else lives.Remove(id);
            int shown = lives.TryGetValue(id, out int cur) ? cur : 0;
            if (TestRun.Running && shown != was)
                Kit.Info($"[enemy hp] unit {id} lives {(shown > 0 ? "x" + shown : "hidden")}");
        }

        static string LivesText(int id) => lives.TryGetValue(id, out int n) ? $"<color={LivesColor}> x{n}</color>" : "";
        static int LivesChars(int id) => lives.TryGetValue(id, out int n) ? 2 + Digits(n) : 0;

        internal static string DescribeLives()
        {
            var parts = new List<string>();
            foreach (var kv in lives) parts.Add($"{kv.Key}:x{kv.Value}");
            return parts.Count == 0 ? "lives: none" : "lives: " + string.Join(" ", parts);
        }

        static void SetActive(Component c, bool on)
        {
            if (c != null && c.gameObject.activeSelf != on) c.gameObject.SetActive(on);
        }

        // A line of text's height in the root's units, as a share of the screen's height.
        internal static float LineHeight(float share) => rootRect != null ? Mathf.Max(8f, rootRect.rect.height * share) : 20f;

        static bool Local(Vector2 screen, Camera cam, out Vector2 local) =>
            RectTransformUtility.ScreenPointToLocalPointInRectangle(rootRect, screen, cam, out local);

        // The root: a full-size child of the battle UI, right before its menus (made again with each
        // new battle UI). Checked each frame: the game may reorder its windows.
        static bool Ready(BattleUIManager ui)
        {
            var menuObject = ui.keyMenuParent;
            var menu = menuObject != null ? menuObject.transform : null;
            Transform parent = menu != null ? menu.parent : null;
            if (parent == null && ui.mainCanvasRect != null) parent = ui.mainCanvasRect;
            if (parent == null && ui.canvas != null) parent = ui.canvas.transform;
            if (parent == null) return false;
            if (root == null || rootRect.parent == null || rootRect.parent.Pointer != parent.Pointer)
            {
                if (root != null) UnityEngine.Object.Destroy(root);
                pool.Clear();
                root = new GameObject("BattleOptions Enemy ATB");
                root.layer = parent.gameObject.layer;
                rootRect = root.AddComponent<RectTransform>();
                rootRect.SetParent(parent, false);
                rootRect.anchorMin = Vector2.zero;
                rootRect.anchorMax = Vector2.one;
                rootRect.pivot = new Vector2(0.5f, 0.5f);
                rootRect.offsetMin = rootRect.offsetMax = Vector2.zero;
                root.AddComponent<UnityEngine.UI.LayoutElement>().ignoreLayout = true;   // a layout group there leaves it be
                placed = false;
            }
            bool beside = menu != null && menu.parent != null && menu.parent.Pointer == parent.Pointer;
            if (beside)
            {
                int at = menu.GetSiblingIndex(), mine = rootRect.GetSiblingIndex();
                if (mine != at - 1) rootRect.SetSiblingIndex(mine < at ? at - 1 : at);
            }
            else if (rootRect.GetSiblingIndex() != 0) rootRect.SetAsFirstSibling();
            if (!placed)
            {
                placed = true;
                var c = ui.canvas != null ? ui.canvas.rootCanvas : null;
                Where = $"{Path(parent)} [{rootRect.GetSiblingIndex()} of {parent.childCount}], " +
                        (beside ? $"before {menu.name} [{menu.GetSiblingIndex()}]" : "first (no menu parent found)") +
                        $", canvas {(c != null ? c.renderMode.ToString() : "none")}";
                Kit.Info($"[enemy atb] gauges in the battle UI: {Where}");
            }
            return true;
        }

        static bool placed;

        static string Path(Transform t)
        {
            var names = new List<string>();
            for (int i = 0; t != null && i < 8; i++, t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }

        static Gauge NewGauge()
        {
            var go = new GameObject("Enemy gauge");
            go.layer = root.layer;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(rootRect, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);   // the root's pivot: its local space
            rt.pivot = new Vector2(0f, 1f);                          // placed by its top left
            var g = new Gauge { Go = go, Rect = rt };
            g.Edge = Part(rt, "Edge", Edge, out _);
            g.Back = Part(rt, "Back", Back, out _);
            g.Fill = Part(rt, "Fill", Fill, out g.FillImage);
            g.Fill.anchorMax = new Vector2(0f, 1f);
            Paint(g.FillImage);
            g.Label = NewText(rt, "HP", TextAnchor.LowerCenter, out g.LabelText);
            g.Label.anchorMin = g.Label.anchorMax = new Vector2(0.5f, 1f);   // above the gauge's top middle
            g.Label.pivot = new Vector2(0.5f, 0f);
            pool.Add(g);
            return g;
        }

        // ---- text, in the battle menus' own font ----

        static Font font;
        static bool fontSought;

        internal static string DescribeFonts()
        {
            var ui = BattleUIManager.Instance;
            if (ui == null) return "no battle UI";
            var parts = new List<string>();
            foreach (var parent in new[] { ui.keyMenuParent, ui.gameObject })
            {
                if (parent == null) continue;
                foreach (var t in parent.GetComponentsInChildren<UiText>(true))
                {
                    if (t == null || !t.gameObject.activeInHierarchy || string.IsNullOrWhiteSpace(t.text)) continue;
                    string value = t.text.Replace("\n", " ");
                    if (value.Length > 22) value = value.Substring(0, 22);
                    parts.Add($"{t.name} '{value}' font {t.font?.name} size {t.fontSize} style {t.fontStyle} " +
                              $"material {t.material?.name} scale {t.transform.lossyScale}");
                    if (parts.Count >= 28) return string.Join(" | ", parts);
                }
                if (parts.Count > 0) break;
            }
            return string.Join(" | ", parts);
        }

        static Font FindFont(BattleUIManager ui)
        {
            if (font != null) return font;
            try
            {
                foreach (var parent in new[] { ui.keyMenuParent, ui.gameObject })
                {
                    if (parent == null) continue;
                    foreach (var t in parent.GetComponentsInChildren<UiText>(true))
                        if (t != null && t.font != null) { font = t.font; break; }
                    if (font != null) break;
                }
                if (font == null) font = Font.CreateDynamicFontFromOSFont("Arial", 32);
            }
            catch (Exception e) { Hooks.WarnOnce("enemy info font", e); }
            if (!fontSought) Kit.Info($"[enemy info] font: {(font != null ? font.name : "none")}");
            fontSought = true;
            return font;
        }

        // White text with a dark outline, the game's look for numbers over the battlefield.
        internal static RectTransform NewText(RectTransform parent, string name, TextAnchor align, out UiText text)
        {
            var go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            text = go.AddComponent<UiText>();
            var ui = BattleUIManager.Instance;
            if (ui != null) text.font = FindFont(ui);
            text.alignment = align;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.supportRichText = true;
            text.raycastTarget = false;
            text.color = Color.white;
            var outline = go.AddComponent<UnityEngine.UI.Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.85f);
            float d = Mathf.Max(1f, Screen.height / 720f);
            outline.effectDistance = new Vector2(d, -d);
            return rt;
        }

        internal static RectTransform Part(RectTransform parent, string name, Color color, out UiImage image)
        {
            var go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            image = go.AddComponent<UiImage>();
            image.color = color;
            image.raycastTarget = false;
            return rt;
        }

        // The fill's look: the first character gauge sprite seen (and its colour), kept. Its sprite
        // can change (a full gauge's), and the enemies' fill shouldn't flicker with it.
        // Only the sprite's middle (0.4.0): the whole one is a capsule with rounded ends
        // (UI_Common_ATBgauge02, 176x16), which looked curved squeezed into the enemy gauge's square
        // frame (the user, 2026-11-29: "the ATB bar is kind of curved despite being in a very rectangle
        // box"). The middle keeps the game's shading with square ends; without one, the plain fill.
        static Sprite art;
        static Color artColor = Fill;
        static bool artTaken, artCut;

        static bool Alive(Sprite s)
        {
            try { return s != null && s.texture != null; }
            catch (Exception) { return false; }
        }

        static void TakeArt()
        {
            if (artTaken)
            {
                if (!artCut || Alive(art)) return;
                artTaken = false;   // the atlas went with a battle UI: cut it again from the next one
                art = null;
                artColor = Fill;
                foreach (var g in pool) Paint(g.FillImage);
            }
            var img = CastBars.GaugeImage;
            var sprite = img != null ? img.sprite : null;
            if (sprite == null) return;
            artTaken = true;
            art = Middle(sprite);
            artCut = art != null;
            artColor = art != null ? img.color : Fill;
            Art = $"{sprite.name} {sprite.rect.width:0}x{sprite.rect.height:0}" +
                  (art != null ? $", middle {art.rect.width:0}x{art.rect.height:0}" : ", plain (no middle)");
            foreach (var g in pool) Paint(g.FillImage);
            Kit.Info($"[enemy atb] gauge fill: {Art}");
        }

        // The sprite's middle columns, a cap's width (half its height) off each end and a pixel more,
        // as a sprite of its own; null if it can't be cut (a tightly packed or too short sprite).
        static Sprite Middle(Sprite sprite)
        {
            try
            {
                var tex = sprite.texture;
                if (tex == null || sprite.packed && sprite.packingMode == SpritePackingMode.Tight) return null;
                var r = sprite.textureRect;
                float cap = Mathf.Ceil(r.height / 2f) + 1f;
                if (r.width < cap * 2f + 4f) return null;
                var mid = new Rect(r.x + cap, r.y, r.width - cap * 2f, r.height);
                var s = Sprite.Create(tex, mid, new Vector2(0.5f, 0.5f), sprite.pixelsPerUnit, 0, SpriteMeshType.FullRect);
                if (s != null) s.name = sprite.name + " (middle)";
                return s;
            }
            catch (Exception e) { Hooks.WarnOnce("enemy atb middle", e); return null; }
        }

        static void Paint(UiImage image)
        {
            image.sprite = art;   // null: the plain fill
            image.type = UiImage.Type.Simple;
            image.preserveAspect = false;
            image.color = art != null ? artColor : Fill;
        }
    }
}
