using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Last.Battle;
using Last.Data.User;
using Last.Interpreter;
using Last.Management;
using Last.Timer;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;
using MenuState = Last.UI.KeyInput.GameOverPopupController.State;
using SaveState = Last.Management.SubSceneManagerMainGame.State;

namespace BattleOptions
{
    // Retry Battle: the window after a lost fight ("Start from recent save data?") has a third choice, Retry Battle, beside
    // Yes and No. It starts the same fight again with the party as it was when the fight began: HP, MP, status, items, gil,
    // story flags and an event's countdown. The window's own choices work as ever. The battle's pause menu has it too
    // (RetryBattlePause.cs).
    //
    // What is kept: as a battle starts (BattleController.StartBattle), the save text the game itself would write
    // (UserDataManager.ToJSON) and the story's variables (DataStorage), the enemy party and the background.
    //
    // The choice: a copy of the window's No in its list of commands. The game's own code moves the cursor over however many
    // the list holds, and Confirm runs one action for the first and another for all the rest, so both lead to Choose, which
    // goes by the entry under the cursor. Before each set-up of the window the list is the game's own again.
    //
    // The restart runs inside the battle scene, as the game's own restart does (BattleController.ReStart, Return in FF V):
    // the scene only leaves a battle whose controller says End, and a lost one waits in GameOverPopup until the window is
    // answered. So the field, and an event waiting for this fight's result, see one battle that took longer.
    // ReStart itself is no use here: it keeps the party as it is now, and in FF I-IV it forgets the background.
    //
    // FF VI never opens that window in a battle: a lost one ends, the field plays its game over scene on another map and
    // opens the same window there, with the fight and the event that started it gone. While this is on, a lost fight opens
    // the battle's own copy of the window instead (BeforeLossEnds), and its Yes and its title question do what the field's do.
    sealed partial class RetryBattle : Feature
    {
        internal static bool Hooked { get; private set; }
        // Not in a mod whose events run in the kit's SNES interpreter: that notes the loss as soon as it is decided and would
        // play the lost fight's branch after a retry that was won (SnesEventPrHost).
        internal static bool Offered => Hooked && !SeedGuide.RunsOwnEvents(Missables.GameId, GameFeatures.SaveTags);
        internal static bool Wanted => Offered && Settings.RetryBattle?.Value == true;

        // --- the fight's start --------------------------------------------------------------------------------------------

        sealed class Start
        {
            public BattleController Controller;
            public int Party, Background;
            public string User, Story;
            public Countdown Clock;
        }

        // an event's countdown: a loss takes it away in FF VI (RemoveTimerFromBattleLose), and that empties the timer itself
        sealed class Countdown
        {
            public float Required, Elapsed;
            public Il2CppSystem.Collections.Generic.List<SaveState> States;
            public Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray Scripts;
            public bool Shown;
        }

        static Start start;
        static int retries;
        static string last = "nothing yet";

        public override void Apply(Harmony harmony)
        {
            var begin = typeof(BattleController).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "StartBattle" && m.GetParameters().Length > 0);
            Hooked = Hooks.Patch(harmony, begin, typeof(RetryBattle), prefix: nameof(BeforeStart))
                && Hooks.Patch(harmony, typeof(GameOverPopupController), "InitSaveLoadPopup", typeof(RetryBattle),
                    prefix: nameof(BeforeWindow), postfix: nameof(AfterWindow))
#if FF6_BUILD
                && Hooks.Patch(harmony, typeof(BattleController), "EndLoseFadeOutCallback", typeof(RetryBattle), prefix: nameof(BeforeLossEnds))
#endif
                && HookPause(harmony);
            Kit.Info($"[retry] retry battle: {(Hooked ? "ready" : "NOT hooked: not offered")}");
        }

#if FF5_BUILD
        public static void BeforeStart(BattleController __instance, InstantiateManager __0, bool __1, bool __2, int __3) => Keep(__instance, __0, __1, __3);
#elif FF3_BUILD || FF6_BUILD
        public static void BeforeStart(BattleController __instance, InstantiateManager __0, bool __1, int __2) => Keep(__instance, __0, __1, __2);
#else
        public static void BeforeStart(BattleController __instance, InstantiateManager __0, bool __1) => Keep(__instance, __0, __1, 0);
#endif

