using System;
using System.Collections.Generic;
using Last.Battle;
using Last.Data.Master;
using Last.Management;
using PrKit;
#if FF1_BUILD
using NewGameParty = Serial.FF1.UI.KeyInput.NewGameWindowController;
#elif FF2_BUILD
using NewGameParty = Serial.FF2.UI.KeyInput.NewGameWindowController;
#elif FF3_BUILD
using NewGameParty = Serial.FF3.UI.KeyInput.NewGameWindowController;
#endif

namespace BattleOptions
{
    // Harness commands for a headless test run (tools/battle_options_test.py; never saves):
    //   bo                     the settings, the battle mode, the queue, enemy gauges, counters
    //   bo set <pause|cast|enemy> <on|off>   as the Config menu would (not written to the file)
    //   bo menu                the Config menu's battle rows and ours, if it's open
    //   bo menu entry          the open Config menu's cursor on its Extra Options row (press action opens the page)
    //   bo menu row <name>     its cursor on that row of ours, its submenu opened (by the row's name, setting key or type)
    //   bo open                open the Config screen from the title (as its Config entry does)
    //   bo layout              where each enemy's gauge goes (a no-graphics run may never paint)
    //   bo enemies             each enemy's HP, KO, animator state and gauge; where the gauges sit
    //   bo auto                Active mode and the party on auto (a headless battle runs by itself)
    //   bo info                the target cursor's enemy, the info panel, every enemy's info lines
    //   bo actbox [id|off]     the game's box naming an act opened with a message (an enemy's name if none) or closed
    //   bo cfg                 the field menu's Config (the one with battle settings)
    //   bo where               scene, field, script, menus, battle (every ATB PR; the kit's state is FF VI's)
    //   bo battle <party>      a random-encounter battle (the kit's encount needs FF VI's MasterManager)
    //   bo find <name>         the monster parties with a monster of that name
    //   bo guests [plans on|off]  other mods' windows: where each is drawn and what was done with it; without the plans, the general rule
    //   bo gui on              call the game's OnGUI every frame (a headless run never does): windows other mods draw from it
    //   bo turnorder           the Turn Order column: each unit's place, phase and time left
    //   bo summary             the Battle Summary: where its window is and each party member's totals this battle (labels: the result menu's text it sizes itself from)
    //   bo walk <frames>       record the field player's position for that many frames; bo walk: the record
    //   bo walkfix <on|off>    Smooth Walking off/on for this run
    //   bo movestate <0-6>     the field player's next steps as walk 0, dash 1, airship 2, ship 3, low flyer 4, chocobo 5 (its speed, no vehicle)
    //   bo snesbg <enable|disable>  toggle the SNES battle background
    //   bo encountertype [normal|back|first|pincer|side|off]  FF VI: the next battles' encounter type (headless test runs only)
    //   bo snesbg motion [tick|on]  the moving background: its state, held at a tick, going on
    //   bo snesbg step [start|path] observe the next FFVI action step or check its native destination
    static class TestCommands
    {
        static float freezeScale = 1f;

        // bo gui on: a headless run draws no IMGUI, so Unity never calls OnGUI there; the Restoration Project draws its windows from a
        // hook on the game's one, which is called here instead
        static bool gui;
        static Il2CppSystem.Input.InputSystemManager guiOwner;
        internal static void RunGui()
        {
            if (!gui) return;
            try
            {
                if (guiOwner == null) guiOwner = UnityEngine.Object.FindObjectOfType<Il2CppSystem.Input.InputSystemManager>();
                guiOwner?.OnGUI();
            }
            catch (Exception e) { Hooks.WarnOnce("test OnGUI", e); }
        }

        // A screen size for a headless run another plugin's harness drives (one without the kit's `resolution`):
        // BepInEx/battleoptions_test_resolution.txt holding "1280 800", set again whenever the game's own config
        // changes it (as the kit's harness does). Headless runs only.
        static int testWidth = -1, testHeight;
        static float testSizeCheckedAt;
        internal static void KeepTestResolution()
        {
            if (testWidth == 0 || UnityEngine.Time.realtimeSinceStartup - testSizeCheckedAt < 0.5f) return;
            testSizeCheckedAt = UnityEngine.Time.realtimeSinceStartup;
            try
            {
                if (testWidth < 0)
                {
                    testWidth = 0;
                    var path = System.IO.Path.Combine(Game.BepInExDir, "battleoptions_test_resolution.txt");
                    if (!System.IO.File.Exists(path)) return;
                    var parts = System.IO.File.ReadAllText(path).Split(new[] { ' ', 'x', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h) || w < 160 || h < 120) return;
                    testWidth = w;
                    testHeight = h;
                    Kit.Info($"[test] screen {w}x{h} kept for the run (from {path})");
                }
                if (UnityEngine.Screen.width != testWidth || UnityEngine.Screen.height != testHeight)
                    UnityEngine.Screen.SetResolution(testWidth, testHeight, UnityEngine.FullScreenMode.Windowed);
            }
            catch (Exception e) { testWidth = 0; Kit.Warn("[test] resolution marker: " + e.Message); }
        }
        internal static void Register()
        {
            if (SnesArt.Offered) ArtHarness.Register("boart", GameFeatures.ArtSystem + " Graphics");
            if (Game.Current == PrGame.FF6) Ff6Probes();   // units / unithp / cond / act (battle_options_test --hp --act)
            Harness.Register("bo", Run, "bo [set <pause|cast|enemy|hp|mp|status|glow|weak|items|respec|snes|snesui> <on|off> | set snesbackgrounds <off|on> | snesbg <enable|disable> | snes | snesmap [pr|snes|redo] | walk [frames] | walkcycle [on|off] | walkfix <on|off> | menu | open | cfg | layout | ui | enemies | info | elements | addstatus [id] | auto | where | battle <party> | find <name>]: Battle Options' state");
        }

        // the kit's FF VI battle probes; its own method, so FF IV / V never JIT the FF VI types
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Ff6Probes()
        {
#if FF6_BUILD
            PrKit.Ff6.HarnessBattle.Register();
            PrKit.Ff6.HarnessStory.Register();   // story join/leave: a test's party (Mog walking, 2026-12-03)
#endif
        }

#if FF5_BUILD || FF6_BUILD
        // "bo shop talk": the game's own action for the map's first shop keeper (a field object whose action is 8), as
        // talking to it does; otherwise the map's objects and their actions
        static string TalkToShop()
        {
            var fc = UnityEngine.Object.FindObjectOfType<global::FieldMap>()?.fieldController;
            var ep = UnityEngine.Object.FindObjectOfType<global::MainGame>()?.eventProcedure;
            if (shopTalked) return "shop keeper already asked";
            if (fc?.entityList == null || ep == null) return "error: not on the field";
            var seen = new List<string>();
            foreach (var e in fc.entityList)
            {
                var p = e?.Property?.TryCast<Last.Map.PropertyEvent>();
                if (p == null) continue;
                seen.Add($"{p.ObjectId}:{p.ActionId}");
                if (p.ActionId != 8) continue;
                var act = ep.RequestEntityAction(e);
                shopTalked = act != null;
                return $"shop keeper {p.ObjectId} ({p.Name}): {(act == null ? "no action" : "action started")}";
            }
            return "no shop keeper here; objects " + string.Join(" ", seen);
        }

        static bool shopTalked;

        // "bo shop goto <map>": the harness's warp, skipped once a shop keeper has been asked (a warp with a shop open
        // hangs the next map load), so a batch can try one map after another
        static string ShopGoto(int map)
        {
            if (shopTalked) return $"shop goto {map} skipped: a shop keeper was asked";
            var ep = UnityEngine.Object.FindObjectOfType<global::MainGame>()?.eventProcedure;
            if (ep == null) return "error: no event procedure";
            var ld = new Last.Map.LoadData();
            ld.NextMapData(map, 1, (Last.Map.ViewType)0);
            ep.EventGotoMap(ld, true, false);   // no fade: a harness warp has no event to fade the map back in
            return $"shop goto {map}";
        }
#endif

#if FF6_BUILD
        // bo encountertype: forces the encounter type of the battles that follow, through the kit's BattleOpening (headless
        // test runs only: a back attack can't be had on demand otherwise). Battle flag 27 still forces a side attack.
        static Last.Battle.BattlePopPlug.PreeMptiveState? forcedOpening;
        static bool openingRegistered;

        // The same from a marker file, for a test run another plugin's harness drives (its harness can't reach bo):
        // BepInEx/battleoptions_encountertype.txt holding normal|back|first|pincer|side. Headless runs only.
        internal static void OpeningFromMarker()
        {
            try
            {
                var path = System.IO.Path.Combine(Game.BepInExDir, "battleoptions_encountertype.txt");
                if (!TestRun.Headless || !System.IO.File.Exists(path)) return;
                Kit.Info("[test] " + Opening(System.IO.File.ReadAllText(path).Trim().ToLowerInvariant()) + " (from " + path + ")");
            }
            catch (Exception e) { Kit.Warn("[test] encounter type marker: " + e.Message); }
        }

        static string Opening(string which)
        {
            if (which == null) return $"encounter type {(forcedOpening?.ToString() ?? "the game's roll")}; last decided by {PrKit.Ff6.BattleOpening.TypeDecidedBy}";
            if (!TestRun.Headless) return "error: bo encountertype is for headless test runs";
            Last.Battle.BattlePopPlug.PreeMptiveState? type = which switch
            {
                "normal" => Last.Battle.BattlePopPlug.PreeMptiveState.Normal,
                "back" => Last.Battle.BattlePopPlug.PreeMptiveState.BackAttack,
                "first" => Last.Battle.BattlePopPlug.PreeMptiveState.PreeMptive,
                "pincer" => Last.Battle.BattlePopPlug.PreeMptiveState.EnemySideAttack,
                "side" => Last.Battle.BattlePopPlug.PreeMptiveState.SideAttack,
                "off" => null,
                _ => Last.Battle.BattlePopPlug.PreeMptiveState.Non,
            };
            if (type == Last.Battle.BattlePopPlug.PreeMptiveState.Non) return "error: bo encountertype normal|back|first|pincer|side|off";
            if (!openingRegistered)
                openingRegistered = PrKit.Ff6.BattleOpening.RegisterType(new HarmonyLib.Harmony(Plugin.Guid + ".opening"), "bo encountertype (test)", _ => forcedOpening, priority: 1000);
            if (!openingRegistered) return "error: the opening hook is not installed";
            forcedOpening = type;
            return $"encounter type {(type?.ToString() ?? "the game's roll")} for the battles that follow";
        }
#endif

