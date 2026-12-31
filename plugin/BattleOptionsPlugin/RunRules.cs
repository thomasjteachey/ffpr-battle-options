using System.Collections.Generic;

namespace BattleOptions
{
    // What another mod may decide (the kit's OptionRules: a randomizer whose seed says how the run plays): the settings
    // that change the game. Those that only change how things look or read are the player's under any rules.
    static class RunRules
    {
        // Every setting that changes how a run plays or tells what the game doesn't, with the value the plain game has.
        internal static readonly Dictionary<string, string> Gameplay = new()
        {
            ["TurnOrder"] = "false", ["TagIn"] = "false", ["SmartAutoBattle"] = "false", ["RetryBattle"] = "false",
            ["EnemyHp"] = "false", ["EnemyMp"] = "false", ["EnemyAtb"] = "false", ["EnemyWeaknesses"] = "false", ["EnemyStealDrop"] = "false",
            ["Missables"] = "false", ["SmoothWalking"] = "true", ["NewGamePlus"] = "false", ["FreeElRespec"] = "false",
            ["PartyMaxHP"] = "100", ["PartyMaxMP"] = "100", ["PartyDamage"] = "100", ["PartyATBSpeed"] = "100",
            ["EnemyMaxHP"] = "100", ["EnemyMaxMP"] = "100", ["EnemyDamage"] = "100", ["EnemyATBSpeed"] = "100",
            ["EXPGain"] = "100", ["ABPGain"] = "100", ["MagicAPGain"] = "100", ["GilGain"] = "100",
            ["ExtraBattleSpeed"] = "1", ["AutoBattleSpeed"] = "1.5", ["EncounterFrequency"] = "1",
            ["DamageCap"] = "true", ["HealingCap"] = "true", ["MaxHpCap"] = "true", ["MaxMpCap"] = "true",
            ["LevelUpRecovery"] = "0", ["SplitExp"] = "true", ["SplitAbilityPoints"] = "false", ["FallenEarn"] = "false", ["BenchEarns"] = "false",
        };
    }
}
