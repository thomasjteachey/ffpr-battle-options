using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BepInEx;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    enum CommandPlacement { Inset, LeftOverlay, Raised, Center }
    enum FieldRail { Standard, Staggered, Jobs }
    enum ConfigHeader { Inset, Centered, Corner }
    enum FrameEdge { Rounded, Pixel }
    enum PageTransition { None, Wipe, Cut, Fade }

    sealed class InterfaceTheme
    {
        public int Version { get; set; } = 1;
        public string Id { get; set; }
        public string Name { get; set; }
        public FrameTheme Frame { get; set; } = new FrameTheme();
        public BattleTheme Battle { get; set; } = new BattleTheme();
        public FieldTheme Field { get; set; } = new FieldTheme();
    }

    sealed class FrameTheme
    {
        public FrameEdge Edge { get; set; }
        public string Top { get; set; } = "#7773CB";
        public string Bottom { get; set; } = "#07082E";
        public string Highlight { get; set; } = "#FAFAEF";
        public string Shadow { get; set; } = "#363A4B";
        public int Radius { get; set; } = 28;
        public int Thickness { get; set; } = 14;
        public int Bands { get; set; } = 18;

        internal static Color ColorOf(string hex)
        {
            if (hex?.Length != 7 || hex[0] != '#' ||
                !uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
                throw new FormatException("Color must be #RRGGBB");
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }
    }

    sealed class BattleTheme
    {
        public bool Layout { get; set; } = true;
        public CommandPlacement Command { get; set; } = CommandPlacement.Inset;
        public float EnemyWidth { get; set; } = .40f;
        public float? CommandWidth { get; set; }
        public float Height { get; set; } = 1.17f;
        internal float EffectiveCommandWidth => CommandWidth ?? (Command == CommandPlacement.Center ? .53f : .85f);
    }

    sealed class FieldTheme
    {
        public bool Roster { get; set; } = true;
        public float RosterWidth { get; set; } = .74f;
        public float RailHeight { get; set; } = .61f;
        public float TimeHeight { get; set; } = .15f;
        public bool SplitCounters { get; set; } = true;
        public FieldRail Rail { get; set; }
        public bool WideItems { get; set; } = true;
        public bool DescriptionAboveItems { get; set; } = true;
        public bool SplitItemHeader { get; set; }
        public bool WideConfig { get; set; } = true;
        public ConfigHeader ConfigurationHeader { get; set; }
        // Every other submenu fills the screen as on the SNES (the command list hides); Titles: page -> "left"/"right" tab.
        public bool WidePages { get; set; } = true;
        public Dictionary<string, string> Titles { get; set; }
        public Dictionary<string, string> TitleNames { get; set; }
        // whose SNES panel arrangement the submenus take inside the full screen: ff4, ff5, ff6 or none
        public string Arrangement { get; set; }
        // how a submenu opens: FF IV's wipe, FF V's cut through black, FF VI's fade
        public PageTransition Transition { get; set; }
    }

    static class InterfaceThemes
    {
        internal const string DefaultId = "pr", LegacyId = "ff6";
        static readonly List<InterfaceTheme> themes = new List<InterfaceTheme>
        {
            new InterfaceTheme { Id = DefaultId, Name = "Default" },
            new InterfaceTheme
            {
                Id = "ff4", Name = "FF4 SNES",
                Frame = new FrameTheme { Edge = FrameEdge.Pixel, Top = "#000062", Bottom = "#000062", Highlight = "#FAFAFA",
                    Shadow = "#737173", Thickness = 15, Bands = 1 },
                Battle = new BattleTheme { Command = CommandPlacement.Center, EnemyWidth = .40f, CommandWidth = .55f, Height = 1.23f },
                Field = new FieldTheme { RosterWidth = .71f, RailHeight = .66f, Rail = FieldRail.Staggered,
                    SplitItemHeader = true, ConfigurationHeader = ConfigHeader.Centered,
                    Arrangement = "ff4", Transition = PageTransition.Wipe,
                    Titles = new Dictionary<string, string> { ["Status"] = "right" } },
            },
            new InterfaceTheme
            {
                Id = "ff5", Name = "FF5 SNES",
                Frame = new FrameTheme { Edge = FrameEdge.Pixel, Top = "#000083", Bottom = "#000083", Highlight = "#FAFAFA",
                    Shadow = "#737173", Thickness = 15, Bands = 1 },
                Battle = new BattleTheme { Command = CommandPlacement.Center, EnemyWidth = .43f, CommandWidth = .53f, Height = 1.15f },
                Field = new FieldTheme { RosterWidth = .77f, RailHeight = .72f, TimeHeight = .11f,
                    Rail = FieldRail.Jobs, SplitItemHeader = true, ConfigurationHeader = ConfigHeader.Corner,
                    Arrangement = "ff5", Transition = PageTransition.Cut,
                    Titles = new Dictionary<string, string> { ["Equip"] = "right", ["Status"] = "right", ["Job"] = "right", ["Abilities"] = "right", ["Save"] = "right" },
                    TitleNames = new Dictionary<string, string> { ["Status"] = "Stats", ["Abilities"] = "Ability" } },
            },
            new InterfaceTheme { Id = LegacyId, Name = "FF6 SNES",
                Battle = new BattleTheme { CommandWidth = .42f },
                Field = new FieldTheme { Arrangement = "ff6", Transition = PageTransition.Fade,
                    Titles = new Dictionary<string, string> { ["Equip"] = "right", ["Status"] = "left" },
                    TitleNames = new Dictionary<string, string> { ["Equip"] = "EQUIP" } } },
        };

        internal static IReadOnlyList<InterfaceTheme> All => themes;
        internal static int IndexOf(string id) => themes.FindIndex(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        internal static int SelectedIndex => Math.Max(0, IndexOf(Settings.InterfaceStyle.Value));
        internal static InterfaceTheme Active => SelectedIndex == 0 ? null : themes[SelectedIndex];

        internal static void Load()
        {
            var dir = Path.Combine(Paths.ConfigPath, "BattleOptions", "Interfaces");
            try
            {
                Directory.CreateDirectory(dir);
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };
                options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
                foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (new FileInfo(file).Length > 64 * 1024) throw new FormatException("Theme files must be at most 64 KiB");
                        var theme = JsonSerializer.Deserialize<InterfaceTheme>(File.ReadAllText(file), options);
                        Validate(theme);
                        if (IndexOf(theme.Id) >= 0) throw new FormatException($"Duplicate interface id '{theme.Id}'");
                        themes.Add(theme);
                    }
                    catch (Exception e) { Kit.Warn($"[interfaces] {Path.GetFileName(file)}: {e.Message}"); }
                }
            }
            catch (Exception e) { Kit.Warn($"[interfaces] {e.Message}"); }
            Kit.Info($"[interfaces] choices: {string.Join(", ", themes.Select(t => t.Id))}");
        }

        static void Validate(InterfaceTheme theme)
        {
            if (theme == null || theme.Version != 1) throw new FormatException("Expected interface version 1");
            if (!Regex.IsMatch(theme.Id ?? "", @"\A[a-z0-9][a-z0-9._-]{1,47}\z") ||
                string.IsNullOrWhiteSpace(theme.Name) || theme.Name.Length > 28 || theme.Name.Any(char.IsControl))
                throw new FormatException("Use a stable lowercase id and a name of at most 28 characters");
            var frame = theme.Frame ?? throw new FormatException("Frame must be an object");
            foreach (var color in new[] { frame.Top, frame.Bottom, frame.Highlight, frame.Shadow }) FrameTheme.ColorOf(color);
            Range(frame.Radius, 0, 36, "frame.radius");
            Range(frame.Thickness, 4, 18, "frame.thickness");
            Range(frame.Bands, 1, 64, "frame.bands");
            var battle = theme.Battle ?? throw new FormatException("Battle must be an object");
            Range(battle.EnemyWidth, .30f, .48f, "battle.enemyWidth");
            Range(battle.EffectiveCommandWidth, battle.Command == CommandPlacement.Center ? .44f : .40f,
                battle.Command == CommandPlacement.Center ? .62f : 1, "battle.commandWidth");
            Range(battle.Height, 1, 1.3f, "battle.height");
            var field = theme.Field ?? throw new FormatException("Field must be an object");
            Range(field.RosterWidth, .69f, .79f, "field.rosterWidth");
            Range(field.RailHeight, .57f, .72f, "field.railHeight");
            Range(field.TimeHeight, .11f, .19f, "field.timeHeight");
            if (field.Titles != null && field.Titles.Values.Any(side => side != "left" && side != "right"))
                throw new FormatException("field.titles values must be \"left\" or \"right\"");
            if (field.TitleNames != null && field.TitleNames.Values.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 12))
                throw new FormatException("field.titleNames must be 1 to 12 characters");
            if (field.Arrangement != null && !ClassicMenuLayout.HasArrangement(field.Arrangement))
                throw new FormatException("field.arrangement must be \"ff4\", \"ff5\" or \"ff6\"");
        }

        static void Range(float value, float min, float max, string name)
        {
            if (!float.IsFinite(value) || value < min || value > max)
                throw new FormatException($"{name} must be between {min} and {max}");
        }
    }
}