        static void Keep(BattleController controller, InstantiateManager im, bool augmented, int bet)
        {
            if (step != Step.None) return;   // our own restart: the first start is the one to go back to
            start = null;
            retries = 0;
            try
            {
                if (!Wanted || augmented || bet != 0 || im == null || !Hooks.IsA<BattleController>(controller)) return;
                var clock = Stopwatch.StartNew();
                var party = im.GetMonsterParty();
                var user = UserDataManager.Instance();
                if (party == null || user == null) return;
                start = new Start
                {
                    Controller = controller,
                    Party = party.Id,
                    Background = im.battleBackGroundAssetId,
                    User = user.ToJSON(false),
                    Story = DataStorage.Instance.Serialize(),
                    Clock = ReadClock(),
                };
                last = $"kept the start of battle {start.Party} (background {start.Background}, {(start.User.Length + start.Story.Length) / 1024} KB, " +
                       $"{clock.Elapsed.TotalMilliseconds:0.0} ms{(start.Clock == null ? "" : $", countdown {start.Clock.Elapsed:0.0} of {start.Clock.Required:0.0} s")})";
                Kit.Info("[retry] " + last);
            }
            catch (Exception e) { start = null; Hooks.WarnOnce("RetryBattle.Keep", e); }
        }

        static Countdown ReadClock()
        {
            var timer = TimerInstanceManager.Instance?.GrobalTimer;
            if (timer?.Timer == null) return null;
            return new Countdown
            {
                Required = timer.Timer.RequiredSeconcds, Elapsed = timer.Timer.ElapsedSeconds,
                States = timer.updateTargetStateList, Scripts = timer.ScriptList, Shown = timer.IsDisplayUI,
            };
        }

        static void RestoreClock(Countdown was)
        {
            var timers = TimerInstanceManager.Instance;
            if (was == null || timers == null) return;
            if (timers.GrobalTimer == null) timers.SetGrobalTimer(was.Required, was.States, was.Scripts, was.Shown);
            timers.SetGrobalTimerElapsedSeconds(was.Elapsed);
        }

        // --- the choice in the window ---------------------------------------------------------------------------------------

        // a lost fight of ours waiting in its game over window (the same window serves a game over on the field)
        static bool Available
        {
            get
            {
                if (start == null || step != Step.None || !Wanted) return false;
                try { return start.Controller != null && Phase() is "PrepareGameOver" or "GameOverFadeIn" or "GameOverPopup"; }
                catch (Exception e) { Hooks.WarnOnce("RetryBattle.Available", e); return false; }
            }
        }

        static string Phase() => start?.Controller?.stateMachine?.Current.ToString() ?? "";

        // the window as it is changed now: its own two commands and ours, and the row they stand in, which lays them out
        sealed class Choice
        {
            public GameOverLoadPopup Popup;
            public CommonCommand Yes, No, Retry;
            public UnityEngine.UI.HorizontalLayoutGroup Row;
            public UnityEngine.UI.LayoutElement Cell;   // ours: how much of the row it takes
            public float Gap;
            public int Left, Right;   // the row's own margins
            public Il2CppSystem.Action Load, Decline;
            public GameOverPopupController Menu;
            public bool Clicks;   // ours takes the mouse
        }

        static Choice choice;

        // before the game sets the window up (each time it is asked): its own list again, as that writes by place in it
        public static void BeforeWindow(GameOverPopupController __instance)
        {
            if (!Hooks.IsA<GameOverPopupController>(__instance) || choice?.Popup == null) return;
            try
            {
                if (__instance.view?.LoadPopup?.Pointer != choice.Popup.Pointer) return;
                var commands = choice.Popup.commandList;
                commands.Clear();
                commands.Add(choice.Yes);
                commands.Add(choice.No);
                Number(commands);
                choice.Retry.gameObject.SetActive(false);
                Spread(false);
            }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.BeforeWindow", e); }
        }

