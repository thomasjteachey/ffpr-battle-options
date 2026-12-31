using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HarmonyLib;
using Last.Battle;
using Last.Data.Master;
using Last.Systems;
using PrKit;
using UnityEngine;
using AbilityType = Last.Defaine.Master.AbilityType;

namespace BattleOptions
{
    sealed partial class CombatLog
    {
        const int Capacity = 4096;
        enum Kind { Battle, Action, Detail, Heal, Status, Miss, Message }
        readonly record struct Entry(string Plain, string Styled);
        static readonly List<Entry> entries = new List<Entry>();
        static readonly Regex markup = new Regex("<[^>]*>");
        static readonly Dictionary<IntPtr, string> names = new();
        static readonly Dictionary<IntPtr, UnitState> units = new();
        static readonly Dictionary<string, int> enemyCounts = new();
        static readonly Dictionary<IntPtr, string> jumps = new();
        static readonly HashSet<int> currentConditions = new();
        static readonly List<int> endedConditions = new();
        static BattleActData recentAction;
        static bool recentStarted;
        static float battleStart;
        static int lastMessageFrame = -1;
        static string lastMessage;
        internal static bool Available { get; private set; }
        static bool CaptureEnabled => Settings.CombatLog?.Value == true;

        sealed class UnitState
        {
            public bool Defeated;
            public readonly Dictionary<int, string> Conditions = new();
        }

        public override void Apply(Harmony harmony)
        {
            MenuKeys.ApplyModal(harmony, () => open);
            ApplyCommand(harmony);
            bool messages = false;
            var signature = new[] { typeof(string), typeof(bool) };
            foreach (var path in new[] { "Last.UI.KeyInput.", "Last.UI.Touch." })
            {
                var controller = AccessTools.TypeByName(path + "BattleCommandMessageController");
                if (controller == null) continue;
                foreach (var name in new[] { "SetMessage", "SetCommandMessage", "SetSystemMessage" })
                {
                    var method = controller.GetMethod(name, signature);
                    if (method != null)
                        messages |= Hooks.Patch(harmony, method, typeof(CombatLog), postfix: nameof(Message_Postfix));
                }
            }
            bool actions = BattleActionEvents.Observe(harmony, ActionStarted, OnMpSpent);
            Available = DamagePopups.Observe(harmony, OnDamage).Success || actions || messages;
            BattleLifecycle.Entered += _ =>
            {
                Reset();
                if (CaptureEnabled) Append("Battle begins", Kind.Battle);
            };
            BattleLifecycle.FormationReady += FormationReady;
            BattleLifecycle.Exited += outcome =>
            {
                if (entries.Count != 0)
                {
                    var result = outcome switch
                    {
                        BattleEndJugment.ResultType.Win => "Victory",
                        BattleEndJugment.ResultType.Lose => "Defeat",
                        BattleEndJugment.ResultType.Escape => "Escaped",
                        _ => "Battle ended"
                    };
                    Append(result, Kind.Battle);
                }
                Close();
            };
            Settings.CombatLog.SettingChanged += (_, __) => Reset();
        }

        static void Reset()
        {
            Close();
            firstEntry += entries.Count + 1;
            entries.Clear();
            names.Clear();
            units.Clear();
            enemyCounts.Clear();
            jumps.Clear();
            recentAction = null;
            recentStarted = false;
            battleStart = Time.time;
            revision++;
            lastMessageFrame = -1;
        }

        static void Append(string text, Kind kind, string styled = null, bool nested = false)
        {
            if (entries.Count == Capacity)
            {
                entries.RemoveRange(0, Capacity / 4);
                firstEntry += Capacity / 4;
            }
            int elapsed = Math.Max(0, (int)(Time.time - battleStart));
            string time = $"{elapsed / 60}:{elapsed % 60:00}";
            string content = styled ?? text;
            bool header = !nested;
            string color = kind switch
            {
                Kind.Action => "#FFE399",
                Kind.Battle => "#A8D8FF",
                Kind.Heal => "#A8F0AD",
                Kind.Status => "#E1BFFF",
                Kind.Miss => "#FFB8AB",
                Kind.Message => "#D6D9E6",
                _ => "#FFFFFF",
            };
            string line = header
                ? $"<color=#BCBDD1>{time}</color>  <color={color}>{content}</color>"
                : $"    <color={color}>{content}</color>";
            entries.Add(new Entry(header ? $"{time} {text}" : text, line));
            revision++;
        }

