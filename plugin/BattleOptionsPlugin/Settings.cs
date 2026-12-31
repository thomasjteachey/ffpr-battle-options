using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Last.Management;
using PrKit;

namespace BattleOptions
{
    enum MenuFont { Current, Snes, Gba, Ff6Snes, AdvanceEu, Ff4Sfc, Ff5Snes, Ff1Nes, Ff2Nes, Ff3Famicom, DawnOfSouls, AdvanceDs }

    // Settings are kept in BepInEx/config/prmod.battleoptions.cfg [Settings] and changed in
    // the game's Config menu (ConfigMenu.cs). A test run never writes the file.
    static class Settings
    {
        internal static ConfigFile File;
        internal static ConfigEntry<bool> Pause, CastBars, EnemyStatus, EnemyGlow;
        // Choice: a mod's rules can hold it (RunRules)
        internal static Choice<bool> EnemyAtb, TurnOrder, EnemyHp, EnemyMp, EnemyElements, EnemyItems, FreeRespec;
        internal static ConfigEntry<bool> SnesArt, SnesParty, SnesEnemies, SnesTiles, SnesBattleUi, LegacySnesBackgrounds;
        internal static ConfigEntry<int> SnesBackgroundMode;
        internal static ConfigEntry<MenuFont> RetroMenuFont;
        internal static ConfigEntry<string> InterfaceStyle;
        internal static ConfigEntry<PrKit.FlashLimiter.Level> Flashes;
        internal static Choice<float> AutoSpeed, BattleSpeed, EncounterFrequency;
        internal static ConfigEntry<bool> CombatLog, BattleSummary, SaveActions;
        internal static Choice<bool> TagIn;
        internal static ConfigEntry<int> TypewriterSpeed;
        internal static ConfigEntry<bool> WindowColor;
        internal static ConfigEntry<int> WindowRed, WindowGreen, WindowBlue;
        internal static ConfigEntry<bool> CrtFilter, CrtGridOnly, CrtFill, CrtMatchField;
        internal static ConfigEntry<bool> HighContrastMap;
        internal static ConfigEntry<bool> PartyFollowers;
        internal static Choice<bool> SmoothWalking;
        internal static ConfigEntry<bool> AlwaysWalk;
        internal static Choice<bool> SmartAuto;
        internal static Choice<bool> Missables, NewGamePlus;
        internal static Choice<bool> DamageCap, HealingCap, MaxHpCap, MaxMpCap;                 // Limits
        internal static Choice<bool> SplitExp, SplitPoints, FallenEarn, BenchEarns;             // BattleRewards
        internal static Choice<int> LevelUpRecovery;
        internal static ConfigEntry<float> CrtScanlines, CrtMask, CrtSharpness, CrtBrightness, CrtLines;
        internal static ConfigEntry<int> CrtMenuPixels;
        // 3: a background pack on the remaster's layout (SnesArt.PackOffered). Not 2: a saved 2 (the former Cropped
        // choice) stays enabled after an upgrade, as On.
        internal const int BackgroundOff = 0, BackgroundOn = 1, BackgroundPack = 3;
        internal static int BackgroundMode => Allowed(SnesBackgroundMode?.Value ?? BackgroundOff);
        static int Allowed(int mode) => mode == BackgroundPack ? (BattleOptions.SnesArt.PackOffered ? BackgroundPack : BackgroundOn) : Math.Clamp(mode, BackgroundOff, BackgroundOn);

