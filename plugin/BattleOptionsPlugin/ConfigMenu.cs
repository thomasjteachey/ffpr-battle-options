using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Management;
using Last.UI;
using PrKit;
using UnityEngine;
using MenuKey = Il2CppSystem.Input.Key;
using Menu = Last.UI.KeyInput.ConfigActualDetailsControllerBase;
using Row = Last.UI.KeyInput.ConfigCommandController;

namespace BattleOptions
{
    // The game's Config menu (keyboard/gamepad UI, Last.UI.KeyInput; decompiled 2026-11-18,
    // tools/decomp/battle_options): its rows are ConfigCommandControllers in the menu's commandList,
    // laid out in the prefab; each row's ConfigCommandsData says which setting it is (ConfigCommandType).
    // InitializeCommandList sets every row up (SetCommandUseType: its name and kind; SetCommandNameList:
    // its choices and the current one, targetIndex). Left/Right: SwitchArrowSelectTypeProcess steps
    // targetIndex through the choices (wrapping) and the game's own class (FF6: Serial.FF6.UI.KeyInput.
    // ConfigActualDetailsController) applies it. A row's help line: SwitchDescriptionText.
    //  * Battle Mode (type 1): the game's choices Wait (0) and Active (1) are Config.BattleModeIndex and
    //    SystemConfig.ATBBattleType (Wait 0, Active 1). Pause is a third choice (2): the game keeps Wait
    //    (index 0, Wait) and Settings.Pause says the rest.
    //  * Cast Bars, Enemy ATB, Enemy HP, Enemy MP, Enemy Weaknesses, Enemy Steal/Drop and the art and style rows:
    //    rows of our own under one Extra Options row at the top of the list, grouped in submenus by where they
    //    apply (Group; "the Extra Options page" below; Cast Bars not in FF V), copies of an On/Off row
    //    (Memory cursor position or Continued auto mode) with types of our own; for a type it doesn't
    //    know, every one of the game's switches does nothing (decompiled), so the hooks below do it all.
    class ConfigMenu : Feature
    {
        internal const int BattleMode = 1, BattleMessage = 3;
        const string RowName = "BattleOptions.";   // our rows' objects: this, then the row's key
        internal const int CastBarsType = 7101, EnemyAtbType = 7102;   // ours: not one of the game's
        internal const int EnemyHpType = 7103, EnemyElementsType = 7104, EnemyItemsType = 7105, EnemyStatusType = 7106;
        internal const int FreeRespecType = 7107;   // Brave New World's ELs only
        internal const int SnesPartyType = 7108, SnesEnemiesType = 7111;
        internal const int SnesTilesType = 7112, SnesBackgroundsType = 7113;
        internal const int InterfaceStyleType = 7114;
        internal const int CrtFilterType = 7115;
        internal const int FlashesType = 7117;
        internal const int AutoSpeedType = 7118;
        internal const int HighContrastMapType = 7119;
        internal const int ExtraOptionsType = 7120;   // the main list's row that opens the Extra Options page
        internal const int TypewriterType = 7121;
        internal const int BattleSpeedType = 7122;
        internal const int CombatLogType = 7127;
        internal const int EncounterFrequencyType = 7128;
        internal const int SaveActionsType = 7129;
        internal const int TurnOrderType = 7130;
        internal const int BattleSummaryType = 7131;
        internal const int PartyFollowersType = 7132;
        internal const int SmoothWalkingType = 7135;
        internal const int AlwaysWalkType = 7136;
        internal const int TagInType = 7137;
        // the Extra Options page's submenus (Groups): a row that opens one, GroupType + its Group
        internal const int GroupType = 7180;
        internal const int DamageCapType = 7160, HealingCapType = 7161, MaxHpCapType = 7162, MaxMpCapType = 7163;
        internal const int LevelUpRecoveryType = 7164, SplitExpType = 7165, SplitPointsType = 7166, FallenEarnType = 7167, BenchEarnsType = 7168;
        internal const int MissablesType = 7133;
        internal const int NewGamePlusType = 7134;
        // Window Color (WindowColor.cs): Default/Custom, then the custom colour's red, green and blue, 0-31
        internal const int WindowColorType = 7123, WindowRedType = 7124, WindowGreenType = 7125, WindowBlueType = 7126;
        internal const int FontStyleType = (int)ConfigCommandType.SwitchFont;
        internal const int EnemyMpType = 7109;
        internal const int EnemyGlowType = 7110;
        internal const int Wait = 0, Active = 1, Pause = 2;            // Battle Mode's choices
        internal static int RowsAdded, MenusSeen;
        static readonly Dictionary<IntPtr, int> nativeFontCounts = new Dictionary<IntPtr, int>();
        static bool BnwNatb => AppDomain.CurrentDomain.GetData("pr.bnw.natb") is bool on && on;
        static int PauseChoice => BnwNatb ? Active : Pause;
        // Brave New World with its Esper Levels on (BnwPlugin/EsperMenu.cs sets it at load)
        static bool BnwEspers => GameFeatures.HasEsperRespec && AppDomain.CurrentDomain.GetData("pr.bnw.espers") is bool on && on;

        public override void Apply(Harmony h)
        {
            var game = Patching.GameType("Serial.FF{0}.UI.KeyInput.ConfigActualDetailsController", typeof(Menu));
            int n = 0;
            var initialize = AccessTools.Method(typeof(Menu), "InitializeCommandList");
            EncounterConfig.Bind(initialize);
            if (Hooks.Patch(h, initialize, typeof(ConfigMenu), prefix: nameof(RestoreList_Prefix), priority: Priority.First) &&
                Hooks.Patch(h, initialize, typeof(ConfigMenu), prefix: nameof(InitList_Prefix),
                    postfix: nameof(InitList_Postfix), priority: Priority.Last)) n++;
            if (Patching.Patch(h, AccessTools.Method(typeof(Menu), "ConfigAction"), typeof(ConfigMenu), prefix: nameof(Action_Prefix))) n++;
            var keyDown = AccessTools.Method(typeof(Il2CppSystem.Input.InputListener), nameof(Il2CppSystem.Input.InputListener.GetKeyDown),
                new[] { typeof(MenuKey), typeof(Il2CppSystem.Input.KeyConfig.KeyValue.InputDeviceType), typeof(bool), typeof(bool) });
            if (Patching.Patch(h, keyDown, typeof(ConfigMenu), postfix: nameof(KeyDown_Postfix))) n++;
            if (Patching.Patch(h, Patching.Find(game, "SetCommandUseType", 1), typeof(ConfigMenu), postfix: nameof(UseType_Postfix))) n++;
            if (Patching.Patch(h, Patching.Find(game, "SetCommandNameList", 1), typeof(ConfigMenu), postfix: nameof(Names_Postfix))) n++;
            if (Patching.Patch(h, Patching.Find(game, "SwitchArrowSelectTypeProcess", 2), typeof(ConfigMenu), prefix: nameof(Arrow_Prefix), postfix: nameof(Arrow_Postfix))) n++;
            if (GameFeatures.HasAtb && Patching.Patch(h, Patching.Find(game, "SetDescriptionText", 2), typeof(ConfigMenu), postfix: nameof(ModeText_Postfix))) n++;
            if (Patching.Patch(h, Patching.Find(game, "SwitchDescriptionText", 2), typeof(ConfigMenu), postfix: nameof(Describe_Postfix))) n++;
            if (Patching.Patch(h, AccessTools.Method(typeof(Menu), "SetSwitchFontDefaultSelect"), typeof(ConfigMenu), postfix: nameof(DefaultFont_Postfix))) n++;
            Kit.Info($"[config] {n} of {(GameFeatures.HasAtb ? 9 : 8)} Config menu hooks on {game.FullName}");
        }