        static string Plain(string text) => string.IsNullOrWhiteSpace(text)
            ? "" : markup.Replace(text, "").Replace('\r', ' ').Replace('\n', ' ').Replace("<", "‹").Replace(">", "›").Trim();

        static string TextOf(string key) => string.IsNullOrEmpty(key) ? "" : Plain(GameText.Get(key));

        public static void Message_Postfix(string __0)
        {
            if (!CaptureEnabled || BattleLifecycle.Current == null) return;
            string message = Plain(__0);
            if (message.Length == 0 || (lastMessageFrame == Time.frameCount && lastMessage == message)) return;
            // The battle banner often prints only the spell name we just recorded.
            if (recentAction != null && BattleLifecycle.Current.BattleActExection?.GetStatingAct() == true &&
                string.Equals(message, ActionName(recentAction), StringComparison.OrdinalIgnoreCase)) return;
            lastMessageFrame = Time.frameCount;
            lastMessage = message;
            Append(message, Kind.Message);
        }

        internal static string UnitBaseName(BattleUnitData unit)
        {
            var enemy = unit?.TryCast<BattleEnemyData>();
            return enemy != null ? TextOf((enemy.MonsterMaster ?? enemy.GetMonster())?.MesIdName)
                : Plain(unit?.GetOwnedCharacterData()?.Name);
        }

        static string UnitName(BattleUnitData unit)
        {
            if (unit == null) return "";
            if (names.TryGetValue(unit.Pointer, out var name)) return name;
            name = UnitBaseName(unit);
            if (name.Length == 0) return name;
            if (unit.TryCast<BattleEnemyData>() != null)
            {
                enemyCounts.TryGetValue(name, out int count);
                enemyCounts[name] = count + 1;
                // Later reinforcements with an existing name receive the next unused suffix.
                if (count > 0) name += EnemySuffix(count);
            }
            names[unit.Pointer] = name;
            return name;
        }

        static string EnemySuffix(int index) => index < 26 ? $" {(char)('A' + index)}" : $" #{index + 1}";

        static void FormationReady(BattlePlugManager battle)
        {
            if (!CaptureEnabled) return;
            var groups = new Dictionary<string, List<BattleEnemyData>>();
            var enemies = battle.GetEnemyUnits();
            if (enemies == null) return;
            foreach (var enemy in enemies)
            {
                string name = UnitBaseName(enemy);
                if (name.Length == 0) continue;
                if (!groups.TryGetValue(name, out var group)) groups[name] = group = new();
                group.Add(enemy);
            }
            foreach (var pair in groups)
            {
                enemyCounts[pair.Key] = pair.Value.Count;
                for (int i = 0; i < pair.Value.Count; i++)
                {
                    string suffix = pair.Value.Count > 1 ? EnemySuffix(i) : "";
                    names[pair.Value[i].Pointer] = pair.Key + suffix;
                }
            }
        }

        // Ability 1 is the Attack command's ability in FF IV, V and VI. Its name labels the nameless enemy attacks that
        // run the same battle function (FF V's monster attacks), as the game itself shows no name for them.
        const int AttackAbility = 1;
        static int attackFunctionGroup = -1;

        static string ActionName(BattleActData act) => ActionName(act, out _);