        internal static void Bind(ConfigFile cfg)
        {
            File = cfg;
            if (GameFeatures.HasAtb)
            {
                Pause = cfg.Bind("Settings", "PauseMode", false,
                    "Battle Mode: Pause. As Wait, and every ATB gauge, cast time and status timer (Regen, Poison, Stop...) also stops while a command is being chosen or an action plays out. " +
                    "Time runs during escape attempts. " +
                    "Chosen in the game's Config menu (Battle Mode: Wait / Active / Pause).");
                CastBars = cfg.Bind("Settings", "CastBars", true,
                    "A character's ATB gauge drains through the wait between a chosen command and its action. Config menu: Cast Bars.");
                EnemyAtb = cfg.Bind("Settings", "EnemyAtb", true,
                    "Each enemy's ATB gauge is shown under it. Config menu: Enemy ATB.");
                TurnOrder = cfg.Bind("Settings", "TurnOrder", false,
                    "A column of the party's and the enemies' sprites down the right edge of the battle, in the order they are expected to act, soonest at the top. Config menu: Turn Order.");
            }
            CombatLog = cfg.Bind("Settings", "CombatLog", false,
                "Record actions, targets, damage, healing, MP costs and status changes. In battle, choose Combat Log on " + Words.CombatLogPage + ".");
            SmartAuto = cfg.Bind("Settings", "SmartAutoBattle", true,
                "Characters follow the rules set for them under [SmartAuto] in auto-battle. Off: the game's own auto-battle for everyone; the rules are kept. With no rules set, on and off are the same.");
            BattleSummary = cfg.Bind("Settings", "BattleSummary", false,
                "With the victory screen, a window with one line per party member: damage dealt, HP healed, damage taken and the biggest single hit in that battle. Config menu: Battle Summary.");
            if (Game.Current == PrGame.FF6)
                TagIn = cfg.Bind("Settings", "TagIn", false,
                    "Wherever the story lets you change the party, a battle command under Defend that trades the character whose turn it is for one who isn't in the party. Config menu: Tag In.");
            SaveActions = cfg.Bind("Settings", "SaveActions", true,
                "On the Save screen, Copy (Left) and Delete (Right) for the highlighted file. Config menu: Save File Actions.");
            EncounterFrequency = cfg.Bind("Settings", "EncounterFrequency", 1f,
                "Random encounter pacing: 0, 0.25, 0.5, 1, 2, 4 or 10. Use -1 for a battle on every eligible step.");
            EnemyHp = cfg.Bind("Settings", "EnemyHp", false,
                "Each enemy's HP is shown under it. Config menu: Enemy HP.");
            EnemyMp = cfg.Bind("Settings", "EnemyMp", false,
                "Each enemy's MP is shown under it. Config menu: Enemy MP.");
            EnemyStatus = cfg.Bind("Settings", "EnemyStatus", false,
                "While the cursor is on an enemy: the status effects on it now. Config menu: Enemy Status.");
            if (EnemyInfo.ElementsOffered)
                EnemyElements = cfg.Bind("Settings", "EnemyWeaknesses", false,
                    "While the cursor is on an enemy: its elemental weaknesses, resistances, absorptions and immunities, and the statuses it is immune to. Config menu: Enemy Weaknesses.");
            if (GameFeatures.HasEnemyItems)
                EnemyItems = cfg.Bind("Settings", "EnemyStealDrop", false,
                    "While the cursor is on an enemy: what can be stolen from it and what it drops. Config menu: Enemy Steal/Drop.");
            if (GameFeatures.HasEnemyGlow)
                EnemyGlow = cfg.Bind("Settings", "EnemyStatusGlow", true,
                    "Enemy status visuals match the party's. In FF VI, this also shows a flashing afterimage for Image. Config menu: Enemy Status Glow.");
            if (GameFeatures.HasEsperRespec)
            {
                FreeRespec = cfg.Bind("Settings", "FreeElRespec", false,
                    "Brave New World only: on the esper screen's EL row, Shortcut (Q) twice refunds every EL that character has spent, for free, to spend again. " +
                    "Config menu: Free EL Respec (shown only with Brave New World).");
                PublishFreeRespec();
                FreeRespec.Entry.SettingChanged += (_, __) => PublishFreeRespec();
            }
            if (GameFeatures.HasSnesArt)
            {
                SnesArt = cfg.Bind("Settings", "SnesGraphics", false,
                    "Legacy SNES Graphics setting. Its saved value initializes the separate party and enemy sprite settings on upgrade.");
                SnesBattleUi = cfg.Bind("Settings", "SnesBattleUi", false,
                    "Legacy SNES Menus setting. It initializes InterfaceStyle on upgrade.");
                LegacySnesBackgrounds = cfg.Bind("Settings", "SnesBattleBackgrounds", false,
                    "Legacy SNES battle background switch. The SNES Battle Backgrounds mode replaces this setting.");
            }
            if (GameFeatures.HasSnesArt || GameFeatures.HasNesArt) BindArt(cfg);
            InterfaceStyle = cfg.Bind("Settings", "InterfaceStyle",
                SnesBattleUi?.Value == true ? InterfaceThemes.LegacyId : InterfaceThemes.DefaultId,
                "Menu layout and frame: pr, ff6, ff5, ff4, or an installed interface pack's ID.");
            RetroMenuFont = cfg.Bind("Settings", "MenuFont", MenuFont.Current,
                "Current uses the game's own font (Modern or Classic in its Config). The others are fonts from the original releases.");
            BindCrt(cfg);
            if (BattleOptions.PartyFollowers.Offered)
                PartyFollowers = cfg.Bind("Settings", "PartyFollowers", false,
                    "On the field, the rest of the party walks behind the leader. Any dialogue or event, a vehicle and the airship put them back inside the leader. Config menu: Party Followers.");
            SmoothWalking = cfg.Bind("Settings", "SmoothWalking", true,
                "true: the party moves a whole number of pixels every frame on the field, and on 60/120 Hz screens the game waits for the refresh. " +
                "false: the game's own movement; Extra Options leaves walking speed and vsync alone, for use with another mod that sets them. " +
                "Config menu: Smooth Walking.");
            AlwaysWalk = cfg.Bind("Settings", "AlwaysWalk", false,
                "Characters on the field keep stepping while they stand still, at the same steady pace as while they move: the party, its followers and everyone else, as in the early Dragon Quest games. " +
                "Stepping pauses throughout events, dialogue and choices. Poses and other animations in scenes play as they are. Config menu: Always Walk Animation.");
            Missables = cfg.Bind("Settings", "Missables", false,
                "Guide on the main menu (Shortcut) with spoiler-free route hints, exploration progress and missable warnings.");
            NewGamePlus = cfg.Bind("Settings", "NewGamePlus", true,
                "With a finished file in the save list, New Game on the title asks whether to start over with that file's levels, abilities, items and gil. Config menu: New Game+.");
            HighContrastMap = cfg.Bind("Settings", "HighContrastMap", false,
                "The world map's minimap drawn opaque in stronger colours (darker water, brighter land), with a larger party marker. Config menu: High Contrast Map.");
            Flashes = cfg.Bind("Settings", "ReduceFlashes", PrKit.FlashLimiter.Level.Off,
                "Reduce Flashes (photosensitivity): Off; Worst = the bright full-screen battle flashes and bright white event flashes; " +
                "Most = every battle background flash, the critical-hit flash and every event screen flash. Effects keep their timing. Config menu: Reduce Flashes.");
            BindLimits(cfg);
            AutoSpeed = cfg.Bind("Settings", "AutoBattleSpeed", PrKit.AutoBattleSpeed.GameMultiplier,
                "How fast a battle runs while auto-battle is on, as a multiple of normal speed: 1, 1.5 (the game's own), 2 or 4. " +
                "Config menu: Auto-Battle Speed.");
            BattleSpeed = cfg.Bind("Settings", "ExtraBattleSpeed", 1f,
                "How fast every battle runs, as a multiple of normal speed: 1 (the game's own), 1.5, 2 or 4. " +
                "Multiplies with Auto-Battle Speed while auto-battle is on (2 here and 1.5 there = 3). Config menu: Extra Battle Speed.");
            // a saved value that is no longer a choice (3x before 0.5.16, or a hand edit) runs as the choice the menu shows
            if (AutoSpeed.Value != Words.AutoSpeedValues[Words.AutoSpeedIndex(AutoSpeed.Value)])
                AutoSpeed.Entry.Value = Words.AutoSpeedValues[Words.AutoSpeedIndex(AutoSpeed.Value)];
            if (BattleSpeed.Value != Words.BattleSpeedValues[Words.BattleSpeedIndex(BattleSpeed.Value)])
                BattleSpeed.Entry.Value = Words.BattleSpeedValues[Words.BattleSpeedIndex(BattleSpeed.Value)];
            TypewriterSpeed = cfg.Bind("Settings", "TypewriterText", 0,
                "Message window letters typed out one by one: 0 Off (pages appear whole, the game's own), 1 Slow, 2 Normal, 3 Fast. " +
                "A press shows the rest of the page. Config menu: Typewriter Text.");
            WindowColor = cfg.Bind("Settings", "WindowColor", false,
                "Window Color: false = each Interface Style's own window colour; true = WindowRed/WindowGreen/WindowBlue. Config menu: Window Color.");
            WindowRed = cfg.Bind("Settings", "WindowRed", BattleOptions.WindowColor.DefaultRed,
                "Window Color's red, 0 to 31 (as on the SNES). Config menu: Window Red.");
            WindowGreen = cfg.Bind("Settings", "WindowGreen", BattleOptions.WindowColor.DefaultGreen,
                "Window Color's green, 0 to 31. Config menu: Window Green.");
            WindowBlue = cfg.Bind("Settings", "WindowBlue", BattleOptions.WindowColor.DefaultBlue,
                "Window Color's blue, 0 to 31. Config menu: Window Blue.");
            // FF5 SNES and FF2 NES now share FF6's and FF1's choices.
            if (RetroMenuFonts.Merged(RetroMenuFont.Value) != RetroMenuFont.Value)
                RetroMenuFont.Value = RetroMenuFonts.Merged(RetroMenuFont.Value);
            // Snes (Jersey 15) and Gba (Tiny5) are no longer offered: back to the game's own font
            if (RetroMenuFonts.ChoiceOf(RetroMenuFont.Value) < 0 && RetroMenuFont.Value != MenuFont.Current)
                RetroMenuFont.Value = MenuFont.Current;
        }

