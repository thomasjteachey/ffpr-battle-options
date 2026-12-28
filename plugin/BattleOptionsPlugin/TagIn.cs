#if FF6_BUILD
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Last.Battle;
using Last.Data;
using Last.Data.Master;
using Last.Data.User;
using Last.Defaine.Master;
using Last.Interpreter;
using Last.Management;
using Last.UI;
using PrKit;
using ConditionType = Last.Defaine.ConditionType;
using Controller = Last.UI.KeyInput.BattleCommandSelectController;
using Content = Last.UI.KeyInput.BattleCommandSelectContentController;
using MenuKey = Il2CppSystem.Input.Key;

namespace BattleOptions
{
    // Tag In (Config menu, off by default): wherever the story lets you change the party, a battle command under Defend
    // that trades the character whose turn it is for one who isn't in the party. Picking who comes in is a menu like
    // Magic's or Item's: with Battle Mode on Wait (or Pause) time stands still meanwhile. The one who leaves jumps off
    // the screen, the other jumps in, with an empty gauge: it takes the turn (TagInSwap.cs). For that battle only: the
    // field party stays as it was.
    // FF VI only: no other Pixel Remaster lets the player choose who is in the party.
    //
    // The command is made the way Combat Log's is (CombatLogCommand.cs): a Command of our own in the list of the
    // Defend page, which the game draws like its own entries; picking it opens our window (TagInWindow.cs).
    sealed partial class TagIn : Feature
    {
        internal static bool Offered => Game.Current == PrGame.FF6 && hooked > 0;
        static bool On => Settings.TagIn?.Value == true;

        const int CommandId = 7128;
        const string NameKey = "MSG_BATTLEOPTIONS_TAG_IN";
        static int hooked;
        static Command command;
        static Il2CppSystem.Collections.Generic.List<Command> listWithTag;

        public override void Apply(Harmony harmony)
        {
            MenuKeys.ApplyModal(harmony, () => open);
            void Hook(System.Reflection.MethodBase method, string prefix = null, string postfix = null)
            {
                if (Hooks.Patch(harmony, method, typeof(TagIn), prefix: prefix, postfix: postfix)) hooked++;
            }
            Hook(AccessTools.Method(typeof(Controller), nameof(Controller.SetCommandData)), postfix: nameof(AddToDefendPage));
            Hook(AccessTools.Method(typeof(Controller), nameof(Controller.UpdateByState)), prefix: nameof(AddToDefendPage));
            Hook(AccessTools.Method(typeof(Controller), nameof(Controller.CommandEnableUpdate)), postfix: nameof(EnableUpdate_Postfix));
            foreach (var update in new[] { nameof(Controller.DefenceUpdate), nameof(Controller.NormalUpdate) })
                Hook(AccessTools.Method(typeof(Controller), update), prefix: nameof(Update_Prefix));
            Hook(AccessTools.Method(typeof(Controller), "_SettingClick_b__41_0"), prefix: nameof(Click_Prefix));
            foreach (var name in new[] { nameof(Content.SetCommandNameText), nameof(Content.UpdateView) })
                Hook(AccessTools.Method(typeof(Content), name, new[] { typeof(Command) }), postfix: nameof(Name_Postfix));
            Hook(AccessTools.Method(typeof(BattleActExection), nameof(BattleActExection.UpdateExection)), prefix: nameof(Held_Prefix));
            Hook(AccessTools.DeclaredMethod(typeof(BattleProgressATBFF6), nameof(BattleProgressATBFF6.Update)), prefix: nameof(HeldTime_Prefix));
            Hook(AccessTools.DeclaredMethod(typeof(BattleProgressATBFF6), nameof(BattleProgressATBFF6.SetActData)), prefix: nameof(SetActData_Prefix));
            Hook(AccessTools.DeclaredMethod(typeof(FF6BattlePlayerAnimatorBase), nameof(FF6BattlePlayerAnimatorBase.InBattle)), prefix: nameof(NoRunIn_Prefix));
            BattleLifecycle.Entered += _ => BattleChanged();
            BattleLifecycle.Exited += _ => BattleChanged();
            Kit.Info($"[tag in] {hooked} of 12 hooks");
        }

