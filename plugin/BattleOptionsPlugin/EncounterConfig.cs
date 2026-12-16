using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Last.Management;
using Last.UI;
using PrKit;
using Menu = Last.UI.KeyInput.ConfigActualDetailsControllerBase;
using Row = Last.UI.KeyInput.ConfigCommandController;

namespace BattleOptions
{
    static class EncounterConfig
    {
        sealed record Replacement(Row Row, int OriginalType, Func<bool> Enabled, Action<bool> SetEnabled);
        static readonly Dictionary<IntPtr, Replacement> replacements = new();
        static MethodInfo initialize;
        static MethodInfo setNative;

        internal static void Bind(MethodInfo initializer)
        {
            initialize = initializer;
            setNative = AccessTools.Method(typeof(Menu), "SetEnableEncount", new[] { typeof(bool) });
        }

        // Restore the original command type before other plugins add their rows.
        internal static void Restore(Menu menu)
        {
            if (replacements.Remove(menu.Pointer, out var replaced) && replaced.Row != null)
                replaced.Row.commandsData.configCommandType = (ConfigCommandType)replaced.OriginalType;
        }

        internal static bool Replace(Menu menu)
        {
            if (!RandomEncounterFrequency.Available || menu.commandList == null) return false;
            var list = menu.commandList;
            bool main = false;
            for (int i = 0; i < list.Count; i++)
            {
                int type = ConfigMenu.TypeOf(list[i]);
                if (type == ConfigMenu.BattleMessage || type == (int)ConfigCommandType.MemoryCursorPosition
                    || type == (int)ConfigCommandType.GameBooster)
                {
                    main = true;
                    break;
                }
            }
            if (!main) return false;   // The Boosters submenu has its own per-save settings.

            var toggles = RegisteredToggles();
            for (int i = 0; i < list.Count; i++)
            {
                var row = list[i];
                int type = ConfigMenu.TypeOf(row);
                Replacement replaced;
                if (toggles.TryGetValue(type, out var toggle))
                    replaced = new Replacement(row, type, toggle.Get, toggle.Set);
                else if (type == (int)ConfigCommandType.EnableEncount && setNative != null)
                    replaced = new Replacement(row, type,
                        () => UserDataManager.Instance()?.CheatSettingsData?.IsEnableEncount != false,
                        enabled => setNative.Invoke(menu, new object[] { enabled }));
                else continue;

                row.commandsData.configCommandType = (ConfigCommandType)ConfigMenu.EncounterFrequencyType;
                replacements[menu.Pointer] = replaced;
                return true;
            }
            return false;
        }

        static Dictionary<int, (Func<bool> Get, Action<bool> Set)> RegisteredToggles()
        {
            var toggles = new Dictionary<int, (Func<bool>, Action<bool>)>();
            var patches = initialize == null ? null : Harmony.GetPatchInfo(initialize);
            if (patches == null) return toggles;
            // Each port has its own source-built PrKit. The delegates use BCL types and
            // can be called across copies without depending on a port's assembly.
            foreach (var patch in patches.Prefixes)
            {
                var provider = patch.PatchMethod.DeclaringType;
                if (provider?.FullName != typeof(ConfigRows).FullName ||
                    AccessTools.Field(provider, "rows")?.GetValue(null) is not IEnumerable rows) continue;
                foreach (var row in rows)
                {
                    var type = row.GetType();
                    if (type.GetField("Key")?.GetValue(row) is not string key ||
                        (key != "Encounters" && key != "RandomEncounters")) continue;
                    if (type.GetField("Type")?.GetValue(row) is int id &&
                        type.GetField("Get")?.GetValue(row) is Func<bool> get &&
                        type.GetField("Set")?.GetValue(row) is Action<bool> set)
                        toggles[id] = (get, set);
                }
            }
            return toggles;
        }

        internal static float Rate(Menu menu) =>
            replacements.TryGetValue(menu.Pointer, out var replaced) && !replaced.Enabled()
                ? 0f : Settings.EncounterFrequency.Value;

        internal static void Set(Menu menu, float rate)
        {
            if (replacements.TryGetValue(menu.Pointer, out var replaced) && replaced.Enabled() != (rate > 0))
                replaced.SetEnabled(rate > 0);
            Settings.Set(Settings.EncounterFrequency, rate);
        }
    }
}
