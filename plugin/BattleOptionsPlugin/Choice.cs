using System;
using BepInEx.Configuration;
using PrKit;

namespace BattleOptions
{
    // A setting that changes how a run plays: the player's choice in the config file, unless a mod's rules hold it at a
    // value of theirs (RunRules). Read it like a ConfigEntry; Settings.Set still writes the player's own choice.
    sealed class Choice<T>
    {
        internal readonly ConfigEntry<T> Entry;
        readonly string key;
        int revision = -1;
        bool held;
        T value;

        Choice(ConfigEntry<T> entry) { Entry = entry; key = entry.Definition.Key; }

        public static implicit operator Choice<T>(ConfigEntry<T> entry) => entry == null ? null : new Choice<T>(entry);

        internal ConfigDefinition Definition => Entry.Definition;
        internal bool Locked { get { Follow(); return held; } }
        internal T Value { get { Follow(); return held ? value : Entry.Value; } }

        void Follow()
        {
            if (revision == OptionRules.Revision) return;
            revision = OptionRules.Revision;
            var text = OptionRules.Held(key);
            held = text != null;
            if (held && !Read(text, out value)) Read(RunRules.Gameplay[key], out value);
        }

        bool Read(string text, out T read)
        {
            read = default;
            try
            {
                read = TomlTypeConverter.ConvertToValue<T>(text);
                if (Entry.Description?.AcceptableValues?.IsValid(read) != false) return true;
            }
            catch (Exception) { }   // not a value of this setting's type
            Kit.Warn($"[rules] {key} can't be '{text}'");
            return false;
        }
    }
}