        static string Run(string[] args)
        {
            try
            {
                if (args.Length >= 1 && args[0] == "walk")
                    return args.Length > 1 && int.TryParse(args[1], out var wf) ? SmoothWalk.StartLog(wf) : SmoothWalk.Describe();
                if (args.Length >= 2 && args[0] == "freeze")
                {
                    if (args[1] == "on") { freezeScale = UnityEngine.Time.timeScale; UnityEngine.Time.timeScale = 0f; }
                    else if (args[1] == "off") UnityEngine.Time.timeScale = freezeScale;
                    return $"test freeze {args[1]}: time scale {UnityEngine.Time.timeScale}";
                }
                if (args.Length >= 1 && args[0] == "chara")
                    return args.Length > 1 && int.TryParse(args[1], out var cf) ? CharaProbe.Start(cf) : CharaProbe.Dump();
                if (args.Length >= 1 && args[0] == "wmsprite") return CharaProbe.WorldSprites();
                // each world map camera draw logged: whether the party's sprites were scaled to the grid ([crt] wmtrace)
                // the world map camera and the leader's size every frame for N frames, drawn or not ([crt] wmcam)
                if (args.Length == 2 && args[0] == "wmscan" && int.TryParse(args[1], out var wms))
                { PixelCrt.ScanFrames = wms; return $"character sprites scanned for {wms} frames"; }
                if (args.Length == 2 && args[0] == "wmcam" && int.TryParse(args[1], out var wmc))
                { PixelCrt.CamFrames = wmc; return $"world map camera logged for {wmc} frames"; }
                if (args.Length >= 2 && args[0] == "wmtrace")
                {
                    PixelCrt.TraceWorldSprites = args[1] == "on";
                    return $"world map sprite trace {(PixelCrt.TraceWorldSprites ? "on" : "off")}";
                }
                if (args.Length >= 2 && args[0] == "wmgroup")
                {
                    PixelCrt.GroupScale = args[1] == "on";
                    return $"world map sprites scale {(PixelCrt.GroupScale ? "about their character" : "each about its own pivot")}";
                }
#if FF6_BUILD
                // a windowless game never hands the world map mesh its map texture (BirdViewMesh.UpdateRenerTexture),
                // and boarding a chocobo throws on it (BirdViewController.ChangeAllTextureFilterMode): the pre-render
                // camera's target stands in. Run before a boarding script (sc_chocobo_*_2) in a harness run (crt_sandbox.py chocobo).
                if (args.Length == 1 && args[0] == "maptex")
                {
                    var m = UnityEngine.Object.FindObjectOfType<Last.Map.BirdViewController>()?.birdView?.birdViewMeshCmp;
                    if (m == null) return "error: no world map mesh";
                    if (m.mapRenderTexture != null) return $"map texture already {m.mapRenderTexture.name}";
                    foreach (var cam in UnityEngine.Camera.allCameras)
                        if (cam != null && cam.name == "CameraBirdViewRT" && cam.targetTexture != null)
                        {
                            m.mapRenderTexture = cam.targetTexture;
                            return $"map texture set to {cam.targetTexture.name}";
                        }
                    return "error: no CameraBirdViewRT target";
                }
                // the world map's view: 0 Normal, 1 Bird (the tilted 3D view), 2 FlatBird (top-down)
                if (args.Length == 2 && args[0] == "view" && int.TryParse(args[1], out int viewType))
                {
                    var fc = PrKit.FieldMaps.Controller;
                    if (fc == null) return "error: no field controller";
                    fc.ChangeTransportationViewType((Last.Map.ViewType)viewType);
                    return $"world view {(Last.Map.ViewType)viewType} asked";
                }
#endif
                if (args.Length >= 1 && args[0] == "shadows")
                {
                    if (args.Length >= 2) SnesShadows.On = args[1] == "on";
                    return SnesShadows.Describe();
                }
                if (args.Length >= 1 && args[0] == "walkcycle")
                {
                    if (args.Length >= 2) SnesWalkCycle.On = args[1] == "on";
                    return SnesWalkCycle.Describe();
                }
                if (args.Length >= 2 && args[0] == "walkfix") { Settings.Set(Settings.SmoothWalking, args[1] == "on"); return $"smooth walking {(SmoothWalk.On ? "on" : "off")}"; }
                if (args.Length == 2 && args[0] == "autodash") return NewGameConfig.Apply(-1, -1, args[1] == "on", null);   // a run without holding a second key
                if (args.Length == 2 && args[0] == "movestate" && int.TryParse(args[1], out int moveState)) return SmoothWalk.TestMoveState(moveState);
#if FF4_BUILD
                if (args.Length == 1 && args[0] == "testjoinrydia")
                {
                    Last.Interpreter.Instructions.SystemCall.Current.JoinCharacter(4, -1, (Last.Defaine.User.CorpsId)1, true, false);
                    return "Rydia joined for isolated test";
                }
                if (args.Length == 1 && args[0] == "testkorydia")
                {
                    var units = BattlePlugManager.Instance()?.GetPlayerUnits();
                    if (units == null) return "error: no battle";
                    var names = new List<string>();
                    foreach (var unit in units)
                    {
                        if (unit != null) names.Add(unit.GetOwnedCharacterData()?.Name ?? "?");
                        if (unit == null || unit.GetOwnedCharacterData()?.Name != "Rydia") continue;
                        unit.BattleUnitDataInfo.Parameter.CurrentHP = 0;
                        BattlePlugManager.Instance().BattleConditionController.InterruptAddCondition(unit, Last.Defaine.ConditionType.UnableFight);
                        return "Rydia KO in battle";
                    }
                    return "error: Rydia not in battle; players " + string.Join(", ", names);
                }
#endif
                if (args.Length == 2 && args[0] == "menu" && args[1] == "entry") return ConfigMenu.CursorToEntry();
                if (args.Length >= 3 && args[0] == "menu" && args[1] == "row") return ConfigMenu.CursorToRow(string.Join(" ", args, 2, args.Length - 2));
                if (args.Length >= 1 && args[0] == "menu") return ConfigMenu.Describe();
                if (args.Length >= 2 && args[0] == "geartext" && int.TryParse(args[1], out int contentId))
                {
                    var content = Master.Get<Content>(contentId);
                    if (content == null) return "error: unknown equipment content";
                    var client = new OwnedItemClient();
                    if (args.Length == 3 && args[2] == "give") client.AddOwnedItem(contentId, 1);
                    var gear = client.CreateOwnedItem(content, 1);
                    return gear == null ? "error: cannot create item" : $"{gear.Name} | {gear.Deiscription?.Replace("\n", " | ")}";
                }
#if FF5_BUILD
                if (args.Length == 4 && args[0] == "gearcounters" &&
                    int.TryParse(args[1], out int escapes) && int.TryParse(args[2], out int bladeEscapes) &&
                    int.TryParse(args[3], out int bladeWins) && UserDataManager.Instance() is { } player)
                {
                    player.EscapeCount = escapes;
                    player.BraveBladeEscapeCount = bladeEscapes;
                    player.BraveBladeReliefCount = bladeWins;
                    return $"escapes {escapes}; blade escapes {bladeEscapes}; blade wins {bladeWins}";
                }
#elif FF6_BUILD
                if (args.Length == 2 && args[0] == "gearcounters" && int.TryParse(args[1], out int shieldWins) &&
                    Last.Interpreter.DataStorage.Instance is { } storage)
                {
                    storage.Set(Last.Interpreter.DataStorage.Category.kScenarioVariable, 9, shieldWins);
                    return $"shield wins {shieldWins}";
                }
#endif
                if (args.Length >= 1 && args[0] == "flashes") return $"Extra Options {Plugin.Version}: " + PrKit.FlashLimiter.Report();
                if (args.Length == 2 && args[0] == "fontstep" && args[1] is "left" or "right")
                    return ConfigMenu.StepFont(args[1] == "right");
                if (args.Length >= 1 && args[0] == "ui") return BattleWindowStyle.Status();
                if (args.Length >= 1 && args[0] == "opening")
                    return args.Length >= 2 ? MenuOpenAudit.Start() : MenuOpenAudit.Report();
                if (args.Length >= 1 && args[0] == "fontframes")
                    return RetroMenuFonts.Audit(args.Length >= 2 && int.TryParse(args[1], out var frames) ? frames : 0);
                if (args.Length >= 1 && args[0] == "steady")
                    return SteadyAudit.Run(args.Length >= 2 && int.TryParse(args[1], out var steady) ? steady : 0);
                if (args.Length >= 1 && args[0] == "campstate") return CampState();
                if (args.Length == 2 && args[0] == "gui") { gui = args[1] == "on"; return $"the game's OnGUI is called every frame: {gui}"; }
                if (args.Length == 3 && args[0] == "guests" && args[1] == "plans") GuestWindows.Plans = args[2] == "on";
                if (args.Length >= 1 && args[0] == "guests") return GuestWindows.Describe();
                if (args.Length >= 1 && args[0] == "rate") return Multipliers.Test(args[1..]);
                if (args.Length >= 2 && args[0] == "motionclock")
                {
                    ClassicMenuLayout.FrameClock = args[1] == "on";
                    return $"menu transitions count {(ClassicMenuLayout.FrameClock ? "rendered frames" : "time")}";
                }
                if (args.Length >= 1 && args[0] == "cams") return DescribeCameras();
                if (args.Length >= 1 && args[0] == "talk") return BattleWindowStyle.TalkStatus();
                if (args.Length >= 1 && args[0] == "windowcolor") return WindowColor.Status();
                if (args.Length >= 1 && args[0] == "record")
                {
                    if (args.Length < 3) return ClassicMenuLayout.RecordStatus();
                    return ClassicMenuLayout.Record(int.Parse(args[1]), args[2], args.Length >= 4 ? int.Parse(args[3]) : 320);
                }
                if (args.Length >= 2 && args[0] == "motion")
                {
                    ClassicMenuLayout.PinFrame = args[1] == "off" ? -1f : float.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
                    return ClassicMenuLayout.DescribeMotion();
                }
                if (args.Length >= 1 && args[0] == "motion") return ClassicMenuLayout.DescribeMotion();
                if (args.Length >= 1 && args[0] == "cameras")
                {
                    var lines = new List<string>();
                    foreach (var camera in UnityEngine.Camera.allCameras)
                    {
                        if (camera == null) continue;
                        var c = camera.backgroundColor;
                        lines.Add($"{camera.name}: clear {camera.clearFlags}, background {c.r * 255:0},{c.g * 255:0},{c.b * 255:0},{c.a * 255:0}, " +
                                  $"depth {camera.depth}, mask 0x{camera.cullingMask:X}, target {(camera.targetTexture == null ? "screen" : camera.targetTexture.name)}");
                    }
                    return lines.Count == 0 ? "no cameras" : string.Join("\n", lines);
                }
                if (args.Length >= 1 && args[0] == "snesmap")
                {
                    if (!SnesArt.TilesOffered) return $"{GameFeatures.ArtSystem} tiles are unavailable in {Game.Describe()}";
                    if (args.Length > 1 && args[1] == "enable") Settings.Set(Settings.SnesTiles, true);
                    if (args.Length > 1 && args[1] == "disable") Settings.Set(Settings.SnesTiles, false);
                    // bo snesmap redirect ...: the hybrid's cell redirect (SnesMaps' own harness: mesh, drawn, anim, played)
                    if (args.Length > 1 && args[1] == "redirect") return SnesMaps.Harness(args[1..]);
                    return SnesRepaint.Harness(args);
                }
                if (args.Length >= 1 && args[0] is "snesbg" or "nesbg")
                {
                    bool nes = args[0] == "nesbg";
                    if (nes ? !GameFeatures.HasNesArt || !SnesArt.BackgroundsOffered : !GameFeatures.HasSnesArt)
                        return $"{(nes ? "NES" : "SNES")} backgrounds are unavailable in {Game.Describe()}";
#if FF6_BUILD
                    if (args.Length > 2 && args[1] == "step" && args[2] == "path") return SnesBattleBg.CheckStepPath();
                    if (args.Length > 1 && args[1] == "step") return SnesBattleBg.CheckStep(args.Length > 2);
                    if (args.Length > 1 && args[1] == "home") return SnesBattleBg.CheckHome(args.Length > 2 ? args[2] : null);
#endif
                    if (args.Length > 1 && args[1] == "bodies") return SnesBattleBg.DescribeBodies();
                    // bo snesbg motion [tick|on]: the moving background, held at a tick of its loop or let go on
                    if (args.Length > 1 && args[1] == "motion") return args.Length > 2 ? SnesBattleBg.HoldMotion(args[2] == "on" ? -1 : long.Parse(args[2])) : SnesBattleBg.DescribeMotion();
                    if (args.Length > 1 && args[1] == "scale") return SnesBattleBg.DescribeScale();
                    if (args.Length > 1 && args[1] == "cursors") return SnesBattleBg.DescribeCursors();
                    if (args.Length > 1 && args[1] == "enable") Settings.Set(Settings.SnesBackgroundMode, Settings.BackgroundOn);
                    // bo snesbg pack: the background pack (mode 3), read on the next frame's SnesArt.Update
                    if (args.Length > 1 && args[1] == "pack")
                    {
                        if (!SnesArt.PackOffered) return $"no background pack in {SnesArt.PackFolder}";
                        Settings.Set(Settings.SnesBackgroundMode, Settings.BackgroundPack);
                    }
                    if (args.Length > 1 && args[1] == "disable") { Settings.Set(Settings.SnesBackgroundMode, Settings.BackgroundOff); SnesBattleBg.Mode = Settings.BackgroundOff; SnesBattleBg.Off(); }
                    return DescribeBattleBackground() + "; " + SnesBattleBg.Describe() + "; " +
                        (SnesArt.PackOffered ? $"pack '{SnesArt.PackName}' {BattleBackdropTextures.Describe()}" : "no background pack");
                }
                if (args.Length >= 1 && (args[0] == "snes" || args[0] == "nes" || args[0] == "art"))
                    return args.Length > 1 && args[1] == "bodies" ? SnesArt.DescribeBodies() : args.Length > 1 && args[1] == "cover" ? SnesArt.DescribeCover() : args.Length > 1 && args[1] == "screen" ? ArtSwap.DescribeScreen() : args.Length > 1 && args[1] == "monsters" ? EnemyArtKeep.DescribeBattle() : args.Length > 2 && args[1] == "keep" ? $"monster art kept: {!(EnemyArtKeep.Off = args[2] == "off")}" : SnesArt.Describe();
                if (args.Length >= 1 && args[0] == "enemies") return EnemyAtb.Describe();
                if (args.Length >= 1 && args[0] == "bodies") return EnemyAtb.DescribeBodies();
                if (args.Length >= 1 && args[0] == "phase")
                {
                    var bc = UnityEngine.Object.FindObjectOfType<BattleController>();
                    var ui = Last.UI.BattleUIManager.Instance;
                    return $"phase {bc?.stateMachine?.Current} ui {(ui != null ? ui.IsPause().ToString() : "none")} timescale {UnityEngine.Time.timeScale} frame {UnityEngine.Time.frameCount}";
                }
                if (args.Length >= 3 && args[0] == "cond") return EnemyGlow.TestCond(args[1], args[2]);
                if (args.Length >= 1 && args[0] == "outlines") return EnemyGlow.Outlines(args.Length > 1 && args[1] == "start");
#if FF6_BUILD
                if (args.Length >= 1 && args[0] == "images") return EnemyImage.Describe();
#endif
                if (args.Length >= 1 && args[0] == "info") return EnemyInfo.Describe();
                if (args.Length >= 1 && args[0] == "actbox") return EnemyInfo.ActBox(args.Length > 1 ? args[1] : null);
                if (args.Length >= 1 && args[0] == "fonts") return EnemyAtb.DescribeFonts();
                if (args.Length >= 1 && args[0] == "elements") return EnemyInfo.DescribeNames();
                if (args.Length >= 1 && args[0] == "addstatus") return EnemyInfo.AddStatus(args.Length > 1 && int.TryParse(args[1], out var sid) ? sid : 0);
                if (args.Length == 3 && args[0] == "partycond" && int.TryParse(args[1], out var slot) && int.TryParse(args[2], out var ctype))
                    return PartyCondition(slot, ctype);
                if (args.Length == 3 && args[0] == "row" && int.TryParse(args[1], out var rowSlot) && int.TryParse(args[2], out var row))
                    return PartyRow(rowSlot, row);
#if FF6_BUILD
                if (args.Length == 2 && args[0] == "stepforward" && int.TryParse(args[1], out var stepSlot))
                    return StepForward(stepSlot);
                if (args.Length >= 1 && args[0] == "partyhome")
                    return PartyHome.Test(args.Length > 1 ? args[1] : "");
                if (args.Length >= 3 && args[0] == "dualcast" && int.TryParse(args[1], out var dualSpell) && int.TryParse(args[2], out var dualFoe))
                    return Dualcast(dualSpell, dualFoe, args.Length > 3 && args[3] == "kneel");
#endif
                if (args.Length == 4 && args[0] == "popup" && args[1].StartsWith("e") && int.TryParse(args[1].Substring(1), out var ei)
                    && int.TryParse(args[2], out var pv))
                {
                    // a damage popup made with the game's own arguments: an absorbed hit is a negative value with
                    // isRecovery already set (BattleBasicFunction.CreateDamageView), e.g. "bo popup e0 -50 1"
                    var foes = BattlePlugManager.Instance()?.GetEnemyUnits();
                    if (foes == null || ei < 0 || ei >= foes.Count || foes[ei] == null) return "no such enemy";
                    var made = BattleUtility.CreateDamageView(foes[ei], pv, args[3] == "1", false);
                    return made != null ? $"popup made: e{ei} value {pv} recovery {args[3] == "1"}" : "no popup";
                }
                if (args.Length > 0 && args[0] == "combatlog")
                    return CombatLog.Test(args.Length > 1 ? args[1] : "");
                if (args.Length > 0 && args[0] == "frequency")
                {
                    if (args.Length > 1 && float.TryParse(args[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float rate))
                        Settings.Set(Settings.EncounterFrequency, Words.EncounterRates[Words.EncounterIndex(rate)]);
                    string choice = Words.EncounterChoices[Words.EncounterIndex(Settings.EncounterFrequency.Value)];
                    return $"encounter frequency: offered {RandomEncounterFrequency.Available}; rate {choice}; counter {RandomEncounterFrequency.Counter}";
                }
                if (args.Length == 1 && args[0] == "autospeed")
                {
                    var ui = Last.UI.BattleUIManager.Instance;
                    var option = Last.Battle.BattlePlugManager.Instance()?.BattleOption;
                    return $"auto-battle speed setting {Settings.AutoSpeed.Value}x, extra battle speed {Settings.BattleSpeed.Value}x, hook {PrKit.AutoBattleSpeed.Hooked}, auto {ui != null && ui.IsAuto()}, " +
                           $"game speed {option?.GetGameSpeed():0.##}, time scale {UnityEngine.Time.timeScale:0.##}, frames rescaled {PrKit.AutoBattleSpeed.Frames}";
                }
                if (args.Length == 2 && args[0] == "say" && args[1] == "close")
                {
                    var open = Last.Message.MessageWindowManager.Instance;
                    if (open == null) return "no message manager";
                    open.Close();
                    return "message closed";
                }
                if (args.Length == 2 && args[0] == "say")
                {
                    // "bo say <message id>": a message window as a script opens one (story_mes ids, e.g. E0011_01_323_b_01)
                    var client = Last.Management.MessageWindowClient.Instance();
                    if (client == null) return "no message client";
#if FF6_BUILD
                    client.Play(args[1], default, default, true, default, false, default, 0f);
#else
                    client.Play(args[1], default, default, true, default, false);
#endif
                    return $"message {args[1]} playing";
                }
#if FF4_BUILD || FF5_BUILD || FF6_BUILD
                if (args.Length >= 1 && args[0] == "choice")
                {
                    // "bo choice [open]": the Yes/No window a script opens under its message (MessageSelectWindowManager), and
                    // whether Typewriter Text holds it
                    var select = Last.Message.MessageSelectWindowManager.Instance;
                    if (select == null) return "no choice manager";
                    if (args.Length > 1 && args[1] == "open") select.Play(0);
                    var go = select.controller == null ? null : select.controller.gameObject;
                    var group = go == null ? null : go.GetComponent<UnityEngine.CanvasGroup>();
                    return $"choice open {select.IsOpen()}, shown {(go != null && go.activeInHierarchy)}, alpha {(group == null ? 1f : group.alpha):0.##}, " +
                           $"typing {PrKit.Typewriter.Typing}";
                }
                if (args.Length >= 1 && args[0] == "shop")
                {
                    // "bo shop [<group id>]": open a shop as a script does (ShopUIManager.Open), or report the open one's windows
#if FF5_BUILD || FF6_BUILD
                    if (args.Length > 1 && args[1] == "talk") return TalkToShop();
                    if (args.Length > 2 && args[1] == "goto" && int.TryParse(args[2], out int map)) return ShopGoto(map);
                    if (args.Length > 1 && int.TryParse(args[1], out int group))
                    {
                        // as a script's shop SysCall does: OpenShopCommon every frame until the shop closes
                        BattleWindowStyle.TestShopGroup = group;
                        BattleWindowStyle.TestShopFirst = true;
                        return $"shop {group} opening";
                    }
#endif
                    return BattleWindowStyle.ShopStatus();
                }
#endif
                if (args.Length == 1 && args[0] == "typewriter")
                {
                    // "bo typewriter": the Typewriter Text setting and the open message window's label
                    string label = "";
                    try
                    {
                        var m = Last.Message.MessageWindowManager.Instance;
                        var text = m?.currentWindowController?.view?.MessageText;
                        if (text != null) label = $", label '{text.text.Replace("\n", "\\n")}'";
                    }
                    catch (Exception e) { label = ", label unreadable: " + e.Message; }
                    return $"typewriter {Words.TypewriterChoices[Words.TypewriterIndex(Settings.TypewriterSpeed.Value)]} " +
                           $"({PrKit.Typewriter.Current()} letters/s), hook {PrKit.Typewriter.Hooked}, typing {PrKit.Typewriter.Typing}, " +
                           $"pages {PrKit.Typewriter.Pages}, skipped {PrKit.Typewriter.Skipped}, last '{PrKit.Typewriter.Last}'{label}";
                }
                if (args.Length >= 1 && args[0] == "minimap")
                {
                    // "bo minimap [on|off]": the High Contrast Map setting and what the world map's minimap is made of
                    if (args.Length >= 2) Settings.Set(Settings.HighContrastMap, args[1] == "on");
                    var maps = UnityEngine.Object.FindObjectsOfType<Last.UI.GpsOverlayController>();
                    var parts = new List<string>();
                    foreach (var m in maps) parts.Add(PrKit.HighContrastMinimap.Describe(m));
                    return $"high contrast map {Settings.HighContrastMap.Value}, hooked {PrKit.HighContrastMinimap.Hooked}, last '{PrKit.HighContrastMinimap.Last}', " +
                           $"{maps.Length} minimap(s): " + string.Join(" | ", parts);
                }
                if (args.Length >= 1 && args[0] == "auto")
                {
                    // Wait freezes a headless battle (command menus open with nobody to answer); "auto wait" keeps Wait
                    // (Pause needs it) and lets the game's auto battle answer the menus
                    bool keepWait = args.Length >= 2 && args[1] == "wait";
                    var config = UserDataManager.Instance()?.Config;
                    if (config != null && !keepWait) config.BattleModeIndex = 0;
                    var ui = Last.UI.BattleUIManager.Instance;
                    if (ui == null) return "no battle UI";
                    ui.SetIsAuto(true);
                    return keepWait ? "auto on, battle mode kept" : "Active, auto on";
                }
                if (args.Length >= 1 && args[0] == "open")
                {
                    var title = UnityEngine.Object.FindObjectOfType<Last.UI.KeyInput.TitleWindowController>();
                    if (title == null) return "no title screen";
                    title.SetCommand(Last.Defaine.TitleCommandId.Config, Last.UI.KeyInput.TitleWindowController.State.Select, false, true);
                    return "Config opened";
                }
                if (args.Length >= 2 && args[0] == "tree") return Tree(string.Join(" ", args, 1, args.Length - 1));
                if (args.Length == 3 && args[0] == "saverow" && int.TryParse(args[1], out int saveRow) && int.TryParse(args[2], out int saveSlot))
                    return FillSaveRow(saveRow, saveSlot);
                if (args.Length >= 2 && args[0] == "click") return Click(string.Join(" ", args, 1, args.Length - 1));
                if (args.Length >= 1 && args[0] == "overflow") return ClassicMenuLayout.OverflowReport();
                if (args.Length >= 1 && args[0] == "newgame")
                {
                    var title = UnityEngine.Object.FindObjectOfType<Last.UI.KeyInput.TitleWindowController>();
                    if (title == null) return "no title screen";
                    title.SetCommand(Last.Defaine.TitleCommandId.NewGame, Last.UI.KeyInput.TitleWindowController.State.Select, false, true);
                    return "New Game selected";
                }
#if FF1_BUILD || FF2_BUILD || FF3_BUILD
                if (args.Length >= 1 && args[0] == "newparty")
                {
                    var party = UnityEngine.Object.FindObjectOfType<NewGameParty>();
                    var selected = party?.SelectedDataList;
                    if (selected == null || selected.Count == 0) return "no new game party setup";
                    if (args.Length > 1 && args[1] == "confirm")
                    {
                        var accept = party.popup?.OnPositiveAction;
                        if (accept == null) return "waiting for new game confirmation";
                        accept.Invoke();
                        return "confirmed new game party";
                    }
                    for (int i = 0; i < selected.Count; i++)
                    {
                        var member = selected[i];
                        if (member != null && string.IsNullOrWhiteSpace(member.CharacterName)) member.CharacterName = $"Probe{i + 1}";
                    }
                    if (!party.IsSelectedAllNames()) return "new game party names not ready";
                    party.CharacterContentUpdate();
                    party.SetNextState(NewGameParty.State.StartPopup);
                    return "new game party ready to confirm";
                }
#endif
                if (args.Length >= 1 && (args[0] == "camp" || args[0] == "campclose"))
                {
                    var main = UnityEngine.Object.FindObjectOfType<global::MainGame>();
                    if (main == null) return "no field to open the main menu";
                    if (args[0] == "campclose")
                    {
                        var camp = UnityEngine.Object.FindObjectOfType<Last.UI.KeyInput.MainMenuController>();
                        if (camp?.IsOpne == true) camp.Close();
                        main.ChangeState(SubSceneManagerMainGame.State.Player);
                        return "main menu camp closed";
                    }
                    main.ChangeState(SubSceneManagerMainGame.State.Menu);
                    return "main menu camp opened";
                }
#if FF6_BUILD
                if (args.Length >= 2 && args[0] == "give" && int.TryParse(args[1], out int item))
                {
                    var master = MasterManager.Instance;
                    if (master == null) return "error: no item data";
                    foreach (var content in master.GetList<Content>().Values)
                        if (content != null && content.TypeId == 1 && content.TypeValue == item)
                        {
                            new OwnedItemClient().AddOwnedItem(content.Id, 3);
                            return $"item {item} added to test inventory";
                        }
                    return $"error: item {item} not found";
                }
#endif
                if (args.Length >= 1 && (args[0] == "cfg" || args[0] == "item" || args[0] == "page"))
                {
                    // the in-game menu's Config (the title's has only system settings)
                    Last.UI.KeyInput.MainMenuController menu = null;
                    foreach (var m in UnityEngine.Resources.FindObjectsOfTypeAll<Last.UI.KeyInput.MainMenuController>())
                    {
                        if (m == null || !m.gameObject.scene.IsValid()) continue;
                        menu ??= m;
                        if (!m.IsOpne || !m.gameObject.activeInHierarchy) continue;
                        menu = m;
                        break;
                    }
                    if (menu == null) return "no main menu";
                    if (args[0] == "page")
                    {
                        // bo page <MenuCommandId>: any main-menu page, whatever the cursor remembers
                        if (args.Length < 2 || !Enum.TryParse<Last.Defaine.MenuCommandId>(args[1], true, out var page))
                            return "pages: " + string.Join(", ", Enum.GetNames<Last.Defaine.MenuCommandId>());
                        menu.ShowBySpecifiedCommandId(page, null);
                        return $"main menu {page} opened";
                    }
                    bool itemPage = args[0] == "item";
                    menu.ShowBySpecifiedCommandId(itemPage ? Last.Defaine.MenuCommandId.Item : Last.Defaine.MenuCommandId.Config, null);
                    return itemPage ? "main menu Items opened" : "main menu Config opened";
                }
                // FF IV/V: the kit's state and encount commands use FF VI-only members (Integrator.IsMainCoreAlive,
                // MasterManager.isInitialized), so these use only what every ATB PR has
                if (args.Length >= 2 && args[0] == "bgswap" && TestRun.Headless)
                {
                    SnesBattleBg.SwapOff = args[1] == "off";
                    return $"background swap hook {(SnesBattleBg.SwapOff ? "off" : "on")}";
                }
                if (args.Length >= 1 && args[0] == "configrows")
                {
                    var rows = new List<string>();
                    foreach (var menu in UnityEngine.Object.FindObjectsOfType<Last.UI.KeyInput.ConfigActualDetailsControllerBase>())
                    {
                        var list = menu?.commandList;
                        if (list == null) continue;
                        for (int i = 0; i < list.Count; i++)
                            rows.Add($"{ConfigMenu.TypeOf(list[i])}:{list[i]?.NameText?.text}={list[i]?.GetArrowChangeText()?.text}");
                    }
                    return $"config rows [{string.Join(" | ", rows)}]; graphic display {ConfigMenu.GraphicDisplayNote}; display {Words.DisplayChoices[ConfigMenu.DisplayIndex]}";
                }
                if (args.Length >= 1 && args[0] == "pixelmenus") return PixelMenus.Report(args);
                if (args.Length >= 1 && args[0] == "crt") return $"crt {Settings.CrtFilter.Value} grid-only {Settings.CrtGridOnly.Value} fill {Settings.CrtFill.Value}: {PixelCrt.Last}; battle UI positions adjusted {PixelCrt.Adjusted}; {PixelCrt.LastWorldSprites}; {PixelCrt.LastMenus}";
                if (args.Length >= 1 && args[0] == "where") return Where();
                if (args.Length == 3 && args[0] == "place" && float.TryParse(args[1], out var placeX) && float.TryParse(args[2], out var placeY))
                    return Place(placeX, placeY);
                if (args.Length >= 1 && args[0] == "order") return Order();
                if (args.Length >= 1 && args[0] == "openings") return Openings(args);
                if (args.Length >= 1 && args[0] == "rules")
                {
                    // "bo rules TurnOrder=player;PartyMaxHP=150": what a mod would set; "bo rules none" takes them away
                    if (args.Length > 1) OptionRules.GiveText(args[1] == "none" ? null : string.Join(" ", args, 1, args.Length - 1));
                    OptionRules.Poll();
                    return OptionRules.Describe();
                }
                if (args.Length >= 1 && args[0] == "turnorder") return TurnOrder.Describe();
                if (args.Length >= 1 && args[0] == "padpress") return PadPress.Run(args);
                if (args.Length >= 1 && args[0] == "ngplus") return NewGamePlus.Test(args);
                if (args.Length >= 3 && args[0] == "missables" && args[1] == "flags") return Missables.TestFlags(args);
                if (args.Length >= 1 && args[0] == "missables") return args.Length > 1 ? MissablesWindow.Test(args[1]) : Missables.Describe();
                if (args.Length >= 1 && args[0] == "smartauto") return SmartAuto.Test(args);
                if (args.Length >= 1 && args[0] == "retry")
                {
                    if (args.Length > 1 && args[1] == "lose") return RetryBattle.Lose();
                    if (args.Length > 2 && args[1] == "gil" && int.TryParse(args[2], out int gil)) RetryBattle.SetGil(gil);
                    if (args.Length > 1 && args[1] == "fail") RetryBattle.failNext = true;   // the next retry gives up halfway
                    return RetryBattle.Describe();
                }
                if (args.Length >= 1 && args[0] == "summary") return BattleSummary.Describe(args.Length >= 2 && args[1] == "labels");
#if FF6_BUILD
                if (args.Length >= 1 && args[0] == "tagin") return TagIn.Test(args);
#endif
                if (args.Length == 3 && args[0] == "followers" && args[1] == "poison" && int.TryParse(args[2], out int ill)) return PartyFollowers.Poison(ill);
                if (args.Length == 3 && args[0] == "followers" && args[1] == "leader" && int.TryParse(args[2], out int lead)) return PartyFollowers.Lead(lead);
                if (args.Length >= 1 && args[0] == "alwayswalk")
                {
                    if (args.Length >= 2 && args[1] == "trace")
                        return args.Length >= 3 && int.TryParse(args[2], out int traced) ? AlwaysWalk.StartTrace(traced) : AlwaysWalk.DescribeTrace();
                    if (args.Length >= 2) Settings.Set(Settings.AlwaysWalk, args[1] == "on");
                    return AlwaysWalk.Describe();
                }
                if (args.Length == 3 && args[0] == "followers" && args[1] == "floors") { PartyFollowers.TestRawFloors = args[2] == "off"; return $"followers: floors {args[2]}"; }
                if (args.Length >= 2 && args[0] == "followers" && args[1] == "ride") return PartyFollowers.Ride(args.Length > 2 ? args[2] : null);
                if (args.Length == 2 && args[0] == "followers" && args[1] == "call") return PartyFollowers.Call();
                if (args.Length >= 1 && args[0] == "followers") return args.Length > 1 && args[1] == "talk" ? PartyFollowers.Beside() : PartyFollowers.Describe();
                if (args.Length == 3 && args[0] == "resolution" && TestRun.Headless &&
                    int.TryParse(args[1], out int width) && int.TryParse(args[2], out int height) &&
                    width > 0 && height > 0)
                {
                    UnityEngine.Screen.SetResolution(width, height, UnityEngine.FullScreenMode.Windowed);
                    return $"requested {width}x{height}";
                }
                if (args.Length >= 1 && args[0] == "confirmname")
                {
                    var popup = UnityEngine.Object.FindObjectOfType<Last.UI.KeyInput.ChangeNamePopup>();
                    var input = popup?.inputField;
                    if (input == null) return "error: no name prompt ready";
                    if (args.Length > 1) input.text = args[1];
                    if (string.IsNullOrWhiteSpace(input.text)) return "error: name is blank";
                    var name = input.text;
                    // In batch mode the Unity input field never receives a Submit event.
                    if (popup.OnEndEdit != null) popup.OnEndEdit.Invoke(name);
                    else input.onEndEdit.Invoke(name);
                    return $"confirmed name {name}";
                }
                if (args.Length >= 1 && args[0] is "limits" or "rewards") return LimitTests.Run(args);
                if (args.Length >= 3 && args[0] == "set" && LimitTests.Set(args[1], args[2]) is { } limited) return limited;
                if (args.Length >= 1 && args[0] == "localbattle")
                {
                    var fc = UnityEngine.Object.FindObjectOfType<FieldMap>()?.fieldController;
                    var set = fc?.Last_Map_IMapAccessor_GetCurrentEncountMonsterset();
                    if (set == null || set.MonsterSet1 <= 0) return "error: no local encounter on this tile";
                    var party = EnemyInfo.Row<Last.Data.Master.MonsterParty>(set.MonsterSet1);
                    if (party == null) return "error: no local encounter formation";
                    fc.Last_Map_IMapEncounter_ExcuteEncount(party, party.BattleBackgroundAssetId);
                    return $"local encounter {party.Id} started";
                }
                if (args.Length >= 2 && args[0] == "battle" && int.TryParse(args[1], out var pid))
                {
                    var fc = UnityEngine.Object.FindObjectOfType<FieldMap>()?.fieldController;
                    if (fc == null) return "error: not on the field";
                    var party = EnemyInfo.Row<Last.Data.Master.MonsterParty>(pid);
                    if (party == null) return $"error: no party {pid}";
                    int ground = args.Length > 2 && int.TryParse(args[2], out var g) ? g : party.BattleBackgroundAssetId;   // bo battle <party> [background]
                    fc.Last_Map_IMapEncounter_ExcuteEncount(party, ground);
                    return $"encounter {pid} started on background {ground}";
                }
                // bo battlebg <battle_background_asset id>: another background in the running battle, as Dance puts one in
                if (args.Length >= 2 && args[0] == "battlebg" && int.TryParse(args[1], out var bgId))
                {
                    var loader = Last.Battle.BattlePlugManager.Instance()?.InstantiateManager;
                    if (loader == null) return "error: not in a battle";
                    loader.battleBackGroundLoadId = bgId;
                    loader.LoadBackground(bgId);
                    return $"background {bgId} asked for";
                }
                if (args.Length >= 2 && args[0] == "find") return Find(string.Join(" ", args, 1, args.Length - 1));
#if FF6_BUILD
                if (args.Length >= 1 && args[0] == "encountertype") return Opening(args.Length > 1 ? args[1] : null);
                if (args.Length >= 1 && args[0] == "blitzbar") return BlitzBar(args.Length >= 2 && args[1] == "fill");
#endif
                if (args.Length >= 1 && args[0] == "layout")
                {
                    var rects = EnemyAtb.Layout(out var why);
                    var parts = new List<string>();
                    foreach (var (id, r, amount, hp, maxHp, mp, maxMp) in rects) parts.Add($"enemy {id} at {r.x:0},{r.y:0} {r.width:0}x{r.height:0} {amount:P0} hp {hp}/{maxHp} mp {mp}/{maxMp}");
                    return $"screen {UnityEngine.Screen.width}x{UnityEngine.Screen.height}: " + (parts.Count > 0 ? string.Join("; ", parts) : why);
                }
                if (args.Length >= 3 && args[0] == "set")
                {
                    if (args[1] == "interface")
                    {
                        int index = InterfaceThemes.IndexOf(args[2]);
                        if (index < 0) return $"error: unknown interface '{args[2]}'";
                        var id = InterfaceThemes.All[index].Id;
                        Settings.Set(Settings.InterfaceStyle, id);
                        return $"interface set to {id}";
                    }
                    if (args[1] == "font")
                    {
                        if (!Enum.TryParse<MenuFont>(args[2], true, out var font) || !Enum.IsDefined(typeof(MenuFont), font))
                            return "menu font: " + string.Join(", ", Enum.GetNames<MenuFont>());
                        Settings.Set(Settings.RetroMenuFont, font);
                        return $"menu font set to {font}";
                    }
                    if (args[1] == "flashes")
                    {
                        if (!Enum.TryParse<PrKit.FlashLimiter.Level>(args[2], true, out var level) || !Enum.IsDefined(typeof(PrKit.FlashLimiter.Level), level))
                            return "flashes: off, worst, most";
                        Settings.Set(Settings.Flashes, level);
                        return $"flashes set to {level}; {PrKit.FlashLimiter.Report()}";
                    }
                    if (args[1] == "gamefont")
                    {
                        // the game's own Font Style (SystemConfig.FontType: 0 Modern; FF VI's Classic is 7), as its Config applies it
                        var config = Last.Management.SystemConfig.Instance();
                        if (config == null) return "error: no system config";
                        if (int.TryParse(args[2], out int type))
                        {
                            config.FontType = (Last.Management.FontManager.FontType)type;
                            Last.Management.FontManager.Instance?.UpdateFont((System.Action)(() => { }));
                        }
                        return $"game font {config.FontType} ({(int)config.FontType})";
                    }
                    if (args[1] == "combatlog")
                    {
                        Settings.Set(Settings.CombatLog, args[2] == "on");
                        return $"combat log {(Settings.CombatLog.Value ? "on" : "off")}";
                    }
                    if (args[1] == "autospeed")
                    {
                        if (!float.TryParse(args[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float speed) || speed <= 0f)
                            return "autospeed: " + string.Join(", ", Words.AutoSpeedChoices);
                        Settings.Set(Settings.AutoSpeed, Words.AutoSpeedValues[Words.AutoSpeedIndex(speed)]);
                        return $"auto-battle speed set to {Settings.AutoSpeed.Value}x";
                    }
                    if (args[1] == "battlespeed")
                    {
                        if (!float.TryParse(args[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float speed) || speed <= 0f)
                            return "battlespeed: " + string.Join(", ", Words.BattleSpeedChoices);
                        Settings.Set(Settings.BattleSpeed, Words.BattleSpeedValues[Words.BattleSpeedIndex(speed)]);
                        return $"extra battle speed set to {Settings.BattleSpeed.Value}x";
                    }
                    if (args[1] == "windowcolor")
                    {
                        // bo set windowcolor default | custom | <red> <green> <blue> (0-31: Custom too)
                        if (args[2] == "default" || args[2] == "custom")
                            Settings.Set(Settings.WindowColor, args[2] == "custom");
                        else if (args.Length >= 5 && int.TryParse(args[2], out int red) && int.TryParse(args[3], out int green) && int.TryParse(args[4], out int blue))
                        {
                            Settings.Set<int>(Settings.WindowRed, Math.Clamp(red, 0, WindowColor.Max));
                            Settings.Set<int>(Settings.WindowGreen, Math.Clamp(green, 0, WindowColor.Max));
                            Settings.Set<int>(Settings.WindowBlue, Math.Clamp(blue, 0, WindowColor.Max));
                            Settings.Set(Settings.WindowColor, true);
                        }
                        else return "windowcolor: default, custom, or <red> <green> <blue> (0-31)";
                        return WindowColor.Status();
                    }
                    if (args[1] == "typewriter")
                    {
                        int pick = Array.FindIndex(Words.TypewriterChoices, c => c.Equals(args[2], StringComparison.OrdinalIgnoreCase));
                        if (pick < 0) return "typewriter: " + string.Join(", ", Words.TypewriterChoices);
                        Settings.Set<int>(Settings.TypewriterSpeed, pick);
                        return $"typewriter set to {Words.TypewriterChoices[pick]}";
                    }
                    if (args[1] == "crtmenus" && int.TryParse(args[2], out int menuPixels))
                    {
                        Settings.Set<int>(Settings.CrtMenuPixels, Math.Clamp(menuPixels, 0, 2));   // not Set(int): that one clamps to 0-1
                        return $"crt menus {Settings.CrtMenuPixels.Value}";
                    }
                    if (args[1] == "display" && int.TryParse(args[2], out int display))
                    {
                        ConfigMenu.SetDisplay(Math.Clamp(display, 0, 2));
                        return $"display {Words.DisplayChoices[ConfigMenu.DisplayIndex]}";
                    }
                    bool on = args[2] == "on";
                    if (!GameFeatures.HasAtb && args[1] is "pause" or "cast" or "enemy" or "glow")
                        return $"{args[1]} is unavailable in {Game.Describe()}";
                    if ((!GameFeatures.HasEsperRespec && args[1] == "respec") ||
                        (!GameFeatures.HasSnesArt && args[1] is "weak" or "items" or "externalsnes" or "snesbackgrounds") ||
                        (!SnesArt.TilesOffered && args[1] == "snestiles"))
                        return $"{args[1]} is unavailable in {Game.Describe()}";
                    if (args[1] == "pause") { if (on) ConfigMenu.KeepWait(); Settings.Set(Settings.Pause, on); }
                    else if (args[1] == "cast") Settings.Set(Settings.CastBars, on);
                    else if (args[1] == "enemy") Settings.Set(Settings.EnemyAtb, on);
                    else if (args[1] == "turnorder") Settings.Set(Settings.TurnOrder, on);
                    else if (args[1] == "summary") Settings.Set(Settings.BattleSummary, on);
                    else if (args[1] == "smartauto") Settings.Set(Settings.SmartAuto, on);
                    else if (args[1] == "combatlog") Settings.Set(Settings.CombatLog, on);
                    else if (args[1] == "tagin" && Settings.TagIn != null) Settings.Set(Settings.TagIn, on);
                    else if (args[1] == "followers" && Settings.PartyFollowers != null) Settings.Set(Settings.PartyFollowers, on);
                    else if (args[1] == "missables") Settings.Set(Settings.Missables, on);
                    else if (args[1] == "ngplus") Settings.Set(Settings.NewGamePlus, on);
                    else if (args[1] == "hp") Settings.Set(Settings.EnemyHp, on);
                    else if (args[1] == "mp") Settings.Set(Settings.EnemyMp, on);
                    else if (args[1] == "weak") Settings.Set(Settings.EnemyElements, on);
                    else if (args[1] == "items") Settings.Set(Settings.EnemyItems, on);
                    else if (args[1] == "status") Settings.Set(Settings.EnemyStatus, on);
                    else if (args[1] == "glow") Settings.Set(Settings.EnemyGlow, on);
                    else if (args[1] == "crt") Settings.Set(Settings.CrtFilter, on);
                    else if (args[1] == "crtgrid") Settings.Set(Settings.CrtGridOnly, on);
                    else if (args[1] == "crtfill") Settings.Set(Settings.CrtFill, on);
                    else if (args[1] == "respec") Settings.Set(Settings.FreeRespec, on);
                    else if (args[1] is "snes" or "nes") { Settings.Set(Settings.SnesParty, on); Settings.Set(Settings.SnesEnemies, on); }
                    else if (args[1] is "snesparty" or "nesparty") Settings.Set(Settings.SnesParty, on);
                    else if (args[1] is "snesenemies" or "nesenemies") Settings.Set(Settings.SnesEnemies, on);
                    else if (args[1] == "snestiles") Settings.Set(Settings.SnesTiles, on);
                    else if (args[1] == "snesui") Settings.Set(Settings.InterfaceStyle, on ? InterfaceThemes.LegacyId : InterfaceThemes.DefaultId);
                    else if (args[1] == "snesbackgrounds")
                    {
                        if (!on && args[2] != "off") return "set snesbackgrounds on|off";
                        Settings.Set(Settings.SnesBackgroundMode, on ? Settings.BackgroundOn : Settings.BackgroundOff);
                    }
                    else return "set what? pause, cast, enemy, hp, mp, status, weak, items, respec, snesparty, snesenemies, snestiles, snesui or snesbackgrounds";
                }
                if (args.Length >= 2 && args[0] == "set" &&
                    args[1] is "snes" or "nes" or "snesparty" or "nesparty" or "snesenemies" or "nesenemies" or "snestiles")
                    return SnesArt.Describe();
                return State();
            }
            catch (Exception e) { return "error: " + e; }
        }

        // test: bo partycond <slot> <ConditionType number>: a status on a party member through the battle's own
        // condition controller, so its condition function (pose, skin colours) runs as in play; a negative number
        // takes that status off.
        // test: bo row <slot> <1 front | 2 back>: a party member's row in the saved party, as the Row menu sets it;
        // send it outside battle (a battle places its fighters from this when it starts)
        static string PartyRow(int slot, int row)
        {
            var corps = UserDataManager.Instance()?.corpsList;
            if (corps == null || slot < 0 || slot >= corps.Count || corps[slot] == null) return $"error: no party slot {slot}";
            corps[slot].Id = (Last.Defaine.User.CorpsId)row;
            return $"row: party slot {slot} (character {corps[slot].CharacterId}) now row {(int)corps[slot].Id}";
        }

#if FF6_BUILD
        // test: bo stepforward <slot>: a party member steps out to act (the animator's own FrontMoveSetting), so a
        // status can catch them away from their spot
        static string StepForward(int slot)
        {
            var bm = BattlePlugManager.Instance();
            var players = bm?.GetPlayerUnits();
            if (players == null || slot < 0 || slot >= players.Count) return $"error: no party slot {slot}";
            var actor = bm.EventCommand.GetPlayerEntity(players[slot].ownedCharacterData.Id);
            var animator = actor?.GetAnimator()?.TryCast<FF6BattlePlayerAnimatorBase>();
            if (animator == null) return "error: no player animator";
            animator.ChangeState(Last.Management.BattleAnimatorBase.SpriteEntityState.MoveFront);
            return $"stepforward: slot {slot} state {animator.GetState()} from {actor.transform.localPosition.x:F2} to {animator.goalPos.x:F2}";
        }
#endif

#if FF6_BUILD
        // test: bo dualcast <ability> <enemy 0..> [kneel]: the party member whose command menu is up casts that spell
        // twice as one Dualcast turn (command 31; the two acts the menu confirms for it), so a run can watch the caster
        // between the two spells. "kneel": they drop to 1 HP and the low-HP kneel once stepped out (PartyHome.TestKneel).
        // Until a command menu is up it answers "dualcast: waiting", so a run can repeat it.
        static string Dualcast(int ability, int enemy, bool kneel)
        {
            var bm = BattlePlugManager.Instance();
            var menu = Last.UI.BattleUIManager.Instance;
            var who = menu?.GetSelectedTarget();
            var foes = bm?.GetEnemyUnits();
            if (who == null) return "dualcast: waiting for a battle command menu";
            if (foes == null || enemy < 0 || enemy >= foes.Count || foes[enemy] == null) return $"error: no enemy {enemy}";
            var command = MasterManager.Instance?.GetData<Command>(31);
            var spell = MasterManager.Instance?.GetData<Ability>(ability);
            if (command == null || spell == null) return $"error: no Dualcast command or no ability {ability}";
            var acts = new Il2CppSystem.Collections.Generic.List<BattleActData>();
            foreach (var kind in new[] { BattleActData.ActAbilityType.ContinuousMagicFirst, BattleActData.ActAbilityType.ContinuousMagicSecond })
            {
                var targets = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BattleUnitData>(1);
                targets[0] = foes[enemy];
                var spells = new Il2CppSystem.Collections.Generic.List<Ability>();
                spells.Add(spell);
                acts.Add(new BattleActData(who, targets, command, spells, BattleActData.ActType.Normal,
                    BattleActData.TargetType.SingleEnemy, BattleActData.ArmType.Right, kind, 1, false));
            }
            menu.OnCommandSelected(acts);
            if (kneel) PartyHome.TestKneel = who.Pointer;
            return $"dualcast: {who.ownedCharacterData?.Name} casts ability {ability} twice on enemy {enemy}{(kneel ? ", to kneel once stepped out" : "")}";
        }
#endif

        static string PartyCondition(int slot, int type)
        {
            var bm = BattlePlugManager.Instance();
            if (bm == null || !bm.IsBattle()) return "error: no battle";
            var players = bm.GetPlayerUnits();
            if (players == null || slot < 0 || slot >= players.Count) return $"error: no party slot {slot}";
            if (type < 0)
            {
                bm.BattleConditionController.InterruptRemoveCondition(players[slot], (Last.Defaine.ConditionType)(-type));
                return $"partycond: condition {-type} off party slot {slot}";
            }
            bm.BattleConditionController.InterruptAddCondition(players[slot], (Last.Defaine.ConditionType)type);
            return $"partycond: condition {type} on party slot {slot}";
        }

        // Read the active background without changing it.
        static string DescribeBattleBackground()
        {
            var bg = UnityEngine.Object.FindObjectOfType<BattleBackgroundController>();
            var renderer = bg?.GetSpriteObj()?.GetComponentInChildren<UnityEngine.SpriteRenderer>(true);
            var sprite = renderer?.sprite;
            if (sprite == null) return "no battle background";
            var name = sprite.name;
            var address = $"Assets/GameAssets/Serial/Res/Battle/Background/{name}/{name}";
            var t = renderer.transform;
            var cameras = new System.Collections.Generic.List<string>();
            foreach (var c in UnityEngine.Camera.allCameras)
                if (c != null && c.name.IndexOf("Battle", StringComparison.OrdinalIgnoreCase) >= 0)
                    cameras.Add($"{c.name} pos {c.transform.position} ortho {c.orthographicSize:0.##} pixel {c.pixelWidth}x{c.pixelHeight}");
            return $"battle background {name}; texture {sprite.texture?.name}; ArtSwap override {ArtSwap.Serves(address)}; " +
                   $"sprite {sprite.rect.width}x{sprite.rect.height} ppu {sprite.pixelsPerUnit:0.##} pivot {sprite.pivot}; " +
                   $"renderer pos {t.position} local {t.localPosition} scale {t.lossyScale} bounds {renderer.bounds.min}-{renderer.bounds.max}; cameras [{string.Join(" | ", cameras)}]";
        }

        // bo saverow <row> <slot>: the open save list's row (0 = the first file) shows save slot <slot>, as the game shows
        // a file it has just saved to (SaveContentController.SetData): an Empty file filled while the page is open,
        // without writing a save (a test copy that can't save, the laptop's FF V, 2026-12-18)
        static string FillSaveRow(int row, int slot)
        {
            var root = ClassicMenuLayout.CampRoot();
            if (root == null) return "error: no main menu open";
            var rows = root.GetComponentsInChildren<Last.UI.KeyInput.SaveContentController>(false);
            if (rows == null || row < 0 || row >= rows.Length) return $"saverow: no row {row} ({rows?.Length ?? 0} shown)";
            var mgr = SaveSlotManager.Instance();
            if (mgr == null) return "error: no save manager";
            // (the autosave and the quick save aren't in GetTargetSaveSlotData's list)
            var data = mgr.AutoSlot?.Id == slot ? mgr.AutoSlot : mgr.SuspendedSlot?.Id == slot ? mgr.SuspendedSlot : mgr.GetTargetSaveSlotData(slot);
            if (data == null) return $"saverow: no save in slot {slot}";
            rows[row].SetData(data);
            // (the list's Save then hides the row's Empty and shows its details)
            rows[row].SetEmptyContent(false);
            rows[row].SetAnyContent(true);
            return $"saverow: row {row} ({rows[row].name}) shows slot {slot}";
        }

        // bo click <text>: a mouse click where that text is drawn in the open menu or the game over window, through the EventSystem's raycast,
        // so it reaches whatever hit area really lies under the text (GUIClickController on the native click filters)
        static string Click(string label)
        {
            var root = ClassicMenuLayout.CampRoot() ?? RetryBattle.Window();
            if (root == null) return "error: no main menu, pause menu or game over window open";
            UnityEngine.UI.Text target = null;
            foreach (var text in root.GetComponentsInChildren<UnityEngine.UI.Text>(false))
                if (text != null && text.enabled && string.Equals(text.text?.Trim(), label, StringComparison.OrdinalIgnoreCase))
                { target = text; break; }
            if (target == null) return $"click: no text '{label}'";
            var system = UnityEngine.EventSystems.EventSystem.current;
            if (system == null) return "click: no EventSystem";
            var canvas = target.canvas?.rootCanvas;
            var camera = canvas == null || canvas.renderMode == UnityEngine.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var rect = target.rectTransform;
            var screen = UnityEngine.RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center));
            var data = new UnityEngine.EventSystems.PointerEventData(system) { position = screen, button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
            var hits = new Il2CppSystem.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            system.RaycastAll(data, hits);
            if (hits.Count == 0) return $"click: nothing under '{label}' at {screen.x:0},{screen.y:0}";
            var hit = hits[0].gameObject;
            data.pointerCurrentRaycast = hits[0];
            data.pointerPressRaycast = hits[0];
            UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hit, data, UnityEngine.EventSystems.ExecuteEvents.pointerEnterHandler);
            UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hit, data, UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
            UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hit, data, UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
            var handler = UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hit, data, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
            string path = hit.name;
            for (var up = hit.transform.parent; up != null && path.Length < 160; up = up.parent) path = up.name + "/" + path;
            return $"clicked '{label}' at {screen.x:0},{screen.y:0}: hit {path}; handled by {(handler == null ? "nothing" : handler.name)}";
        }

        // bo tree <file>: the open main menu's active UI objects (rects in canvas units, texts, window frames)
        static string Tree(string path)
        {
            // the open menu; else the open shop and the message windows (field, battle, their choices)
            var roots = new List<UnityEngine.GameObject>();
            // (the pause menu in a battle and the game over window come before those)
            var menu = RetryBattle.Window() ?? BattleWindowStyle.MenuRoot();
            if (menu != null) roots.Add(menu);
            else
            {
                var shop = BattleWindowStyle.ShopRoot();
                if (shop != null) roots.Add(shop);
                foreach (var talk in BattleWindowStyle.TalkRootsForTest())
                    if (talk != null && talk.activeInHierarchy) roots.Add(talk);
            }
            if (roots.Count == 0) return "error: no main menu, shop or message window open";
            var sb = new System.Text.StringBuilder();
            void Walk(UnityEngine.Transform node, int depth)
            {
                if (node == null || !node.gameObject.activeInHierarchy || depth > 14) return;
                var rect = node.TryCast<UnityEngine.RectTransform>();
                var line = new string(' ', depth * 2) + node.name;
                if (rect != null)
                {
                    var c = rect.TransformPoint(rect.rect.center);
                    var scale = rect.lossyScale.x == 0 ? 1 : rect.lossyScale.x;
                    var canvas = node.GetComponentInParent<UnityEngine.Canvas>()?.rootCanvas;
                    var local = canvas == null ? c : canvas.transform.InverseTransformPoint(c);
                    line += $" [{rect.rect.width:0}x{rect.rect.height:0} @{local.x:0},{local.y:0}]";
                }
                var text = node.GetComponent<UnityEngine.UI.Text>();
                if (text != null && text.enabled && !string.IsNullOrEmpty(text.text))
                    line += $" text '{text.text.Replace("\n", "\\n")}' size {text.fontSize} {text.alignment}" +
                            // what decides whether it draws: font, best fit and the size it chose, wrap modes, glyphs drawn
                            $" | font {text.font?.name} fit {text.resizeTextForBestFit} {text.resizeTextMinSize}-{text.resizeTextMaxSize}" +
                            $" used {text.cachedTextGenerator?.fontSizeUsedForBestFit} wrap {text.horizontalOverflow}/{text.verticalOverflow}" +
                            $" drawn {text.cachedTextGenerator?.characterCountVisible}";
                var image = node.GetComponent<UnityEngine.UI.Image>();
                if (image != null && image.enabled && image.sprite != null)
                    line += $" img {image.sprite.name}{(BattleWindowStyle.IsWindowSprite(image.sprite) ? " (frame)" : "")}";
                sb.AppendLine(line);
                for (int i = 0; i < node.childCount; i++) Walk(node.GetChild(i), depth + 1);
            }
            foreach (var root in roots) Walk(root.transform, 0);
            System.IO.File.WriteAllText(path, sb.ToString());
            return $"tree written to {path} ({sb.Length} chars)";
        }

        // bo cams: every active camera (depth, target, layers, clear) and root canvas (mode, camera, order)
        static string DescribeCameras()
        {
            var lines = new List<string>();
            foreach (var c in UnityEngine.Resources.FindObjectsOfTypeAll<UnityEngine.Camera>())
            {
                if (c == null || !c.gameObject.scene.IsValid() || !c.gameObject.activeInHierarchy) continue;
                var t = c.targetTexture;
                lines.Add($"camera {c.name} enabled {c.enabled} depth {c.depth} target {(t == null ? "screen" : $"{t.name} {t.width}x{t.height}")} " +
                          $"mask 0x{c.cullingMask:x} clear {c.clearFlags}");
            }
            foreach (var cv in UnityEngine.Object.FindObjectsOfType<UnityEngine.Canvas>())
            {
                if (cv == null || !cv.isRootCanvas || !cv.gameObject.activeInHierarchy) continue;
                lines.Add($"canvas {cv.name} mode {cv.renderMode} camera {(cv.worldCamera == null ? "none" : cv.worldCamera.name)} " +
                          $"order {cv.sortingOrder} layer {cv.gameObject.layer} enabled {cv.enabled}");
            }
            return string.Join("\n", lines);
        }

        // bo where: the scene, the field, a script running, the menus there
        static string CampState()
        {
            foreach (var menu in UnityEngine.Object.FindObjectsOfType<Last.UI.KeyInput.MainMenuController>())
            {
                if (menu == null || !menu.IsOpne) continue;
                var icons = new List<string>();
                bool formationShortcut = false;
                if (menu.KeyHelp != null)
                    foreach (var icon in menu.KeyHelp.GetComponentsInChildren<Last.UI.KeyInput.KeyIconController>())
                    {
                        if (icon.view?.KeyText != null) icons.Add(icon.view.KeyText.text);
                        if (icon.MessageId == UiMessageConstants.MENU_KEY_HELP_FORMATION) formationShortcut = true;
                    }
                var focus = Last.Defaine.MenuCommandId.Non;
                var commands = menu.commandMenuController?.contents;
                var entries = new List<string>();
                if (commands != null)
                    foreach (var command in commands)
                    {
                        if (command?.Data == null) continue;
                        entries.Add(command.Data.Id.ToString());
                        if (command.isFocus) focus = command.Data.Id;
                    }
                return $"camp state {menu.stateMachine?.Current}; focus {focus}; formation shortcut {formationShortcut}; key help {string.Join(", ", icons)}; entries {string.Join(" ", entries)}";
            }
            return "camp closed";
        }

        // "bo openings open": every gate, door and chest of the room as it stands once an event has opened it;
        // "bo openings shut": as before. No event runs: only the tiles change (the walls of a shut gate stay).
        static string Openings(string[] args)
        {
            var fc = UnityEngine.Object.FindObjectOfType<FieldMap>()?.fieldController;
            if (fc?.entityList == null) return "error: not on the field";
            int regions = 0, tiles = 0;
            foreach (var entity in fc.entityList)
            {
                if (entity?.TryCast<Last.Entity.Field.FieldTileAnimRegionEntity>() is not { } region) continue;
                regions++;
                tiles += region.animationUVDatas?.Length ?? 0;
                if (args.Length > 1) region.CueAnimation("", args[1] == "open" ? 1f : 0f);
            }
            return $"openings: {regions} regions, {tiles} tiles {(args.Length > 1 ? args[1] : "")}";
        }

        // bo place <x> <y>: the party leader onto a cell of the map, for a picture of a sprite against the tiles there
        // (a test run only: the game still thinks the leader is where it was).
        static string Place(float x, float y)
        {
            var fc = UnityEngine.Object.FindObjectOfType<FieldMap>()?.fieldController;
            var player = fc?.player;
            if (player == null) return "error: no field player";
            var from = player.GetEntityPosition();
            var here = fc.ConvertWorldPositionToCellPosition(player.transform.position);
            var world = fc.ConvertCellPositionToWorldPosition(new UnityEngine.Vector3(x, y, here.z));
            var t = player.transform;
            t.position = new UnityEngine.Vector3(world.x, world.y, t.position.z);
            var to = fc.ConvertWorldPositionToCellPosition(t.position);
            return $"place: leader from ({from.x:0.#},{from.y:0.#}) [cell {here.x:0.#},{here.y:0.#},{here.z:0.#}] to cell ({to.x:0.#},{to.y:0.#},{to.z:0.#})";
        }

        // bo order: what decides whether a tile layer is drawn over the leader: every map mesh and the leader's renderers
        // with their depth, sorting layer, order and render queue, and the camera's sorting rule.
        static string Order()
        {
            var fc = UnityEngine.Object.FindObjectOfType<FieldMap>()?.fieldController;
            var player = fc?.player;
            if (player == null) return "error: no field player";
            var text = new System.Text.StringBuilder();
            var p = player.transform.position;
            var cell = fc.ConvertWorldPositionToCellPosition(p);
            text.Append($"order: leader at ({p.x:0.##},{p.y:0.##},{p.z:0.####}) cell ({cell.x:0.#},{cell.y:0.#},{cell.z:0.#})");
            string Line(UnityEngine.Renderer r)
            {
                var b = r.bounds;
                var m = r.sharedMaterial;
                return $"{r.GetIl2CppType().Name} {r.gameObject.name} < {r.transform.parent?.name} z {r.transform.position.z:0.####} " +
                       $"bounds z {b.min.z:0.####}..{b.max.z:0.####} y {b.min.y:0.#}..{b.max.y:0.#} sort {r.sortingLayerName}/{r.sortingOrder} " +
                       $"queue {m?.renderQueue} shader {m?.shader?.name} on {r.enabled && r.gameObject.activeInHierarchy}";
            }
            foreach (var r in player.gameObject.GetComponentsInChildren<UnityEngine.Renderer>(true))
                text.Append(" | " + Line(r));
            foreach (var r in UnityEngine.Object.FindObjectsOfType<UnityEngine.MeshRenderer>())
                if (r != null && r.enabled && r.gameObject.activeInHierarchy) text.Append(" || " + Line(r));
            var cam = UnityEngine.Camera.main;
            if (cam != null)
                text.Append($" || camera {cam.gameObject.name} ortho {cam.orthographic} z {cam.transform.position.z:0.##} " +
                            $"sort {cam.transparencySortMode} axis {cam.transparencySortAxis} opaque {cam.opaqueSortMode}");
            return text.ToString();
        }

        static string Where()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            var fm = UnityEngine.Object.FindObjectOfType<FieldMap>();
            string script = "?";
            try { script = Last.Interpreter.Integrator.Instance?.scriptName ?? "none"; } catch (Exception) { }
            int menus = 0;
            foreach (var m in UnityEngine.Resources.FindObjectsOfTypeAll<Last.UI.KeyInput.MainMenuController>())
                if (m != null && m.gameObject.scene.IsValid()) menus++;
            var bm = BattlePlugManager.Instance();
            bool title = UnityEngine.Object.FindObjectOfType<Last.UI.KeyInput.TitleWindowController>() != null;
            return $"scene {scene} title {title} field {fm != null} controller {fm?.fieldController != null} map {MapScripts.MapId} script '{script}' " +
                   $"main menus {menus} battle {bm != null && bm.IsBattle()} time scale {UnityEngine.Time.timeScale} frame {UnityEngine.Time.frameCount}";
        }

