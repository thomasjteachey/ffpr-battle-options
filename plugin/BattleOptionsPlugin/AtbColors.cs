using System;
using Last.Battle;
using Last.Defaine;
using PrKit;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // Brave New World's Wait Gauge palette, shared by both sides of the battle.
    static class AtbColors
    {
        internal static readonly Color Stop = new Color32(213, 41, 41, 255);
        static readonly Color Slow = new Color32(255, 222, 0, 255);
        static readonly Color Haste = new Color32(41, 213, 41, 255);

        internal static Color? For(BattleUnitData unit)
        {
            try
            {
                // The same active conditions as EnemyGlow, available in IV, V and VI.
                var conditions = unit?.BattleUnitDataInfo?.BattleConditionFunction;
                if (conditions == null) return null;
                Color? color = null;
                foreach (var condition in conditions)
                {
                    if (condition == null) continue;
                    switch (condition.ConditionType)
                    {
                        case ConditionType.Stop: return Stop;
                        case ConditionType.Slow: color = Slow; break;
                        case ConditionType.Heist: color ??= Haste; break;
                    }
                }
                return color;
            }
            catch (Exception e) { Hooks.WarnOnce("atb.status", e); }
            return null;
        }

        // Keep the original image color for EnemyAtb.TakeArt. The renderer multiplies
        // it by the tint once, even when BNW is also drawing its Wait Gauge.
        internal static void Apply(Image image, Color? tint)
        {
            if (image == null) return;
            var renderer = image.canvasRenderer;
            if (renderer == null) return;
            var color = tint ?? Color.white;
            color.a = renderer.GetAlpha();
            if (renderer.GetColor() != color) renderer.SetColor(color);
        }
    }
}