        static string ActionName(BattleActData act, out bool landing)
        {
            landing = false;
            if (act.itemList != null)
                foreach (var item in act.itemList)
                {
                    if (item == null) continue;
                    var content = MasterManager.Instance?.GetData<Content>(item.ContentId);
                    string name = TextOf(content?.MesIdName);
                    if (name.Length != 0) return name;
                }
            if (act.abilityList != null)
                foreach (var ability in act.abilityList)
                {
                    if (ability == null) continue;
                    string name = Plain(ContentUtitlity.GetAbilityName(ability));
                    var actor = act.AttackUnitData;
                    if (ability.TypeId == (int)AbilityType.JumpUp && name.Length != 0 && actor != null)
                        jumps[actor.Pointer] = name;
                    if (name.Length != 0) return name;
                    // The landing half of a jump is its own nameless ability: name it after the jump it ends.
                    if (ability.TypeId == (int)AbilityType.JumpDown)
                    {
                        landing = true;
                        if (actor != null && jumps.TryGetValue(actor.Pointer, out name)) return name;
                    }
                    else if (IsNamelessAttack(ability))
                    {
                        name = Plain(ContentUtitlity.GetAbilityName(AttackAbility));
                        if (name.Length != 0) return name;
                    }
                }
            return TextOf(act.Command?.MesIdName);
        }

        static bool IsNamelessAttack(Ability ability)
        {
            if (ability.TypeId != (int)AbilityType.Fight && ability.TypeId != (int)AbilityType.Enemy) return false;
            if (attackFunctionGroup < 0)
                attackFunctionGroup = MasterManager.Instance?.GetData<Ability>(AttackAbility)?.BattleFunctionGroupId ?? 0;
            return attackFunctionGroup != 0 && ability.BattleFunctionGroupId == attackFunctionGroup;
        }

        static void ActionStarted(BattleActData act)
        {
            if (!CaptureEnabled || BattleLifecycle.Current == null) return;
#if !PRKIT_PORTS
            // turn-based: the next action follows within a few frames, too soon for Update's look at the statuses
            CaptureUnits(BattleLifecycle.Current);
#endif
            RecordAction(act, started: true);
        }

        static void RecordAction(BattleActData act, bool started)
        {
            if (act == null) return;
            if (recentAction?.Pointer == act.Pointer)
            {
                if (!started) return;
                if (!recentStarted) { recentStarted = true; return; }
            }
            recentAction = act;
            recentStarted = started;
            string actor = UnitName(act.AttackUnitData);
            if (actor.Length == 0) return;

            string action = ActionName(act, out bool landing);
            string verb = landing ? "lands" : action.Length == 0 ? "acts" : "uses";
#if FF5_BUILD || FF6_BUILD
            if (act.isCounter) verb = action.Length == 0 ? "counters" : "counters with";
#endif
            string actionText = action.Length == 0 ? "" : $" {action}";
            var targets = new List<string>();
            if (act.TargetUnitDatas != null)
                foreach (var target in act.TargetUnitDatas)
                {
                    string name = UnitName(target);
                    if (name.Length != 0) targets.Add(name);
                }
            string destination = targets.Count == 0 ? "" : " on " + string.Join(", ", targets);
            string actorColor = act.AttackUnitData.TryCast<BattleEnemyData>() != null ? "#FFADAD" : "#A8D8FF";
            Append($"{actor} {verb}{actionText}{destination}", Kind.Action,
                $"<color={actorColor}>{actor}</color> {verb}{actionText}<color=#D6D9E6>{destination}</color>");
        }

        static void OnMpSpent(BattleActData act, int amount)
        {
            if (!CaptureEnabled || BattleLifecycle.Current == null) return;
            string name = UnitName(act?.AttackUnitData);
            if (name.Length == 0) return;
            RecordAction(act, started: false);
            Append($"{name} spent {amount} MP", Kind.Detail, nested: true);
        }

