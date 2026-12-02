using System;
using System.IO;
using System.Text.Json;
using PrKit;

namespace BattleOptions
{
    // A local pack maps existing Pixel Remaster sprites or field atlas frames to supplied PNGs.
    internal static class NesArtPack
    {
        internal static (bool Party, bool Enemies, bool Backgrounds, string Status) Inspect(string folder, PrGame game)
        {
            var manifest = Path.Combine(folder, "art.json");
            if (!File.Exists(manifest)) return (false, false, false, $"no NES graphics pack in {folder}");
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
                var root = doc.RootElement;
                if (!root.TryGetProperty("game", out var target) || target.GetString() != $"ff{(int)game}")
                    throw new InvalidDataException($"pack must identify this game as ff{(int)game}");
                if (root.TryGetProperty("keys", out _) || root.TryGetProperty("new_groups", out _))
                    throw new InvalidDataException("NES packs replace existing art only");

                bool party = false, enemies = false;
                if (root.TryGetProperty("sprites", out var sprites))
                    foreach (var sprite in sprites.EnumerateObject())
                    {
                        CheckImage(folder, sprite.Value);
                        party |= SnesArt.PartyAddress(sprite.Name);
                        enemies |= SnesArt.EnemyAddress(sprite.Name);
                    }
                if (root.TryGetProperty("atlases", out var atlases))
                    foreach (var atlas in atlases.EnumerateObject())
                        foreach (var frame in atlas.Value.EnumerateObject())
                        {
                            CheckImage(folder, frame.Value);
                            party = true;
                        }
                bool backgrounds = Directory.GetFiles(folder, $"g_bg_ff{(int)game}_*.png").Length > 0;
                return (party, enemies, backgrounds,
                    $"NES pack ff{(int)game} ready: party {party}, enemies {enemies}, backgrounds {backgrounds}");
            }
            catch (Exception e)
            {
                Kit.Warn($"[nes art] {manifest}: {e.Message}");
                return (false, false, false, "NES pack could not be loaded");
            }
        }

        static void CheckImage(string folder, JsonElement entry)
        {
            var name = entry.GetProperty("png").GetString();
            if (string.IsNullOrEmpty(name) || Path.IsPathRooted(name) ||
                !Path.GetExtension(name).Equals(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("art entries need a relative PNG path");
            var basePath = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(Path.Combine(folder, name));
            if (!fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                throw new InvalidDataException($"PNG is missing or outside the pack: {name}");

            var rect = Numbers(entry.GetProperty("rect"), 4);
            if (rect[0].GetSingle() < 0 || rect[1].GetSingle() < 0 || rect[2].GetSingle() <= 0 || rect[3].GetSingle() <= 0)
                throw new InvalidDataException($"invalid sprite rectangle: {name}");
            if (entry.TryGetProperty("pivot", out var pivot)) Numbers(pivot, 2);
            if (entry.TryGetProperty("border", out var border)) Numbers(border, 4);
            if (entry.TryGetProperty("ppu", out var ppu) && (!ppu.TryGetSingle(out var scale) || !float.IsFinite(scale) || scale <= 0))
                throw new InvalidDataException($"invalid pixels per unit: {name}");
        }

        static JsonElement Numbers(JsonElement array, int length)
        {
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != length)
                throw new InvalidDataException($"expected {length} numbers");
            foreach (var item in array.EnumerateArray())
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetSingle(out var value) || !float.IsFinite(value))
                    throw new InvalidDataException("invalid sprite geometry");
            return array;
        }
    }
}
