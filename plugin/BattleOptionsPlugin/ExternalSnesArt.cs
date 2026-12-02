using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BattleOptions
{
    // Convert a Magicite-format sprite pack shipped in the zip (bundled_snes_ffN: FF IV's party
    // pack) into ArtSwap layers. Magicite keeps its assets for the life of the process, so it
    // cannot implement an in-game Off switch. Players can no longer import their own packs.
    static class ExternalSnesArt
    {
        const string Stamp = ".battle-options-external";
        sealed record Entry(string Png, float[] Rect, float[] Pivot, float Ppu, float[] Border);

        internal static string Folder(string root, string category) => Path.Combine(root, category + "-artswap");

        internal static void Prepare(string root, string category)
        {
            var source = Path.Combine(root, category + "-magicite");
            var sourceStamp = Path.Combine(source, Stamp);
            if (!File.Exists(sourceStamp)) return;
            var output = Folder(root, category);
            var stamp = Path.Combine(output, "stamp.txt");
            var art = Path.Combine(output, "art.json");
            var sourceVersion = File.ReadAllText(sourceStamp);
            if (File.Exists(art) && File.Exists(stamp) && File.ReadAllText(stamp) == sourceVersion) return;

            var sprites = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var atlases = new Dictionary<string, Dictionary<string, Entry>>(StringComparer.OrdinalIgnoreCase);
            var keys = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var sizes = new Dictionary<string, (int Width, int Height)>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in Directory.GetDirectories(source))
            {
                var groupKeys = new Dictionary<string, string>(StringComparer.Ordinal);
                var keyDir = Path.Combine(group, "keys");
                if (!Directory.Exists(keyDir)) continue;
                foreach (var file in Directory.GetFiles(keyDir, "*.json"))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var names = doc.RootElement.GetProperty("keys").EnumerateArray().Select(e => e.GetString()).ToArray();
                    var addresses = doc.RootElement.GetProperty("values").EnumerateArray().Select(e => e.GetString()).ToArray();
                    if (names.Length != addresses.Length) throw new InvalidDataException($"{file}: keys and values differ");
                    for (int i = 0; i < names.Length; i++) groupKeys[names[i]] = addresses[i].Replace('\\', '/');
                }
                if (groupKeys.Count == 0) continue;
                keys[Path.GetFileName(group)] = groupKeys;
                foreach (var address in groupKeys.Values.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var basePath = Path.Combine(group, address);
                    var atlasPath = basePath + ".atlas";
                    if (File.Exists(atlasPath))
                    {
                        var frames = new Dictionary<string, Entry>(StringComparer.Ordinal);
                        foreach (var line in File.ReadLines(atlasPath))
                        {
                            int split = line.IndexOf(';');
                            if (split <= 0) continue;
                            string frame = line.Substring(0, split);
                            string framePath = Path.Combine(group, line.Substring(split + 1).Trim().Replace('\\', '/'));
                            var entry = ReadEntry(group, framePath, output, sizes);
                            if (entry != null) frames[frame] = entry;
                        }
                        if (frames.Count > 0) atlases[Path.GetFileName(address)] = frames;
                    }
                    else
                    {
                        var entry = ReadEntry(group, basePath, output, sizes);
                        if (entry != null) sprites[address] = entry;
                    }
                }
            }

            if (sprites.Count == 0 && atlases.Count == 0)
                throw new InvalidDataException($"no sprite art in {source}");
            Directory.CreateDirectory(output);
            var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            var temporary = art + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new { sprites, atlases, keys }, options));
            File.Move(temporary, art, true);
            File.WriteAllText(stamp, sourceVersion);
            PrKit.Kit.Info($"[snes art] imported {category}: {sprites.Count} sprites, {atlases.Count} atlases as a live layer");
        }

        static Entry ReadEntry(string group, string basePath, string output,
            Dictionary<string, (int Width, int Height)> sizes)
        {
            string dataPath = basePath + ".spritedata";
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(dataPath))
                foreach (var line in File.ReadLines(dataPath))
                {
                    int split = line.IndexOf('=');
                    if (split > 0) fields[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
                }
            string texture = fields.TryGetValue("TextureOverride", out var name)
                ? Path.Combine(group, name.Replace('\\', '/')) + ".png" : basePath + ".png";
            if (!File.Exists(texture)) return null;
            if (!sizes.TryGetValue(texture, out var size)) sizes[texture] = size = PngSize(texture);
            float[] rect = fields.TryGetValue("Rect", out var rectangle)
                ? JsonSerializer.Deserialize<float[]>(rectangle) : new[] { 0f, 0f, (float)size.Width, size.Height };
            if (rect == null || rect.Length != 4 || rect[2] <= 0 || rect[3] <= 0)
                throw new InvalidDataException($"invalid rect in {dataPath}");
            // Magicite's rect starts at the bottom; ArtSwap's starts at the top.
            rect[1] = size.Height - rect[1] - rect[3];
            float[] pivot = fields.TryGetValue("Pivot", out var p)
                ? JsonSerializer.Deserialize<float[]>(p) : new[] { 0.5f, 0f };
            float[] border = fields.TryGetValue("Border", out var b)
                ? JsonSerializer.Deserialize<float[]>(b) : new float[4];
            float ppu = fields.TryGetValue("PixelsPerUnit", out var u) &&
                float.TryParse(u, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 1f;
            return new Entry(Path.GetRelativePath(output, texture).Replace('\\', '/'), rect, pivot, ppu, border);
        }

        static (int Width, int Height) PngSize(string path)
        {
            using var stream = File.OpenRead(path);
            var header = new byte[24];
            if (stream.Read(header, 0, header.Length) != header.Length ||
                header[0] != 137 || header[1] != 80 || header[2] != 78 || header[3] != 71)
                throw new InvalidDataException($"invalid PNG {path}");
            int Number(int at) => (header[at] << 24) | (header[at + 1] << 16) |
                              (header[at + 2] << 8) | header[at + 3];
            return (Number(16), Number(20));
        }
    }
}