        public static void AfterWindow(GameOverPopupController __instance)
        {
            if (!Hooks.IsA<GameOverPopupController>(__instance) || !Available) return;
            try
            {
                var popup = __instance.view?.LoadPopup;
                var commands = popup?.commandList;
                if (commands == null || commands.Count != 2 || popup.selectCursor == null) return;
                if (choice?.Popup == null || choice.Popup.Pointer != popup.Pointer || choice.Retry == null) choice = Make(popup);
                choice.Load = popup.OnPositiveAction;
                choice.Decline = popup.OnNegativeAction;
                var menu = choice.Menu = __instance;
                popup.OnPositiveAction = popup.OnNegativeAction = (Action)(() => Choose(menu));
                if (__instance.saveData == null) commands.RemoveAt(0);   // no save: Yes is grey, and the hand never goes there
                commands.Add(choice.Retry);
                choice.Retry.Text.text = Words.RetryBattleName;
                choice.Retry.SetEnable(true);
                choice.Retry.gameObject.SetActive(true);
                Number(commands);
                popup.InitializeButton();
                Clicks(false);
                Spread(true);
                Fit();
                popup.selectCursor.Index = commands.Count - 1;   // on ours: Confirm pressed through the defeat keeps the fight
                popup.SetCommandSelectCursor();
                popup.UpdateFocus();
#if FF6_BUILD
                __instance.GotoLoadCallback = (Action)(() => Leave(false));
                __instance.GotoTitleCallBack = (Action)(() => Leave(true));
#endif
                last = "offered";
            }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.AfterWindow", e); }
        }

        static Choice Make(GameOverLoadPopup popup)
        {
            var yes = popup.commandList[0];
            var no = popup.commandList[1];
            var copy = UnityEngine.Object.Instantiate(no.gameObject, no.transform.parent, false);
            copy.name = "retry_battle";
            // the cursor sits on the selected command: a copy of the one that has it now would show a second
            foreach (var cursor in copy.GetComponentsInChildren<Last.UI.Cursor>(true)) UnityEngine.Object.Destroy(cursor.gameObject);
            var row = no.transform.parent.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            var cell = copy.GetComponent<UnityEngine.UI.LayoutElement>() ?? copy.AddComponent<UnityEngine.UI.LayoutElement>();
            return new Choice
            {
                Popup = popup, Yes = yes, No = no, Retry = copy.GetComponent<CommonCommand>(), Cell = cell,
                Row = row, Gap = row?.spacing ?? 0, Left = row?.padding.left ?? 0, Right = row?.padding.right ?? 0,
            };
        }

        // The row shares its width out evenly, and a word too long for its share is drawn smaller. With three in it, it gets
        // wider at both ends, with room for the hand between them, and ours takes what its word needs (Fit).
        static void Spread(bool three)
        {
            if (choice.Row == null) return;
            choice.Row.spacing = choice.Gap + (three ? 60 : 0);
            int more = three ? 60 : 0;
            var own = choice.Row.padding;
            choice.Row.padding = new RectOffset(choice.Left - more, choice.Right - more, own.top, own.bottom);
        }

        static void Fit() => choice.Cell.minWidth = Mathf.Min(choice.Retry.Text.preferredWidth, 340);

        // Each command's own number for the mouse: a click on the one the hand is on confirms it, on another moves the hand there
        // (InitializeButton).
        static void Number(Il2CppSystem.Collections.Generic.List<CommonCommand> commands)
        {
            for (int i = 0; i < commands.Count; i++) commands[i].GUIClickController?.SetContentIndex(i);
        }

        static void Clicks(bool on)
        {
            choice.Retry.GUIClickController?.SetEnableClick(choice.Retry.Text, on);
            choice.Clicks = on;
        }

