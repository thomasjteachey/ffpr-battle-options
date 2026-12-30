using Last.Battle;
using Last.Data.Master;
using Last.Systems;

namespace PrKit.Ff6
{
    // The hand a physical strike is made with, asked as the game's own GetFightStatus and drain function do: from the
    // running act, the right hand when there is none. CalcInfo can't tell: BattleUtility.SetCalcInfo leaves userWeapon at
    // the right hand's weapon for both strikes of a fighter with two weapons.
    public static class StrikingHand
    {
        const int UnarmedType = 2;   // the weapon type of an empty hand

        public static BattleActData.ArmType Arm => Of(BattlePlugManager.Instance()?.BattleActExection?.InStagingBattleActData);

        public static BattleActData.ArmType Of(BattleActData act) => act?.GetFightAttackArmType() ?? BattleActData.ArmType.Right;

        // the weapon of the strike being worked out: the left hand's when that hand strikes and holds one, else userWeapon
        // (also for a thrown item or a tool, which no hand strikes with)
        public static Weapon Weapon(CalcControllerProvider c)
        {
            var info = c?.calcInfo;
            var left = c?.item == null ? info?.userLeftWeapon : null;
            return left != null && left.TypeId != UnarmedType && Arm == BattleActData.ArmType.Left ? left : info?.userWeapon;
        }
    }
}
