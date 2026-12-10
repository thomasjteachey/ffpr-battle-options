using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Data.User;
using Last.Management;

namespace PrKit.Ff6
{
    // A mod supplies an equip policy. The kit handles the game's character lookup and patch safety.
    public sealed class SnesEsperEquipMod
    {
        public string Name = "mod";
        public Func<bool> On = () => true;
        public Func<OwnedCharacterData, int, bool> CanEquip = (_, __) => true;
        public Action<OwnedCharacterData, int> Rejected;
    }

    public static class SnesEsperEquip
    {
        static readonly object Sync = new object();
        static readonly List<SnesEsperEquipMod> Policies = new List<SnesEsperEquipMod>();
        static readonly HashSet<string> Patched = new HashSet<string>();

        // Register multiple independent policies in one plugin. The method is patched once per
        // Harmony owner; each enabled policy may veto an equip. A failed patch can be retried.
        public static bool Apply(Harmony harmony, SnesEsperEquipMod policy)
        {
            if (harmony == null) throw new ArgumentNullException(nameof(harmony));
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            lock (Sync)
            {
                if (!Policies.Contains(policy)) Policies.Add(policy);
                if (Patched.Contains(harmony.Id)) return true;
                var report = new HookGroup(harmony, typeof(SnesEsperEquip), "esper equip")
                    .Add(typeof(OwnedCharacterClient), "SetMagicStone", prefix: nameof(SetMagicStone_Prefix))
                    .Apply();
                if (report.Success) Patched.Add(harmony.Id);
                return report.Success;
            }
        }

        public static bool SetMagicStone_Prefix(OwnedCharacterClient __instance, int characterId, int contentId)
        {
            if (!Hooks.IsA<OwnedCharacterClient>(__instance)) return true;
            OwnedCharacterData character = null;
            try
            {
                var owned = UserDataManager.Instance()?.OwnedCharacterList;
                if (owned != null)
                    foreach (var c in owned)
                        if (c != null && c.Id == characterId) { character = c; break; }
            }
            catch (Exception e) { Hooks.WarnOnce("esper-equip-lookup", e); return true; }
            if (character == null) return true;

            SnesEsperEquipMod[] policies;
            lock (Sync) policies = Policies.ToArray();
            foreach (var policy in policies)
            {
                bool allowed;
                try { allowed = !policy.On() || policy.CanEquip(character, contentId); }
                catch (Exception e) { Hooks.WarnOnce("esper-equip-" + policy.Name, e); continue; }
                if (allowed) continue;
                try { policy.Rejected?.Invoke(character, contentId); }
                catch (Exception e) { Hooks.WarnOnce("esper-equip-notice-" + policy.Name, e); }
                return false;
            }
            return true;
        }
    }
}