        // The window takes no clicks until the picture has faded in; then the game lets the first two commands take them.
        static void Listen()
        {
            if (choice == null || choice.Clicks || choice.Retry == null || !Available) return;
            Fit();   // (Menu Font puts its letters in a little later)
            if (choice.Menu?.stateMachine?.Current == MenuState.SaveLoadPopup && Il2CppSystem.Fade.FadeManager.Instance?.IsStateFadeIn() == true) Clicks(true);
        }

        static void Choose(GameOverPopupController menu)
        {
            try
            {
                var popup = choice.Popup;
                var chosen = popup.commandList[popup.selectCursor.Index];
                if (chosen.Pointer == choice.Retry.Pointer) Retry(menu);
                else if (chosen.Pointer == choice.Yes.Pointer) choice.Load?.Invoke();
                else choice.Decline?.Invoke();
            }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.Choose", e); }
        }

        static void Retry(GameOverPopupController menu)
        {
            if (step != Step.None) return;
            menu.nextState = MenuState.End;
            fromPause = false;
            Kit.Info($"[retry] battle {start?.Party}: again");
            Go(Step.Dark);
        }

#if FF6_BUILD
        // --- FF VI: the window in the battle ----------------------------------------------------------------------------------

        // The faded-out end of a lost battle. (A fight the story lets the party lose is never lost by the game's own count,
        // BattleFlagType.LoseEvent, or carries the flag asked for here; both end as they always do.)
        public static bool BeforeLossEnds(BattleController __instance)
        {
            try
            {
                if (!Hooks.IsA<BattleController>(__instance) || step != Step.None || !Wanted) return true;
                if (start?.Controller == null || start.Controller.Pointer != __instance.Pointer) return true;
                if (BattlePlugManager.Instance()?.IsMatchBattleFlagTypes(Last.Defaine.Master.BattleFlagType.NoGameOverBattleEndUnableFight) != false) return true;
                var windows = GameOverPopupManager.Instance;
                if (windows == null) return true;
                if (!windows.Initialized || windows.controller == null) windows.Initialize();
                if (windows.controller == null) { Hooks.NoteOnce("retry-window", () => "[retry] the battle has no game over window: the field's game over"); return true; }
                Last.UI.ResultUIManager.Instance?.Close();
                __instance.StateChange(BattleController.BattleState.PrepareGameOver);
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.BeforeLossEnds", e); return true; }
        }

        // Yes, or the title: the battle put away, then what the field's own window does for the same answer.
        static void Leave(bool title)
        {
            toTitle = title;
            Go(Step.Leave);
        }

        static bool toTitle;
#endif

        // --- the restart --------------------------------------------------------------------------------------------------

        // Dark: fade out, and the battle put away. Settle: a few frames for everything that undoes its changes when a
        // battle is over (BattleLifecycle.Exited: Tag In, the multipliers), before the party is put back. Restore: the
        // save text is being read (partly on another thread). Load: the enemies' and the background's files.
        // Enter: the battle's objects are being made. Walk: the party walks in. Leave: FF VI, the window's other answers.
        enum Step { None, Dark, Settle, Restore, Load, Enter, Walk, Leave }

        static Step step;
        static float since;
        static int frames;
        static InstantiateManager loading;
        static Func<bool> restored;
        static double played;
        static string config;
        internal static bool failNext;   // a test: the restart gives up halfway

        static void Go(Step next) { step = next; since = Time.realtimeSinceStartup; frames = 0; }

        public override void Update()
        {
            if (step == Step.None)
            {
                try { Listen(); }
                catch (Exception e) { choice.Clicks = true; Hooks.WarnOnce("RetryBattle.Listen", e); }
                return;
            }
            try
            {
                frames++;
                float waited = Time.realtimeSinceStartup - since;
                if (waited > 20) { Fail($"stuck in {step} (battle phase {Phase()})"); return; }
                Drive(waited);
            }
            catch (Exception e) { Fail($"{step}: {e}"); }
        }

        static void Drive(float waited)
        {
            var fade = Il2CppSystem.Fade.FadeManager.Instance;
            var controller = start.Controller;
            switch (step)
            {
                case Step.Dark:
                    if (frames == 1)
                    {
                        fade?.FadeOut(0.3f, new Color(0, 0, 0, 1));
                        if (fromPause) fade?.fadeImage?.CrossFadeAlpha(1, 0.3f, true);   // (time stands still in a paused battle)
                    }
                    if (waited < 0.35f) return;
                    if (fromPause) Unpause();
                    else GameOverPopupClient.Instance()?.Close();
                    controller.Exit(false);   // None, and Clear: as ReStart. The files stay loaded for the same fight
                    Go(Step.Settle);
                    return;

                case Step.Settle:
                    if (frames < 4) return;
                    var user = UserDataManager.Instance();
                    played = user.PlayTime;
                    config = user.ConfigToJSON();
                    DataStorage.Instance.Deserialize(start.Story);
                    var reading = user.FromJsonAsync(start.User, false, false).GetAwaiter();
                    restored = () =>
                    {
                        if (!reading.IsCompleted) return false;
                        reading.GetResult();
                        return true;
                    };
                    Go(Step.Restore);
                    return;

                case Step.Restore:
                    if (!restored()) return;
                    restored = null;
                    if (failNext) { failNext = false; Fail("asked to by a test"); return; }
                    // a save text has no settings in it: the game reads them back from a text of their own. Theirs of now
                    UserDataManager.Instance().ConfigFromJson(config);
                    UserDataManager.Instance().PlayTime = played;   // the time went by all the same
                    RestoreClock(start.Clock);
                    loading = InstantiateManager.Create(start.Party, start.Background);
                    Go(Step.Load);
                    return;

                case Step.Load:
                    if (!loading.UpdateLoad()) return;
                    controller.afterGameOverScene = BattleController.AfterGameOverScene.None;
#if FF5_BUILD
                    controller.StartBattle(loading, false, false, 0);
#elif FF3_BUILD || FF6_BUILD
                    controller.StartBattle(loading, false, 0);
#else
                    controller.StartBattle(loading, false);
#endif
                    loading = null;
                    Go(Step.Enter);
                    return;

                case Step.Enter:
                    // the scene's own part of a start: it lets the battle in as the picture appears
                    if (Phase() != "CreateObj") return;
                    controller.StartInBattleAnim();
                    fade?.FadeIn(0.5f, new Color(0, 0, 0, 1));
                    Go(Step.Walk);
                    return;

                case Step.Walk:
                    if (Phase() != "InBattle" || !controller.IsEndInBattle()) return;
                    controller.StartBattle();
                    retries++;
                    last = $"battle {start.Party} started again ({retries})";
                    Kit.Info("[retry] " + last);
                    Go(Step.None);
                    return;

#if FF6_BUILD
                case Step.Leave:
                    if (frames == 1) fade?.FadeOut(0.5f, new Color(0, 0, 0, 1));
                    if (waited < 0.55f) return;
                    GameOverPopupClient.Instance()?.Close();
                    controller.Exit(true);
                    start = null;
                    last = toTitle ? "to the title" : "to the last save";
                    var field = FieldGameOverPopupManager.Instance?.controller;
                    var answer = toTitle ? field?.GotoTitleCallBack : field?.GotoLoadCallback;
                    Go(Step.None);
                    if (answer == null) { Fail("the field has no game over window"); return; }
                    answer.Invoke();
                    return;
#endif
            }
        }

        // Nothing sensible can be played on from here: the title screen, as the window's other answer.
        static void Fail(string why)
        {
            Kit.Warn($"[retry] battle {start?.Party} could not start again: {why}; back to the title");
            last = "failed: " + why;
            loading = null;
            restored = null;
            start = null;
            try { ToTitle(); }
            catch (Exception e) { Hooks.WarnOnce("RetryBattle.Title", e); }
            Go(Step.None);
        }

        static void ToTitle()
        {
            Time.timeScale = 1f;
            var game = UnityEngine.Object.FindObjectOfType<MainGame>();
            var change = typeof(MainGame).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "ChangeState" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType.IsEnum);
            if (game == null || change == null) return;
            var ps = change.GetParameters();
            var args = ps.Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            args[0] = Enum.Parse(ps[0].ParameterType, "GotoTitle");
            change.Invoke(game, args);
        }