        // bo find <name>: the monster parties with a monster whose name has <name> (Monster1..9 by reflection:
        // each game has its own count)
#if FF6_BUILD
        // the Blitz input bar (Last.UI.KeyInput.SpecialAbilityCommandImageController): each slot's arrow images and
        // button icon (SpecialAbilityCommandImageContent.keyIconController) as drawn, with the CanvasGroup alpha above
        // it. `fill` first gives every bar ActionKey, Down, SwitchLeft, Up (the Deck report 2026-12-03: a Blitz's button
        // inputs were missing under the SNES style, only its arrows showed).
        static string BlitzBar(bool fill)
        {
            var bars = UnityEngine.Resources.FindObjectsOfTypeAll<Last.UI.KeyInput.SpecialAbilityCommandImageController>();
            var parts = new List<string> { $"{bars.Length} bars" };
            foreach (var bar in bars)
            {
                if (bar == null || bar.gameObject.scene.name == null) continue;
                if (fill)
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Last.Defaine.SpecialAbilityCommandId>();
                    list.Add(Last.Defaine.SpecialAbilityCommandId.ActionKey);
                    list.Add(Last.Defaine.SpecialAbilityCommandId.DownArrow);
                    list.Add(Last.Defaine.SpecialAbilityCommandId.SwitchLeft);
                    list.Add(Last.Defaine.SpecialAbilityCommandId.UpArrow);
                    try { bar.SetImageListByCommandIdList(list); }
                    catch (Exception e) { parts.Add($"fill: {e.GetType().Name} {e.Message}"); }
                }
                parts.Add($"bar {Path(bar.transform)} active {bar.gameObject.activeInHierarchy}");
                int n = 0;
                foreach (var c in bar.GetComponentsInChildren<Last.UI.SpecialAbilityCommandImageContent>(true))
                {
                    if (!c.gameObject.activeInHierarchy || n++ >= 6) continue;
                    var key = c.keyIconController;
                    string Img(UnityEngine.UI.Image i) => i == null ? "none" :
                        $"{(i.gameObject.activeInHierarchy && i.enabled ? "on" : "off")} {(i.sprite != null ? i.sprite.name : "-")} a{Alpha(i.transform):0.##}";
                    string keyText = "none";
                    if (key != null)
                    {
                        var imgs = new List<string>();
                        foreach (var i in key.GetComponentsInChildren<UnityEngine.UI.Image>(true)) imgs.Add($"{i.name}:{Img(i)}");
                        keyText = $"{Path(key.transform)} active {key.gameObject.activeInHierarchy} a{Alpha(key.transform):0.##} [{string.Join(", ", imgs)}]";
                    }
                    parts.Add($"  slot {n}: up {Img(c.upArrowImage)}; diag {Img(c.diagonalArrowImage)}; key {keyText}");
                }
            }
            return string.Join(" | ", parts);
        }