        static void OnDamage(DamagePopup popup)
        {
            if (!CaptureEnabled || BattleLifecycle.Current == null || popup.Target == null) return;
            string name = UnitName(popup.Target);
            if (name.Length == 0) return;
            var act = BattleActionEvents.SourceOf(popup);
            if (act != null) RecordAction(act, started: false);
            var hit = popup.SourceHit;
            string pool = popup.Kind == DamagePopupKind.HpOrUnknown ? "HP" : "MP";
            Kind kind = popup.IsMiss || hit == HitType.Zero ? Kind.Miss : popup.IsRecovery ? Kind.Heal : Kind.Detail;
            string detail = popup.IsMiss ? "missed"
                : hit == HitType.Zero ? "no effect"
#if FF5_BUILD || FF6_BUILD
                : (hit == HitType.HpAbs || hit == HitType.MpAbs) ? $"absorbed {popup.Value} {pool}"
#endif
                : popup.IsRecovery ? $"recovered {popup.Value} {pool}"
                : $"{popup.Value} {pool} damage" + (hit == HitType.Critical ? " (critical)" : "");
            Append($"{name}: {detail}", kind, nested: act != null);
            if (!popup.IsMiss && !popup.IsRecovery && hit != HitType.Zero && popup.Value > 0 &&
                popup.Kind == DamagePopupKind.HpOrUnknown)
                CheckDefeat(popup.Target, name, act != null);
        }

        static void CheckDefeat(BattleUnitData unit, string name, bool nested)
        {
            if (!units.TryGetValue(unit.Pointer, out var state)) return;
            var hp = unit.BattleUnitDataInfo?.Parameter?.CurrentHP;
            if (!hp.HasValue) return;
            bool defeated = hp.Value <= 0;
            if (state.Defeated != defeated)
                Append(defeated ? $"{name} was knocked out" : $"{name} recovered from KO", Kind.Status, nested: nested);
            state.Defeated = defeated;
        }

        // Snapshot what the game actually applied, including scripted conditions that do
        // not have a popup. Read only while recording and reuse the scratch list.
        static void CaptureConditions()
        {
            var battle = BattleLifecycle.Current;
            if (battle == null || battle.BattleActExection?.GetStatingAct() == true) return;
            CaptureUnits(battle);
        }

        static void CaptureUnits(BattlePlugManager battle)
        {
            var players = battle.GetPlayerUnits();
            var enemies = battle.GetEnemyUnits();
            if (players != null) foreach (var unit in players) CaptureUnit(unit);
            if (enemies != null) foreach (var unit in enemies) CaptureUnit(unit);
        }

        static void CaptureUnit(BattleUnitData unit)
        {
            var parameter = unit?.BattleUnitDataInfo?.Parameter;
            if (parameter == null) return;
            string name = UnitName(unit);
            if (name.Length == 0) return;
            bool alreadySeen = units.TryGetValue(unit.Pointer, out var state);
            if (!alreadySeen)
                units[unit.Pointer] = state = new UnitState { Defeated = parameter.CurrentHP <= 0 };
            else
                CheckDefeat(unit, name, nested: false);
            // A knocked-out unit's statuses are cleared with it: track them, but log nothing more about it.
            bool quiet = state.Defeated || parameter.CurrentHP <= 0;

            var conditions = parameter.CurrentConditionList;
            currentConditions.Clear();
            if (conditions != null)
                foreach (var condition in conditions)
                {
                    if (condition == null || EnemyInfo.IsKo(condition)) continue;
                    currentConditions.Add(condition.Id);
                    if (state.Conditions.ContainsKey(condition.Id)) continue;
                    string status = EnemyInfo.ConditionName(condition.Id, condition);
                    if (status.Length == 0) continue;
                    // FF II's buffs have a row for each strength: a stronger Haste is no second one
                    bool held = state.Conditions.ContainsValue(status);
                    state.Conditions.Add(condition.Id, status);
                    if (alreadySeen && !quiet && !held) Append($"{name} gained {status}", Kind.Status);
                }
            endedConditions.Clear();
            foreach (var id in state.Conditions.Keys)
                if (!currentConditions.Contains(id)) endedConditions.Add(id);
            foreach (int id in endedConditions)
            {
                string status = state.Conditions[id];
                state.Conditions.Remove(id);
                if (!quiet && !state.Conditions.ContainsValue(status)) Append($"{name}: {status} ended", Kind.Status);
            }
        }
    }
}