        internal static int TypeOf(Row r)
        {
            try { var d = r == null ? null : r.commandsData; return d == null ? 0 : (int)d.configCommandType; }
            catch (Exception) { return 0; }
        }

        // The Extra Options page's submenus: where in the game a row's setting shows. Everything that scales the game
        // by a factor is in Multipliers, which has submenus of its own.
        enum Group { Battle, EnemyInfo, Exploration, Graphics, Menus, Multipliers, PartyRates, EnemyRates, RewardRates, PaceRates, Limits, Growth, SmartAuto, SmartRules }

        // in menu order; In: the submenu it is inside (null: on the Extra Options page itself)
        static readonly (Group Group, Group? In, string Key, string Name)[] Groups =
        {
            (Group.Battle, null, "Battle", Words.BattleGroupName),
            (Group.SmartAuto, Group.Battle, "SmartAuto", Words.SmartAutoName),
            (Group.SmartRules, Group.SmartAuto, "SmartRules", ""),   // one page for whichever party member's row opens it
            (Group.Multipliers, null, "Multipliers", Words.MultipliersGroupName),
            (Group.PartyRates, Group.Multipliers, "PartyMultipliers", Words.PartyRatesGroupName),
            (Group.EnemyRates, Group.Multipliers, "EnemyMultipliers", Words.EnemyRatesGroupName),
            (Group.RewardRates, Group.Multipliers, "RewardMultipliers", Words.RewardRatesGroupName),
            (Group.PaceRates, Group.Multipliers, "PaceMultipliers", Words.PaceRatesGroupName),
            (Group.Limits, null, "Limits", Words.LimitsGroupName),
            (Group.Growth, null, "Growth", Words.GrowthGroupName),
            (Group.EnemyInfo, null, "EnemyInfo", Words.EnemyGroupName),
            (Group.Exploration, null, "Exploration", Words.ExplorationGroupName),
            (Group.Graphics, null, "Graphics", Words.GraphicsGroupName),
            (Group.Menus, null, "Menus", Words.MenusGroupName),
        };

        // Our rows, each submenu's in menu order: submenu, type, boolean setting (null for the background mode), name, help, offered
        static readonly List<(Group Group, int Type, Func<Choice<bool>> Entry, string Name, string Help, Func<bool> Offered)> OurRows = new()
        {
            (Group.Battle, CastBarsType, () => Settings.CastBars, Words.CastBarsName, Words.CastBarsHelp, () => GameFeatures.HasCastBars),
            (Group.Battle, TurnOrderType, () => Settings.TurnOrder, Words.TurnOrderName, Words.TurnOrderHelp, () => TurnOrder.Offered),
            (Group.Battle, CombatLogType, () => Settings.CombatLog, Words.CombatLogName, Words.CombatLogHelp, () => CombatLog.Available),
            (Group.Battle, BattleSummaryType, () => Settings.BattleSummary, Words.BattleSummaryName, Words.BattleSummaryHelp, () => BattleSummary.Offered),
#if FF6_BUILD
            (Group.Battle, TagInType, () => Settings.TagIn, Words.TagInName, Words.TagInHelp, () => TagIn.Offered),
#endif

            (Group.PaceRates, BattleSpeedType, () => null, Words.BattleSpeedName, Words.BattleSpeedHelp, () => PrKit.AutoBattleSpeed.Hooked),
            (Group.PaceRates, AutoSpeedType, () => null, Words.AutoSpeedName, Words.AutoSpeedHelp, () => PrKit.AutoBattleSpeed.Hooked),
            (Group.PaceRates, EncounterFrequencyType, () => null, Words.EncounterFrequencyName, Words.EncounterFrequencyHelp, () => RandomEncounterFrequency.Available),

            (Group.Limits, DamageCapType, () => Settings.DamageCap, Words.DamageCapName, Words.DamageCapHelp, () => Limits.HitsOffered),
            (Group.Limits, HealingCapType, () => Settings.HealingCap, Words.HealingCapName, Words.HealingCapHelp, () => Limits.HitsOffered),
            (Group.Limits, MaxHpCapType, () => Settings.MaxHpCap, Words.MaxHpCapName, Words.MaxHpCapHelp, () => true),
            (Group.Limits, MaxMpCapType, () => Settings.MaxMpCap, Words.MaxMpCapName, Words.MaxMpCapHelp, () => Limits.HasMp),

            (Group.Growth, LevelUpRecoveryType, () => null, Words.LevelUpRecoveryName, Words.LevelUpRecoveryHelp, () => BattleRewards.Offered),
            (Group.Growth, SplitExpType, () => Settings.SplitExp, Words.SplitExpName, Words.SplitExpHelp, () => BattleRewards.Offered && BattleRewards.HasExp),
            (Group.Growth, SplitPointsType, () => Settings.SplitPoints, Words.SplitPointsName, Words.SplitPointsHelp, () => BattleRewards.Offered && BattleRewards.HasPoints),
            (Group.Growth, FallenEarnType, () => Settings.FallenEarn, Words.FallenEarnName, Words.FallenEarnHelp, () => BattleRewards.Offered),
            (Group.Growth, BenchEarnsType, () => Settings.BenchEarns, Words.BenchEarnsName, Words.BenchEarnsHelp, () => BattleRewards.Offered && BattleRewards.HasBench),

            (Group.EnemyInfo, EnemyHpType, () => Settings.EnemyHp, Words.EnemyHpName, Words.EnemyHpHelp, () => true),
            (Group.EnemyInfo, EnemyMpType, () => Settings.EnemyMp, Words.EnemyMpName, Words.EnemyMpHelp, () => true),
            (Group.EnemyInfo, EnemyAtbType, () => Settings.EnemyAtb, Words.EnemyAtbName, Words.EnemyAtbHelp, () => GameFeatures.HasAtb),
            (Group.EnemyInfo, EnemyStatusType, () => Settings.EnemyStatus, Words.EnemyStatusName, Words.EnemyStatusHelp, () => true),
            (Group.EnemyInfo, EnemyGlowType, () => Settings.EnemyGlow, Words.EnemyGlowName,
                Game.Current == PrGame.FF6 ? Words.EnemyGlowHelpFF6 : Words.EnemyGlowHelp, () => GameFeatures.HasEnemyGlow),
            (Group.EnemyInfo, EnemyElementsType, () => Settings.EnemyElements, Words.EnemyElementsName, Words.EnemyElementsHelp, () => EnemyInfo.ElementsOffered),
            (Group.EnemyInfo, EnemyItemsType, () => Settings.EnemyItems, Words.EnemyItemsName, Words.EnemyItemsHelp, () => GameFeatures.HasEnemyItems),

            (Group.Exploration, SmoothWalkingType, () => Settings.SmoothWalking, Words.SmoothWalkingName, Words.SmoothWalkingHelp, () => SmoothWalk.Hooked),
            (Group.Exploration, AlwaysWalkType, () => Settings.AlwaysWalk, Words.AlwaysWalkName, Words.AlwaysWalkHelp, () => true),
            (Group.Exploration, PartyFollowersType, () => Settings.PartyFollowers, Words.PartyFollowersName, Words.PartyFollowersHelp, () => PartyFollowers.Offered),
            (Group.Exploration, MissablesType, () => Settings.Missables, Words.MissablesName, Words.MissablesHelp, () => Missables.Offered),
            (Group.Exploration, NewGamePlusType, () => Settings.NewGamePlus, Words.NewGamePlusName, Words.NewGamePlusHelp, () => !GameFeatures.OtherGame),
            (Group.Exploration, HighContrastMapType, () => Settings.HighContrastMap, Words.HighContrastMapName, Words.HighContrastMapHelp, () => PrKit.HighContrastMinimap.Hooked),

            (Group.Graphics, SnesPartyType, () => Settings.SnesParty, Words.SnesPartyName, Words.SnesPartyHelp, () => (GameFeatures.HasSnesArt || GameFeatures.HasNesArt) && SnesArt.PartyOffered),
            (Group.Graphics, SnesEnemiesType, () => Settings.SnesEnemies, Words.SnesEnemiesName, Words.SnesEnemiesHelp, () => (GameFeatures.HasSnesArt || GameFeatures.HasNesArt) && SnesArt.EnemiesOffered),
            (Group.Graphics, SnesTilesType, () => Settings.SnesTiles, Words.SnesTilesName, Words.SnesTilesHelp, () => (GameFeatures.HasSnesArt || GameFeatures.HasNesArt) && SnesArt.TilesOffered),
            (Group.Graphics, SnesBackgroundsType, () => null, Words.SnesBackgroundsName, Words.SnesBackgroundsHelp, () => SnesArt.BackgroundsOffered),
            (Group.Graphics, CrtFilterType, () => Settings.CrtFilter, Words.CrtFilterName, Words.CrtFilterHelp, () => GameFeatures.HasCrtFilter),
            (Group.Graphics, FlashesType, () => null, Words.FlashesName, Words.FlashesHelp, () => true),

            (Group.Menus, InterfaceStyleType, () => null, Words.InterfaceStyleName, Words.InterfaceStyleHelp, () => true),
            (Group.Menus, WindowColorType, () => null, Words.WindowColorName, Words.WindowColorHelp, () => true),
            (Group.Menus, WindowRedType, () => null, Words.WindowRedName, Words.WindowChannelHelp, () => true),
            (Group.Menus, WindowGreenType, () => null, Words.WindowGreenName, Words.WindowChannelHelp, () => true),
            (Group.Menus, WindowBlueType, () => null, Words.WindowBlueName, Words.WindowChannelHelp, () => true),
            (Group.Menus, TypewriterType, () => null, Words.TypewriterName, Words.TypewriterHelp, () => PrKit.Typewriter.Hooked),
            (Group.Menus, SaveActionsType, () => Settings.SaveActions, Words.SaveActionsName, Words.SaveActionsHelp, () => true),
            (Group.Menus, FreeRespecType, () => Settings.FreeRespec, Words.FreeRespecName, Words.FreeRespecHelp, () => BnwEspers),
        };

