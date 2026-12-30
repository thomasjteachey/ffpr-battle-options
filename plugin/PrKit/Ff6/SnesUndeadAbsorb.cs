using System;
using HarmonyLib;
using Last.Battle;
using Last.Battle.Function;
using Last.Data;
using Last.Data.Master;
using Last.Data.User;

namespace PrKit.Ff6
{
    // A monster's heal on an undead monster flips as a party member's does. The SNES flips heal and damage once for the
    // undead (C2/0BAF: a "reverse on undead" attack, $11A2 bit 3, on a target with the undead bit $3C95.7), whoever
    // casts, and once more for an absorbed element (C2/0BDF). The PR flips for the absorbed element too, but
    // BattleUtility.IsReverseRecovery (asked by DamageAggregater.CheckUndead, after a function's own Calc) leaves the
    // undead flip out when a monster heals a monster. A party member's heal gets it and needs nothing.
    //  * absorbed element: both flips, a heal. An undead White Dragon that absorbs Holy: its own Pearl Wind heals it on
    //    the SNES (seen in the emulator, 2026-12-24: 20000 HP to 29999) and hurt it in the port.
    //  * otherwise: the undead flip, damage (the port healed it).
    public static class SnesUndeadAbsorb
    {
        const int Absorb = 4;   // ResistanceAttributeType
        public static int Applied;
        public static string Last = "";
        static Func<bool> enabled;
        static Action<string> log;
        [ThreadStatic] static Ability current;   // the ability MainCalc is working out

        public static bool Apply(Harmony h, Func<bool> on, Action<string> info = null)
        {
            enabled = on;
            log = info;
            bool main = Hooks.Patch(h, typeof(FunctionBase), "MainCalc", typeof(SnesUndeadAbsorb), prefix: nameof(Main_Prefix),
                finalizer: nameof(Main_Finalizer),
                args: new[] { typeof(CharacterParameterBase), typeof(CharacterParameterBase), typeof(Ability), typeof(OwnedItemData) });
            return Hooks.Patch(h, typeof(BattleUtility), "IsReverseRecovery", typeof(SnesUndeadAbsorb), postfix: nameof(Reverse_Postfix),
                args: new[] { typeof(CharacterParameterBase), typeof(CharacterParameterBase) }) && main;
        }

        public static void Main_Prefix(Ability __2) => current = __2;

        public static void Main_Finalizer() => current = null;

        public static void Reverse_Postfix(CharacterParameterBase __0, CharacterParameterBase __1, ref bool __result)
        {
            if (__result || current == null || __0 == null || __1 == null) return;
            try
            {
                if (enabled?.Invoke() != true) return;
                if (__0.TryCast<EnemyCharacterParameter>() == null || __1.TryCast<EnemyCharacterParameter>() == null
                    || !__1.IsUndead()) return;
                int element = current.AttributeId;
                var resistance = element > 0 ? __1.ConfirmedResistanceAttributeList() : null;
                bool absorbs = resistance != null && resistance.TryGetValue(element, out int type) && type == Absorb;
                __result = true;
                Last = absorbs
                    ? $"ability {current.Id}: a monster heals an undead one that absorbs element {element}: both flips, a heal"
                    : $"ability {current.Id}: a monster heals an undead one: the undead flip, damage";
                if (Applied++ < 3) log?.Invoke(Last);
            }
            catch (Exception e) { Hooks.WarnOnce("SnesUndeadAbsorb", e); }
        }
    }
}
