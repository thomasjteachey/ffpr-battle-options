using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // Apply terrain art at the texture level. The PR still decides which tiles are at each cell,
    // which layers are above the player, and which animation frame each tile is drawing.
    static class SnesMaps
    {
        const int TileSize = 16;
        internal const string PackName = "tile_atlases.bin";
        sealed record Tile(int Index, byte[] Pixels);
        readonly record struct Redirect(int Cell, int NativeId, int SnesId);
        sealed record WorldTile(MapTileUVData Tile, int NativeId, int SnesId,
            Il2CppReferenceArray<TileMapTileAnimData> NativeFrames, Il2CppReferenceArray<TileMapTileAnimData> SnesFrames);
        sealed record Atlas(int Width, int Height, Tile[] Tiles, Redirect[] Bottom, Redirect[] Ground, string ExternalPng = null);
        sealed record Binding(Material Material, Texture Source, Texture2D Replacement, Atlas Patch, IntPtr? LayerData);

        static readonly Dictionary<int, MapLayerMesh> layers = new();
        static readonly Dictionary<int, Binding> bindings = new();
        static readonly Dictionary<(int Texture, Atlas Patch), Texture2D> replacements = new();
        // PR atlas slot 164 draws a cave marker over two different SNES mountain tiles.
        // PR slots 97 and 99 already carry the matching SNES tiles 33 and 35.
        static readonly (int X, int Y, int Slot)[] caveTops =
        {
            (84, 32, 97), (104, 63, 97), (98, 91, 99), (102, 99, 99)
        };
        const int CaveMarkerTileId = 165;   // the live world renderer uses one-based atlas IDs
        static readonly Dictionary<IntPtr, (MapTileUVData Tile, int ReplacementId)> caveTiles = new();
        static readonly HashSet<IntPtr> redirectedLayerData = new();
        static readonly HashSet<int> redirectedMeshes = new();
        static readonly List<WorldTile> worldTiles = new();
        static Task<Dictionary<string, Atlas>> loading;
        static Dictionary<string, Atlas> atlases;
        static Dictionary<string, Atlas> externalAtlases = new(StringComparer.OrdinalIgnoreCase);
        static string externalFolder;
        static bool externalOnly;
        static bool enabled, dirty, showPr;
        static string status = "not loaded";
        static int mapId = -1;

        internal static void Install(Harmony h)
        {
            if (!Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "CreatePolygonMesh", 2), typeof(SnesMaps),
                    postfix: nameof(MeshCreated)))
                Kit.Warn("[snes tiles] map mesh creation hook unavailable");
            if (!Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "SetupMesh", 4), typeof(SnesMaps),
                    postfix: nameof(MeshSetup)))
                Kit.Warn("[snes tiles] map mesh setup hook unavailable");
            Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "Destroy", 0), typeof(SnesMaps),
                prefix: nameof(MeshDestroyed));
        }

        public static void MeshCreated(MapLayerMesh __instance)
        {
            if (__instance == null) return;
            layers[__instance.GetInstanceID()] = __instance;
            dirty = true;
        }

        // The world renderer reuses meshes on landing. SetupMesh restores the game's atlas,
        // so rebind the cached replacement when the mesh still uses the same map data.
        public static void MeshSetup(MapLayerMesh __instance)
        {
            if (!enabled || __instance == null) return;
            var material = __instance.meshRenderer?.sharedMaterial;
            var source = material?.mainTexture;
            if (source == null) return;
            if (bindings.TryGetValue(material.GetInstanceID(), out var binding) &&
                binding.LayerData == __instance.LayerData?.Pointer && binding.Replacement != null)
            {
                if (source == binding.Replacement) return;
                if (source == binding.Source)
                {
                    material.mainTexture = binding.Replacement;
                    return;
                }
            }
            if (binding != null || ((atlases != null || externalOnly) && AtlasFor(source) != null))
                MeshCreated(__instance);
        }

        public static void MeshDestroyed(MapLayerMesh __instance)
        {
            if (__instance != null && layers.Remove(__instance.GetInstanceID())) dirty = true;
        }

        internal static void Update(bool setting, string folder, string worldFolder = null, bool useExternalOnly = false)
        {
            bool wanted = setting && !showPr;
            if (enabled != wanted)
            {
                enabled = wanted;
                dirty = true;
                if (!enabled) RestoreAll();
            }
            if (!enabled) return;
            if (externalFolder != worldFolder || externalOnly != useExternalOnly)
            {
                RestoreAll();
                externalFolder = worldFolder;
                externalOnly = useExternalOnly;
                externalAtlases.Clear();
                dirty = true;
            }
            if (atlases == null && !externalOnly)
            {
                if (loading == null) loading = Task.Run(() =>
                {
                    var path = Path.Combine(folder, PackName);
                    return File.Exists(path) ? ReadPack(path) : new Dictionary<string, Atlas>();
                });
                if (!loading.IsCompleted) return;
                atlases = loading.Result;
                dirty = true;
            }
            int nextMap = MapScripts.MapId;
            if (nextMap != mapId)
            {
                RestoreCaveTiles();
                RestoreWorldTiles();
                mapId = nextMap;
                dirty = true;
            }
            if (!dirty) return;
            dirty = false;
            try { Apply(); }
            catch (Exception e)
            {
                Hooks.WarnOnce("snes tiles", e);
                RestoreAll();
            }
        }

        static void Apply()
        {
            var active = new HashSet<int>();
            var dead = new List<int>();
            foreach (var (id, layer) in layers)
            {
                if (layer == null) { dead.Add(id); continue; }
                var material = layer.meshRenderer?.sharedMaterial;
                var source = material?.mainTexture;
                if (source == null) continue;
                int materialId = material.GetInstanceID();
                if (bindings.TryGetValue(materialId, out var binding))
                {
                    if (source == binding.Replacement)
                    {
                        if (AtlasFor(binding.Source) == binding.Patch)
                        {
                            if (binding.Patch.ExternalPng == null) ApplyCaveTiles(layer, binding.Source);
                            ApplyWorldTiles(layer, binding.Patch);
                            active.Add(materialId);
                            continue;
                        }
                        Restore(materialId);
                        source = binding.Source;
                    }
                    bindings.Remove(materialId);
                }
                var patch = AtlasFor(source);
                if (patch == null) continue;
                var cacheKey = (source.GetInstanceID(), patch);
                if (!replacements.TryGetValue(cacheKey, out var replacement))
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    if (patch.ExternalPng != null)
                    {
                        replacement = LoadExternalTexture(source, patch);
                        if (replacement == null)
                        {
                            externalAtlases[$"{source.name}#{mapId}"] = null;
                            dirty = true;
                            continue;
                        }
                    }
                    else replacement = MakeTexture(source, patch);
                    replacements[cacheKey] = replacement;
                    Kit.Info($"[snes tiles] {source.name}: {patch.Tiles.Length} tiles in {clock.Elapsed.TotalMilliseconds:0.0} ms");
                }
                bindings[materialId] = new Binding(material, source, replacement, patch, layer.LayerData?.Pointer);
                material.mainTexture = replacement;
                if (patch.ExternalPng == null) ApplyCaveTiles(layer, source);
                ApplyWorldTiles(layer, patch);
                active.Add(materialId);
            }
            foreach (int id in dead) layers.Remove(id);
            foreach (int id in new List<int>(bindings.Keys))
                if (!active.Contains(id)) Restore(id);
            var used = new HashSet<(int Texture, Atlas Patch)>();
            foreach (var binding in bindings.Values)
                if (binding.Source != null) used.Add((binding.Source.GetInstanceID(), binding.Patch));
            foreach (var key in new List<(int Texture, Atlas Patch)>(replacements.Keys))
                if (!used.Contains(key))
                {
                    Object.Destroy(replacements[key]);
                    replacements.Remove(key);
                }
        }

        static Atlas AtlasFor(Texture source)
        {
            if (source == null) return null;
            string name = source.name;
            if (externalFolder != null)
            {
                string key = $"{name}#{mapId}";
                if (!externalAtlases.TryGetValue(key, out var external))
                {
                    var path = Path.Combine(externalFolder, key + ".png");
                    external = File.Exists(path) ? new Atlas(source.width, source.height, Array.Empty<Tile>(), null, null, path) : null;
                    externalAtlases.Add(key, external);
                }
                if (external != null && source.width == external.Width && source.height == external.Height) return external;
            }
            if (externalOnly || atlases == null) return null;
            if (atlases.TryGetValue($"{name}#{mapId}", out var local) &&
                source.width == local.Width && source.height == local.Height) return local;
            return atlases.TryGetValue(name, out var shared) &&
                source.width == shared.Width && source.height == shared.Height ? shared : null;
        }

        static Texture2D LoadExternalTexture(Texture source, Atlas patch)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(patch.ExternalPng), true) ||
                    texture.width != source.width || texture.height != source.height)
                    throw new InvalidDataException("does not match the game's atlas dimensions");
                texture.name = source.name + ".external-snes";
                texture.filterMode = source.filterMode;
                texture.wrapModeU = source.wrapModeU;
                texture.wrapModeV = source.wrapModeV;
                texture.hideFlags = HideFlags.HideAndDontSave;
                Kit.Info($"[snes tiles] external atlas {source.name}");
                return texture;
            }
            catch (Exception e)
            {
                Object.Destroy(texture);
                Hooks.WarnOnce("snes tiles " + patch.ExternalPng, e);
                return null;
            }
        }

        static void ApplyCaveTiles(MapLayerMesh layer, Texture source)
        {
            if (!Game.Is(PrGame.FF6) || mapId != 1 || source == null || source.name != "wmap_chip_000" ||
                layer.LayerData?.LayerName != "BottomLayer") return;
            var tiles = layer.LayerData.MapTileUvDatas;
            if (tiles?.Length != 256 * 256) return;
            bool refresh = false;
            foreach (var (x, y, slot) in caveTops)
            {
                var tile = tiles[y * 256 + x];
                if (tile == null || tile.IsExistAnimation) continue;
                if (tile.TileId == CaveMarkerTileId)
                {
                    int replacementId = slot + 1;
                    tile.tileId = replacementId;
                    caveTiles[tile.Pointer] = (tile, replacementId);
                }
                refresh |= caveTiles.ContainsKey(tile.Pointer);
            }
            if (refresh && layer.cellList != null) layer.UpdateScroll(layer.cellList);
        }

        static void RestoreCaveTiles()
        {
            if (caveTiles.Count == 0) return;
            foreach (var (tile, replacementId) in caveTiles.Values)
                if (tile.TileId == replacementId) tile.tileId = CaveMarkerTileId;
            caveTiles.Clear();
            foreach (var layer in layers.Values)
                if (layer != null && layer.LayerData?.LayerName == "BottomLayer" && layer.cellList != null)
                    layer.UpdateScroll(layer.cellList);
        }

        static void ApplyWorldTiles(MapLayerMesh layer, Atlas atlas)
        {
            if (atlas.Bottom == null || atlas.Bottom.Length == 0) return;
            var data = layer.LayerData;
            var edits = data?.LayerName switch
            {
                "BottomLayer" => atlas.Bottom,
                "GroundLayer" => atlas.Ground,
                _ => null
            };
            if (edits == null || edits.Length == 0 || !redirectedMeshes.Add(layer.GetInstanceID())) return;
            var tiles = data.MapTileUvDatas;
            if (tiles == null) return;
            if (redirectedLayerData.Add(tiles.Pointer))
            {
                int previous = worldTiles.Count;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                foreach (var edit in edits)
                {
                    if (edit.Cell >= tiles.Length) continue;
                    var tile = tiles[edit.Cell];
                    if (tile == null || tile.TileId != edit.NativeId) continue;
                    Il2CppReferenceArray<TileMapTileAnimData> nativeFrames = null, snesFrames = null;
                    if (tile.IsExistAnimation)
                    {
                        // Only the FFVI pack requests a base-frame edit on an animated cell.
                        // The frame array can be shared, so clone it and leave its timing and alternate frame alone.
                        if (!Game.Is(PrGame.FF6) || mapId != 1) continue;
                        nativeFrames = tile.tileAnimDatas;
                        if (nativeFrames?.Length != 2 || nativeFrames[0]?.tileid != edit.NativeId ||
                            nativeFrames[1] == null || nativeFrames[1].tileid == edit.NativeId) continue;
                        snesFrames = new Il2CppReferenceArray<TileMapTileAnimData>(2);
                        snesFrames[0] = new TileMapTileAnimData { tileid = edit.SnesId, duration = nativeFrames[0].duration };
                        snesFrames[1] = nativeFrames[1];
                        tile.tileAnimDatas = snesFrames;
                    }
                    tile.tileId = edit.SnesId;
                    worldTiles.Add(new WorldTile(tile, edit.NativeId, edit.SnesId, nativeFrames, snesFrames));
                }
                Kit.Info($"[snes tiles] map {mapId} {data.LayerName}: {worldTiles.Count - previous} of {edits.Length} cells redirected in {clock.Elapsed.TotalMilliseconds:0.0} ms");
            }
            RefreshWorldMesh(layer);
        }

        static void RefreshWorldMesh(MapLayerMesh layer)
        {
            var cells = layer.cellList;
            if (cells == null) return;
            layer.ExtractOnlyViewMeshInfo(cells);
            layer.UpdateScroll(cells);
        }

        static void RestoreWorldTiles()
        {
            if (redirectedMeshes.Count == 0) return;
            foreach (var (tile, nativeId, snesId, nativeFrames, snesFrames) in worldTiles)
            {
                if (tile.TileId == snesId) tile.tileId = nativeId;
                if (snesFrames != null && tile.tileAnimDatas?.Pointer == snesFrames.Pointer)
                    tile.tileAnimDatas = nativeFrames;
            }
            worldTiles.Clear();
            foreach (int id in redirectedMeshes)
                if (layers.TryGetValue(id, out var layer) && layer != null)
                    RefreshWorldMesh(layer);
            redirectedLayerData.Clear();
            redirectedMeshes.Clear();
        }

        static Texture2D MakeTexture(Texture source, Atlas patch)
        {
            var result = new Texture2D(patch.Width, patch.Height, TextureFormat.RGBA32, false)
            {
                name = source.name + ".snes",
                filterMode = source.filterMode,
                wrapModeU = source.wrapModeU,
                wrapModeV = source.wrapModeV,
                hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                var original = source.TryCast<Texture2D>();
                if (original != null && original.isReadable) result.SetPixels32(original.GetPixels32());
                else
                {
                    var previous = RenderTexture.active;
                    var copy = RenderTexture.GetTemporary(patch.Width, patch.Height, 0, RenderTextureFormat.ARGB32);
                    try
                    {
                        Graphics.Blit(source, copy);
                        RenderTexture.active = copy;
                        result.ReadPixels(new Rect(0, 0, patch.Width, patch.Height), 0, 0, false);
                    }
                    finally
                    {
                        RenderTexture.active = previous;
                        RenderTexture.ReleaseTemporary(copy);
                    }
                }
                var pixels = result.GetPixels32();
                int columns = patch.Width / TileSize;
                // The PR stores open sea as a transparent world tile over a separate water effect.
                // The matching SNES world tiles supply an opaque ocean and shore in the same cells.
                bool world = Game.Is(PrGame.FF4)
                    ? source.name is "earth" or "under" or "lunar"
                    : source.name is "wmap_chip_000" or "wmap_chip_001" or "wmap_chip_002";
                foreach (var tile in patch.Tiles)
                {
                    int x = tile.Index % columns * TileSize;
                    // The map renderer's tile coordinates use the atlas's stored row order.
                    int y = tile.Index / columns * TileSize;
                    for (int row = 0; row < TileSize; row++)
                        for (int col = 0; col < TileSize; col++)
                        {
                            int offset = (row * TileSize + col) * 4;
                            if (tile.Pixels[offset + 3] == 0) continue;
                            int dest = (y + row) * patch.Width + x + col;
                            var native = pixels[dest];
                            if (native.a == 0 && !world) continue;
                            pixels[dest] = new Color32(tile.Pixels[offset], tile.Pixels[offset + 1], tile.Pixels[offset + 2],
                                world ? tile.Pixels[offset + 3] : native.a);
                        }
                }
                result.SetPixels32(pixels);
                result.Apply(false, true);
                return result;
            }
            catch
            {
                Object.Destroy(result);
                throw;
            }
        }

        static Dictionary<string, Atlas> ReadPack(string path)
        {
            var data = new Dictionary<string, Atlas>(StringComparer.Ordinal);
            try
            {
                using var zip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
                using var reader = new BinaryReader(zip);
                if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "SNESTILE")
                    throw new InvalidDataException("unsupported terrain atlas pack");
                byte version = reader.ReadByte();
                if (version != 1 && version != 2)
                    throw new InvalidDataException("unsupported terrain atlas pack");
                int atlasCount = reader.ReadUInt16();
                for (int i = 0; i < atlasCount; i++)
                {
                    string name = reader.ReadString();
                    int width = reader.ReadUInt16(), height = reader.ReadUInt16(), tileCount = reader.ReadUInt16();
                    if (width <= 0 || height <= 0 || width % TileSize != 0 || height % TileSize != 0 ||
                        tileCount > (width / TileSize) * (height / TileSize))
                        throw new InvalidDataException($"invalid dimensions for {name}");
                    var tiles = new Tile[tileCount];
                    for (int t = 0; t < tiles.Length; t++)
                    {
                        int index = reader.ReadUInt16();
                        byte[] rgba = reader.ReadBytes(TileSize * TileSize * 4);
                        if (rgba.Length != TileSize * TileSize * 4 || index >= (width / TileSize) * (height / TileSize))
                            throw new InvalidDataException($"invalid tile in {name}");
                        tiles[t] = new Tile(index, rgba);
                    }
                    int maxTileId = (width / TileSize) * (height / TileSize);
                    var bottom = version == 2 ? ReadRedirects(reader, maxTileId) : null;
                    var ground = version == 2 ? ReadRedirects(reader, maxTileId) : null;
                    data.Add(name, new Atlas(width, height, tiles, bottom, ground));
                }
                status = $"{data.Count} texture atlases ready";
            }
            catch (Exception e)
            {
                data.Clear();
                status = e.Message;
                Kit.Warn($"[snes tiles] {status}");
            }
            return data;
        }

        static Redirect[] ReadRedirects(BinaryReader reader, int maxTileId)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > 256 * 256) throw new InvalidDataException("invalid terrain cell count");
            var redirects = new Redirect[count];
            for (int i = 0; i < redirects.Length; i++)
            {
                int cell = reader.ReadUInt16(), native = reader.ReadUInt16(), snes = reader.ReadUInt16();
                if (native == 0 || native > maxTileId || snes == 0 || snes > maxTileId)
                    throw new InvalidDataException("invalid terrain cell tile");
                redirects[i] = new Redirect(cell, native, snes);
            }
            return redirects;
        }

        static void Restore(int id)
        {
            if (bindings.Remove(id, out var b) && b.Material != null && b.Material.mainTexture == b.Replacement)
                b.Material.mainTexture = b.Source;
        }

        static void RestoreAll()
        {
            RestoreCaveTiles();
            RestoreWorldTiles();
            foreach (int id in new List<int>(bindings.Keys)) Restore(id);
            foreach (var t in replacements.Values) Object.Destroy(t);
            replacements.Clear();
        }

        internal static string Harness(string[] args)
        {
            if (args.Length > 1 && args[1] == "caves") return DescribeCaveTiles();
            if (args.Length > 1)
            {
                if (args[1] == "pr") showPr = true;
                if (args[1] == "snes") showPr = false;
                if (args[1] == "redo") dirty = true;
            }
            var names = new HashSet<string>();
            foreach (var layer in layers.Values)
            {
                if (layer == null) continue;
                var texture = layer.meshRenderer?.sharedMaterial?.mainTexture;
                if (texture != null) names.Add(texture.name);
            }
            return $"SNES tiles: {status}; enabled {enabled}; map {MapScripts.MapId}; {bindings.Count} materials replaced; " +
                   $"author bundle profile active {ExternalTileBundles.Active}; " +
                   $"{caveTiles.Count + worldTiles.Count} world cells redirected; textures [{string.Join(", ", names)}]";
        }

        static string DescribeCaveTiles()
        {
            foreach (var layer in layers.Values)
            {
                if (layer == null || layer.LayerData?.LayerName != "BottomLayer") continue;
                var tiles = layer.LayerData.MapTileUvDatas;
                if (tiles?.Length != 256 * 256) continue;
                var samples = new List<string>();
                foreach (var (x, y, _) in caveTops)
                    samples.Add($"{x},{y}={tiles[y * 256 + x]?.TileId}");
                return string.Join(" ", samples);
            }
            return "no world tile layer";
        }
    }
}
