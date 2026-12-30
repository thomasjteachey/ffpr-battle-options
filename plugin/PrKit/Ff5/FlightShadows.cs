#if FF5_BUILD
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Last.Map;

namespace PrKit.Ff5
{
    // A flying vehicle's take-off plays a "Shadow" animation for everything on the map that casts one from the air: the
    // vehicle and each parked vehicle and creature the map has an object for. One of them without that picture stops the
    // take-off half way with an exception: the view stays flat, the ship and the towns are gone from it and the party is
    // still on foot. The remaster never flies its airship over the second world, so its data has no answer there; a port
    // that hands the airship out does. Such a thing keeps the shadow it has, and the flight goes on.
    static class FlightShadows
    {
        static readonly HashSet<string> told = new HashSet<string>();

        internal static void Enable(Harmony h)
        {
            Hooks.Patch(h, typeof(BirdViewPuppet), "StartTakeOff", typeof(FlightShadows), prefix: nameof(TakeOff_Prefix));
            Hooks.Patch(h, typeof(BirdViewPuppet), "StartLanding", typeof(FlightShadows), prefix: nameof(Landing_Prefix));
        }

        static bool TakeOff_Prefix(BirdViewPuppet __instance) => Has(__instance, "Shadow");
        static bool Landing_Prefix(BirdViewPuppet __instance) => Has(__instance, "ShadowR");

        static bool Has(BirdViewPuppet puppet, string animation)
        {
            try
            {
                var shadow = puppet?.ShadowEntity;
                if (shadow == null) return true;            // (the game skips it itself)
                string name = animation + puppet.ShadowAnimationSuffix;
                var pictures = shadow.AssetStructure?.SpriteAnimStructure?.AnimAsset;
                if (pictures?.animation != null && pictures.GetDataByName(name) != null) return true;
                var who = puppet.TargetEntity;
                string line = $"{who?.name} (asset {shadow.AssetStructure?.AssetId ?? 0}, object {who?.Property?.EntityId ?? 0})";
                if (told.Add(line + name)) Kit.Info($"[flight] map {MapScripts.MapId}: {line} has no '{name}' picture ({string.Join(" ", pictures?.animation?.ToArray().Take(12).Select(a => a.name) ?? new string[0])}): left as it is");
                return false;
            }
            catch (System.Exception e) { Hooks.WarnOnce("flight-shadow", e); return true; }
        }
    }
}
#endif
