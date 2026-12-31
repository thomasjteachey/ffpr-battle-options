using System;
using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // Extra Options (Battle Options before 0.4.36; files, GUID and cfg keep the old name): settings in the game's own Config menu. An add-on: it installs
    // beside the unmodded game, Brave New World, Worlds Collide or HD-2D, and changes no game data.
    //  * Battle Mode gets a third choice, Pause: Wait, and every ATB gauge, cast time and status timer
    //    also stops while a command is being chosen or an action plays out (PauseAtb.cs)
    //  * Cast Bars: a character's ATB gauge drains through the wait between a chosen command and
    //    its action (CastBars.cs; Brave New World's Wait Gauge, made a setting for every game)
    //  * Enemy ATB: each enemy's ATB gauge under it (EnemyAtb.cs)
    //  * Turn Order: the party and the enemies down the right edge, in the order they are expected to act (TurnOrder.cs)
    //  * Battle Summary: each party member's damage, healing and damage taken beside the victory screen (BattleSummary.cs)
    //  * Smart Auto-Battle: rules each character follows in the game's auto-battle (SmartAuto.cs)
    //  * Retry Battle: a lost fight can be started again from the game over window (RetryBattle.cs)
    //  * Tag In (FF VI): a command under Defend that trades a character for one outside the party (TagIn.cs)
    //  * Party Followers: the rest of the party walks behind the leader on the field (PartyFollowers.cs)
    //  * Missables: a spoiler-free list on the main menu of what the story will close for good (Missables.cs)
    //  * More Save Files: 100 files instead of 20, the last three autosaves instead of one (MoreSaves.cs)
    //  * New Game+: a new game with a finished file's levels, abilities, items and gil (NewGamePlus.cs)
    //  * Limits: the caps on damage, healing, max HP and max MP, each on or off (Limits.cs; the kit's WideNumbers)
    //  * EXP and Level Ups: who earns, split or in full, and what a level-up does to HP and MP (BattleRewards.cs)
    //  * Enemy Status Glow: a pulsing outline on an enemy under Haste, Stop, Slow, Protect, Shell or Reflect (EnemyGlow.cs)
    //  * SNES Graphics (FF4/5/6): the original SNES sprites and monsters (SnesArt.cs)
    //  * Always Walk Animation: everyone on the field steps in place while standing still (AlwaysWalk.cs)
    //  * Smooth Walking, on by default: the field walk's stutter (SmoothWalk.cs: whole pixels a frame, the step
    //    timer in whole frames, no time lost between tiles, vsync on 60/120 Hz screens)
    // The rows: ConfigMenu.cs. The choices live in BepInEx/config/prmod.battleoptions.cfg
    // [Settings]; under Pause the game's own config keeps Wait, so removing the mod leaves Wait.
    // GameFeatures selects the options supported by each Pixel Remaster.
    [BepInPlugin(Guid, "Extra Options", Version)]
    public class Plugin : BasePlugin
    {
        public const string Guid = "prmod.battleoptions";
        public const string Version = "0.5.126";
        internal static FeatureHost Features;

        public override void Load()
        {
            // the start's cost, for the log's [load] line (the Steam Deck's console phase was slow:
            // 2026-11-18, about 26 s of Battle Options alone)
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var laps = new System.Collections.Generic.List<string>();
            long lapAt = 0;
            void Lap(string name) { long now = clock.ElapsedMilliseconds; laps.Add($"{name} {now - lapAt}"); lapAt = now; }

            Kit.Init(Log, "Battle Options");
            // A batch-mode launch is a developer/test run. Mute immediately, before the request
            // file and feature host are processed, and keep it muted in the runner below. This
            // also makes a malformed or wrong request file fail silently instead of playing the
            // title music through a supposedly headless run.
            if (TestRun.Headless) TestRun.Mute();
            if (!GameFeatures.Supported) return;
            AppDomain.CurrentDomain.SetData("pr.battleoptions.present", true);
            OptionRules.Follow(RunRules.Gameplay);
            Settings.Bind(Config);
            InterfaceThemes.Load();
            var harmony = new Harmony(Guid);
            Features = new FeatureHost(Config, harmony);
            Lap("config");
            // Test runs of its own only (BepInEx/battleoptions_test.request, tools/battle_options_test.py):
            // beside another kit mod (Brave New World), that mod's runs keep the kit's own request.
            try
            {
                var mine = TestRun.RequestPath("battleoptions_test");
                Features.TestRuns = File.Exists(mine);
                if (Features.TestRuns)
                {
                    File.Copy(mine, TestRun.RequestPath(TestRun.RequestName), true);
                    File.Delete(mine);
                }
            }
            catch (Exception e) { Kit.Warn($"[test] request: {e.Message}"); Features.TestRuns = false; }
            Features.Add(new Limits());
            Features.Add(new Multipliers());
            Features.Add(new BattleRewards());   // after Multipliers: it shares out the scaled totals
            Features.Add(new ConfigMenu());
            if (GameFeatures.HasAtb)
            {
                Features.Add(new PauseAtb());
                Features.Add(new CastBars());   // FF5 still supplies the native gauge style to the enemy overlay
            }
#if FF6_BUILD
            Features.Add(new TranceGauge());
#endif
            Features.Add(new EnemyAtb());
            Features.Add(new EnemyInfo());   // after EnemyAtb: its panel goes in that root
            if (TurnOrder.Offered) Features.Add(new TurnOrder());   // after both: the same root, below EnemyInfo's strip
            Features.Add(new CombatLog());
            Features.Add(new BattleSummary());   // the party's totals beside the victory screen
            Features.Add(new RetryBattle());   // a choice of its own in the game over window and the pause menu
#if FF6_BUILD
            if (Game.Current == PrGame.FF6) Features.Add(new TagIn());   // a command under Defend: trade a character for one outside the party
#endif
            Features.Add(new SmartAuto());   // rules for the game's auto-battle
            Features.Add(new MoreSaves());   // before SaveActions, which offers its files
            Features.Add(new SaveActions());
            Features.Add(new EquipmentProgress());
            Features.Add(new Missables());
            Features.Add(new NewGamePlus());
            if (GameFeatures.HasEnemyGlow) Features.Add(new EnemyGlow());
#if FF6_BUILD
            if (Game.Current == PrGame.FF6) Features.Add(new EnemyImage());
#endif
            Features.Add(new BattleWindowStyle());
            Features.Add(new ClassicMenuInput());
            if (PartyFollowers.Offered) Features.Add(new PartyFollowers());   // moved from SmoothWalk's hook on the leader
            Features.Add(new SmoothWalk());  // the field walk's stutter (its hook also serves the CRT Filter and Party Followers)
            Features.Add(new AlwaysWalk());  // characters step in place while they stand (drawn from LateUpdate)
            Features.Add(new SnesWalkCycle());   // FF VI's SNES party sprites walk on the SNES's frame schedule
            Features.Add(new SnesShadows());     // SNES party sprites: no remaster shadow under them (FF VI map, FF V battle)
            Features.Add(new SnesArt());     // game-specific NES or SNES graphics pack
#if FF6_BUILD
            Features.Add(new PartyHome());   // a fix, not a setting: a fighter cured or revived away from their spot walks home
#endif
            if (GameFeatures.HasCrtFilter) Features.Add(new PixelCrt());    // CRT Filter: one whole-pixel grid + scanlines
            Features.ApplyAll();
            RandomEncounterFrequency.Apply(harmony,
                () => Settings.EncounterFrequency.Value == Words.EncounterEveryStep
                    ? 1f : Words.EncounterRates[Words.EncounterIndex(Settings.EncounterFrequency.Value)],
                () => Settings.EncounterFrequency.Value == Words.EncounterEveryStep);
            // Reduce Flashes: the kit's flash limiter (PrKit/FlashLimiter.cs) at the setting's level
            PrKit.FlashLimiter.Current = () => Settings.Flashes?.Value ?? PrKit.FlashLimiter.Level.Off;
            PrKit.FlashLimiter.Apply(harmony, "[bo]");
            // Auto-Battle Speed: the kit's auto-battle time scale (PrKit/AutoBattleSpeed.cs) at the setting's multiplier
            PrKit.AutoBattleSpeed.Current = () => Settings.AutoSpeed?.Value ?? PrKit.AutoBattleSpeed.GameMultiplier;
            // Extra Battle Speed: every battle, times Auto-Battle Speed's multiplier while auto-battle is on
            PrKit.AutoBattleSpeed.Battle = () => Settings.BattleSpeed?.Value ?? 1f;
            PrKit.AutoBattleSpeed.Apply(harmony, "[bo]");
            BattleInput.Apply(harmony);
            // High Contrast Map: the kit's world minimap redraw (PrKit/HighContrastMinimap.cs)
            PrKit.HighContrastMinimap.Current = () => Settings.HighContrastMap?.Value ?? false;
            // Extra Options' switch decides for every mod that draws it (a seed's high contrast minimap flag too)
            PrKit.HighContrastMinimap.Decide(PrKit.HighContrastMinimap.Current);
            PrKit.HighContrastMinimap.Apply(harmony, "[bo]");
            if (Settings.HighContrastMap != null)
                Settings.HighContrastMap.SettingChanged += (_, __) => PrKit.HighContrastMinimap.Refresh();
            // Typewriter Text: the kit's letter-by-letter message windows (PrKit/Typewriter.cs) at the setting's rate
            PrKit.Typewriter.Current = () => Words.TypewriterRates[Words.TypewriterIndex(Settings.TypewriterSpeed?.Value ?? 0)];
            PrKit.Typewriter.Apply(harmony, "[bo]");
#if FF6_BUILD
            TestCommands.OpeningFromMarker();   // headless tests only
#endif
            if (TestRun.Running)
            {
                if (TestRun.Settings.ContainsKey("savesandbox"))
                {
                    var savePath = AccessTools.Method(typeof(Last.Management.SaveSlotManager), "GetSavePath");
                    harmony.Patch(savePath, postfix: new HarmonyMethod(typeof(ModSaves), nameof(ModSaves.GetSavePath_Postfix)));
                }
                TestCommands.Register();
                SaveActions.RegisterTests();
                MoreSaves.RegisterTests();
            }
            Lap("hooks");
            AddComponent<BattleOptionsRunner>();
            Lap("runner");
            Kit.Info($"[settings] {Game.Describe()}, art {GameFeatures.ArtSystem}, ATB {GameFeatures.HasAtb}, Enemy HP {Settings.EnemyHp.Value}, Enemy MP {Settings.EnemyMp.Value}, Status {Settings.EnemyStatus.Value}, Interface Style {Settings.InterfaceStyle.Value}, Reduce Flashes {Settings.Flashes.Value}, Auto-Battle Speed {Settings.AutoSpeed.Value}x");
            Kit.Info($"[load] {clock.Elapsed.TotalSeconds:0.00} s (ms: {string.Join(", ", laps)})");
        }
    }

    // Unity calls this every frame; it ticks the features. Every plugin needs its own runner class
    // with its own name: IL2CPP registers injected classes by name, two of one name would clash.
    public class BattleOptionsRunner : MonoBehaviour
    {
        public BattleOptionsRunner(IntPtr ptr) : base(ptr) { }
        void Update()
        {
            if (TestRun.Headless) { TestRun.Mute(); TestCommands.KeepTestResolution(); }
            if (OptionRules.Poll())   // before anything reads a setting
            {
                if (Settings.FreeRespec != null) Settings.PublishFreeRespec();
                Kit.Info("[rules] " + OptionRules.Describe());
            }
            BattleLifecycle.Update();
            Plugin.Features?.Update();
        }
        void LateUpdate()
        {
#if FF6_BUILD
            SnesBattleBg.ObserveStep();
#endif
            if (TestRun.Headless) TestCommands.RunGui();
            MoreSaves.Late();   // before the interface style, which fits the rows it shows
            try { Plugin.Features?.Get<BattleWindowStyle>()?.Tick(); }
            catch (Exception e) { Hooks.WarnOnce("retro menus", e); }
            try { ClassicMenuLayout.PlaceGuests(); }   // other mods' windows, once the menu has its layout
            catch (Exception e) { Hooks.WarnOnce("guest windows", e); }
            AlwaysWalk.Tick();
            if (TestRun.Headless) ClassicMenuLayout.RecordFrame(BattleWindowStyle.MenuRoot());
        }
        void OnGUI() => Plugin.Features?.OnGUI();
    }
}
