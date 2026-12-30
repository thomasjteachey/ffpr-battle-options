using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Last.Management;
using Object = UnityEngine.Object;

namespace PrKit
{
    // The harness's `fieldtasks`: what the field is waiting for. The main game's scenes run their work as task machines (a
    // map change is one machine: fade out, clear, load, music, fade in), each task a coroutine or a function that says when
    // it's done. A map load that never ends sits in one of them; this names it, with every running task under it:
    //   seq[ LoadMap@2 { par[ StopBgmWait@1 ] } ]    a machine in order or side by side, a coroutine at its step
    // A map's files load in tasks of their own; the ones not done yet follow, each with its files and with the parts of the
    // map its worker threads haven't handed back. (Such a part waits for ever if its worker threw: nobody sees that error.)
    // Read straight from the objects' own fields, so any task of any Pixel Remaster shows, named by the game's classes.
    static class HarnessTasks
    {
        const int Deepest = 12;

        public static string Read(string[] a) => $"fieldtasks: {Waiting()}";

        // --- a New Game's or a save's field that doesn't come: said once in the log, whoever runs the game ---

        const float Patience = 45f;   // seconds; a slow machine's first field takes about 20
        static float expected = -1f;
        static string expectedBy;

        // `newgame` or `load` went through: a field is on its way
        public static void Expect(string by) { expected = UnityEngine.Time.realtimeSinceStartup; expectedBy = by; }

        public static void Tick()
        {
            if (expected < 0f || UnityEngine.Time.frameCount % 30 != 0) return;
            var state = Harness.FieldState();
            if (state != null && state != Last.Management.SubSceneManagerMainGame.State.Init
                && state != Last.Management.SubSceneManagerMainGame.State.ChangeMap) { expected = -1f; return; }
            float waited = UnityEngine.Time.realtimeSinceStartup - expected;
            if (waited < Patience) return;
            expected = -1f;
            try { Kit.Warn($"[harness] {expectedBy}: no field after {waited:0} s: {Waiting()}"); }
            catch (Exception e) { Kit.Warn($"[harness] {expectedBy}: no field after {waited:0} s ({e.Message})"); }
        }

        static string Waiting()
        {
            var main = Object.FindObjectOfType<MainGame>();
            if (main == null) return "no main game" + (HarnessTitle.Preloaded() ? "" : "; the title's preload isn't done") + Scenes() + Files();
            var seen = new HashSet<IntPtr>();
            string resident = main.residentMultiTask is { } r ? Machine(r.Pointer, seen, 0) : "none";
            string other = "";
            if (TaskManager.Instance is { } tm)
                other = $"; task manager: running {Items(Pointer(tm.Pointer, "runningTaskList"), seen, 0)}, asked {Items(Pointer(tm.Pointer, "requestTaskQueue"), seen, 0)}";
            return $"field state {Harness.FieldState()}; {resident}{other}{Fade()}{Scenes()}{Files()}{Loads()}";
        }

