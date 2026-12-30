#if PRKIT_PORTS   // the SNES port hosts' parts (FF IV-VI builds: PrKit.props)
using System;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using Last.Battle;
using Last.Data.Master;
using Last.Data.User;
using Last.Management;
using Last.Systems;
using PrKit.Events;
using Equipment = Il2CppSystem.Collections.Generic.Dictionary<Last.Defaine.EquipSlotType, Last.Data.User.OwnedItemData>;

namespace PrKit.Ff5
{
    // What the remaster does for a few weapons by their item, whatever their row says, where a port's are otherwise (its
    // combat.json: "weapon_rules": {"plain": [items], "escapes": {"chicken_knife": n, "brave_blade": n}}, written by
    // tools/port_ff5.py port_weapon_rules from the mod's records and code; items: content.csv's ids):
    //  * plain: weapons whose own special the mod took away: Double Lance's second blow, the Masamune's first turn, the
    //    Wonder Rod's spells one after another, the blows the Guardian, the Hardened Dagger and the Defender block.
    //  * escapes: how many escapes the Chicken Knife and the Brave Blade count, in battle and in the menus, whatever the
    //    party ran from. The save goes on counting the real ones.
    // Harness: `weaponrules`.
    static class WeaponRules
    {
        const string Setting = "weapon_rules";
        const int Guardian = 64, HardenedDagger = 75, Defender = 91, DoubleLance = 102, Masamune = 124, WonderRod = 134;
        const int BareHand = 59;         // what the game has in an empty hand

        static readonly PortRule rule = new PortRule("weapons by their item", Setting);
        static int applied;
        static string last = "nothing yet";
        static bool counting;            // the game adds an escape: it reads the real count

        internal static void Start(Harmony harmony) => rule.Start(() =>
        {
            if (!Game.Require(PrGame.FF5)) return "not FF V";
            Harness.Register("weaponrules", _ => $"weaponrules: {CombatRules.PortSetting(Setting)?.GetRawText()}; {rule.State}; applied {applied}; last: {last}",
                             "weaponrules: a port's weapons without the special the remaster gives their item, and the escapes two of them count");
            var hooks = typeof(WeaponRules);
            bool all = Hooks.Patch(harmony, typeof(UserDataManager), "get_EscapeCount", hooks, postfix: nameof(Chicken_Postfix));
            all &= Hooks.Patch(harmony, typeof(UserDataManager), "get_BraveBladeEscapeCount", hooks, postfix: nameof(Brave_Postfix));
            all &= Hooks.Patch(harmony, typeof(BattleController), "StartEscape", hooks, prefix: nameof(Escape_Prefix), finalizer: nameof(Escape_Finalizer));
            all &= Hooks.Patch(harmony, typeof(BattleUtility), "IsTwoAttackDamage", hooks, postfix: nameof(TwoBlows_Postfix));
            all &= Hooks.Patch(harmony, typeof(BattleWonderWandPlug), "GetCurrentAbilityAndSetNext", hooks, prefix: nameof(WandSpell_Prefix));
            all &= Hooks.Patch(harmony, typeof(BattleActExection), "IsWonderWandFightMagic", hooks, postfix: nameof(Wand_Postfix));
            all &= Hooks.Patch(harmony, typeof(BattleProgressATB), "SetPreeMptive", hooks, prefix: nameof(FirstTurn_Prefix), finalizer: nameof(FirstTurn_Finalizer));
            all &= Hooks.Patch(harmony, typeof(CalcControllerProvider), "GetUniqueStatus", hooks, prefix: nameof(Blow_Prefix), finalizer: nameof(Blow_Finalizer));
            return all ? null : "a weapon's special isn't hooked";
        });

        // the mod's weapon has nothing of what the remaster does for this item
        internal static bool Plain(int item) =>
            Part("plain") is { ValueKind: JsonValueKind.Array } items && items.EnumerateArray().Any(i => i.TryGetInt32(out int id) && id == item);

