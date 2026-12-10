using System;
using HarmonyLib;
using Last.Battle;
using Last.Management;
using Last.Map;
using UnityEngine;

namespace PrKit
{
    public readonly record struct ReadyRoster(int RestoreRevision, ActiveField Field, int Characters);

    public static class SaveRoster
    {
        static HookReport? hooks;
        static bool reading;
        static int restoredFrame = -1;

        public static int RestoreRevision { get; private set; }

        public static bool Install(Harmony harmony)
        {
            if (Game.Current != PrGame.FF6) return false;
            hooks ??= new HookGroup(harmony, typeof(SaveRoster), "save roster")
                .Add(typeof(UserDataManager), "FromJsonAsync", prefix: nameof(BeforeRead),
                    args: new[] { typeof(string), typeof(bool), typeof(bool) })
                .Add(typeof(UserDataManager), "Initialize", postfix: nameof(AfterInitialize), args: Type.EmptyTypes)
                .Add(typeof(LoadData), "RestoreSaveData", postfix: nameof(AfterRestore), args: Type.EmptyTypes)
                .Apply();
            return hooks.Value.Success;
        }

        // Deserialization finishes before RestoreSaveData. A new session's native Initialize
        // also clears the gate if a failed load never reached its map restoration.
        public static void BeforeRead(UserDataManager __instance, string __0, bool __2)
        {
            if (hooks?.Success != true || __2 || string.IsNullOrEmpty(__0) || !Hooks.IsA<UserDataManager>(__instance)) return;
            reading = true;
        }

        public static void AfterInitialize(UserDataManager __instance, bool __runOriginal)
        {
            if (hooks?.Success != true || !__runOriginal || !Hooks.IsA<UserDataManager>(__instance)) return;
            reading = false;
        }

        public static void AfterRestore(LoadData __instance, bool __runOriginal)
        {
            // The game also restores map data outside the save reader. Consume each read once.
            if (!reading || !__runOriginal || !Hooks.IsA<LoadData>(__instance)) return;
            reading = false;
            restoredFrame = Time.frameCount;
            RestoreRevision++;
        }

        // The field's next sample can still describe the old scene on the frame of restoration.
        // The roster is also usable on a fresh game, where there is no save restoration.
        public static ReadyRoster? Current
        {
            get
            {
                if (reading || restoredFrame == Time.frameCount) return null;
                try
                {
                    if (FieldMaps.Active is not ActiveField field || BattlePlugManager.Instance()?.IsBattle() == true) return null;
                    int characters = UserDataManager.Instance()?.OwnedCharacterList?.Count ?? 0;
                    return characters == 0 ? null : new ReadyRoster(RestoreRevision, field, characters);
                }
                catch (Exception e) { Hooks.WarnOnce("SaveRoster.Current", e); return null; }
            }
        }

        internal static string Report() => Current is ReadyRoster ready
            ? $"roster ready, restore {ready.RestoreRevision}, map {ready.Field.MapId}, field {ready.Field.Revision}, characters {ready.Characters}"
            : $"roster {(reading ? "reading" : "waiting")}, restore {RestoreRevision}";
    }
}