        static void BattleChanged()
        {
            Close();
            EndSwap("the battle changed");
            replaced.Clear();
            gone.Clear();
            blocked = null;
            askedList = IntPtr.Zero;
        }

        public override void Update()
        {
            try
            {
                keys.Update();
                MenuKeys.UpdateModalRelease();
                UpdateWindow();
            }
            catch (Exception e) { Hooks.WarnOnce("tag in window", e); Close(); }
            UpdateSwap();
        }

        // ---- when the party can change ------------------------------------------------------------------------------

        // Areas (the master's area ids) of Cyan's dream, whose party the story picks, and of the two places where several
        // parties are out at once: there a member of another party is not on hand.
        static readonly HashSet<int> DreamAreas = new() { 19, 23, 51, 52 };
        static readonly HashSet<int> SplitPartyAreas = new() { 42, 50 };   // Kefka's Tower, the Phoenix Cave
        const int Blackjack = 4, Falcon = 5;

        static string blocked;   // why this battle has no Tag In ("" when it has one), read once a battle: its flags don't change
        static bool testAllow;

        static int Flag(int block, int index) => DataStorage.Instance?.Get(DataStorage.Category.kScenarioFlag1 + (block - 1), index) ?? 0;

        static int Area() => Master.Get<Map>(UserDataManager.Instance()?.CurrentMapId ?? 0)?.AreaId ?? 0;

        static bool Flies(int transport)
        {
            var all = UserDataManager.Instance()?.GetOwnedTransportationsClone();
            for (int i = 0; all != null && i < all.Count; i++)
                if (all[i]?.Id == transport) return all[i].Enable;
            return false;
        }

        static string Blocked(BattlePlugManager battle)
        {
            if (testAllow) return "";
            if (blocked != null) return blocked;
            return blocked = WhyNot(battle);
        }

        static string WhyNot(BattlePlugManager battle)
        {
            if (battle.IsArBattle || battle.IsColosseumBattle()) return "the Colosseum";
            foreach (var flag in new[] { BattleFlagType.NoResultNoSave, BattleFlagType.FinalBattle, BattleFlagType.EventBattle })
                if (battle.IsMatchBattleFlagTypes(flag)) return $"a story battle ({flag})";
            if (DreamAreas.Contains(Area())) return "Cyan's dream";
            // Narshe, while the party for Zozo is being chosen
            if (Flag(1, 138) == 1 && Flag(1, 207) == 0) return "";
            // the airship is where the party changes: the Falcon after the world's ruin, the Blackjack before it,
            // except while the story has taken it away or fixed who comes along
            if (Flag(2, 41) == 1) return Flies(Falcon) ? "" : "no Falcon yet";
            if (!Flies(Blackjack)) return "no airship";
            if (Flag(2, 28) == 1) return "";
            if (Flag(2, 2) == 1 || Flag(1, 225) == 1) return "the story has fixed the party";
            return "";
        }

