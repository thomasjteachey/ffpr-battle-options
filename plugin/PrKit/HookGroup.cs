using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace PrKit
{
    // A mod owns its callbacks and game rules. The kit only resolves and safely installs patches.
    // Grouping registrations makes optional cross-game hooks and partial failures visible at startup.
    public sealed class HookGroup
    {
        sealed class Entry
        {
            public Type Type;
            public string TypeName;
            public MethodBase Method;
            public string MethodName;
            public string Prefix;
            public string Postfix;
            public string Transpiler;
            public string Finalizer;
            public Type[] Args;
            public int Priority;
            public bool Optional;
        }

        readonly Harmony harmony;
        readonly Type callbacks;
        readonly string name;
        readonly List<Entry> entries = new List<Entry>();
        HookReport? result;

        public HookGroup(Harmony harmony, Type callbacks, string name)
        {
            this.harmony = harmony ?? throw new ArgumentNullException(nameof(harmony));
            this.callbacks = callbacks ?? throw new ArgumentNullException(nameof(callbacks));
            this.name = string.IsNullOrWhiteSpace(name) ? callbacks.Name : name;
        }

        // Select an overload with args. Optional patches may be absent in another PR or game version.
        public HookGroup Add(Type type, string method, string prefix = null, string postfix = null,
            Type[] args = null, int priority = -1, bool optional = false,
            string transpiler = null, string finalizer = null) =>
            AddEntry(new Entry { Type = type, MethodName = method, Prefix = prefix, Postfix = postfix,
                                 Args = args, Priority = priority, Optional = optional,
                                 Transpiler = transpiler, Finalizer = finalizer });

        // Resolve a game type at apply time, useful when the same plugin targets several PR games.
        public HookGroup Add(string gameType, string method, string prefix = null, string postfix = null,
            Type[] args = null, int priority = -1, bool optional = false,
            string transpiler = null, string finalizer = null) =>
            AddEntry(new Entry { TypeName = gameType, MethodName = method, Prefix = prefix, Postfix = postfix,
                                 Args = args, Priority = priority, Optional = optional,
                                 Transpiler = transpiler, Finalizer = finalizer });

        // Use a MethodBase when the caller needs more control over overload resolution.
        public HookGroup Add(MethodBase method, string prefix = null, string postfix = null,
            int priority = -1, bool optional = false, string transpiler = null, string finalizer = null) =>
            AddEntry(new Entry { Method = method, Prefix = prefix, Postfix = postfix,
                                 Priority = priority, Optional = optional,
                                 Transpiler = transpiler, Finalizer = finalizer });

        HookGroup AddEntry(Entry entry)
        {
            if (result.HasValue) throw new InvalidOperationException("Cannot add hooks after Apply");
            if (entry.Prefix == null && entry.Postfix == null && entry.Transpiler == null && entry.Finalizer == null)
                throw new ArgumentException("A hook needs a prefix, postfix, transpiler or finalizer");
            entries.Add(entry);
            return this;
        }

        // A second call returns the first result; it never installs the same callbacks twice.
        public HookReport Apply()
        {
            if (result.HasValue) return result.Value;
            int installed = 0, requiredFailed = 0, optionalFailed = 0;
            foreach (var e in entries)
            {
                bool ok;
                if (e.TypeName != null)
                {
                    var type = Hooks.TypeByName(e.TypeName);
                    ok = type != null && Hooks.Patch(harmony, type, e.MethodName, callbacks,
                        e.Prefix, e.Postfix, e.Args, e.Priority, e.Transpiler, e.Finalizer);
                }
                else if (e.MethodName != null)
                    ok = Hooks.Patch(harmony, e.Type, e.MethodName, callbacks,
                        e.Prefix, e.Postfix, e.Args, e.Priority, e.Transpiler, e.Finalizer);
                else
                    ok = Hooks.Patch(harmony, e.Method, callbacks, e.Prefix, e.Postfix,
                        e.Priority, e.Transpiler, e.Finalizer);
                if (ok) installed++;
                else if (e.Optional) optionalFailed++;
                else requiredFailed++;
            }
            result = new HookReport(name, installed, requiredFailed, optionalFailed);
            if (requiredFailed == 0) Kit.Info("[patch] " + result.Value);
            else Kit.Warn("[patch] " + result.Value);
            return result.Value;
        }
    }

    public readonly struct HookReport
    {
        public string Name { get; }
        public int Installed { get; }
        public int RequiredFailed { get; }
        public int OptionalFailed { get; }
        public bool Success => RequiredFailed == 0;

        internal HookReport(string name, int installed, int requiredFailed, int optionalFailed)
        {
            Name = name;
            Installed = installed;
            RequiredFailed = requiredFailed;
            OptionalFailed = optionalFailed;
        }

        public override string ToString() =>
            $"{Name}: {Installed} installed, {RequiredFailed} required failed, {OptionalFailed} optional failed";
    }
}
