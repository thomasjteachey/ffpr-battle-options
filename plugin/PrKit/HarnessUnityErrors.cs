using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;

namespace PrKit
{
    // Test runs only: the engine's own errors in the plugin's log. An exception inside the game's code stops whatever
    // it was doing (a boarding, a scene) and shows nothing on screen, and BepInEx leaves Unity's messages out of its
    // log file (WriteUnityLog), so such a stop has no trace at all. Each distinct error is written once, with where it
    // was thrown; `unityerrors` lists them with how often each came.
    public static class HarnessUnityErrors
    {
        sealed class Listener : ILogListener
        {
            public LogLevel LogLevelFilter => LogLevel.Error | LogLevel.Fatal;
            public void LogEvent(object sender, LogEventArgs e)
            {
                if (e.Source?.SourceName == "Unity") Seen(e.Data?.ToString());
            }
            public void Dispose() { }
        }

        const int Most = 200;   // distinct errors kept
        static readonly Dictionary<string, int> seen = new Dictionary<string, int>();

        // distinct errors so far (a story run compares it before and after a stop)
        public static int Distinct { get { lock (seen) return seen.Count; } }
        public static List<string> Since(int n) { lock (seen) return seen.Keys.Skip(n).ToList(); }

        public static void Register()
        {
            Logger.Listeners.Add(new Listener());
            Harness.Register("unityerrors", (a, tick) =>
            {
                lock (seen)
                    return seen.Count == 0 ? "no errors from the engine" : string.Join("\n", seen.Select(p => $"{p.Value}x {p.Key}"));
            }, "unityerrors: the engine's own errors since the start, each with how often it came");
        }

        static void Seen(string text)
        {
            string line = Line(text);
            if (line == null) return;
            lock (seen)
            {
                bool known = seen.TryGetValue(line, out int n);
                if (!known && seen.Count >= Most) return;
                seen[line] = n + 1;
                if (known) return;
            }
            Kit.Info("[unity] " + line);
        }

        // "message; at A.B; at C.D": the message and the first frames of the stack, on one line
        public static string Line(string text)
        {
            var lines = (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("Stack trace")).ToList();
            if (lines.Count == 0) return null;
            var frames = lines.Skip(1).Select(l => l.StartsWith("at ") ? l.Substring(3) : l)
                .Select(l => l.IndexOf(" (") is > 0 and var i ? l.Substring(0, i) : l).Take(8);
            return string.Join("; at ", new[] { lines[0] }.Concat(frames));
        }
    }
}