        static float Alpha(UnityEngine.Transform t)
        {
            float a = 1f;
            for (; t != null; t = t.parent)
            {
                var g = t.GetComponent<UnityEngine.CanvasGroup>();
                if (g != null) a *= g.alpha;
            }
            return a;
        }

        static string Path(UnityEngine.Transform t)
        {
            var names = new List<string>();
            for (int k = 0; t != null && k < 8; t = t.parent, k++) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }
#endif

        static string Find(string name)
        {
            var mm = Last.Data.Master.MasterManager.Instance;
            var monsters = mm?.GetList<Last.Data.Master.Monster>();
            var parties = mm?.GetList<Last.Data.Master.MonsterParty>();
            if (monsters == null || parties == null) return "error: no master data";
            var ids = new Dictionary<int, string>();
            foreach (var kv in monsters)
            {
                var n = GameText.Get(kv.Value.MesIdName) ?? "";
                if (n.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) ids[kv.Key] = n;
            }
            var found = new List<string>();
            var props = new List<System.Reflection.PropertyInfo>();
            for (int i = 1; i <= 9; i++)
            {
                var p = typeof(Last.Data.Master.MonsterParty).GetProperty("Monster" + i);
                if (p != null) props.Add(p);
            }
            foreach (var kv in parties)
            {
                var names = new List<string>();
                foreach (var p in props)
                    if (p.GetValue(kv.Value) is int m && m > 0 && ids.TryGetValue(m, out var n)) names.Add($"{n} ({m})");
                if (names.Count > 0) found.Add($"party {kv.Key}: {string.Join(", ", names)}");
                if (found.Count >= 12) break;
            }
            return $"{ids.Count} monsters match; " + (found.Count > 0 ? string.Join(" | ", found) : "no party");
        }