        static ConfigMenu()
        {
            int type = Multipliers.FirstType;
            foreach (var rate in Multipliers.Rows)
                OurRows.Add((Array.IndexOf(Multipliers.Party, rate) >= 0 ? Group.PartyRates
                    : Array.IndexOf(Multipliers.Enemies, rate) >= 0 ? Group.EnemyRates : Group.RewardRates,
                    type++, () => null, rate.Name, rate.Help, () => rate.Entry != null && rate.Available));
            OurRows.Add((Group.SmartAuto, SmartAuto.SwitchType, () => Settings.SmartAuto, Words.SmartSwitchName, Words.SmartSwitchHelp, () => SmartAuto.Offered));
            for (int i = 0; i < SmartAuto.RuleRows.Length; i++)
                OurRows.Add((Group.SmartRules, SmartAuto.RuleType + i, () => null, SmartAuto.RuleRows[i].Name, SmartAuto.RuleRows[i].Help, () => SmartAuto.Offered));
        }

        static string KeyOf(int type) => type switch
        {
            SnesBackgroundsType => Settings.SnesBackgroundMode.Definition.Key,
            InterfaceStyleType => Settings.InterfaceStyle.Definition.Key,
            FlashesType => Settings.Flashes.Definition.Key,
            AutoSpeedType => Settings.AutoSpeed.Definition.Key,
            BattleSpeedType => Settings.BattleSpeed.Definition.Key,
            EncounterFrequencyType => Settings.EncounterFrequency.Definition.Key,
            TypewriterType => Settings.TypewriterSpeed.Definition.Key,
            LevelUpRecoveryType => Settings.LevelUpRecovery.Definition.Key,
            WindowColorType => Settings.WindowColor.Definition.Key,
            WindowRedType or WindowGreenType or WindowBlueType => Channel(type).Definition.Key,
            _ => SmartAuto.Rule(type)?.Key ?? Multipliers.Row(type)?.Entry.Definition.Key ?? OurRows[OurRow(type)].Entry().Definition.Key,
        };

        static int GroupOf(int type)
        {
            if (SmartAuto.IsWho(type)) type = GroupType + (int)Group.SmartRules;
            for (int i = 0; i < Groups.Length; i++) if (GroupType + (int)Groups[i].Group == type) return i;
            return -1;
        }

        // a submenu row's help line: the rows this game has in it
        static string GroupHelp(int type)
        {
            var group = Groups[GroupOf(type)].Group;
            if (group == Group.Multipliers) return Words.MultipliersGroupHelp;
            if (group == Group.SmartAuto) return Words.SmartAutoHelp;
            if (group == Group.SmartRules) return SmartAuto.MemberHelp(type);
            var names = new List<string>();
            if (group == Group.Battle && SmartAuto.Offered) names.Add(Words.SmartAutoName);
            foreach (var r in OurRows)
                if (r.Group == group && r.Type != WindowRedType && r.Type != WindowGreenType && r.Type != WindowBlueType && r.Offered())
                    names.Add(r.Name);
            return string.Join(", ", names) + ".";
        }

        static bool Ours(int type) => OurRow(type) >= 0;

        // a row whose setting a mod's rules hold: it shows their value, and Left and Right leave it alone
        static bool Held(int type)
        {
            if (!OptionRules.Active || !Ours(type)) return false;
            if (SmartAuto.Rule(type) != null) return OptionRules.Locked(Settings.SmartAuto.Definition.Key);
            return OptionRules.Locked(KeyOf(type));
        }

        static bool IsWindowRow(int type) => type >= WindowColorType && type <= WindowBlueType;

        static BepInEx.Configuration.ConfigEntry<int> Channel(int type) => type switch
        {
            WindowRedType => Settings.WindowRed,
            WindowGreenType => Settings.WindowGreen,
            WindowBlueType => Settings.WindowBlue,
            _ => null,
        };

        static int OurRow(int type)
        {
            var rows = OurRows;
            for (int i = 0; i < rows.Count; i++) if (rows[i].Type == type) return i;
            return -1;
        }

        // --- the rows -----------------------------------------------------------------------------

        public static void RestoreList_Prefix(Menu __instance)
        {
            if (!Hooks.IsA<Menu>(__instance)) return;
            try { RestoreForInit(__instance); }
            catch (Exception e) { Hooks.WarnOnce("config.rows.restore", e); }
        }

        public static void InitList_Prefix(Menu __instance)
        {
            if (!Hooks.IsA<Menu>(__instance)) return;
            try
            {
                EncounterConfig.FindSwitch(__instance);
                if (PageOf(__instance) == null) AddRows(__instance);
            }
            catch (Exception e) { Hooks.WarnOnce("config.rows", e); }
        }