        // Limits (Limits.cs) and EXP and Level Ups (BattleRewards.cs): every default is what the game does by itself
        static void BindLimits(ConfigFile cfg)
        {
            DamageCap = cfg.Bind("Limits", "DamageCap", true,
                "true: one hit does at most the game's own limit (9,999). false: up to 999,999, for the party and the enemies. Config menu: Damage Cap.");
            HealingCap = cfg.Bind("Limits", "HealingCap", true,
                "true: one heal restores at most the game's own limit (9,999). false: up to 999,999. Config menu: Healing Cap.");
            MaxHpCap = cfg.Bind("Limits", "MaxHpCap", true,
                "true: max HP stops at the game's own limit (9,999; 999 in FF I). false: it can reach 99,999. Config menu: Max HP Cap.");
            if (Limits.HasMp)
                MaxMpCap = cfg.Bind("Limits", "MaxMpCap", true,
                    "true: max MP stops at the game's own limit (999). false: it can reach 9,999. Config menu: Max MP Cap.");
            LevelUpRecovery = cfg.Bind("Growth", "LevelUpRecovery", RewardRules.KeepAmount, new ConfigDescription(
                "What a level-up (in FF II: a raised maximum) does to current HP and MP: 0 nothing (the games' own), 1 refills them, " +
                "2 keeps the same percentage of the maximum. Config menu: " + Words.LevelUpRecoveryName + ".",
                new AcceptableValueRange<int>(RewardRules.KeepAmount, RewardRules.KeepShare)));
            if (BattleRewards.HasExp)
                SplitExp = cfg.Bind("Growth", "SplitExp", true,
                    "true: a battle's EXP is divided among the characters who earn it. false: each of them gets all of it. Config menu: Split EXP.");
            if (BattleRewards.HasPoints)
                SplitPoints = cfg.Bind("Growth", "SplitAbilityPoints", false,
                    "false: each character who earns them gets all of a battle's ability points. true: they are divided. Config menu: " + Words.SplitPointsName + ".");
            FallenEarn = cfg.Bind("Growth", "FallenEarn", false,
                "true: characters who end a battle KO'd or petrified are rewarded like the others. Config menu: " + Words.FallenEarnName + ".");
            if (BattleRewards.HasBench)
                BenchEarns = cfg.Bind("Growth", "BenchEarns", false,
                    "true: recruited characters outside the party earn EXP and Magic AP from every battle too. Config menu: Benched Allies Earn.");
        }