        // --- tests --------------------------------------------------------------------------------------------------------

        // the whole party knocked out, however many they are
        internal static string Lose()
        {
            var conditions = BattlePlugManager.Instance()?.BattleConditionController;
            if (conditions == null) return "error: no battle";
            int fallen = 0;
            foreach (var member in BattlePlugManager.Instance().GetPlayerUnits())
            {
                if (member == null) continue;
                conditions.InterruptAddCondition(member, Last.Defaine.ConditionType.UnableFight);
                fallen++;
            }
            return $"{fallen} knocked out";
        }

        // the open window with our choice, or the open pause menu (or its question), for bo click and bo tree
        internal static GameObject Window()
        {
            if (Available && choice?.Popup != null && choice.Popup.gameObject.activeInHierarchy) return choice.Popup.gameObject;
            var menu = PauseMenu();
            return menu == null ? null : menu.backToTitlePopup != null ? menu.backToTitlePopup.gameObject : menu.gameObject;
        }

        internal static void SetGil(int want)
        {
            var user = UserDataManager.Instance();
            if (user != null) user.OwendGil = want;
        }

        internal static string Describe() =>
            $"retry battle: {(Wanted ? "on" : Offered ? "off" : "not offered")}; {last}; step {step}; retries {retries}; " +
            (start == null ? "no start kept" : $"battle {start.Party} background {start.Background} phase {Phase()}") +
            (ReadClock() is { } clock ? $"; countdown {clock.Elapsed:0.0} of {clock.Required:0.0} s" : "") + Party() + Lines() + PauseLines();