        static void AddRows(Menu menu)
        {
            var list = menu.commandList;
            if (list == null || list.Count == 0) return;
            MenusSeen++;
            Row anchor = null, source = null;
            int anchorAt = -1, sourceAt = -1;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                int t = TypeOf(r);
                // this menu has them already (by name: another mod's row can have a number of ours)
                if (r != null && r.gameObject.name.StartsWith(RowName)) return;
                if (t == BattleMessage || GameFeatures.HasAtb && t >= BattleMode && t < BattleMessage)
                {
                    anchor = r;
                    anchorAt = i;
                }
                if ((t == 5 || t == 4) && source == null) { source = r; sourceAt = i; }      // an On/Off row to copy
            }
            // Turn-based titles can omit the battle rows. Use their gameplay toggle as the anchor.
            if (anchor == null && !GameFeatures.HasAtb) { anchor = source; anchorAt = sourceAt; }
            if (anchor == null)
            {
                Hooks.NoteOnce("config-no-battle-rows", () => "[config] a Config menu without battle rows: no rows added");
                return;
            }
            if (source == null) source = anchor;
            // at the very top of the list (the user, 12-03), the page's rows behind it until InitList_Postfix takes them out
            var parent = list[0].transform.parent;
            int sibling = list[0].transform.GetSiblingIndex() - 1, at = -1;
            // the page's row first, then each submenu's row, its own submenus and its rows
            var root = new Page { Name = Words.ExtraOptionsName };
            var plan = new List<(int Type, string Key, Page In, Page Opens)> { (ExtraOptionsType, "ExtraOptions", null, root) };
            void Fill(Group? parentGroup, Page page)
            {
                foreach (var (group, inGroup, key, name) in Groups)
                {
                    if (inGroup != parentGroup) continue;
                    var submenu = new Page { Name = name, Parent = page };
                    int before = plan.Count;
                    if (group != Group.SmartRules) plan.Add((GroupType + (int)group, key, page, submenu));
                    else if (SmartAuto.Offered)   // a row for each place in the party, all opening this page
                        for (int i = SmartAuto.Members - 1; i >= 0; i--) plan.Insert(before, (SmartAuto.WhoType + i, "SmartWho" + (i + 1), page, submenu));
                    else continue;
                    if (group != Group.SmartAuto) Fill(group, submenu);
                    foreach (var r in OurRows)
                        if (r.Group == group && r.Offered()) plan.Add((r.Type, KeyOf(r.Type), submenu, null));
                    if (group == Group.SmartAuto) Fill(group, submenu);   // its switch goes above the party
                    if (plan.Count == before + 1) plan.RemoveAt(before);   // nothing of it in this game
                    else page.Submenus.Add(submenu);
                }
            }
            Fill(null, root);
            var made = new List<Row>();
            foreach (var (type, key, on, opens) in plan)
            {
                var go = UnityEngine.Object.Instantiate(source.gameObject, parent);
                go.name = RowName + key;
                go.transform.SetSiblingIndex(++sibling);
                var row = go.GetComponent<Row>();
                var data = row == null ? null : row.commandsData;
                if (data == null || !data.transform.IsChildOf(go.transform))
                {
                    // its setting data isn't the copy's own: changing it would change the original row
                    UnityEngine.Object.Destroy(go);
                    foreach (var earlier in made) list.Remove(earlier);
                    Hooks.NoteOnce("config-shared-data", () => "[config] a row's setting data isn't part of the row: no rows added");
                    return;
                }
                data.configCommandType = (ConfigCommandType)type;
                list.Insert(++at, row);   // in the list while the game sets the rows up; InitList_Postfix takes the pages' out
                made.Add(row);
                if (opens != null && opens.Entry == null) opens.Entry = row;   // the first of those that open it
                on?.Rows.Add(row);
                RowsAdded++;
            }
            pages[menu.Pointer] = root;
            var src = TypeOf(source);
            var names = string.Join(", ", plan.ConvertAll(r => r.Key));
            Hooks.NoteOnce("config-rows", () => $"[config] rows {names} added at the top (a copy of a type {src} row) under '{parent?.name}'");
        }

        // --- the Extra Options page ------------------------------------------------------------------
        // The main list keeps the game's rows (Font Style among them) under one Extra Options row of ours, first.
        // Confirm on it swaps the list for the page's rows, one per submenu, and Confirm on one of those for the
        // submenu's, which can hold submenus too; Cancel swaps back a level, cursor on the row that opened it.
        // The game walks commandList live (Cursor.SkipNextIndex counts it each press) and the kit hides
        // rows the same way (ConfigRows.HideRows: out of the list, object inactive).

        sealed class Page
        {
            public string Name;
            public Row Entry;      // the row that opens it, on the main list or on its Parent's page
            public Page Parent;    // null: the Extra Options page itself
            public readonly List<Page> Submenus = new List<Page>();
            public readonly List<Row> Rows = new List<Row>();
            public readonly List<Row> Main = new List<Row>();
            public readonly List<GameObject> Hidden = new List<GameObject>();
            public bool Open;
        }

        static readonly Dictionary<IntPtr, Page> pages = new Dictionary<IntPtr, Page>();
        static Menu openMenu;
        static Page openPage;
        static int closedFrame = -1, openedFrame = -1;

        // a row that opens a page: Extra Options, or one of its submenus
        static bool Opens(int type) => type == ExtraOptionsType || GroupOf(type) >= 0;

        // the page a row opens, on this menu
        static Page OpenedBy(Page root, Row row)
        {
            if (root == null || row == null) return null;
            if (SmartAuto.IsWho(TypeOf(row))) return RulesOf(root, row);
            foreach (var page in AllPages(root))
                if (page.Entry != null && page.Entry.Pointer == row.Pointer) return page;
            return null;
        }

        // Smart Auto-Battle's page of rules, made the party member's whose row this is
        static Page RulesOf(Page root, Row row)
        {
            var page = AllPages(root).Find(p => p.Rows.Exists(r => SmartAuto.Rule(TypeOf(r)) != null));
            if (page == null) return null;
            SmartAuto.Who = TypeOf(row) - SmartAuto.WhoType;
            page.Entry = row;
            page.Name = SmartAuto.MemberName(TypeOf(row));
            return page;
        }

        // A page's row that has something to show: not a place no one has in the party, nor Smart Auto-Battle before a
        // game is loaded (the title screen's Config)
        static bool Shown(int type)
        {
            if (SmartAuto.IsWho(type)) return SmartAuto.Member(type - SmartAuto.WhoType) != null;
            return type != GroupType + (int)Group.SmartAuto || SmartAuto.Member(0) != null;
        }

        // the page and every submenu in it, each before its own submenus
        static List<Page> AllPages(Page root)
        {
            var all = new List<Page> { root };
            for (int i = 0; i < all.Count; i++) all.AddRange(all[i].Submenus);
            return all;
        }

        static void CloseAll(Menu menu, Page root)
        {
            var all = AllPages(root);
            for (int i = all.Count - 1; i >= 0; i--) if (all[i].Open) Close(menu, all[i], select: false);   // the innermost first
        }

        // a page, with the pages it is inside opened on the way
        static void OpenTo(Menu menu, Page page)
        {
            if (page.Parent != null) OpenTo(menu, page.Parent);
            Open(menu, page);
        }

        static Page PageOf(Menu menu)
        {
            if (menu == null || !pages.TryGetValue(menu.Pointer, out var page)) return null;
            if (page.Entry != null) return page;
            pages.Remove(menu.Pointer);   // its rows are gone (the menu was rebuilt)
            return null;
        }

        // Before the game sets the rows up again: the main list, with the page's rows back in it behind
        // Extra Options, so their choices are read fresh
        static void RestoreForInit(Menu menu)
        {
            var page = PageOf(menu);
            if (page != null) CloseAll(menu, page);
            EncounterConfig.Restore(menu);
            if (page == null) return;
            var list = menu.commandList;
            if (list == null) return;
            int at = list.IndexOf(page.Entry);
            if (at < 0) return;
            foreach (var row in AllRows(page))
            {
                if (row == null || list.Contains(row)) continue;
                row.gameObject.SetActive(true);
                list.Insert(++at, row);
            }
        }