        // Display (PixelCrt.cs): one Config menu row, Modern / Pixel Perfect / CRT; the rest is tuned in the file.
        // CrtFilter is the whole-pixel grid, PixelGridOnly leaves its scanlines out: Modern = grid off, Pixel Perfect =
        // grid only, CRT = grid with scanlines (CRT needs the grid).
        static void BindCrt(ConfigFile cfg)
        {
            CrtFilter = cfg.Bind("Settings", "CrtFilter", false,
                "The field, world map and battles on one whole-pixel grid (every pixel the same size on screen), with CRT scanlines unless PixelGridOnly. Menus: MenuPixels below. Config menu: Display (Pixel Perfect or CRT).");
            CrtGridOnly = cfg.Bind("CRT", "PixelGridOnly", false,
                "true: only the whole-pixel grid, no scanlines or mask (Config menu: Display Pixel Perfect; false with CrtFilter: CRT).");
            CrtFill = cfg.Bind("CRT", "Fill", false,
                "false: the largest whole-pixel size that fits the screen (black borders). true: the nearest whole-pixel size, cropping the edges if it is larger.");
            CrtMatchField = cfg.Bind("CRT", "MatchFieldPixels", true,
                "true: battles and the world map use the field's pixel size, so a battle's edges go off screen (its picture is larger than the field's). false: each scene at its own largest fit.");
            CrtMenuPixels = cfg.Bind("CRT", "MenuPixels", 2,
                "Menus, text and damage numbers: 0 as the game draws them (no scanlines), 1 on the game's own pixel grid, 2 on a grid of half-size pixels (sharper text). With 1 and 2, menu sprites and the console fonts are drawn at whole pixels of that grid (PixelMenus.cs), and CRT gives them the scanlines.");
            CrtScanlines = cfg.Bind("CRT", "Scanlines", 0.7f, "Scanline strength, 0 (none) to 1 (full beam shape).");
            CrtMask = cfg.Bind("CRT", "Mask", 0.25f, "Aperture-grille mask strength, 0 to 1 (only where a game pixel is at least 3 screen pixels).");
            CrtSharpness = cfg.Bind("CRT", "Sharpness", 3f, "Horizontal sharpness between pixels: 1 soft, 8 nearly hard edges.");
            CrtBrightness = cfg.Bind("CRT", "Brightness", 1.45f, "Brightness after scanlines and mask (they darken the picture).");
            CrtLines = cfg.Bind("CRT", "WorldMapLines", 180f, "The world map (drawn at 540 lines) is cut to about this many lines; 180 matches the field's pixels, 540 keeps its own.");
        }

        static void BindArt(ConfigFile cfg)
        {
            string prefix = GameFeatures.HasNesArt ? "Nes" : "Snes";
            bool legacy = SnesArt?.Value == true;
            SnesParty = cfg.Bind("Settings", prefix + "PartySprites", legacy,
                Words.SnesPartyHelp);
            SnesEnemies = cfg.Bind("Settings", prefix + "EnemySprites", legacy,
                $"Original {GameFeatures.ArtSystem} enemy sprites. Config menu: {Words.SnesEnemiesName}.");
            SnesTiles = cfg.Bind("Settings", prefix + "Tiles", false,
                $"Original {GameFeatures.ArtSystem} tiles on field and world maps (the art comes with the mod). Config menu: {Words.SnesTilesName}.");
            SnesBackgroundMode = cfg.Bind("Settings", prefix + "BattleBackgroundMode",
                LegacySnesBackgrounds?.Value == true ? BackgroundOn : BackgroundOff,
                $"{Words.SnesBackgroundsName} mode: 0 Off, 1 On (show the full image), 3 the bundled background pack on the remaster's own layout (FF IV: SNES Extended; FF V: metalliguy's SNES Backgrounds).");
        }

