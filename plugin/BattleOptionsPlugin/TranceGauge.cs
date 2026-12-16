#if FF6_BUILD
using System;
using HarmonyLib;
using PrKit;
using UnityEngine;
using PartyRow = Last.UI.KeyInput.BattlePlayerInfomationContentController;

namespace BattleOptions
{
    // FFVI overlays the Trance gauge on the ATB gauge. Reposition the native Trance art so
    // the game can keep updating both gauges, including the timer's normal hide and reset.
    sealed class TranceGauge : Feature
    {
        public override void Apply(Harmony harmony)
        {
            Hooks.Patch(harmony, typeof(PartyRow), nameof(PartyRow.SetTranceGauge), typeof(TranceGauge),
                prefix: nameof(BeforeGauge), postfix: nameof(AfterGauge));
        }

        public static void BeforeGauge(PartyRow __instance, out bool __state)
        {
            __state = __instance.IsEnableTrance;
        }

        public static void AfterGauge(PartyRow __instance, bool isEnableTrance, bool __state)
        {
            if (!isEnableTrance || __state) return;
            try
            {
                var view = __instance.view;
                var timer = view?.tranceGaugeParent?.GetComponent<RectTransform>();
                var atb = view?.atbGauge?.gaugeImage?.rectTransform;
                var fillImage = view?.tranceGauge?.gaugeImage;
                var fill = fillImage?.rectTransform;
                if (timer == null || atb == null || fill == null) return;

                var atbBottom = atb.TransformPoint(new Vector3(atb.rect.center.x, atb.rect.yMin - 3f, 0f));
                var scale = timer.localScale;
                scale.y = 0.4f;
                timer.localScale = scale;
                var timerTop = fill.TransformPoint(new Vector3(fill.rect.center.x, fill.rect.yMax, 0f));
                timer.position += atbBottom - timerTop;

                // The thin countdown only needs the green fill. Hide the timer's frame and full-gauge overlay.
                foreach (var image in timer.GetComponentsInChildren<UnityEngine.UI.Image>(true))
                    if (image != fillImage) image.enabled = false;
            }
            catch (Exception e) { Hooks.WarnOnce("TranceGauge.Layout", e); }
        }
    }
}
#endif
