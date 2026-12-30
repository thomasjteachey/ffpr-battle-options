using System;
using HarmonyLib;
using Last.Data.Master;
using Last.Data.User;
using Last.Defaine;
using Last.Management;

namespace PrKit.Ff6
{
    // A weapon in each hand from the start. The SNES strikes once with each hand that holds a weapon, whoever holds them
    // (C2/31A0 skips only a hand without attack power); the Genji Glove matters in the equip menu alone. The remaster asks
    // for the glove's ability whenever a weapon goes into a hand, a joining character's own gear included, so one whose
    // row holds two weapons (a randomizer's guests) came without the first. In battle it asks for the glove again before
    // it adds the left hand's strike (SerialBattleUtility.IsSecondlyAttack). Here a character who still holds the two
    // weapons of their own row may do both. With any other weapon the game's rule stands, as the SNES's menu has it.
    public static class SnesStartingHands
    {
        static Func<bool> on;

        public static bool Apply(Harmony harmony, Func<bool> when)
        {
            on = when;
            return new HookGroup(harmony, typeof(SnesStartingHands), "starting hands")
                .Add(typeof(OwnedCharacterData), "get_HasTwoSwordStyle", postfix: nameof(TwoWeapons_Postfix))
                .Add(typeof(Serial.FF6.Management.SerialBattleUtility), "IsSecondlyAttack", postfix: nameof(SecondStrike_Postfix),
                     args: new[] { typeof(OwnedCharacterData) }).Apply().Success;
        }

        public static void TwoWeapons_Postfix(OwnedCharacterData __instance, ref bool __result) => Allow(__instance, ref __result);

        public static void SecondStrike_Postfix(OwnedCharacterData __0, ref bool __result) => Allow(__0, ref __result);

        static void Allow(OwnedCharacterData c, ref bool result)
        {
            if (result || on == null || !on()) return;
            try { result = OwnPair(c); }
            catch (Exception e) { Hooks.WarnOnce("starting-hands", e); }
        }

        static bool OwnPair(OwnedCharacterData c)
        {
            var worn = c?.EquipmentData;
            if (worn == null) return false;
            int right = Weapon(worn, EquipSlotType.Slot1), left = Weapon(worn, EquipSlotType.Slot2);
            if (right == 0 || left == 0) return false;
            var row = MasterManager.Instance?.GetData<CharacterStatus>(c.characterStatusId);
            return row != null && row.ContentId1 == right && row.ContentId2 == left;
        }

        // the content id of a real weapon in a hand (weapon type 2 is the bare hand), else 0
        static int Weapon(Il2CppSystem.Collections.Generic.Dictionary<EquipSlotType, OwnedItemData> worn, EquipSlotType slot)
        {
            var item = worn.ContainsKey(slot) ? worn[slot] : null;
            var weapon = item?.Weapon;
            return weapon != null && weapon.TypeId != 2 ? item.ContentId : 0;
        }
    }
}