        // Brave New World reads it from the AppDomain (the two mods share no code): BnwPlugin/EsperMenu.cs
        internal static void PublishFreeRespec() => AppDomain.CurrentDomain.SetData("pr.battleoptions.freerespec", FreeRespec.Value);

        internal static void Set(ConfigEntry<int> entry, int value)
            => Write(entry, Allowed(value));

        internal static void Set<T>(ConfigEntry<T> entry, T value) => Write(entry, value);

        internal static void Set<T>(Choice<T> choice, T value) => Write(choice?.Entry, value);

        static void Write<T>(ConfigEntry<T> entry, T value)
        {
            if (entry == null || System.Collections.Generic.EqualityComparer<T>.Default.Equals(entry.Value, value)) return;
            if (TestRun.Running) File.SaveOnConfigSet = false;
            entry.Value = value;
            Kit.Info($"[settings] {entry.Definition.Key} = {value}{(TestRun.Running ? " (test run: not saved)" : "")}");
        }
    }

    // The rows' words. The game's own On/Off and Battle Mode texts come from its message tables (every
    // language); the mod's own are English.
    static class Words
    {
        internal const string PauseName = "Pause";
        internal const string CastBarsName = "Cast Bars";
        internal const string EnemyAtbName = "Enemy ATB";
        internal const string PauseHelp = "ATB gauges, cast times and status timers pause while you choose a command or an action plays out. Time runs while you try to escape.";
        internal const string CastBarsHelp = "Show the wait between a chosen command and its action on the character's ATB gauge.";
        internal const string EnemyAtbHelp = "Show each enemy's ATB gauge under it.";
        internal const string TurnOrderName = "Turn Order";
        internal const string TurnOrderHelp = "Show the party and the enemies down the right edge of the battle in the order they are expected to act.";
        internal const string BattleSummaryName = "Battle Summary";
        internal const string BattleSummaryHelp = "Show each party member's damage dealt, healing, damage taken and biggest hit with the victory screen.";
        internal const string BattleSummaryDealt = "Damage", BattleSummaryHealed = "Healing", BattleSummaryTaken = "Taken", BattleSummaryTop = "Top Hit";
        internal const string SmartAutoName = "Smart Auto-Battle";
        internal const string SmartAutoHelp = "Rules each character follows in auto-battle. When none applies, they repeat their last command as usual.";
        internal const string SmartSwitchName = SmartAutoName;
        internal const string SmartSwitchHelp = "Off: everyone uses the game's own auto-battle. The rules set below are kept.";
        internal const string SmartNotUsed = "Not in use now: ";
        internal const string SmartNobodyHelp = "Nothing set: this character repeats their last command in auto-battle.";
        internal const string SmartReviveName = "Revive", SmartReviveHelp = "Raise a fallen ally.";
        internal const string SmartHealName = "Heal Below", SmartHealHelp = "Heal an ally whose HP is under this share.";
        internal const string SmartCureName = "Cure Statuses", SmartCureHelp = "Cure an ally of ailments such as Poison, Blind or Silence.";
        internal const string SmartWeaknessName = "Attack Weakness", SmartWeaknessHelp = "Cast the strongest spell an enemy is weak to.";
        internal const string SmartKeepMpName = "Keep MP", SmartKeepMpHelp = "Fight instead of casting attack spells when MP is under this share. Healing can still use it.";
        internal const string SmartKeepMpHelpCharges = "Fight instead of casting attack spells when a spell level's MP is under this share. Healing can still use it.";
        internal const string SmartItemsName = "Use Items", SmartItemsHelp = "Let Revive, Heal Below and Cure Statuses use items when no spell will do. Elixirs are kept.";
        internal const string RetryBattleName = "Retry Battle";
        internal const string RetryBattleAsk = "Start this battle again?\nYour party and items will be as they were when it began.";
        internal const string TagInName = "Tag In";
        internal const string TagInHelp = "Adds a command under Defend that trades the character for one outside the party, for that battle.";
        internal const string EnemyHpName = "Enemy HP";
        internal const string EnemyMpName = "Enemy MP";
        internal const string EnemyStatusName = "Enemy Status";
        internal const string EnemyElementsName = "Enemy Weaknesses";
        internal const string EnemyItemsName = "Enemy Steal/Drop";
        internal const string EnemyHpHelp = "Show each enemy's HP under it.";
        internal const string EnemyMpHelp = "Show each enemy's MP under it, alongside its HP.";
        internal const string EnemyStatusHelp = "When you target an enemy, show the status effects on it now.";
        internal const string EnemyElementsHelp = "When you target an enemy, show its elemental weaknesses, resistances and immunities, and the statuses it is immune to.";
        internal const string EnemyItemsHelp = "When you target an enemy, show what you can steal from it and what it drops.";
        internal const string EnemyGlowName = "Enemy Status Glow";
        internal const string EnemyGlowHelp = "Outline an enemy under Haste, Stop, Slow, Protect, Shell or Reflect in the party's status colours.";
        internal const string EnemyGlowHelpFF6 = "Match the party's status outlines and show a flashing afterimage while an enemy has Image.";
        internal const string FreeRespecName = "Free EL Respec";
        internal static string SnesPartyName => $"{GameFeatures.ArtSystem} Party Sprites";
        internal static string SnesEnemiesName => $"{GameFeatures.ArtSystem} Enemy Sprites";
        internal static string SnesTilesName => $"{GameFeatures.ArtSystem} Tiles";
        internal static string SnesBackgroundsName => $"{GameFeatures.ArtSystem} Battle Backgrounds";
        internal const string InterfaceStyleName = "Interface Style";
        internal const string CrtFilterName = "Display";
        internal const string SmoothWalkingName = "Smooth Walking";
        internal const string SmoothWalkingHelp = "The party moves evenly on the field, without stutter. Off uses the game's own movement, or another mod's.";
        internal const string AlwaysWalkName = "Always Walk Animation";
        internal const string AlwaysWalkHelp = "Everyone steps at one steady pace, even at rest. Stepping pauses for events, dialogue and choices.";
        internal const string PartyFollowersName = "Party Followers";
        internal const string PartyFollowersHelp = "The rest of the party walks behind the leader on the field. They step back inside the leader for dialogue and events.";
        internal const string MissablesName = "Guide";
        internal const string MissablesHelp = "Open the spoiler-free Guide with Shortcut on the main menu. See your next step, collection progress and missable warnings.";
        internal const string MissablesTitle = "Guide";
        internal const string MissableNowhere = "Somewhere";
        internal const string MissableUnnamed = "an item";
        internal const string MissableGil = "Gil";
        internal const string MissableMoreHint = "Confirm: read on    Cancel: close";
        internal const string MissableBackHint = "Cancel: close";
        internal const string MissableNotice = "{0} things will soon be out of reach. See Guide on the main menu.";
        internal const string MissableNoticeOne = "Something will soon be out of reach. See Guide on the main menu.";
        internal const string NewGamePlusName = "New Game+";
        internal const string NewGamePlusHelp = "After you finish the game, New Game on the title offers to start over with that file's levels, abilities, items and gil.";
        internal const string NewGamePlain = "New Game";
        internal const string NewGamePlainHelp = "Start from the beginning with nothing carried over.";
        internal const string NewGameCancel = "Cancel";
        internal static string NewGamePlusCarries => "Levels, stats, abilities, items and gil carry over. Characters get theirs back when they join. " +
            (Game.Current switch
            {
                PrGame.FF6 => "The story, key items and espers start fresh.",
                PrGame.FF3 or PrGame.FF5 => "The story and key items start fresh; jobs return with the crystals, at the levels they had.",
                _ => "The story and key items start fresh.",
            });
        internal const string HighContrastMapName = "High Contrast Map";
        internal const string HighContrastMapHelp = "Draw the world map's minimap solid in stronger colours, with a larger marker for the party.";
        internal const string FlashesName = "Reduce Flashes";
        internal const string FlashesHelp = "For light sensitivity. Worst removes the bright full-screen flashes of spells and events; Most removes nearly all screen flashes, critical hits included.";
        internal static readonly string[] FlashesChoices = { "Off", "Worst", "Most" };
        internal const string AutoSpeedName = "Auto-Battle Speed";
        internal const string AutoSpeedHelp = "How fast battles play while auto-battle is on. 1.5x is the game's own speed-up.";
        internal static readonly float[] AutoSpeedValues = { 1f, 1.5f, 2f, 4f };
        internal static readonly string[] AutoSpeedChoices = { "1x", "1.5x", "2x", "4x" };
        internal const string BattleSpeedName = "Extra Battle Speed";
        internal const string BattleSpeedHelp = "Speeds up every battle: gauges, animations and effects together. Multiplies with Auto-Battle Speed.";
        internal const string CombatLogName = "Combat Log";
#if PRKIT_PORTS
        internal const string CombatLogPage = "the Row page of the commands";
#else
        internal const string CombatLogPage = "the second page of the commands (Left or Right)";
#endif
        internal const string CombatLogHelp = "Record actions, targets, damage, healing, MP costs and status changes. In battle, choose it on " + CombatLogPage + ".";
        internal const string SaveActionsName = "Save File Actions";
        internal const string SaveActionsHelp = "On the Save screen, copy the highlighted file with Left or delete it with Right. Both ask first.";
        internal const string EncounterFrequencyName = "Encounter Frequency";
        internal const string EncounterFrequencyHelp = "Adjust random battles. Every Step starts a battle on each eligible step. Event battles are unaffected.";
        internal const float EncounterEveryStep = -1f;
        internal static readonly string[] EncounterChoices = { "0x", "0.25x", "0.5x", "1x", "2x", "4x", "10x", "Every Step" };
        internal static readonly float[] EncounterRates = { 0f, 0.25f, 0.5f, 1f, 2f, 4f, 10f, EncounterEveryStep };
        internal static int EncounterIndex(float rate)
        {
            int index = Array.IndexOf(EncounterRates, rate);
            return index >= 0 ? index : Array.IndexOf(EncounterRates, 1f);
        }

