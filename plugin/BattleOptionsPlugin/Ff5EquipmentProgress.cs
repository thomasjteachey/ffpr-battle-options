#if FF5_BUILD
using System;
using Last.Data.User;
using Last.Management;
using PrKit;

namespace BattleOptions
{
    static class Ff5EquipmentProgress
    {
        const int ChickenKnife = 14, BraveBlade = 37;
        const int ChickenKnifeMax = 127, EscapesPerPoint = 2;
        const int WinsPerPoint = 5;

        internal static string Describe(OwnedItemData item)
        {
            var weapon = item?.Weapon;
            if (weapon == null || weapon.Id is not (ChickenKnife or BraveBlade) || !Game.Require(PrGame.FF5)) return null;
            var player = UserDataManager.Instance();
            if (player == null) return null;

            if (weapon.Id == ChickenKnife)
            {
                int escapes = Math.Max(0, player.EscapeCount);
                int attack = Math.Min(ChickenKnifeMax, escapes / EscapesPerPoint);
                int remaining = Math.Max(0, ChickenKnifeMax * EscapesPerPoint - escapes);
                return Attack(attack, ChickenKnifeMax, remaining, "escape", "escapes");
            }

            var battle = BattleProviderManager.Instance?.GetSerialBattleUtility();
            if (battle == null) return null;
            int max = Math.Max(0, weapon.Attack);
            int unrecovered = Math.Max(0, player.BraveBladeEscapeCount - battle.GetBraveBladeRemediesValue());
            long wins = Math.Max(0L, (long)player.BraveBladeEscapeCount * WinsPerPoint - player.BraveBladeReliefCount);
            return Attack(Math.Max(0, max - unrecovered), max, wins, "win", "wins");
        }

        static string Attack(int current, int max, long remaining, string singular, string plural) =>
            remaining == 0 ? $"Attack {current}/{max} (max)" :
                $"Attack {current}/{max} · {EquipmentProgress.Remaining(remaining, singular, plural)} to max";
    }
}
#endif