        // the page's rows, then every submenu's own
        static IEnumerable<Row> AllRows(Page root)
        {
            foreach (var page in AllPages(root))
                foreach (var row in page.Rows) yield return row;
        }

        public static void InitList_Postfix(Menu __instance)
        {
            if (!Hooks.IsA<Menu>(__instance)) return;
            try { HideGraphicDisplay(__instance); }
            catch (Exception e) { Hooks.WarnOnce("config.graphicdisplay", e); }
            try
            {
                var page = PageOf(__instance);
                var list = __instance.commandList;
                if (page == null || list == null) return;
                bool hasEncounterFrequency = false;
                foreach (var row in AllRows(page))
                {
                    if (row == null) continue;
                    hasEncounterFrequency |= TypeOf(row) == EncounterFrequencyType;
                    list.Remove(row);
                    row.gameObject.SetActive(false);
                }
                if (hasEncounterFrequency) EncounterConfig.HideSwitch(__instance);
                Renumber(list);
            }
            catch (Exception e) { Hooks.WarnOnce("config.page.init", e); }
        }

        // The game's own Graphic Display row (MSG_CFG_INF_153: Standard / Classic) leaves the list while our Display row
        // is offered: Display's Pixel Perfect and CRT choices do its job. Found by its name once the game has named the
        // rows; out of the list the cursor walks and its object inactive (the page's Open/Close only toggles active rows).
        static string graphicDisplayName;
        internal static string GraphicDisplayNote = "not seen";