        // The recruited characters who are neither in this battle nor in another party that is out now
        static List<OwnedCharacterData> Bench(BattlePlugManager battle)
        {
            var bench = new List<OwnedCharacterData>();
            var user = UserDataManager.Instance();
            var all = user?.GetOwnedCharactersClone(false);
            var players = battle?.GetPlayerUnits();
            if (all == null || players == null) return bench;
            var busy = new HashSet<int>();
            foreach (var p in players)
                if (p?.ownedCharacterData != null) busy.Add(p.ownedCharacterData.Id);
            if (SplitPartyAreas.Contains(Area()))
            {
                for (int slot = 0; slot < 3; slot++)
                {
                    var members = user.GetCorpsListClone(slot);
                    for (int i = 0; members != null && i < members.Count; i++)
                        if (members[i] != null && members[i].CharacterId > 0 && !fieldParty.Contains(members[i].CharacterId)) busy.Add(members[i].CharacterId);
                }
            }
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].IsEnableCorps && all[i].Parameter != null && !busy.Contains(all[i].Id)) bench.Add(all[i]);
            return bench;
        }

        // this battle's own field party (whoever was tagged out can come back in)
        static HashSet<int> fieldParty
        {
            get
            {
                var ids = new HashSet<int>();
                var party = UserDataManager.Instance()?.GetCorpsListClone();
                for (int i = 0; party != null && i < party.Count; i++)
                    if (party[i] != null && party[i].CharacterId > 0) ids.Add(party[i].CharacterId);
                return ids;
            }
        }

        static bool Has(Il2CppSystem.Collections.Generic.List<Condition> conditions, params ConditionType[] types)
        {
            for (int i = 0; conditions != null && i < conditions.Count; i++)
                if (conditions[i] != null && types.Contains((ConditionType)conditions[i].ConditionType)) return true;
            return false;
        }

        // KO'd or petrified: they can't come in, and can't leave
        static bool Down(CharacterParameterBase p) =>
            p == null || p.CurrentHP <= 0 || Has(p.CurrentConditionList, ConditionType.UnableFight, ConditionType.Mineralization);

        // The one whose command window is up can leave (not a Magitek rider, nor someone controlling a monster)
        static bool CanLeave(BattlePlugManager battle, BattlePlayerData who)
        {
            if (who?.ownedCharacterData == null || who.corps == null || Down(who.BattleUnitDataInfo?.Parameter)) return false;
            if (who.IsManipulate || who.ManipulatedUnitData != null) return false;
            return battle.EventCommand?.GetPlayerEntity(who.ownedCharacterData.Id) is { } body && !body.RideOnMagicArmor;
        }

        static BattlePlayerData Acting() => BattleUIManager.Instance?.GetSelectedTarget();

        static bool Wanted(BattlePlayerData who)
        {
            var battle = BattlePlugManager.Instance();
            return On && step == Step.None && battle != null && battle.IsBattle() && who != null &&
                   Blocked(battle) == "" && CanLeave(battle, who) && Bench(battle).Count > 0;
        }

        // ---- the command under Defend -------------------------------------------------------------------------------

        static bool IsTag(Command c) => c != null && c.Id == CommandId;

        static Command TagCommand()
        {
            if (command != null) return command;
            if (!GameText.Set(NameKey, Words.TagInName)) return null;
            return command = new Command { Id = CommandId, MesIdName = NameKey, MesIdDescription = NameKey };
        }

        static IntPtr askedList, askedFor;

        // The Defend page's list, with Tag In after the game's entries: set when a character's commands are set, and again
        // before a page is drawn (a list the game has made anew, or another character's turn)
        public static void AddToDefendPage(Controller __instance)
        {
            try
            {
                if (__instance == null || (!On && listWithTag == null)) return;
                var current = __instance.defenceList;
                if (current == null) return;
                var who = __instance.SelectedTarget ?? Acting();
                IntPtr list = current.Pointer, whom = who?.Pointer ?? IntPtr.Zero;
                if (list == askedList && whom == askedFor) return;
                bool ours = listWithTag != null && list == listWithTag.Pointer, wanted = Wanted(who);
                askedList = list;
                askedFor = whom;
                if (ours == wanted) return;
                var made = new Il2CppSystem.Collections.Generic.List<Command>(current);
                for (int i = made.Count - 1; i >= 0; i--)
                    if (IsTag(made[i])) made.RemoveAt(i);
                if (wanted)
                {
                    var tag = TagCommand();
                    if (tag == null) { askedList = IntPtr.Zero; return; }
                    made.Add(tag);
                }
                listWithTag = wanted ? made : null;
                __instance.defenceList = made.Cast<Il2CppSystem.Collections.Generic.IEnumerable<Command>>();
                askedList = made.Pointer;
                // the page is already up (the cursor's place is remembered): draw it again with the new list
                if (__instance.stateMachine?.Current == Controller.State.Defence) __instance.DefenceInit();
            }
            catch (Exception e) { Hooks.WarnOnce("tag in command list", e); }
        }

        // the game names a command through its own tables, which don't have ours
        public static void Name_Postfix(Content __instance, Command command)
        {
            try
            {
                if (IsTag(command) && __instance?.view != null) __instance.view.SetCommandNameText(Words.TagInName);
            }
            catch (Exception e) { Hooks.WarnOnce("tag in command name", e); }
        }

        // the game greys a command it doesn't know how to use
        public static void EnableUpdate_Postfix(Controller __instance)
        {
            try
            {
                var contents = __instance?.contentList;
                for (int i = 0; contents != null && i < contents.Count; i++)
                    if (IsTag(contents[i]?.TargetCommand) && !contents[i].IsEnable) contents[i].SetCommandEnable(true);
            }
            catch (Exception e) { Hooks.WarnOnce("tag in command enable", e); }
        }

        // Action on Tag In opens the window; the game doesn't see that press
        public static bool Update_Prefix(Controller __instance)
        {
            try
            {
                if (open || !MenuKeys.Pressed(MenuKey.Action) || !IsTag(Focused(__instance))) return true;
                MenuKeys.Take(MenuKey.Action);
                Open();
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("tag in command", e); return true; }
        }

        public static bool Click_Prefix(Controller __instance, int index)
        {
            try
            {
                var contents = __instance?.contentList;
                if (contents == null || index < 0 || index >= contents.Count || !IsTag(contents[index]?.TargetCommand)) return true;
                Open();
                return false;
            }
            catch (Exception e) { Hooks.WarnOnce("tag in command click", e); return true; }
        }

        static Command Focused(Controller controller)
        {
            var contents = controller?.contentList;
            int index = controller?.selectCursor?.Index ?? -1;
            return contents != null && index >= 0 && index < contents.Count ? contents[index]?.TargetCommand : null;
        }

        // ---- tests ("bo tagin ...") ---------------------------------------------------------------------------------

        internal static string Test(string[] args)
        {
            var battle = BattlePlugManager.Instance();
            string what = args.Length > 1 ? args[1] : "";
            switch (what)
            {
                case "allow":
                    testAllow = args.Length < 3 || args[2] != "off";
                    askedList = IntPtr.Zero;
                    break;
                case "active" or "wait":   // the battle mode of this session (the save's stays)
                    if (SystemConfig.Instance() is { } mode) mode._ATBBattleType_k__BackingField = what == "wait" ? ATBBattleType.Wait : ATBBattleType.Active;
                    break;
                case "hp": testHp = args.Length > 2 && args[2] != "off" ? args[2] : null; break;
                case "open": Open(); break;
                case "up": Move(0, -1); break;
                case "down": Move(0, 1); break;
                case "left": Move(-1, 0); break;
                case "right": Move(1, 0); break;
                case "ok": Choose(); break;
                case "cancel": Close(); break;
                case "focus": return FocusCommand();
                case "bench":
                    return string.Join("; ", Bench(battle).Select(c => $"{c.Id}:{c.Name} status {c.characterStatusId} hp {c.Parameter.CurrentHP} mp {c.Parameter.CurrentMP} down {Down(c.Parameter)}"));
                case "why": return battle == null ? "no battle" : $"rule: {(WhyNot(battle) is { Length: > 0 } why ? why : "party can change")}";   // the flags as they are now
                case "owned": return DescribeOwned();
                case "party": return DescribeParty(battle);
            }
            return Describe();
        }

        // the Defend page with the hand on Tag In, for a run without a keyboard
        static string FocusCommand()
        {
            var controller = UnityEngine.Object.FindObjectOfType<Controller>();
            if (controller == null) return "command window: none";
            controller.stateMachine.Change(Controller.State.Defence);
            var contents = controller.contentList;
            for (int i = 0; contents != null && i < contents.Count; i++)
                if (IsTag(contents[i]?.TargetCommand) && contents[i].gameObject.activeInHierarchy)
                {
                    controller.selectCursor.Index = i;
                    controller.SetCursor(i);
                    break;
                }
            return Describe();
        }

        internal static string Describe()
        {
            var battle = BattlePlugManager.Instance();
            bool fight = battle != null && battle.IsBattle();
            var controller = UnityEngine.Object.FindObjectOfType<Controller>();
            var names = new List<string>();
            var contents = controller?.contentList;
            for (int i = 0; contents != null && i < contents.Count; i++)
            {
                var c = contents[i];
                if (c == null || !c.gameObject.activeInHierarchy) continue;
                names.Add($"{c.TargetCommand?.Id}{(c.IsEnable ? "" : " off")} [{c.GetComponentInChildren<UnityEngine.UI.Text>()?.text}]");
            }
            string why = fight ? Blocked(battle) : "no battle";
            return $"tag in {(On ? "on" : "off")}, hooks {hooked}, {(why == "" ? "party can change" : "not here: " + why)}; " +
                   $"acting {Acting()?.ownedCharacterData?.Name ?? "nobody"}; page {controller?.stateMachine?.Current} entries {string.Join(", ", names)}; focused {Focused(controller)?.Id}; " +
                   $"window {(open ? $"open on {picked + 1} of {choices.Count}: {string.Join(" / ", choices.Select(c => c.Name + (Down(c.Parameter) ? " (down)" : "")))} {string.Join(" ", cells.Select(c => $"[{(c.Art.sprite != null ? $"{c.Art.sprite.name} {c.Art.sprite.rect.width:F0}x{c.Art.sprite.rect.height:F0}" : "no sprite")} {c.Hp.text}]"))}, hp size {(cells.Count > 0 ? cells[0].Hp.fontSize : 0)} {(cells.Count > 0 ? cells[0].Hp.font?.name : "")}, {columns} across, misfits: {(Misfits() is { Length: > 0 } bad ? bad : "none")}" : "closed")}; " +
                   $"atb {SystemConfig.Instance()?.ATBBattleType}, time waited {TimeWaited}, acts held {ActsHeld}, time held {TimeHeld}; step {step}, swaps {Swaps}, last {LastSwap}";
        }

        static string DescribeParty(BattlePlugManager battle)
        {
            var players = battle?.GetPlayerUnits();
            if (players == null) return "no battle";
            var atb = battle.BattleProgress?.TryCast<BattleProgressATB>();
            var parts = new List<string>();
            foreach (var p in players)
            {
                var q = p.BattleUnitDataInfo.Parameter;
                var body = battle.EventCommand.GetPlayerEntity(p.ownedCharacterData.Id);
                var at = body != null ? body.transform.localPosition : default;
                var conditions = new List<int>();
                for (int i = 0; q.CurrentConditionList != null && i < q.CurrentConditionList.Count; i++) conditions.Add(q.CurrentConditionList[i].Id);
                parts.Add($"{p.ownedCharacterData.Name} hp {q.CurrentHP} mp {q.CurrentMP} at {at.x:F0},{at.y:F0} pose {body?.GetAnimator()?.GetState()} " +
                          $"off by {Drawn(body?.TryCast<BattlePlayerEntity>())} side {body?.transform.parent?.name}*{body?.transform.localScale.x:F0} row {p.corps?.Id} gauge {atb?.GetAtbGaugeByUnitData(p):F0} sprite {body?.TryCast<BattlePlayerEntity>()?.SpriteAnimBattle?.SelectedKey}/{body?.CharacterSR?.Sprite?.name} conds [{string.Join(" ", conditions)}]");
            }
            return string.Join(" | ", parts);
        }

        // what the save would hold: the field party, then everyone's HP, MP, experience and statuses
        static string DescribeOwned()
        {
            var user = UserDataManager.Instance();
            var all = user?.GetOwnedCharactersClone(false);
            var party = user?.GetCorpsListClone();
            if (all == null || party == null) return "no party";
            var slots = new List<string>();
            for (int i = 0; i < party.Count; i++) slots.Add($"{party[i].CharacterId} {party[i].Id}");
            var parts = new List<string>();
            for (int i = 0; i < all.Count; i++)
                parts.Add($"{all[i].Id}:{all[i].Name} hp {all[i].Parameter.CurrentHP} mp {all[i].Parameter.CurrentMP} exp {all[i].CurrentExp} conds {all[i].Parameter.CurrentConditionList?.Count ?? 0}");
            return $"field party {string.Join(",", slots)}; {string.Join("; ", parts)}";
        }
    }
}
#endif