        static string Party()
        {
            var battle = BattlePlugManager.Instance();
            if (battle == null || !battle.IsBattle()) return "";
            var hp = new System.Collections.Generic.List<string>();
            foreach (var member in battle.GetPlayerUnits())
                if (member?.BattleUnitDataInfo?.Parameter is { } p) hp.Add($"{p.CurrentHP}/{p.ConfirmedMaxHp()}");
            return $"; party {string.Join(" ", hp)}, gil {UserDataManager.Instance()?.OwendGil}";
        }

        // the window's commands as they stand, the one under the cursor in brackets
        static string Lines()
        {
            if (choice?.Popup == null || !Available) return "";
            if (choice.Menu?.stateMachine?.Current == MenuState.BackTitlePopup) return $"; title question, line {choice.Menu.commonPopup?.selectCursor?.Index}";
            if (!choice.Popup.gameObject.activeInHierarchy) return "";
            var said = new System.Collections.Generic.List<string>();
            var commands = choice.Popup.commandList;
            for (int i = 0; i < commands.Count; i++)
            {
                var cell = commands[i].transform.Cast<RectTransform>();
                var word = commands[i].Text;
                // where it stands and how wide, then its text: the room it has, what it needs, and the size it is drawn at
                string text = $"{word?.text} {cell.anchoredPosition.x:0} w{cell.rect.width:0}";
                if (word != null)
                    text += $" (room {word.rectTransform.rect.width:0}, needs {word.preferredWidth:0}, size " +
                            $"{(word.resizeTextForBestFit ? word.cachedTextGenerator?.fontSizeUsedForBestFit : word.fontSize)} of {word.fontSize})";
                said.Add(choice.Popup.selectCursor.Index == i ? $"[{text}]" : text);
            }
            return $"; window: {string.Join(" | ", said)} (row {(choice.Row == null ? "none" : $"{choice.Row.GetComponent<RectTransform>().rect.width:0} gap {choice.Gap}+{choice.Row.spacing - choice.Gap} control {choice.Row.childControlWidth} expand {choice.Row.childForceExpandWidth}")})";
        }
    }
}