        static void HideGraphicDisplay(Menu menu)
        {
            if (!GameFeatures.HasCrtFilter) return;
            var list = menu.commandList;
            if (list == null) return;
            if (string.IsNullOrEmpty(graphicDisplayName)) graphicDisplayName = GameText.Get("MSG_CFG_INF_153");
            if (string.IsNullOrEmpty(graphicDisplayName)) return;
            bool gone = false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var r = list[i];
                var name = r == null ? null : r.NameText?.text;
                if (name == null || name.Trim() != graphicDisplayName.Trim()) continue;
                int t = TypeOf(r), choice = r.targetIndex;
                var names = new List<string>();
                if (r.NameList != null) for (int n = 0; n < r.NameList.Count; n++) names.Add(r.NameList[n]);
                string choices = string.Join("/", names);
                list.RemoveAt(i);
                r.gameObject.SetActive(false);
                gone = true;
                GraphicDisplayNote = $"hidden (type {t}, choice {choice} of {choices})";
                Hooks.NoteOnce("config-graphicdisplay", () => $"[config] the game's '{graphicDisplayName}' row (type {t}) hidden: Display does its job");
            }
            if (gone) Renumber(list);
        }

        // the mouse path matches a click to the cursor by each row's own index
        static void Renumber(Il2CppSystem.Collections.Generic.List<Row> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                r.commandClickController?.SetContentIndex(i);
                r.leftArrowClickController?.SetContentIndex(i);
                r.rightArrowClickController?.SetContentIndex(i);
                r.dropDownClickController?.SetContentIndex(i);
            }
        }

        static void Open(Menu menu, Page page)
        {
            var list = menu.commandList;
            if (list == null || page.Open) return;
            page.Main.Clear();
            page.Hidden.Clear();
            for (int i = 0; i < list.Count; i++) page.Main.Add(list[i]);
            var parent = page.Entry.transform.parent;
            if (parent != null)
                for (int i = 0; i < parent.childCount; i++)
                    Hide(page, parent.GetChild(i).gameObject);
            foreach (var row in page.Main) if (row != null) Hide(page, row.gameObject);
            list.Clear();
            foreach (var row in page.Rows)
            {
                int type = TypeOf(row);
                if (row == null || !Shown(type)) continue;
                row.gameObject.SetActive(true);
                list.Add(row);
                if (SmartAuto.IsWho(type)) row.SetNameText(SmartAuto.MemberName(type));
                else if (SmartAuto.Rule(type) is { } rule) ShowRule(row, rule);
            }
            Renumber(list);
            page.Open = true;
            openMenu = menu;
            openPage = page;
            openedFrame = Time.frameCount;
            var scroll = menu.customScrollView?.ScrollRect;
            if (scroll != null) scroll.verticalNormalizedPosition = 1f;
            Select(menu, 0);
            Kit.Info($"[config] {Title(page)} page open: {list.Count} rows");
        }

        static void ShowRule(Row row, SmartAuto.RuleRow rule)
        {
            var names = row.NameList;
            if (names == null) return;
            names.Clear();
            for (int i = 0; i < rule.Choices.Length; i++) names.Add(SmartAuto.Choice(rule, i));
            row.targetIndex = SmartAuto.Chosen(rule);
            row.SetArrowChangeText(names[row.targetIndex]);
        }

        static string Title(Page page) => page.Parent == null ? page.Name : Title(page.Parent) + " > " + page.Name;

        static void Hide(Page page, GameObject go)
        {
            if (go == null || !go.activeSelf || page.Hidden.Contains(go)) return;
            foreach (var row in page.Rows) if (row != null && row.gameObject == go) return;
            go.SetActive(false);
            page.Hidden.Add(go);
        }

        static void Close(Menu menu, Page page, bool select = true)
        {
            var list = menu.commandList;
            if (!page.Open) return;
            page.Open = false;
            if (openPage == page) { openPage = page.Parent; if (openPage == null) openMenu = null; }
            foreach (var row in page.Rows) if (row != null) row.gameObject.SetActive(false);
            foreach (var go in page.Hidden) if (go != null) go.SetActive(true);
            page.Hidden.Clear();
            if (list == null) return;
            list.Clear();
            foreach (var row in page.Main) if (row != null) list.Add(row);
            Renumber(list);
            if (select) Select(menu, Math.Max(0, list.IndexOf(page.Entry)));
            Kit.Info($"[config] {Title(page)} page closed");
        }

        static void Select(Menu menu, int index)
        {
            var parent = menu.commandList.Count > 0 ? menu.commandList[0].transform.parent as RectTransform : null;
            if (parent != null) UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(parent);
            var cursor = menu.selectCursor;
            if (cursor == null) return;
            cursor.Index = index;
            menu.SelectCommand(cursor, default);
            menu.UpdateFocus();
        }

        // Confirm (or a click) on the Extra Options row or a submenu's row opens its page
        public static bool Action_Prefix(Menu __instance)
        {
            try
            {
                int t = TypeOf(__instance.SelectedCommand);
                Hooks.NoteOnce("config-action-" + t, () => $"[config] confirm on a type {t} row");
                if (!Opens(t)) return true;
                if (openedFrame == Time.frameCount) return false;   // the press that opened this page: not its first row's
                var page = OpenedBy(PageOf(__instance), __instance.SelectedCommand);
                if (page == null) Kit.Info("[config] Extra Options row confirmed on a menu without its page");
                if (page != null) Open(__instance, page);
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("config.page.open", e); return false; }
        }

        // Cancel on a page closes that page, not the Config screen: the game never sees that press
        public static void KeyDown_Postfix(MenuKey __0, ref bool __result)
        {
            if (!__result || __0 == null) return;
            if (openPage == null && closedFrame != Time.frameCount) return;
            if (__0.Pointer != MenuKey.Cancel.Pointer) return;
            try
            {
                if (openPage != null && closedFrame != Time.frameCount)   // one level a press, however often it is read
                {
                    // not on screen: the press isn't the page's (InitializeCommandList puts the main list back)
                    if (openMenu == null || !openMenu.gameObject.activeInHierarchy) return;
                    Close(openMenu, openPage);
                    closedFrame = Time.frameCount;
                }
                __result = false;   // and for the rest of this frame, whoever else reads Cancel
            }
            catch (Exception e) { Hooks.WarnOnce("config.page.cancel", e); }
        }

        // a row of ours: its name, and the game's left/right choice look
        public static void UseType_Postfix(Menu __instance, Row __0)
        {
            try
            {
                int t = TypeOf(__0);
                if (Opens(t))
                {
                    // a row that opens a page, like the game's Keyboard Settings: its name only
                    __0.SetNameText(t == ExtraOptionsType ? Words.ExtraOptionsName : SmartAuto.IsWho(t) ? SmartAuto.MemberName(t) : Groups[GroupOf(t)].Name);
                    __0.SetArrowChangeText("");   // the copied row's value text, else the prefab's "New Text"
                    __0.SetEnableArrowSelectType(false);
                    __0.SetEnableSliderType(false);
                    __0.SetEnbaleDropDownRoot(false);
                    return;
                }
                if (!Ours(t)) return;
                __instance.SetCommandNameList(__0);          // the game's (which clears it), then Names_Postfix
                __0.SetNameText(OurRows[OurRow(t)].Name);
                __0.SetEnableArrowSelectType(true);
            }
            catch (Exception e) { Hooks.WarnOnce("config.usetype", e); }
        }

        // the choices and the current one
        public static void Names_Postfix(Menu __instance, Row __0)
        {
            try
            {
                int t = TypeOf(__0);
                if (t == BattleMode && GameFeatures.HasAtb) ModeChoices(__instance, __0);
                else if (SmartAuto.Rule(t) is { } rule) ShowRule(__0, rule);
                else if (Multipliers.Row(t) is { } rate)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (int value in rate.Choices) names.Add(value + "%");
                    __0.targetIndex = Array.IndexOf(rate.Choices, rate.Percent);
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == SnesBackgroundsType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.BackgroundChoices) names.Add(name);
                    __0.targetIndex = Math.Clamp(Words.BackgroundIndex(Settings.BackgroundMode), 0, names.Count - 1);
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == InterfaceStyleType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (var theme in InterfaceThemes.All) names.Add(theme.Name);
                    __0.targetIndex = InterfaceThemes.SelectedIndex;
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == FontStyleType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    int native = names.Count;
                    if (native == 0) return;
                    nativeFontCounts[__0.Pointer] = native;
                    foreach (var choice in RetroMenuFonts.Choices) names.Add(choice.Name);
                    ShowBundledFont(__0, native);
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == FlashesType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.FlashesChoices) names.Add(name);
                    int index = (int)Settings.Flashes.Value;
                    __0.targetIndex = index >= 0 && index < names.Count ? index : 0;
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == AutoSpeedType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.AutoSpeedChoices) names.Add(name);
                    __0.targetIndex = Words.AutoSpeedIndex(Settings.AutoSpeed.Value);
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == BattleSpeedType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.BattleSpeedChoices) names.Add(name);
                    __0.targetIndex = Words.BattleSpeedIndex(Settings.BattleSpeed.Value);
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == EncounterFrequencyType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.EncounterChoices) names.Add(name);
                    __0.targetIndex = Words.EncounterIndex(EncounterConfig.Rate(__instance));
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == TypewriterType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.TypewriterChoices) names.Add(name);
                    __0.targetIndex = Words.TypewriterIndex(Settings.TypewriterSpeed.Value);
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == LevelUpRecoveryType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.LevelUpRecoveryChoices) names.Add(name);
                    __0.targetIndex = Settings.LevelUpRecovery.Value;
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == WindowColorType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.WindowColorChoices) names.Add(name);
                    __0.targetIndex = WindowColor.Custom ? 1 : 0;
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (IsWindowRow(t))
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    for (int v = 0; v <= WindowColor.Max; v++) names.Add(v.ToString());
                    __0.targetIndex = Math.Clamp(Channel(t).Value, 0, WindowColor.Max);
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (t == CrtFilterType)
                {
                    var names = __0.NameList;
                    if (names == null) return;
                    names.Clear();
                    foreach (string name in Words.DisplayChoices) names.Add(name);
                    __0.targetIndex = DisplayIndex;
                    __0.SetArrowChangeText(names[__0.targetIndex]);
                }
                else if (Ours(t)) OnOff(__0, OurRows[OurRow(t)].Entry().Value);
            }
            catch (Exception e) { Hooks.WarnOnce("config.names", e); }
        }

        static void OnOff(Row r, bool on)
        {
            var names = r.NameList;
            if (names == null) return;
            names.Clear();
            names.Add(Words.Off);   // the game's order for On/Off rows: Off 0, On 1
            names.Add(Words.On);
            r.targetIndex = on ? 1 : 0;
            r.SetArrowChangeText(names[r.targetIndex]);
        }

        static void ModeChoices(Menu menu, Row r)
        {
            var names = r.NameList;
            if (names == null) return;
            if (BnwNatb)
            {
                // BNW has no Active mode. Its nATB always uses Wait underneath, while Battle
                // Options offers the extra full Pause as the second visible choice.
                while (names.Count > 2) names.RemoveAt(names.Count - 1);
                if (names.Count < 2) return;
                names[Active] = Words.PauseName;
                r.targetIndex = Settings.Pause.Value ? Active : Wait;
                r.SetArrowChangeText(names[r.targetIndex]);
                if (Settings.Pause.Value) menu.SetDescriptionText((ConfigCommandType)BattleMode, Active);
                return;
            }
            if (names.Count == 2) names.Add(Words.PauseName);
            if (!Settings.Pause.Value) return;
            if (r.targetIndex == Wait)
            {
                r.targetIndex = Pause;
                r.SetArrowChangeText(Words.PauseName);
                menu.SetDescriptionText((ConfigCommandType)BattleMode, Pause);
            }
            else if (r.targetIndex == Active) Settings.Set(Settings.Pause, false);   // Active was chosen another way
        }

        // A bundled face is in use: the row shows it, not the game's font underneath
        static void ShowBundledFont(Row row, int native)
        {
            int choice = RetroMenuFonts.ChoiceOf(Settings.RetroMenuFont.Value);
            if (choice >= 0) row.targetIndex = native + choice;
        }

        // Every Font Style choice applies at once. The game's own choices (Modern/Classic) would
        // ask "Apply changes?" (SwichFont's popup) and then fade the screen out and in
        // (FastSwitchFont), or in a game save and reload the slot (LoadStart); the bundled
        // ones never did. Both now take the step straight away: the game's own choices through
        // the popup's Yes work (SetFont, SystemConfigManager.Save, FontManager.UpdateFont)
        // without the popup, the fade or the reload (decompiled, tools/decomp/font_switch).
        public static bool Arrow_Prefix(Menu __instance, Row __0, MenuKey __1)
        {
            if (Held(TypeOf(__0))) return false;
            try
            {
                if (TypeOf(__0) != FontStyleType || !nativeFontCounts.TryGetValue(__0.Pointer, out int native)) return true;
                var names = __0.NameList;
                if (names == null || names.Count < native || __1 == null) return true;
                int direction = __1.Pointer == MenuKey.Left.Pointer ? -1 :
                    __1.Pointer == MenuKey.Right.Pointer ? 1 : 0;
                if (direction == 0) return __0.targetIndex < native;
                int next = (__0.targetIndex + direction + names.Count) % names.Count;
                __0.targetIndex = next;
                __0.SetArrowChangeText(names[next]);
                if (next < native) UseNativeFont(__instance, next, names[next]);
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("config.fontarrow", e); return false; }
        }

        static void UseNativeFont(Menu menu, int index, string name)
        {
            var config = SystemConfig.Instance();
            var before = config?.FontType;
            menu.SelectedFontTypeIndex = index;
            menu.SelectedFontTypeName = name;
            menu.SetFont();                                    // SystemConfig.FontType, the game's mapping
            if (config == null || config.FontType == before) return;
            SystemConfigManager.Instance()?.Save();
            var fonts = FontManager.Instance;
            if (fonts != null) fonts.UpdateFont((Action)(() => { }));
            Kit.Info($"[config] game font {before} -> {config.FontType} ('{name}') without the Apply changes popup");
        }

        // The game puts the row back on its own font after some popups: keep a bundled face shown
        public static void DefaultFont_Postfix(Menu __instance)
        {
            try
            {
                var row = ModeRow(__instance, FontStyleType);
                if (row == null || !nativeFontCounts.TryGetValue(row.Pointer, out int native)) return;
                var names = row.NameList;
                if (names == null || names.Count <= native) return;
                ShowBundledFont(row, native);
                row.SetArrowChangeText(names[row.targetIndex]);
            }
            catch (Exception e) { Hooks.WarnOnce("config.fontdefault", e); }
        }

        // Left/Right on a row: the game has stepped the choice and applied its own
        public static void Arrow_Postfix(Menu __instance, Row __0)
        {
            try
            {
                int t = TypeOf(__0);
                if (Held(t)) return;
                if (t == BattleMode && GameFeatures.HasAtb)
                {
                    bool pause = __0.targetIndex == PauseChoice;
                    if (pause || BnwNatb) KeepWait();
                    Settings.Set(Settings.Pause, pause);
                }
                else if (SmartAuto.Rule(t) is { } rule) SmartAuto.Choose(rule, __0.targetIndex);
                else if (Multipliers.Row(t) is { } rate)
                {
                    int index = __0.targetIndex;
                    if ((uint)index < rate.Choices.Length) Settings.Set<int>(rate.Entry, rate.Choices[index]);
                }
                else if (t == SnesBackgroundsType) Settings.Set(Settings.SnesBackgroundMode, Words.BackgroundModeAt(__0.targetIndex));
                else if (t == InterfaceStyleType)
                {
                    int index = __0.targetIndex;
                    if (index >= 0 && index < InterfaceThemes.All.Count)
                        Settings.Set(Settings.InterfaceStyle, InterfaceThemes.All[index].Id);
                }
                else if (t == FontStyleType && nativeFontCounts.TryGetValue(__0.Pointer, out int native))
                {
                    int choice = __0.targetIndex - native;
                    Settings.Set(Settings.RetroMenuFont, choice >= 0 && choice < RetroMenuFonts.Choices.Count
                        ? RetroMenuFonts.Choices[choice].Font : MenuFont.Current);
                    if (__instance.SelectedCommand != null && __instance.SelectedCommand.Pointer == __0.Pointer)
                        __instance.SetDescriptionText(__instance.SwitchDescriptionText((ConfigCommandType)FontStyleType));
                }
                else if (t == FlashesType)
                {
                    int index = __0.targetIndex;
                    if (index >= 0 && index < Words.FlashesChoices.Length)
                        Settings.Set(Settings.Flashes, (PrKit.FlashLimiter.Level)index);
                }
                else if (t == AutoSpeedType)
                {
                    int index = __0.targetIndex;
                    if (index >= 0 && index < Words.AutoSpeedValues.Length)
                        Settings.Set(Settings.AutoSpeed, Words.AutoSpeedValues[index]);
                }
                else if (t == BattleSpeedType)
                {
                    int index = __0.targetIndex;
                    if (index >= 0 && index < Words.BattleSpeedValues.Length)
                        Settings.Set(Settings.BattleSpeed, Words.BattleSpeedValues[index]);
                }
                else if (t == EncounterFrequencyType)
                {
                    int index = __0.targetIndex;
                    if (index >= 0 && index < Words.EncounterRates.Length)
                        EncounterConfig.Set(__instance, Words.EncounterRates[index]);
                }
                else if (t == TypewriterType)
                {
                    int index = __0.targetIndex;
                    if (index >= 0 && index < Words.TypewriterChoices.Length)
                        Settings.Set<int>(Settings.TypewriterSpeed, index);   // not Set(int): that one clamps to 0-1
                }
                else if (t == LevelUpRecoveryType)
                {
                    int index = __0.targetIndex;
                    if ((uint)index < Words.LevelUpRecoveryChoices.Length) Settings.Set<int>(Settings.LevelUpRecovery, index);
                }
                else if (t == WindowColorType) Settings.Set(Settings.WindowColor, __0.targetIndex == 1);
                else if (IsWindowRow(t))
                {
                    int value = __0.targetIndex;
                    if (value < 0 || value > WindowColor.Max) return;
                    Settings.Set<int>(Channel(t), value);   // not Set(int): that one clamps to 0-1
                    // mixing a colour is choosing Custom: the Window Color row shows it at once
                    Settings.Set(Settings.WindowColor, true);
                    var row = ModeRow(__instance, WindowColorType);
                    if (row != null && row.targetIndex != 1 && row.NameList?.Count > 1)
                    {
                        row.targetIndex = 1;
                        row.SetArrowChangeText(row.NameList[1]);
                    }
                }
                else if (t == CrtFilterType) SetDisplay(__0.targetIndex);
                else if (Ours(t)) Settings.Set(OurRows[OurRow(t)].Entry(), __0.targetIndex == 1);
            }
            catch (Exception e) { Hooks.WarnOnce("config.arrow", e); }
        }

        // Display: Modern (0, no grid), Pixel Perfect (1, the grid only) or CRT (2, the grid with scanlines)
        internal static int DisplayIndex => Settings.CrtFilter.Value ? (Settings.CrtGridOnly.Value ? 1 : 2) : 0;

        internal static void SetDisplay(int index)
        {
            if (index < 0 || index > 2) return;
            if (index > 0) Settings.Set(Settings.CrtGridOnly, index == 1);
            Settings.Set(Settings.CrtFilter, index > 0);
        }

        // Pause is Wait in the game's own config (saved as Wait, and Wait's menus stop time)
        internal static void KeepWait()
        {
            if (!GameFeatures.HasAtb) return;
            ConfigClient.Instance()?.SetBattleMode(Wait);
            var sys = SystemConfig.Instance();
            if (sys != null) sys._ATBBattleType_k__BackingField = ATBBattleType.Wait;
        }

        // --- help lines ---------------------------------------------------------------------------

        static string PauseText => Words.ModeHeader + Environment.NewLine + Words.PauseHelp;

        // Battle Mode's help for a choice (the game's has Wait's and Active's)
        public static void ModeText_Postfix(Menu __instance, ConfigCommandType __0, int __1, ref string __result)
        {
            try
            {
                if ((int)__0 != BattleMode || __1 != PauseChoice) return;
                __result = PauseText;
                __instance.SetDescriptionText(__result);
            }
            catch (Exception e) { Hooks.WarnOnce("config.modetext", e); }
        }

        // the help line of the row under the cursor
        public static void Describe_Postfix(Menu __instance, ConfigCommandType __0, ref string __result)
        {
            try
            {
                int t = (int)__0;
                if (Held(t)) __result = OptionRules.Help;
                else if (t == SnesBackgroundsType) __result = Words.SnesBackgroundsHelp;   // names the pack, known only once SnesArt starts
                else if (Ours(t)) __result = OurRows[OurRow(t)].Help;
                else if (t == ExtraOptionsType) __result = Words.ExtraOptionsHelp;
                else if (Opens(t)) __result = GroupHelp(t);
                else if (t == FontStyleType && nativeFontCounts.TryGetValue(ModeRow(__instance, FontStyleType)?.Pointer ?? IntPtr.Zero, out int native)
                         && ModeRow(__instance, FontStyleType)?.targetIndex >= native) __result = Words.MenuFontHelp;
                else if (GameFeatures.HasAtb && t == BattleMode && ModeRow(__instance)?.targetIndex == PauseChoice) __result = PauseText;
            }
            catch (Exception e) { Hooks.WarnOnce("config.describe", e); }
        }

        static Row ModeRow(Menu menu)
            => ModeRow(menu, BattleMode);

        static Row ModeRow(Menu menu, int type)
        {
            var list = menu.commandList;
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
                if (TypeOf(list[i]) == type) return list[i];
            return null;
        }

        internal static string StepFont(bool right)
        {
            foreach (var menu in Resources.FindObjectsOfTypeAll<Menu>())
            {
                if (menu == null || !menu.gameObject.scene.IsValid() || !menu.gameObject.activeInHierarchy) continue;
                var row = ModeRow(menu, FontStyleType);
                if (row == null) continue;
                menu.SwitchArrowSelectTypeProcess(row, right ? MenuKey.Right : MenuKey.Left);
                return $"font style '{row.GetArrowChangeText()?.text}' index {row.targetIndex} of {row.NameList?.Count ?? 0}; bundled {Settings.RetroMenuFont.Value}";
            }
            return "error: no active Font Style row";
        }

        public override string Check() => "";

        internal static string CursorToEntry()
        {
            foreach (var menu in Resources.FindObjectsOfTypeAll<Menu>())
            {
                if (menu == null || !menu.gameObject.scene.IsValid() || !menu.gameObject.activeInHierarchy) continue;
                var page = PageOf(menu);
                if (page == null) continue;
                if (page.Open) return "error: the Extra Options page is open";
                int at = menu.commandList.IndexOf(page.Entry);
                if (at < 0) return "error: no Extra Options row in the list";
                Select(menu, at);
                return $"cursor on Extra Options, row {at} of {menu.commandList.Count}";
            }
            return "error: no open Config menu with an Extra Options row";
        }

        // The cursor on any row of ours by its name, setting key or type, its submenu opened on the way: a test
        // needn't know where a row sits ("bo menu row Reduce Flashes")
        internal static string CursorToRow(string wanted)
        {
            foreach (var menu in Resources.FindObjectsOfTypeAll<Menu>())
            {
                if (menu == null || !menu.gameObject.scene.IsValid() || !menu.gameObject.activeInHierarchy) continue;
                var root = PageOf(menu);
                if (root == null) continue;
                foreach (var on in AllPages(root))
                    foreach (var row in on.Rows)
                    {
                        int t = TypeOf(row), at = OurRow(t), group = GroupOf(t);
                        if (at < 0 && group < 0) continue;
                        if (!Shown(t)) continue;
                        string name = at >= 0 ? OurRows[at].Name : SmartAuto.IsWho(t) ? SmartAuto.MemberName(t) : Groups[group].Name;
                        if (!Is(wanted, t, name, at >= 0 ? KeyOf(t) : SmartAuto.IsWho(t) ? "SmartWho" + (t - SmartAuto.WhoType + 1) : Groups[group].Key)) continue;
                        CloseAll(menu, root);
                        if (SmartAuto.Rule(t) != null) OpenedBy(root, on.Entry);   // the party member last opened, or the first
                        OpenTo(menu, on);
                        Select(menu, menu.commandList.IndexOf(row));
                        return $"cursor on {Title(on)} > {name}";
                    }
                return $"error: no row '{wanted}' offered here";
            }
            return "error: no open Config menu with an Extra Options row";
        }

        static bool Is(string wanted, int type, string name, string key)
            => wanted == type.ToString() || string.Equals(wanted, name, StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(wanted, key, StringComparison.OrdinalIgnoreCase);

        // --- test (TestCommands: "bo menu") --------------------------------------------------------

        internal static string Describe()
        {
            // every Config page, hidden ones too (the screen opens on its page list)
            var menus = Resources.FindObjectsOfTypeAll<Menu>();
            if (menus == null || menus.Length == 0) return $"no Config menu (menus set up {MenusSeen}, rows added {RowsAdded})";
            var lines = new List<string>();
            // first, the menu on screen in one short line (the harness's transcript cuts long replies)
            foreach (var m in menus)
            {
                if (m == null || !m.gameObject.scene.IsValid() || !m.gameObject.activeInHierarchy) continue;
                var p = PageOf(m);
                if (p == null) continue;
                var sel = m.SelectedCommand;
                lines.Add($"on screen '{m.name}': {m.commandList?.Count ?? 0} rows, cursor {m.selectCursor?.Index ?? -1} on type {TypeOf(sel)} " +
                          $"'{sel?.NameText?.text}' = '{sel?.GetArrowChangeText()?.text}', Extra Options page {(p.Open ? "open" : "closed")}" +
                          (openMenu != null && openMenu.Pointer == m.Pointer && openPage != null ? $", at {Title(openPage)}" : ""));
            }
            foreach (var m in menus)
            {
                if (m == null || !m.gameObject.scene.IsValid()) continue;   // prefabs, not in a scene
                var list = m.commandList;
                var types = new List<string>();
                if (list != null) for (int i = 0; i < list.Count; i++) types.Add(TypeOf(list[i]).ToString());
                var page = PageOf(m);
                lines.Add($"menu '{m.name}' active {m.gameObject.activeInHierarchy}: {list?.Count ?? 0} rows, types [{string.Join(" ", types)}], " +
                          $"selected {TypeOf(m.SelectedCommand)} cursor {m.selectCursor?.Index ?? -1}, Extra Options page {(page == null ? "none" : page.Open ? $"open ({page.Rows.Count} submenus)" : $"closed ({page.Rows.Count} submenus)")}");
                if (list == null || GameFeatures.HasAtb && !types.Contains(BattleMode.ToString())) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var r = list[i];
                    int t = TypeOf(r);
                    if (t > BattleMessage + 2 && !Ours(t) && t != FontStyleType && !Opens(t)) continue;
                    var rt = r.GetComponent<RectTransform>();
                    var names = r.NameList;
                    lines.Add($"  [{i}] type {t} '{r.NameText?.text}' = '{r.GetArrowChangeText()?.text}' index {r.targetIndex} of " +
                              $"{names?.Count ?? 0} ({Join(names)}) parent '{r.transform.parent?.name}' " +
                              $"sibling {r.transform.GetSiblingIndex()} active {r.gameObject.activeSelf} size {rt?.rect.width:0}x{rt?.rect.height:0} y {rt?.anchoredPosition.y:0}");
                }
                var p = list.Count > 0 ? list[0].transform.parent : null;
                if (p != null)
                {
                    var comps = new List<string>();
                    foreach (var c in p.GetComponents<Component>()) comps.Add(c.GetIl2CppType().Name);
                    var prt = p.GetComponent<RectTransform>();
                    lines.Add($"  parent '{p.name}' [{string.Join(", ", comps)}] size {prt?.rect.width:0}x{prt?.rect.height:0} children {p.childCount}");
                }
                var d = m.descriptionText;
                lines.Add($"  help: '{d?.text?.Replace("\n", " | ").Replace("\r", "")}'");
            }
            return string.Join("\n", lines);
        }

        static string Join(Il2CppSystem.Collections.Generic.List<string> names)
        {
            if (names == null) return "";
            var parts = new List<string>();
            for (int i = 0; i < names.Count; i++) parts.Add(names[i]);
            return string.Join("/", parts);
        }
    }
}