        // the scenes Unity hasn't finished (its scene list counts one from the start of its load)
        static string Scenes()
        {
            var not = new List<string>();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) not.Add(scene.name);
            }
            return not.Count == 0 ? "" : $"; scenes not loaded: {string.Join(" ", not)}";
        }

        // the files the game itself asked for and doesn't hold yet, each with its load's status (2: loaded, not taken over),
        // "held" if something else put one of that name in meanwhile: the game's own loop over its loads throws at such a file
        // every frame, and every load after it waits for good
        static string Files()
        {
            try
            {
                var files = ResourceManager.Instance;
                if (files?.loadOperationDic == null) return "";
                var open = new List<string>();
                foreach (var load in files.loadOperationDic)
                    open.Add($"{load.Key}#{Int(load.Value.Pointer, "resourceStatus")}{(files.completeAssetDic.ContainsKey(load.Key) ? " held" : "")}");
                return open.Count == 0 ? "" : $"; {open.Count} files open: {string.Join(", ", open.Take(12))}";
            }
            catch (Exception e) { return $"; files ? ({e.Message})"; }
        }

        // what the map load still waits for
        static string Loads()
        {
            try
            {
                var maps = Last.Map.MapLoadProcessor.Instance?.mapManager;
                if (maps == null) return "";
                var waiting = List(Pointer(maps.Pointer, "loadTaskList")).Select(Loader).ToList();
                return waiting.Count == 0 ? "" : "; loading " + string.Join(", ", waiting);
            }
            catch (Exception e) { return $"; loading ? ({e.Message})"; }
        }

        static string Loader(IntPtr loader)
        {
            string text = $"{Name(loader)}@{Int(loader, "state")}";
            if (Text(loader, "<AssetName>k__BackingField") is { } file) return $"{text} {Text(loader, "<AssetGroupName>k__BackingField")}/{file}";
            IntPtr parts = Pointer(loader, "completeThreadCheckList");
            var not = new List<string>();
            if (parts != IntPtr.Zero)
                foreach (var part in new Il2CppSystem.Collections.Generic.Dictionary<string, bool>(parts))
                    if (!part.Value) not.Add(part.Key);
            var inner = List(Pointer(loader, "loaderList")).Concat(List(Pointer(loader, "loadTaskList"))).Select(Loader).ToList();
            return text + (not.Count == 0 ? "" : $" without {string.Join(" ", not)}") + (inner.Count == 0 ? "" : $" [{string.Join(", ", inner)}]");
        }

        static string Fade()
        {
            try
            {
                var f = Il2CppSystem.Fade.FadeManager.Instance;
                return f == null ? "" : $"; fade {(f.IsStateFadeOut() ? "out" : f.IsStateFadeIn() ? "in" : "between")}, {(f.IsFadeFinish() ? "finished" : "going")}";
            }
            catch (Exception e) { return $"; fade ? ({e.Message})"; }
        }

        static string Machine(IntPtr machine, HashSet<IntPtr> seen, int depth)
        {
            if (!seen.Add(machine) || depth > Deepest) return "...";
            string running = Items(Pointer(machine, "runningTaskList"), seen, depth), asked = Items(Pointer(machine, "requestTaskQueue"), seen, depth);
            return $"{(Int(machine, "type") == 1 ? "par" : "seq")}{running}{(asked == "[]" ? "" : " asked " + asked)}";
        }

        static string Items(IntPtr list, HashSet<IntPtr> seen, int depth)
        {
            return "[" + string.Join(", ", List(list).Select(task => Task(task, seen, depth + 1))) + "]";
        }

        // a List<T>'s objects
        static List<IntPtr> List(IntPtr list)
        {
            var found = new List<IntPtr>();
            IntPtr items = Pointer(list, "_items");
            int n = Int(list, "_size");
            for (int i = 0; i < n && items != IntPtr.Zero; i++)
            {
                IntPtr one = Marshal.ReadIntPtr(items, 4 * IntPtr.Size + i * IntPtr.Size);   // an il2cpp array's first element
                if (one != IntPtr.Zero) found.Add(one);
            }
            return found;
        }

        static string Task(IntPtr task, HashSet<IntPtr> seen, int depth)
        {
            IntPtr work = Pointer(task, "handler");
            string status = $"#{Int(task, "<Status>k__BackingField")}";
            return work == IntPtr.Zero ? Name(task) + status + " (nothing left)" : Work(work, seen, depth) + status;
        }

        static string Work(IntPtr work, HashSet<IntPtr> seen, int depth)
        {
            var method = Pointer(work, "method");
            if (Field(work, "method_ptr", out _) && method != IntPtr.Zero)   // a delegate
                return Marshal.PtrToStringAnsi(IL2CPP.il2cpp_method_get_name(method)) + "()";
            if (Name(work) == "TaskMachine") return Machine(work, seen, depth);
            if (!seen.Add(work) || depth > Deepest) return Name(work) + "...";
            // a coroutine: its step, and the machines and coroutines it holds
            var inner = new List<string>();
            foreach (var (name, type, at) in Fields(work))
            {
                if (!type.EndsWith("TaskMachine", StringComparison.Ordinal) && !type.EndsWith("IEnumerator", StringComparison.Ordinal)
                    && !type.EndsWith("MapLoadProcessor", StringComparison.Ordinal)) continue;
                IntPtr held = Marshal.ReadIntPtr(work, at);
                if (held == IntPtr.Zero) continue;
                if (type.EndsWith("MapLoadProcessor", StringComparison.Ordinal)) held = Pointer(held, "<taskMachine>k__BackingField");
                if (held != IntPtr.Zero) inner.Add(Work(held, seen, depth + 1));
            }
            return $"{Name(work)}@{Int(work, "<>1__state")}{(inner.Count == 0 ? "" : " { " + string.Join(", ", inner) + " }")}";
        }

        // --- an object's fields, by the runtime's own tables ---

        static string Name(IntPtr o) => Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(o))) ?? "?";

        static IEnumerable<(string Name, string Type, int At)> Fields(IntPtr o)
        {
            var found = new List<(string, string, int)>();
            for (IntPtr k = IL2CPP.il2cpp_object_get_class(o); k != IntPtr.Zero; k = IL2CPP.il2cpp_class_get_parent(k))
            {
                IntPtr at = IntPtr.Zero, f;
                while ((f = IL2CPP.il2cpp_class_get_fields(k, ref at)) != IntPtr.Zero)
                {
                    if ((IL2CPP.il2cpp_field_get_flags(f) & 0x10) != 0) continue;   // static
                    found.Add((Marshal.PtrToStringAnsi(IL2CPP.il2cpp_field_get_name(f)),
                               Marshal.PtrToStringAnsi(IL2CPP.il2cpp_type_get_name(IL2CPP.il2cpp_field_get_type(f))) ?? "",
                               (int)IL2CPP.il2cpp_field_get_offset(f)));
                }
            }
            return found;
        }

        static bool Field(IntPtr o, string name, out int at)
        {
            foreach (var f in Fields(o)) if (f.Name == name) { at = f.At; return true; }
            at = 0;
            return false;
        }

        static IntPtr Pointer(IntPtr o, string name) => o != IntPtr.Zero && Field(o, name, out int at) ? Marshal.ReadIntPtr(o, at) : IntPtr.Zero;
        static string Text(IntPtr o, string name) => Pointer(o, name) is var p && p != IntPtr.Zero ? IL2CPP.Il2CppStringToManaged(p) : null;
        static int Int(IntPtr o, string name) => o != IntPtr.Zero && Field(o, name, out int at) ? Marshal.ReadInt32(o, at) : -1;
    }
}
