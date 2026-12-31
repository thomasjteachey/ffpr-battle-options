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
        sealed record Replacement(Row Row, Func<bool> Enabled, Action<bool> SetEnabled)
        {
            internal int HiddenIndex = -1;
        }
        static readonly Dictionary<IntPtr, Replacement> replacements = new();
        static MethodInfo initialize;
        static MethodInfo setNative;

        internal static void Bind(MethodInfo initializer)
        {
            initialize = initializer;
            setNative = AccessTools.Method(typeof(Menu), "SetEnableEncount", new[] { typeof(bool) });
        }

        // Put the switch back before other plugins check which rows already exist.
        internal static void Restore(Menu menu)
        {
            if (!replacements.Remove(menu.Pointer, out var replaced) || replaced.Row == null ||
                replaced.HiddenIndex < 0 || menu.commandList is not { } list) return;
            if (!list.Contains(replaced.Row)) list.Insert(Math.Min(replaced.HiddenIndex, list.Count), replaced.Row);
            replaced.Row.gameObject.SetActive(true);
        }

        internal static void FindSwitch(Menu menu)
        {
            if (!RandomEncounterFrequency.Available || menu.commandList == null) return;
            if (Settings.EncounterFrequency.Locked) return;   // our row can't be changed: the game's own switch stays beside it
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
            if (!main) return;   // The Boosters submenu has its own per-save settings.

            var toggles = RegisteredToggles();
            for (int i = 0; i < list.Count; i++)
            {
                var row = list[i];
                int type = ConfigMenu.TypeOf(row);
                Replacement replaced;
                if (toggles.TryGetValue(type, out var toggle))
                    replaced = new Replacement(row, toggle.Get, toggle.Set);
                else if (type == (int)ConfigCommandType.EnableEncount && setNative != null)
                    replaced = new Replacement(row,
                        () => UserDataManager.Instance()?.CheatSettingsData?.IsEnableEncount != false,
                        enabled => setNative.Invoke(menu, new object[] { enabled }));
                else continue;

                replacements[menu.Pointer] = replaced;
                return;
            }
        }

        internal static void HideSwitch(Menu menu)
        {
            if (!replacements.TryGetValue(menu.Pointer, out var replaced) || replaced.Row == null) return;
            var list = menu.commandList;
            replaced.HiddenIndex = list.IndexOf(replaced.Row);
            if (replaced.HiddenIndex < 0) return;
            list.RemoveAt(replaced.HiddenIndex);
            replaced.Row.gameObject.SetActive(false);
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
            bool enabled = rate != 0f;
            if (replacements.TryGetValue(menu.Pointer, out var replaced) && replaced.Enabled() != enabled)
                replaced.SetEnabled(enabled);
            Settings.Set(Settings.EncounterFrequency, rate);
        }
    }
}