        static JsonElement? Part(string key) =>
            CombatRules.PortSetting(Setting) is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty(key, out var v) ? v : null;

        static void Applied(string what)
        {
            applied++;
            last = what;
        }

        // --- escapes ---
        static void Count(string weapon, ref int count)
        {
            if (!counting && Part("escapes") is { ValueKind: JsonValueKind.Object } all && all.TryGetProperty(weapon, out var v) && v.TryGetInt32(out int n)) count = n;
        }

        public static void Chicken_Postfix(ref int __result) => Count("chicken_knife", ref __result);
        public static void Brave_Postfix(ref int __result) => Count("brave_blade", ref __result);
        public static void Escape_Prefix() => counting = true;

        public static Exception Escape_Finalizer(Exception __exception)
        {
            counting = false;
            return __exception;
        }

        // --- by the attacker's weapon ---
        public static void TwoBlows_Postfix(ref bool __result)
        {
            if (!__result || !Plain(DoubleLance)) return;
            __result = false;
            Applied("one blow, not two");
        }

        public static bool WandSpell_Prefix(ref Last.Data.Master.Ability __result)
        {
            if (!Plain(WonderRod)) return true;
            __result = null;
            Applied("a blow, not the next spell");
            return false;
        }

        public static void Wand_Postfix(ref bool __result) => __result = __result && !Plain(WonderRod);

        // --- by what someone wears: their hand is empty while the game looks ---
        public static void FirstTurn_Prefix(out Gear[] __state) =>
            __state = Plain(Masamune) ? PartyState.Members().Select(m => Gear.Without(m, Masamune)).ToArray() : null;

        public static Exception FirstTurn_Finalizer(Gear[] __state, Exception __exception)
        {
            foreach (var g in __state ?? Array.Empty<Gear>()) g.PutBack();
            return __exception;
        }

        // (one who hits themself blocks nothing, and is the attacker, whose weapon the game needs)
        public static void Blow_Prefix(CalcControllerProvider __instance, out Gear __state)
        {
            var target = __instance.targetCharaData;
            bool own = target != null && __instance.userCharaData?.Id == target.Id;
            __state = own ? default : Gear.Without(target, new[] { Guardian, HardenedDagger, Defender }.Where(Plain).ToArray());
        }

        public static Exception Blow_Finalizer(Gear __state, Exception __exception)
        {
            __state.PutBack();
            return __exception;
        }

        // Someone's gear, swapped for a copy without some items. (The game's threads read the old one or the new one, never half.)
        // An empty hand holds the game's own item for one: its damage code reads both hands and fails on a missing one.
        public readonly struct Gear
        {
            readonly OwnedCharacterData who;
            readonly Equipment all;

            Gear(OwnedCharacterData who, Equipment all) { this.who = who; this.all = all; }

            internal static Gear Without(OwnedCharacterData who, params int[] items)
            {
                var all = who?.EquipmentData;
                if (all == null || items.Length == 0) return default;
                var left = new Equipment();
                string taken = null;
                foreach (var worn in all)
                {
                    bool own = worn.Value != null && items.Contains(worn.Value.ContentId);
                    if (own) taken = $"item {worn.Value.ContentId} of character {who.Id} has no special";
                    left.Add(worn.Key, own ? Bare() : worn.Value);
                }
                if (taken == null) return default;
                who.EquipmentData = left;
                Applied(taken);
                return new Gear(who, all);
            }

            static OwnedItemData bare;

            static OwnedItemData Bare()
            {
                if (bare != null) return bare;
                var content = MasterManager.Instance.GetData<Content>(BareHand);
                return bare = new OwnedItemData(content, MasterManager.Instance.GetData<Weapon>(content.TypeValue), 0, null);
            }

            internal void PutBack()
            {
                if (who != null) who.EquipmentData = all;
            }
        }
    }
}
#endif
