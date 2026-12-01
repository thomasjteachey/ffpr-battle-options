using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Last.Map.Renderer;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // SNES Graphics' field maps: the SNES map's own tiles, drawn from the player's ROM (SnesMapBuild), laid over the PR
    // map in place of its tile layers while the row is on.
    // How the PR draws a field (decompiled interface, measured with `bo snesmap`): MainViewMapRenderer keeps one
    // MapLayerMesh per Tiled layer (TileGroup: Bottom/Ground/Upper/CeilLayer; WaterGroup: BottomWater/GroundWater; Far/NearBG
    // layers: parallax pictures), each a view-sized grid of 16 px cells whose UVs follow the camera. Here: two quads the
    // size of the whole map, textured with the SNES picture split by the tiles' priority bit: "low" (priority 0, under the
    // characters) drawn like the PR's lower tile layer, "high" (priority 1, over them) like its upper one; the PR's tile
    // and water layers are kept from rendering (forceRenderingOff), its Far/NearBG layers stay (the SNES's parallax BG2
    // and BG3 overlays: flag 1 in the table leaves BG2 to the PR's FarBG). Not done: tile animation (water, torches) and
    // palette cycling, event tile changes after the map loads (the SNES's entrance and event map edits), BG3, the world maps.
    static class SnesMaps
    {
        internal static string Status = "not prepared";
        static byte[] rom;
        static Dictionary<int, SnesMapBuild.Map> bundle;   // no ROM: snes_art/maps.bin (the zip's)
        static System.Threading.Tasks.Task loading;
        static Dictionary<int, int[]> table;
        static readonly Dictionary<int, (int Width, int Height)> reviewed = new();
        static bool ready;
        internal static bool ShowPr;               // harness: the PR's tiles back for a before/after (bo snesmap pr|snes)
        static bool previewUnreviewed;             // harness only, to capture a candidate before allowing it
        internal static bool Enabled = false;

        // placed state
        static FieldMap field;
        static int mapId = -1, tries;
        static GameObject root;
        static readonly List<Texture2D> textures = new List<Texture2D>();
        static readonly List<Material> materials = new List<Material>();
        static readonly List<MapLayerMesh> hidden = new List<MapLayerMesh>();
        static string placed = "";
        static int frame;

        // the background task (SnesArt.Build): the table, the ROM's map inputs checked against the vanilla fingerprint
        internal static void Prepare(byte[] unheadered, JsonElement data) => Prepare(unheadered, null, data);

        // no ROM: the bundled maps (snes_art/maps.bin), checked against the same fingerprint
        static void PrepareBundle()
        {
            try
            {
                var path = Path.Combine(SnesArt.Dir, "snes_art", "maps.bin");
                if (!File.Exists(path)) { Status = "no ROM and no bundled maps (snes_art/maps.bin): map tiles stay the PR's"; return; }
                string json;
                using (var st = typeof(SnesMaps).Assembly.GetManifestResourceStream("snes_art.json"))
                using (var rd = new StreamReader(st)) json = rd.ReadToEnd();
                using var doc = JsonDocument.Parse(json);
                Prepare(null, SnesMapBuild.Unpack(File.ReadAllBytes(path)), doc.RootElement);
            }
            catch (Exception e) { Status = $"can't read the bundled maps: {e.Message}"; Kit.Warn($"[snes maps] {e}"); }
        }

        static void Prepare(byte[] unheadered, Dictionary<int, SnesMapBuild.Map> packed, JsonElement data)
        {
            try
            {
                if (!data.TryGetProperty("maps", out var maps) || !data.TryGetProperty("map_fingerprint", out var fpEl))
                { Status = "no map table in snes_art.json"; return; }
                var t = new Dictionary<int, int[]>();
                var used = new List<int>();
                foreach (var e in maps.EnumerateObject())
                {
                    var v = new[] { e.Value[0].GetInt32(), e.Value[1].GetInt32(), e.Value[2].GetInt32(), e.Value[3].GetInt32() };
                    t[int.Parse(e.Name)] = v;
                    used.Add(v[0]);
                }
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var fp = unheadered != null ? SnesMapBuild.Fingerprint(unheadered, used) : SnesMapBuild.Fingerprint(packed);
                if (fp != fpEl.GetString())
                {
                    Status = unheadered != null ? "this ROM's maps aren't the vanilla game's: map tiles stay the PR's" : "the bundled maps don't match this version's table: map tiles stay the PR's";
                    Kit.Warn($"[snes maps] {Status}");
                    return;
                }
                ReadReviewedLayouts(t);
                rom = unheadered;
                bundle = packed;
                table = t;
                ready = true;
                Status = $"{t.Count} PR maps catalogued, {reviewed.Count} field layouts reviewed ({(rom != null ? "ROM" : "bundled maps")} checked in {clock.ElapsedMilliseconds} ms)";
                Kit.Info($"[snes maps] {Status}");
            }
            catch (Exception e) { Status = $"can't read the maps: {e.Message}"; Kit.Warn($"[snes maps] {e}"); }
        }

        // A layout match is also used for exit placement and may tolerate different tiles or layers.
        // Whole-room replacement requires a separate review of that exact match and viewport size.
        static void ReadReviewedLayouts(Dictionary<int, int[]> candidates)
        {
            using var stream = typeof(SnesMaps).Assembly.GetManifestResourceStream("snes_field_layouts.json");
            using var doc = JsonDocument.Parse(stream);
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                int id = int.Parse(entry.Name);
                var source = entry.Value.GetProperty("source");
                if (!candidates.TryGetValue(id, out var pair) || pair[0] != source[0].GetInt32() ||
                    pair[1] != source[1].GetInt32() || pair[2] != source[2].GetInt32() || pair[3] != source[3].GetInt32())
                {
                    Kit.Warn($"[snes maps] map {id}: source changed since review");
                    continue;
                }
                reviewed[id] = (entry.Value.GetProperty("width").GetInt32(), entry.Value.GetProperty("height").GetInt32());
            }
        }

        // every frame while the SNES layer is on
        // BepInEx/BattleOptions/snes_tiles_on.txt: a test switch that turns the map tiles on (no player has it)
        static bool markerChecked;

        internal static void Update()
        {
            if (!markerChecked)
            {
                markerChecked = true;
                try { if (File.Exists(Path.Combine(SnesArt.Dir, "snes_tiles_on.txt"))) { Enabled = true; Kit.Info("[snes maps] snes_tiles_on.txt: map tiles on"); } }
                catch (Exception) { }
            }
            if (!Enabled) return;
            if (!ready)
            {
                if (loading == null && SnesArt.RomPath == null) loading = System.Threading.Tasks.Task.Run(PrepareBundle);
                return;
            }
            frame++;
            try
            {
                var fm = FieldMaps.Current;
                int id = MapScripts.MapId;
                if (fm == null) return;   // a battle or the title: the field's objects (ours among them) are inactive
                if (fm != field || id != mapId) { Remove(null); field = fm; mapId = id; tries = 0; placed = $"map {id}: placing"; }
                if (root == null)
                {
                    if (tries > 600 || frame % 10 != 0) return;   // the map's meshes come a few frames after the field
                    tries++;
                    Place();
                    return;
                }
                if (frame % 30 == 0) Hide(!ShowPr);
                if (root.activeSelf == ShowPr) root.SetActive(!ShowPr);
            }
            catch (Exception e) { Status = $"error: {e.Message}"; Kit.Warn($"[snes maps] {e}"); Remove("error"); tries = 9999; }
        }

        // the layer turned off: the PR's tiles back
        internal static void Off() => Remove("off");

        static void Remove(string why)
        {
            Hide(false);
            hidden.Clear();
            if (root != null) Object.Destroy(root);
            root = null;
            foreach (var t in textures) if (t != null) Object.Destroy(t);
            foreach (var m in materials) if (m != null) Object.Destroy(m);
            textures.Clear();
            materials.Clear();
            if (why != null) { field = null; mapId = -1; placed = why; }
        }

        static void Hide(bool off)
        {
            foreach (var m in hidden)
            {
                try { var r = m != null ? m.meshRenderer : null; if (r != null && r.forceRenderingOff != off) r.forceRenderingOff = off; }
                catch (Exception) { }
            }
        }

        static MainViewMapRenderer Renderer()
        {
            foreach (var r in Object.FindObjectsOfType<MainViewMapRenderer>())
                if (r != null && r.mainBGLayerMeshList != null && r.mainBGLayerMeshList.Count > 0) return r;
            return null;
        }

        static bool IsTileLayer(string name) => name != null && !name.StartsWith("FarBG", StringComparison.Ordinal) && !name.StartsWith("NearBG", StringComparison.Ordinal);

        static void Place()
        {
            if (!table.TryGetValue(mapId, out var pair)) { placed = $"map {mapId}: no SNES map (the PR's tiles)"; tries = 9999; return; }
            if (!previewUnreviewed && !reviewed.ContainsKey(mapId))
            {
                placed = $"map {mapId}: SNES field layout unverified (the PR's tiles)";
                tries = 9999;
                Kit.Info($"[snes maps] {placed}");
                return;
            }
            var fc = field.fieldController;
            var rd = Renderer();
            if (fc == null || rd == null) return;
            // the PR's layers: the tile ones to hide, the lowest and highest as models for ours
            MapLayerMesh lowRef = null, highRef = null;
            int W = 0, H = 0;
            var layers = new List<MapLayerMesh>();
            foreach (var m in rd.mainBGLayerMeshList) if (m != null && m.LayerData != null) layers.Add(m);
            foreach (var m in layers)
            {
                var d = m.LayerData;
                if (!IsTileLayer(d.LayerName)) continue;
                var g = d.TileMapLayerGroupData;
                if (g != null && W == 0)
                {
                    W = g.width > 0 ? g.width : (g.layers != null && g.layers.Length > 0 ? g.layers[0].width : 0);
                    H = g.height > 0 ? g.height : (g.layers != null && g.layers.Length > 0 ? g.layers[0].height : 0);
                }
                var r = m.meshRenderer;
                // each layer comes twice: an opaque mesh (Last/MapOpaqueTileShader) and a transparent one: ours has see-through
                // pixels (an SNES colour 0), so it's drawn like the transparent one
                if (r == null || r.sharedMaterial == null || (r.sharedMaterial.shader?.name ?? "").IndexOf("Transparent", StringComparison.Ordinal) < 0) continue;
                string n = d.LayerName;
                bool upper = n.StartsWith("Upper", StringComparison.Ordinal) || n.StartsWith("Ceil", StringComparison.Ordinal);
                // the PR's layers sit at z 350 (Bottom), 250 (Ground), 150 (Upper), 50 (Ceil), the characters at 249: the
                // nearest layer behind them and the farthest in front of them
                if (upper) { if (highRef == null || Order(m) > Order(highRef)) highRef = m; }
                else if (lowRef == null || Order(m) < Order(lowRef)) lowRef = m;
            }
            // the tile group's own size is often unset: the renderer's map size (cells)
            if (W <= 0 || H <= 0) { W = rd.mapWidth; H = rd.mapHeight; }
            if (lowRef == null || W <= 0 || H <= 0) { placed = $"map {mapId}: waiting for its layers ({(lowRef == null ? "no transparent tile layer" : $"size {W}x{H}")})"; return; }
            if (!previewUnreviewed && reviewed[mapId] != (W, H))
            {
                placed = $"map {mapId}: tile grid changed to {W}x{H} (the PR's tiles)";
                tries = 9999;
                Kit.Info($"[snes maps] {placed}");
                return;
            }
            highRef ??= lowRef;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            SnesMapBuild.Map map = null;
            if (rom != null) map = SnesMapBuild.Read(rom, pair[0]);
            else if (bundle == null || !bundle.TryGetValue(pair[0], out map)) { placed = $"map {mapId}: SNES map {pair[0]} not in the bundle"; tries = 9999; return; }
            var (low, high) = SnesMapBuild.Draw(map, W, H, pair[1], pair[2], (pair[3] & 1) == 0);
            double drawMs = clock.Elapsed.TotalMilliseconds;
            // cell -> world: the field's own conversion (cell (x, y) is that cell's centre)
            float z = 0;
            try { z = fc.ConvertWorldPositionToCellPosition(fc.player.transform.position).z; } catch (Exception) { }
            var c0 = fc.ConvertCellPositionToWorldPosition(new Vector3(0, 0, z));
            var ex = fc.ConvertCellPositionToWorldPosition(new Vector3(1, 0, z)) - c0;
            var ey = fc.ConvertCellPositionToWorldPosition(new Vector3(0, 1, z)) - c0;
            var corner = c0 - 0.5f * (ex + ey) + Anchor * (ex + ey);
            // the tile layers are drawn by CameraTileMap, which stays at the origin while the PR scrolls its view-sized meshes;
            // ours is the whole map in world space, so it's drawn by the characters' camera (CameraFieldMain) on a layer only
            // that one renders, sorted around the characters by render queue
            Cameras(out var tileCam, out var fieldCam);
            fieldLayer = -1;
            if (UseFieldCamera && tileCam != null && fieldCam != null)
            {
                int only = fieldCam.cullingMask & ~tileCam.cullingMask;
                for (int b = 0; b < 32; b++) if ((only >> b & 1) != 0) { fieldLayer = b; break; }
            }
            root = new GameObject("BattleOptions.SnesMap");
            root.transform.SetParent(field.transform, true);
            rootBase = root.transform.position;
            fieldCamera = fieldCam;
            if (preCull == null)
            {
                preCull = new Action<Camera>(OnPreCull);
                var cull = Camera.onPreCull;
                Camera.onPreCull = cull == null ? preCull : cull + preCull;
            }
            Quad("low", low, W, H, corner, ex, ey, lowRef);
            if (Any(high)) Quad("high", high, W, H, corner, ex, ey, highRef);
            hidden.Clear();
            foreach (var m in layers) if (IsTileLayer(m.LayerData.LayerName)) hidden.Add(m);
            Hide(!ShowPr);
            placed = $"map {mapId} = SNES map {pair[0]} at ({pair[1]:+0;-0}, {pair[2]:+0;-0}){((pair[3] & 1) != 0 ? " without BG2" : "")}: {W}x{H} cells drawn in {drawMs:0.0} ms, " +
                     $"placed in {clock.Elapsed.TotalMilliseconds:0.0} ms; {hidden.Count} PR tile layers hidden; low like {lowRef.LayerData.LayerName}, high like {highRef.LayerData.LayerName}; " +
                     $"cell 0,0 at {c0}, x {ex}, y {ey}";
            Kit.Info($"[snes maps] {placed}");
        }

        internal static float Anchor;   // harness: 0 = the conversion gives a cell's centre, 0.5 = its corner
        internal static string ShaderOverride;   // harness: another shader for ours (a probe)
        internal static bool UseFieldCamera;   // harness: bo snesmap cam tile|field (field: measured, CameraFieldMain draws nothing of ours)
        internal static int LowQueue = 1990, HighQueue = 3100;   // before the characters (opaque, alpha-tested or not), after them
        static int fieldLayer = -1;

        // CameraTileMap stays at the origin and the PR scrolls its view-sized meshes under it; ours is the whole map, so
        // just before that camera culls, ours moves by (tile camera - field camera): the map shows where the characters
        // (drawn as seen from CameraFieldMain, which follows the player) stand. Every frame, after the game moved its cameras.
        static Camera.CameraCallback preCull;
        static Vector3 rootBase;
        static Camera fieldCamera;

        static void OnPreCull(Camera cam)
        {
            try
            {
                if (root == null || cam == null || cam.name != "CameraTileMap" || UseFieldCamera) return;
                if (fieldCamera == null) Cameras(out _, out fieldCamera);
                if (fieldCamera == null) return;
                var d = cam.transform.position - fieldCamera.transform.position;
                root.transform.position = rootBase + new Vector3(d.x, d.y, 0);
            }
            catch (Exception) { }
        }

        static void Cameras(out Camera tile, out Camera field)
        {
            tile = field = null;
            foreach (var c in Camera.allCameras)
            {
                if (c == null) continue;
                if (c.name == "CameraTileMap") tile = c;
                else if (c.name == "CameraFieldMain") field = c;
            }
        }

        static string Props(Material m)
        {
            if (m == null) return "no material";
            var sb = new StringBuilder($"'{m.shader?.name}' kw [{string.Join(",", m.shaderKeywords)}]");
            var sh = m.shader;
            int n = sh != null ? sh.GetPropertyCount() : 0;
            for (int i = 0; i < n; i++)
            {
                string pn = sh.GetPropertyName(i);
                var t = sh.GetPropertyType(i);
                if (t == UnityEngine.Rendering.ShaderPropertyType.Color) sb.Append($" {pn}={m.GetColor(pn)}");
                else if (t == UnityEngine.Rendering.ShaderPropertyType.Vector) sb.Append($" {pn}={m.GetVector(pn)}");
                else if (t == UnityEngine.Rendering.ShaderPropertyType.Float || t == UnityEngine.Rendering.ShaderPropertyType.Range) sb.Append($" {pn}={m.GetFloat(pn)}");
                else if (t == UnityEngine.Rendering.ShaderPropertyType.Texture) sb.Append($" {pn}={m.GetTexture(pn)?.name}");
            }
            return sb.ToString();
        }

        // bo snesmap mat: our materials' and the PR's ground layer's shader properties, the PR mesh's vertex attributes
        static string Materials()
        {
            var sb = new StringBuilder();
            if (root != null)
                foreach (var r in root.GetComponentsInChildren<MeshRenderer>()) sb.Append($" | ours {r.gameObject.name}: {Props(r.sharedMaterial)}");
            var rd = Renderer();
            if (rd != null)
                foreach (var m in rd.mainBGLayerMeshList)
                {
                    if (m == null || m.LayerData == null || !m.LayerData.LayerName.StartsWith("Ground", StringComparison.Ordinal)) continue;
                    var mesh = m.meshFilter?.sharedMesh;
                    var uv = mesh != null ? mesh.uv : null;
                    var v = mesh != null ? mesh.vertices : null;
                    sb.Append($" | PR {m.LayerData.LayerName}: {Props(m.meshRenderer.sharedMaterial)}; mesh {mesh?.vertexCount} verts, colors {mesh?.colors32?.Length}, uv2 {mesh?.uv2?.Length}, " +
                              $"v0 {(v != null && v.Length > 0 ? v[0].ToString() : "-")} v1 {(v != null && v.Length > 1 ? v[1].ToString() : "-")} v2 {(v != null && v.Length > 2 ? v[2].ToString() : "-")} " +
                              $"uv0 {(uv != null && uv.Length > 0 ? uv[0].ToString("F4") : "-")} uv1 {(uv != null && uv.Length > 1 ? uv[1].ToString("F4") : "-")} uv2 {(uv != null && uv.Length > 2 ? uv[2].ToString("F4") : "-")}");
                }
            return sb.ToString();
        }

        static float Order(MapLayerMesh m) => m.meshRenderer.transform.position.z;   // larger z: farther (the camera looks along +z)

        static bool Any(byte[] rgba)
        {
            for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] != 0) return true;
            return false;
        }

        static void Quad(string name, byte[] rgba, int W, int H, Vector3 corner, Vector3 ex, Vector3 ey, MapLayerMesh like)
        {
            var tex = new Texture2D(W * 16, H * 16, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = $"snes_map_{mapId}_{name}" };
            tex.LoadRawTextureData(rgba);
            tex.Apply(false, true);
            textures.Add(tex);
            var src = like.meshRenderer;
            var mat = new Material(src.sharedMaterial) { name = $"snes_map_{name}", mainTexture = tex };
            materials.Add(mat);
            var go = new GameObject(name);
            go.layer = fieldLayer >= 0 ? fieldLayer : like.gameObject.layer;
            // the PR's tile shaders draw ours black (they want more than a texture: measured); Sprites/Default at the PR
            // layer's own queue keeps the PR's order around the characters
            int queue = src.sharedMaterial.renderQueue;
            var shader = Shader.Find(ShaderOverride ?? "Sprites/Default");
            if (shader != null) { mat.shader = shader; mat.mainTexture = tex; }
            mat.renderQueue = fieldLayer >= 0 ? (name == "low" ? LowQueue : HighQueue) : queue;
            go.transform.SetParent(root.transform, false);
            // vertices in world space (the root sits at the field's transform: placed in its local space)
            var z = src.transform.position.z;
            Vector3 P(float cx, float cy) { var w = corner + cx * ex + cy * ey; w.z = z; return root.transform.InverseTransformPoint(w); }
            var mesh = new Mesh { name = $"snes_map_{name}" };
            mesh.vertices = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(new[] { P(0, 0), P(W, 0), P(0, H), P(W, H) });
            // texture rows are top-down as drawn: the picture's top row is v = 0
            mesh.uv = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector2>(new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) });
            mesh.triangles = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>(new[] { 0, 1, 2, 2, 1, 3, 0, 2, 1, 2, 3, 1 });
            var white = new Color32(255, 255, 255, 255);
            mesh.colors32 = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32>(new[] { white, white, white, white });
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.sortingLayerID = src.sortingLayerID;
            mr.sortingOrder = src.sortingOrder;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        // bo snesmap: what's placed, and the PR's layers (the measurement this was built from)
        internal static string Describe()
        {
            var sb = new StringBuilder($"SNES maps: {Status}; ready {ready}; enabled {Enabled}; {placed}; overlay {(root != null ? (root.activeSelf ? "shown" : "hidden (PR shown)") : "none")}; anchor {Anchor}");
            try
            {
                var fc = FieldMaps.Controller;
                if (fc != null && fc.player != null)
                {
                    var p = fc.player.transform.position;
                    sb.Append($"; player world {p} cell {fc.ConvertWorldPositionToCellPosition(p)}; map id {MapScripts.MapId}");
                }
                var rd = Renderer();
                if (rd != null)
                {
                    sb.Append($"; native renderer grid {rd.mapWidth}x{rd.mapHeight}");
                    foreach (var m in rd.mainBGLayerMeshList)
                    {
                        if (m == null) continue;
                        var r = m.meshRenderer;
                        var d = m.LayerData;
                        var mat = r?.sharedMaterial;
                        sb.Append($" | {d?.LayerName}#{d?.Layer} z{d?.ZOrder} pos {m.transform.position} scale {m.transform.lossyScale} bounds {r?.bounds.min}-{r?.bounds.max} " +
                                  $"on {r?.enabled}/{r?.forceRenderingOff} q {mat?.renderQueue} sort {r?.sortingLayerID}/{r?.sortingOrder} layer {m.gameObject.layer} " +
                                  $"shader '{mat?.shader?.name}' tex {mat?.mainTexture?.name} {mat?.mainTexture?.width}x{mat?.mainTexture?.height}");
                    }
                }
                if (root != null)
                    foreach (var r in root.GetComponentsInChildren<MeshRenderer>())
                        sb.Append($" | ours {r.gameObject.name} bounds {r.bounds.min}-{r.bounds.max} q {r.sharedMaterial?.renderQueue}");
                var player = FieldMaps.Controller?.player;
                if (player != null)
                    foreach (var r in player.gameObject.GetComponentsInChildren<Renderer>(true))
                        sb.Append($" | player {r.gameObject.name} z {r.transform.position.z} q {r.sharedMaterial?.renderQueue} shader '{r.sharedMaterial?.shader?.name}' sort {r.sortingLayerID}/{r.sortingOrder} layer {r.gameObject.layer}");
                Cameras(out var tc, out var fc2);
                foreach (var c in new[] { tc, fc2 })
                    if (c != null) sb.Append($" | camera {c.name} pos {c.transform.position} mask {c.cullingMask:x} depth {c.depth} clear {c.clearFlags} ortho {c.orthographicSize}");
                sb.Append($" | our layer {fieldLayer}");
            }
            catch (Exception e) { sb.Append($"; error {e.Message}"); }
            return sb.ToString();
        }

        // bo snesmap pr|snes|anchor <f>|redo
        internal static string Harness(string[] a)
        {
            if (a.Length > 1 && a[1] == "pr") ShowPr = true;
            else if (a.Length > 1 && a[1] == "snes") ShowPr = false;
            else if (a.Length > 2 && a[1] == "anchor" && float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f)) { Anchor = f; Remove(null); tries = 0; }
            else if (a.Length > 1 && a[1] == "redo") { Remove(null); tries = 0; }
            else if (a.Length > 2 && a[1] == "preview") { previewUnreviewed = a[2] == "on"; Remove(null); tries = 0; }
            else if (a.Length > 1 && a[1] == "enable") { Enabled = true; tries = 0; }
            else if (a.Length > 1 && a[1] == "disable") { Enabled = false; Remove("disabled"); }
            else if (a.Length > 1 && a[1] == "mat") return Materials();
            else if (a.Length > 2 && a[1] == "cam") { UseFieldCamera = a[2] == "field"; Remove(null); tries = 0; return $"cameras: ours with {(UseFieldCamera ? "CameraFieldMain" : "CameraTileMap")}: placing again"; }
            else if (a.Length > 3 && a[1] == "queue" && int.TryParse(a[2], out var lq) && int.TryParse(a[3], out var hq)) { LowQueue = lq; HighQueue = hq; Remove(null); tries = 0; return $"queues {lq}/{hq}: placing again"; }
            else if (a.Length > 1 && a[1] == "shader") { ShaderOverride = a.Length > 2 ? string.Join(" ", a, 2, a.Length - 2) : null; Remove(null); tries = 0; return $"shader {ShaderOverride ?? "(the PR's)"}: placing again"; }
            if (root != null && a.Length > 1 && (a[1] == "pr" || a[1] == "snes")) { root.SetActive(!ShowPr); Hide(!ShowPr); }
            return Describe();
        }
    }
}