        internal static readonly float[] BattleSpeedValues = { 1f, 1.5f, 2f, 4f };
        internal static readonly string[] BattleSpeedChoices = { "1x", "1.5x", "2x", "4x" };

        internal const string TypewriterName = "Typewriter Text";
        internal const string TypewriterHelp = "Type out message text letter by letter, as in the original releases. A button press shows the rest of the page.";
        internal static readonly string[] TypewriterChoices = { "Off", "Slow", "Normal", "Fast" };
        internal static readonly float[] TypewriterRates = { 0f, 20f, 40f, 80f };   // letters a second

        internal static int TypewriterIndex(int value) => Math.Clamp(value, 0, TypewriterChoices.Length - 1);

        // the choice nearest a saved multiplier (a hand-edited value lands on the closest one)
        internal static int AutoSpeedIndex(float value) => Nearest(AutoSpeedValues, value, 1);
        internal static int BattleSpeedIndex(float value) => Nearest(BattleSpeedValues, value, 0);

        static int Nearest(float[] values, float value, int best)
        {
            for (int i = 0; i < values.Length; i++)
                if (Math.Abs(values[i] - value) < Math.Abs(values[best] - value)) best = i;
            return best;
        }
        internal const string CrtFilterHelp = "Modern: the remaster's own picture. Pixel Perfect: every pixel of the field, world map, battles and menu sprites the same size. CRT: Pixel Perfect with scanlines.";
        internal static readonly string[] DisplayChoices = { "Modern", "Pixel Perfect", "CRT" };
        internal const string WindowColorName = "Window Color";
        internal const string WindowColorHelp = "Default: each interface style's own window colour. Custom: menu and message windows in the colour set by Window Red, Green and Blue.";
        internal const string WindowRedName = "Window Red", WindowGreenName = "Window Green", WindowBlueName = "Window Blue";
        internal const string WindowChannelHelp = "Mix the custom window colour, 0 to 31 as in the SNES games. Changing it turns Window Color to Custom.";
        internal static readonly string[] WindowColorChoices = { "Default", "Custom" };
        internal const string ExtraOptionsName = "Extra Options";
        internal const string ExtraOptionsHelp = "Open the Extra Options mod's settings for battles, multipliers, limits, growth, enemy info, exploration, graphics, menus and text.";
        // the page's submenus; each one's help line is the names of its rows (ConfigMenu.GroupHelp)
        internal const string BattleGroupName = "Battle", EnemyGroupName = "Enemy Info", ExplorationGroupName = "Exploration",
            GraphicsGroupName = "Graphics", MenusGroupName = "Menus and Text";
        internal const string LimitsGroupName = "Limits";
        internal static string GrowthGroupName => BattleRewards.HasExp ? "EXP and Level Ups" : "Growth";
        internal const string DamageCapName = "Damage Cap", HealingCapName = "Healing Cap", MaxHpCapName = "Max HP Cap", MaxMpCapName = "Max MP Cap";
        internal static string DamageCapHelp => "On: " + (Game.Current == PrGame.FF1 ? "an attack does at most 9,999 damage and a spell 99,999." : "one hit does at most 9,999 damage.") +
            " Off: up to 999,999, for the party and the enemies.";
        internal static string HealingCapHelp => $"On: one heal restores at most {(Game.Current == PrGame.FF1 ? "99,999" : "9,999")}. Off: up to 999,999.";
        internal static string MaxHpCapHelp => $"On: a character's max HP stops at {(Game.Current == PrGame.FF1 ? "999" : "9,999")}. Off: it can reach 99,999.";
        internal const string MaxMpCapHelp = "On: a character's max MP stops at 999. Off: it can reach 9,999.";
        internal static string LevelUpRecoveryName => BattleRewards.HasExp ? "Level-Up Recovery" : "Growth Recovery";
        internal static string LevelUpRecoveryHelp => (BattleRewards.HasExp ? "When a battle raises a character's level: " : "When a battle raises a character's max HP or MP: ") +
            "None leaves current HP and MP as they are, Full refills them, Percentage keeps them as full as they were.";
        internal static readonly string[] LevelUpRecoveryChoices = { "None", "Full", "Percentage" };
        internal const string SplitExpName = "Split EXP";
        internal const string SplitExpHelp = "On: a battle's EXP is divided among the characters who earn it. Off: each of them gets all of it.";
        static string PointsName => Game.Current == PrGame.FF5 ? "ABP" : "Magic AP";
        internal static string SplitPointsName => "Split " + PointsName;
        internal static string SplitPointsHelp => $"Off: each character who earns {PointsName} gets all of a battle's {PointsName}. On: it is divided among them.";
        internal static string FallenEarnName => BattleRewards.HasExp ? "KO'd Allies Earn" : "KO'd Allies Grow";
        internal static string FallenEarnHelp => "Characters who end a battle KO'd or petrified also get " +
            (Game.Current switch
            {
                PrGame.FF2 => "the weapon skills, magic and stats they grew in it.",
                PrGame.FF3 => "EXP and job levels.",
                PrGame.FF5 or PrGame.FF6 => $"EXP and {PointsName}.",
                _ => "EXP.",
            });
        internal const string BenchEarnsName = "Benched Allies Earn";
        internal const string BenchEarnsHelp = "Recruited characters outside the party also get EXP and Magic AP from every battle.";
        internal const string MultipliersGroupName = "Multipliers", PartyRatesGroupName = "Party", EnemyRatesGroupName = "Enemies",
            RewardRatesGroupName = "Rewards", PaceRatesGroupName = "Speed and Encounters",
            MultipliersGroupHelp = "Party and enemy stats, battle rewards, battle speed and random encounters.";
        internal static string SnesPartyHelp => GameFeatures.HasNesArt
            ? "Use the installed pack's party battle sprites, field character sprites and portraits where available."
            : $"Show original {GameFeatures.ArtSystem} party sprites in battle and on the field, plus portraits where available.";
        internal static string SnesEnemiesHelp => $"Show original {GameFeatures.ArtSystem} enemy sprites in battle.";
        internal static string SnesTilesHelp => $"Draw field and world maps with the original {GameFeatures.ArtSystem} tiles.";
        internal static string SnesBackgroundsHelp => SnesArt.PackOffered
            ? $"{GameFeatures.ArtSystem}: the original battle background in its own frame. {SnesArt.PackName}: " + (SnesArt.PackHelp.Length > 0 ? SnesArt.PackHelp :
              $"{SnesArt.PackCredit}'s {GameFeatures.ArtSystem} backgrounds redrawn to fill the remaster's screen, animated.")
            : GameFeatures.HasNesArt ? "The original NES battle backgrounds: a strip of scenery with black below it."
            : $"Show the full {GameFeatures.ArtSystem} battle background as supplied.";
        // the row's choices, in the menu's order (index 2 = mode 3, BackgroundPack)
        internal static string[] BackgroundChoices => SnesArt.PackOffered
            ? new[] { Off, GameFeatures.ArtSystem, SnesArt.PackName }
            : new[] { Off, On };
        internal static int BackgroundIndex(int mode) => mode == Settings.BackgroundPack ? 2 : mode;
        internal static int BackgroundModeAt(int index) => index == 2 ? Settings.BackgroundPack : index;
        internal const string InterfaceStyleHelp = "Choose the Pixel Remaster interface, a classic FFIV, FFV or FFVI style, or an installed interface pack.";
        internal const string MenuFontHelp = "Choose a font from the original NES, SNES, Game Boy Advance or DS releases. It applies at once.";
        internal const string FreeRespecHelp ="On an esper's EL row, press Shortcut twice to refund every EL that character has spent, for free, and spend them again.";

