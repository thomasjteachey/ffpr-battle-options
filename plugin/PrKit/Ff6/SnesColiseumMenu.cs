using System;
using System.Collections.Generic;
using Last.Management;
using Last.UI;
using ColosseumController = Last.UI.KeyInput.ColosseumController;
using ItemListContentController = Last.UI.KeyInput.ItemListContentController;
using Key = Il2CppSystem.Input.Key;

namespace PrKit.Ff6
{
    // The Coliseum's screens as a SNES mod has them: SnesColiseumMod.PrizeColumn and FinalWager.
    //
    // The prize column. The PR's wager list is a grid of two columns, both of wagers. With the column on, each wager
    // is followed in the list by an entry of its own for its prize, so the grid itself draws wagers on the left and
    // prizes on the right, icons and scrolling included, and up, down and page (two columns at a time) move from
    // wager to wager. What is left to do here: a prize shows no count, the cursor never rests on one, and a click on
    // one means its wager.
    public static partial class SnesColiseum
    {
        static bool PrizesShown => mod?.PrizeColumn != null && mod.On() && mod.PrizeColumn();

        // a prize's entry carries its wager's content id, negative: no item of the game has such an id
        static bool IsPrize(ItemListContentData entry) => entry != null && entry.contentId < 0;

        static void AddMenuHooks(HookGroup hooks, SnesColiseumMod m)
        {
            var t = typeof(ColosseumController);
            if (m.PrizeColumn != null)
            {
                hooks.Add(t, "SelectContent", prefix: nameof(SelectWager_Prefix));
                hooks.Add(t, "ContentUpdate", postfix: nameof(PrizeCell_Postfix));
                hooks.Add(t, "_ContentUpdate_b__15_0", prefix: nameof(ClickPrize_Prefix));   // a list entry's click
            }
            if (m.FinalWager)
            {
                hooks.Add(t, "SelectingChallengerInit", postfix: nameof(FinalWager_Postfix));
                hooks.Add(t, "SetSelectChallengerKeyHelp", postfix: nameof(FinalWagerHelp_Postfix));
            }
        }

        static void AddPrizes(ColosseumControllerBase controller, Il2CppSystem.Collections.Generic.List<ItemListContentData> list)
        {
            try
            {
                if (!PrizesShown || controller == null || list == null) return;
                // all of them first: a list with only some prizes in it would put wagers in the prize column
                var prizes = new List<ItemListContentData>();
                foreach (var wager in list)
                {
                    var prize = RewardName.Invoke(controller, new object[] { wager }) as string;
                    if (string.IsNullOrWhiteSpace(prize)) prize = mod.NoPrize;
                    prizes.Add(new ItemListContentData(-wager.contentId, 0, 1, 0, 0, prize, "", "", false, 0, 0, 0));
                }
                for (int i = prizes.Count - 1; i >= 0; i--) list.Insert(i + 1, prizes[i]);
            }
            catch (Exception e) { Hooks.WarnOnce("coliseum-prize-column", e); }
        }

        // The index is a prize's after left or right (stay on the line the cursor is on) and when the game puts the
        // cursor on the last entry of a list that got shorter (that prize's wager).
        public static void SelectWager_Prefix(ColosseumController __instance, ref int index)
        {
            try
            {
                var list = __instance?.contentDataList;
                if (!PrizesShown || list == null || index < 1 || index >= list.Count || !IsPrize(list[index])) return;
                int line = index - 1;
                for (int i = 0; i < list.Count; i += 2)
                    if (list[i].IsFocus) { line = i; break; }
                index = line;
                if (__instance.selectContentCursor != null) __instance.selectContentCursor.Index = line;
            }
            catch (Exception e) { Hooks.WarnOnce("coliseum-prize-cursor", e); }
        }

        // The game shows the count again each time it fills a cell, so a cell that held a prize is right for a wager.
        public static void PrizeCell_Postfix(ItemListContentData data, UnityEngine.GameObject obj)
        {
            try
            {
                if (IsPrize(data) && obj != null) obj.GetComponent<ItemListContentController>()?.SetCountActive(false);
            }
            catch (Exception e) { Hooks.WarnOnce("coliseum-prize-cell", e); }
        }

        public static void ClickPrize_Prefix(ref int id)
        {
            if (id < 0) id = -id;
        }

        // The fighter screen's update calls the cancel action only while there is one.
        public static void FinalWager_Postfix(ColosseumController __instance)
        {
            try
            {
                if (mod?.On() == true && __instance != null) __instance.onCancel = null;
            }
            catch (Exception e) { Hooks.WarnOnce("coliseum-final-wager", e); }
        }

        public static void FinalWagerHelp_Postfix(ColosseumController __instance)
        {
            try
            {
                var help = mod?.On() == true ? __instance?.view?.ChallengerSelectKeyHelpController : null;
                var shown = help?.allList?.TryCast<Il2CppSystem.Collections.Generic.List<KeyHelpIconManager.KeyHelpIconData>>();
                if (shown == null) return;
                var kept = new Il2CppSystem.Collections.Generic.List<KeyHelpIconManager.KeyHelpIconData>();
                foreach (var key in shown)
                    if (key?.Keys == null || key.Keys.Length != 1 || key.Keys[0]?.Pointer != Key.Cancel.Pointer) kept.Add(key);
                if (kept.Count < shown.Count)
                    help.SetValues(kept.Cast<Il2CppSystem.Collections.Generic.IEnumerable<KeyHelpIconManager.KeyHelpIconData>>());
            }
            catch (Exception e) { Hooks.WarnOnce("coliseum-final-wager-help", e); }
        }

        // the click the game's list entry sends: its content id
        static string ClickWager(string[] args)
        {
            var controller = ColosseumWindowManager.Instance?.controller?.TryCast<ColosseumController>();
            if (args.Length < 1 || !int.TryParse(args[0], out int wager) || ColosseumWindowManager.Instance?.IsOpen != true ||
                controller?.colosseumState != ColosseumControllerBase.ColosseumState.ItemSelect)
                return "error: coliseumclick needs the open wager list and an item content id";
            controller._ContentUpdate_b__15_0(args.Length > 1 ? -wager : wager);
            return $"clicked {wager}{(args.Length > 1 ? "'s prize" : "")}; {MenuState(controller)}";
        }

        // tests: the cursor's place, the first lines as "wager=prize", and whether the screen can be left
        static string MenuState(ColosseumControllerBase controller)
        {
            var list = controller.contentDataList;
            var lines = new List<string>();
            int prizes = 0;
            for (int i = 0; list != null && i < list.Count; i++)
                if (IsPrize(list[i]))
                {
                    prizes++;
                    if (lines.Count < 8) lines.Add($"{-list[i].contentId}={list[i].Name}");
                }
            return $"cursor {controller.selectContentCursor?.Index ?? -1}, {prizes} prizes [{string.Join(", ", lines)}], " +
                   $"cancel {(controller.onCancel != null ? "on" : "off")}";
        }
    }
}