        static string State()
        {
            if (!GameFeatures.HasAtb)
                return $"{Game.Describe()} | ATB unavailable | enemy hp {Settings.EnemyHp.Value} (shown {EnemyAtb.HpShown}) " +
                    $"mp {Settings.EnemyMp.Value} (shown {EnemyAtb.MpShown}) status {Settings.EnemyStatus.Value} panel '{EnemyInfo.Shown}' | " +
                    $"interface {Settings.InterfaceStyle.Value} font {Settings.RetroMenuFont.Value} | {SnesArt.Describe()}";
            var sys = SystemConfig.Instance();
            var cfg = UserDataManager.Instance()?.Config;
            var parts = new List<string>
            {
                $"pause {Settings.Pause.Value} cast {Settings.CastBars.Value} enemy {Settings.EnemyAtb.Value}",
                $"atb type {sys?.ATBBattleType} mode index {cfg?.BattleModeIndex}",
                $"waiting {PauseAtb.Waiting()} turn up {PauseAtb.TurnUp()} held {PauseAtb.Hold()} acting {PauseAtb.Acting} " +
                $"ready {PauseAtb.Ready} (held {PauseAtb.ReadyHeld}) status anim {PauseAtb.StatusAnimating} (held {PauseAtb.StagingHeld}) " +
                $"actions held {PauseAtb.ActionsHeld} frozen {PauseAtb.Frozen} " +
                $"casts held {PauseAtb.ChantsHeld} status held {PauseAtb.ConditionsHeld}",
                $"cast drawn {CastBars.Drawn} full {CastBars.FullValue} gauge art {(CastBars.GaugeImage?.sprite != null ? CastBars.GaugeImage.sprite.name : "none")}",
                $"enemy gauges shown {EnemyAtb.Shown} fill {EnemyAtb.Art} in {EnemyAtb.Where}",
                $"enemy hp {Settings.EnemyHp.Value} (shown {EnemyAtb.HpShown}, {EnemyAtb.DescribeLives()} shown {EnemyAtb.LivesShown}) mp {Settings.EnemyMp.Value} (shown {EnemyAtb.MpShown}) status {Settings.EnemyStatus.Value} weak {Settings.EnemyElements.Value} items {Settings.EnemyItems.Value} panel '{EnemyInfo.Shown}'",
                $"glow {Settings.EnemyGlow?.Value} lit {EnemyGlow.Lit} '{EnemyGlow.Now}' party cycling '{EnemyGlow.PartyNow}'",
            };
            var bm = BattlePlugManager.Instance();
            var progress = bm?.BattleProgress?.TryCast<BattleProgressATB>();
            if (bm != null && bm.IsBattle() && progress?.gaugeStatusDictionary != null)
            {
                var g = progress.gaugeStatusDictionary;
                var units = new List<string>();
                foreach (var u in bm.GetEnemyUnits())
                    if (u != null && g.ContainsKey(u)) units.Add($"enemy {u.UniqueId} {g[u]:0.0}");
                foreach (var u in bm.GetPlayerUnits())
                    if (u != null && g.ContainsKey(u)) units.Add($"{u.GetOwnedCharacterData()?.Name} {g[u]:0.0} wait {CastBars.WaitLeft(u):0.00}");
                parts.Add($"gauges (max {BattleProgressATB.MaxATBGauge}): {string.Join(", ", units)}");
            }
            return string.Join(" | ", parts);
        }
    }
}