        internal static string On => Msg("MENU_CONFIG_ITEMS_DETAIL_OPTION_1", "On");
        internal static string Off => Msg("MENU_CONFIG_ITEMS_DETAIL_OPTION_2", "Off");
        internal static string ModeHeader => Msg("MENU_CONFIG_ITEMS_DESCRIPTION_26", "Set how time flows in battle.");

        internal static string Msg(string key, string fallback)
        {
            try
            {
                var text = MessageManager.Instance?.GetMessageByMessageConclusion(key);
                return string.IsNullOrEmpty(text) ? fallback : text;
            }
            catch (Exception) { return fallback; }
        }
    }

    // Harmony with a priority: these hooks share game methods with other mods (Worlds Collide's and
    // Brave New World's ATB rates and wait times), and must see those mods' results (Last) or the
    // game's own value before them (First). Same shared-code refusal as Hooks.Patch.
    static class Patching
    {
        internal static bool Patch(Harmony h, MethodBase original, Type hooks, string prefix = null, string postfix = null, int priority = Priority.Normal)
        {
            var where = $"{original?.DeclaringType?.Name}.{original?.Name}";
            try
            {
                if (original == null) return false;
                var tiny = Hooks.TinyNativeCode(original);
                if (tiny != null)
                {
                    Kit.Warn($"[patch] {where} not patched: its native code is {tiny}, which other methods share");
                    return false;
                }
                h.Patch(original,
                    prefix: prefix == null ? null : new HarmonyMethod(hooks, prefix) { priority = priority },
                    postfix: postfix == null ? null : new HarmonyMethod(hooks, postfix) { priority = priority });
                return true;
            }
            catch (Exception e)
            {
                Kit.Warn($"[patch] {where}: {e.Message}");
                return false;
            }
        }

        // A method by name and parameter count, declared on the type or the nearest base that has it.
        internal static MethodInfo Find(Type type, string name, int args)
        {
            for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                foreach (var m in AccessTools.GetDeclaredMethods(t))
                    if (m.Name == name && m.GetParameters().Length == args) return m;
            return null;
        }

        // The game's own class of a kind, by name (FF6: Serial.FF6...; FF4/FF5 theirs), else the shared base.
        internal static Type GameType(string format, Type fallback)
        {
            // FF4's older shared implementation is named Serial.FF0 rather than Serial.FF4.
            // (Its battle progress uses the same FF0 suffix.)
            int serial = Game.Current == PrGame.FF4 ? 0 : (int)Game.Current;
            var t = Hooks.TypeByName(string.Format(format, serial));   // not AccessTools': see Hooks.TypeByName
            return t ?? fallback;
        }
    }
}
