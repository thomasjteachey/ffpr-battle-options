using System.Collections.Generic;
using System.Text.Json;

namespace PrKit
{
    // RoomColors' file: ColorGrades by name (`grades`), and what takes them. Several rooms or sheets share a grade.
    // A room may name the tiles it has from other sheets than its own (one_sheet.py writes them), with or without a grade.
    public static class RoomGrades
    {
        // `rooms` (tools/snes_room_colors.py writes it): each room's map id, its map and its ColorGrade (null: none)
        public static List<(int Id, string Map, string Grade)> Read(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<(int, string, string)>();
            if (!doc.RootElement.TryGetProperty("rooms", out var rooms)) return list;
            foreach (var p in rooms.EnumerateObject())
                list.Add((int.Parse(p.Name), p.Value.GetProperty("map").GetString(),
                          p.Value.TryGetProperty("grade", out var g) ? doc.RootElement.GetProperty("grades").GetProperty(g.GetString()).GetString() : null));
            return list;
        }

        // the rooms' borrowed tiles: the room's own sheet, and by other sheet the squares of the own one its tiles go to
        // ("tiles": {"map277": [square, tile, square, tile...]}, squares and tiles counted from the top left)
        public static Dictionary<int, RoomTiles> Tiles(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var all = new Dictionary<int, RoomTiles>();
            if (!doc.RootElement.TryGetProperty("rooms", out var rooms)) return all;
            foreach (var p in rooms.EnumerateObject())
            {
                if (!p.Value.TryGetProperty("tiles", out var tiles)) continue;
                var from = new Dictionary<string, int[]>();
                foreach (var s in tiles.EnumerateObject())
                {
                    var pairs = new List<int>();
                    foreach (var n in s.Value.EnumerateArray()) pairs.Add(n.GetInt32());
                    from[s.Name] = pairs.ToArray();
                }
                all[int.Parse(p.Name)] = new RoomTiles(p.Value.GetProperty("sheet").GetString(), from);
            }
            return all;
        }

        // `sheets` (tools/ff6_palettes.py writes it): each tile sheet's texture, the name of its ColorGrade and the grade
        // ("" and null: it keeps the game's colors)
        public static List<(string Texture, string Name, string Grade)> Sheets(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<(string, string, string)>();
            if (!doc.RootElement.TryGetProperty("sheets", out var sheets)) return list;
            foreach (var p in sheets.EnumerateObject())
            {
                string name = p.Value.GetString();
                list.Add((p.Name, name, name == "" ? null : doc.RootElement.GetProperty("grades").GetProperty(name).GetString()));
            }
            return list;
        }
    }

    // A room's sheet with tiles of other sheets in squares it leaves empty: the game draws a room from one sheet, whatever
    // its tilemap names.
    public sealed class RoomTiles
    {
        public const int Side = 16;
        public readonly string Sheet;
        public readonly IReadOnlyDictionary<string, int[]> From;

        public RoomTiles(string sheet, IReadOnlyDictionary<string, int[]> from) { Sheet = sheet; From = from; }

        // one other sheet's tiles into the own one's pixels; both `T` a pixel, of their own size. The games keep a map's
        // sheet upside down (its mesh reads it so): a texture's first row of pixels is the top of the first row of tiles.
        public static void Copy<T>(T[] own, int width, T[] other, int otherWidth, int[] pairs)
        {
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                for (int y = 0; y < Side; y++)
                    System.Array.Copy(other, At(pairs[i + 1], y, otherWidth), own, At(pairs[i], y, width), Side);
        }

        // where row `y` (from the top) of a tile starts
        static int At(int tile, int y, int width)
        {
            int across = width / Side;
            return (tile / across * Side + y) * width + tile % across * Side;
        }
    }
}
