using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using HarmonyLib;
using PrKit;

namespace BattleOptions
{
    // Graphics: game-specific art packs beside the plugin, served through ArtSwap.
    // Every game uses the bundled art only: no ROM is ever read (players never need one; since 0.4.45).
    // Switching refreshes sprites on the field. Newly loaded maps and battles use the selection.
    class SnesArt : Feature
    {
        const string PartyLayer = "battleoptions.snes.party", EnemyLayer = "battleoptions.snes.enemy";
        const string ExternalPartyLayer = "battleoptions.external.party", ExternalEnemyLayer = "battleoptions.external.enemy";
        internal static bool Offered;          // a matching art pack: the Config row shows
        internal static bool PartyOffered, EnemiesOffered;
        internal static bool BackgroundsOffered;
        internal static bool TilesOffered;
        static bool AdditionalArtOffered => shippedSprites;
        static bool bundled;                   // snes_art/art.json present at start (the zip's)
        internal static string Status = "not started";
        static string folder;
        static string shippedFolder;           // bundled_snes_ffN: a sprite pack shipped in the zip (FF IV)
        static bool shippedSprites;
        internal static string BattleArtFolder => folder;
        static Task<string> building;
        static bool partyApplied, enemyApplied, externalPartyApplied, externalEnemyApplied;
        static string skinApplied;
        internal static bool PartyShown => !GameFeatures.HasNesArt && (partyApplied || externalPartyApplied);   // SnesWalkCycle

        internal static string Dir => Path.Combine(Game.BepInExDir, "BattleOptions");

        // SNES Tiles: a repaint of the PR's own map textures (snes_repaint.bin) in FF IV, V and VI (0.5.70), and from
        // 0.5.71 the cell-by-cell redirection (SnesMaps, snes_tiles.bin) on top of it for the few cells where one
        // picture per slot cannot match the SNES (the hybrid: the user, 2026-12-19). The repaint goes first each frame:
        // the redirect starts its copy of a texture from the painted one.
        internal static bool TilesRepainted, TilesRedirected;
        static bool OfferTiles(string folder)
        {
            TilesRepainted = SnesRepaint.Offered(folder);
            TilesRedirected = SnesMaps.Offered(folder);
            return TilesRepainted || TilesRedirected;
        }
        static void InstallTiles(Harmony h)
        {
            if (TilesRepainted) SnesRepaint.Install(h);
            if (TilesRedirected) SnesMaps.Install(h);
        }
        static void UpdateTiles(bool on, string folder)
        {
            if (TilesRepainted) SnesRepaint.Update(on, folder);
            if (TilesRedirected) SnesMaps.Update(on, folder);
        }

        // A battle background pack drawn for the remaster's own layout (bg_pack/ beside the bundled SNES art: PNGs named
        // after the game's textures, and pack.json {"name": the choice's name, "credit": ..., "help": the row's help line,
        // optional}): the SNES Battle Backgrounds row's third choice. FF IV ships SNES Extended (the SNES backgrounds
        // widened by snes_bg_pack.py), FF V metalliguy's SNES Backgrounds.
        internal static bool PackOffered;
        internal static string PackName = "", PackCredit = "", PackHelp = "";
        internal static string PackFolder => folder == null ? null : Path.Combine(folder, "bg_pack");

        static void InspectPack()
        {
            try
            {
                var dir = PackFolder;
                if (dir == null || !Directory.Exists(dir) || Directory.GetFiles(dir, $"BG_FF{(int)Game.Current}_*.png").Length == 0) return;
                PackName = "Pack";
                var info = Path.Combine(dir, "pack.json");
                if (File.Exists(info))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(info));
                    if (doc.RootElement.TryGetProperty("name", out var name) && name.GetString() is string n && n.Length > 0) PackName = n;
                    if (doc.RootElement.TryGetProperty("credit", out var credit)) PackCredit = credit.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("help", out var help)) PackHelp = help.GetString() ?? "";
                }
                PackOffered = true;
                Kit.Info($"[snes art] background pack '{PackName}' ({PackCredit})");
            }
            catch (Exception e) { Kit.Warn($"[snes art] background pack: {e.Message}"); }
        }

        // Keep FF6's existing folder. The other games need their own
        // art packs: loading FF6's folder in them would silently replace their sprites with FF6 art.
        internal static string ArtFolder(PrGame game) => Path.Combine(Dir,
            game <= PrGame.FF3 ? $"nes_art_ff{(int)game}" : game == PrGame.FF6 ? "snes_art" : $"snes_art_ff{(int)game}");

        public override void Apply(Harmony h)
        {
            if (GameFeatures.HasNesArt)
            {
                folder = ArtFolder(Game.Current);
                (PartyOffered, EnemiesOffered, BackgroundsOffered, Status) = NesArtPack.Inspect(folder, Game.Current);
                // Tiles come with the mod: the tile table and its art, like the SNES games'.
                TilesOffered = OfferTiles(folder);
                Offered = PartyOffered || EnemiesOffered || BackgroundsOffered || TilesOffered;
                if (PartyOffered || EnemiesOffered)
                {
                    // (the map characters' atlases are followed live, as in the SNES games: the people
                    // already on a map change with the switch, not at the next map)
                    var mapAtlasPrefix = $"MO_FF{(int)Game.Current}_";
                    ArtSwap.Install(h, name => name.StartsWith(mapAtlasPrefix, StringComparison.OrdinalIgnoreCase));
                }
                if (EnemiesOffered) EnemyArtKeep.Install(h);
                if (TilesOffered) InstallTiles(h);
                if (BackgroundsOffered) SnesBattleBg.Install(h);
                Kit.Info($"[nes art] {Status}; tiles {(TilesOffered ? "offered" : "none")}");
                return;
            }
            try
            {
                Directory.CreateDirectory(Dir);
                folder = ArtFolder(Game.Current);
                bundled = File.Exists(Path.Combine(folder, "art.json"));
                shippedFolder = Path.Combine(Dir, $"bundled_snes_ff{(int)Game.Current}");
                shippedSprites = NativeSnesPacks.Offered(shippedFolder);
                // Remove old Battle Options Magicite mounts before Magicite scans them. The bundled
                // pack is served by ArtSwap, so switching Off can restore the game's assets live.
                NativeSnesPacks.UnmountLegacy();
            }
            catch (Exception e) { Kit.Warn($"[snes art] {e.Message}"); }
            if (!bundled && !AdditionalArtOffered) { Status = $"no SNES art in {folder}"; Kit.Info($"[snes art] {Status}: the SNES Graphics row is hidden"); return; }
            Offered = true;
            PartyOffered = EnemiesOffered = true;
            BackgroundsOffered = (Directory.Exists(folder) && Directory.GetFiles(folder, $"g_bg_ff{(int)Game.Current}_*.png").Length > 0);
            // Tiles come with the mod: the tile table and its art.
            TilesOffered = OfferTiles(folder);
            var fieldAtlasPrefix = $"MO_FF{(int)Game.Current}_";
            ArtSwap.Install(h, name => name.StartsWith(fieldAtlasPrefix, StringComparison.OrdinalIgnoreCase));
            EnemyArtKeep.Install(h);
#if FF4_BUILD || FF5_BUILD || FF6_BUILD
            SnesSkin.Install(h);
#endif
            if (TilesOffered) InstallTiles(h);
            if (BackgroundsOffered) SnesBattleBg.Install(h);
            InspectPack();
            if (PackOffered) BattleBackdropTextures.Install(h);
            Status = bundled ? "bundled art" : "external art";
            Kit.Info($"[snes art] {Status}; party {Settings.SnesParty.Value}, enemies {Settings.SnesEnemies.Value}, tiles {Settings.SnesTiles.Value}, backgrounds {Settings.BackgroundMode}");
            building = Task.Run(Build);
        }

        public override void Update()
        {
            if (!Offered) return;
            bool party = Settings.SnesParty.Value, enemies = Settings.SnesEnemies.Value;
            if (GameFeatures.HasNesArt)
            {
                UpdateSpriteLayers(PartyOffered && party, EnemiesOffered && enemies);
                if (TilesOffered) UpdateTiles(Settings.SnesTiles.Value, folder);
                if (BackgroundsOffered)
                {
                    SnesBattleBg.Mode = Settings.BackgroundMode;
                    SnesBattleBg.Update(folder);
                }
                ArtSwap.Tick();
                return;
            }
            bool tiles = TilesOffered && Settings.SnesTiles.Value;
            int backgroundMode = BackgroundsOffered ? Settings.BackgroundMode : Settings.BackgroundOff;
            bool backgrounds = backgroundMode != Settings.BackgroundOff;
            if (party || enemies || tiles || backgrounds)
            {
                if (building == null) { building = Task.Run(Build); return; }
                if (!building.IsCompleted) return;
                var err = building.Result;
                if (err != null)
                {
                    Status = err;
                    foreach (var setting in new[] { Settings.SnesParty, Settings.SnesEnemies, Settings.SnesTiles })
                        Settings.Set(setting, false);
                    Settings.Set(Settings.SnesBackgroundMode, Settings.BackgroundOff);
                    building = null;
                    return;
                }
            }
            if (party != partyApplied)
            {
                Kit.Info($"[snes art] party: {ArtSwap.SetLayer(PartyLayer, party ? folder : null, IncludeParty)}");
                partyApplied = party;
            }
            string partyRoot = PackRoot("party");
            bool externalParty = party && File.Exists(Path.Combine(ExternalSnesArt.Folder(partyRoot, "party"), "art.json"));
            if (externalParty != externalPartyApplied)
            {
                Kit.Info($"[snes art] imported party: {ArtSwap.SetLayer(ExternalPartyLayer,
                    externalParty ? ExternalSnesArt.Folder(partyRoot, "party") : null)}");
                externalPartyApplied = externalParty;
            }
#if FF4_BUILD || FF5_BUILD || FF6_BUILD
            // Status skin colours: skin.json lists the SNES palettes' colours both as our art draws them and as
            // SNES rips do (an imported pack, FF IV's bundled one), so it serves whichever party art is drawn.
            string skinFolder = party ? folder : null;
            if (skinFolder != skinApplied) { SnesSkin.Use(skinFolder); skinApplied = skinFolder; }
#endif
            bool monsters = false;
            if (enemies != enemyApplied)
            {
                Kit.Info($"[snes art] enemies: {ArtSwap.SetLayer(EnemyLayer, enemies ? folder : null, IncludeEnemy,
                    _ => false)}");
                enemyApplied = enemies;
                monsters = true;
            }
            string enemyRoot = PackRoot("enemies");
            bool externalEnemy = enemies && File.Exists(Path.Combine(ExternalSnesArt.Folder(enemyRoot, "enemies"), "art.json"));
            if (externalEnemy != externalEnemyApplied)
            {
                Kit.Info($"[snes art] imported enemies: {ArtSwap.SetLayer(ExternalEnemyLayer,
                    externalEnemy ? ExternalSnesArt.Folder(enemyRoot, "enemies") : null)}");
                externalEnemyApplied = externalEnemy;
                monsters = true;
            }
            if (monsters) EnemyArtKeep.Changed(enemies);
            EnemyArtKeep.Tick();
            if (TilesOffered)
                UpdateTiles(tiles, folder);
            // a background pack draws on the remaster's own layout: the SNES picture (and its framing) stays off
            bool pack = backgroundMode == Settings.BackgroundPack;
            if (PackOffered) BattleBackdropTextures.Use(pack ? PackFolder : null);
            SnesBattleBg.Mode = pack ? Settings.BackgroundOff : backgroundMode;
            SnesBattleBg.Update(folder);
            ArtSwap.Tick();   // what's on screen put right for a while after a switch
        }

        static void UpdateSpriteLayers(bool party, bool enemies)
        {
            string tag = GameFeatures.HasNesArt ? "[nes art]" : "[snes art]";
            if (party != partyApplied)
            {
                Kit.Info($"{tag} party: {ArtSwap.SetLayer(PartyLayer, party ? folder : null, IncludeParty)}");
                partyApplied = party;
            }
            if (enemies != enemyApplied)
            {
                Kit.Info($"{tag} enemies: {ArtSwap.SetLayer(EnemyLayer, enemies ? folder : null, IncludeEnemy,
                    _ => false)}");
                enemyApplied = enemies;
                EnemyArtKeep.Changed(enemies);
            }
            EnemyArtKeep.Tick();
        }

        internal static bool PartyAddress(string address) => address.Contains("/Chara/", StringComparison.OrdinalIgnoreCase);
        internal static bool EnemyAddress(string address) => address.Contains("/Battle/Monster/", StringComparison.OrdinalIgnoreCase) ||
            (GameFeatures.HasNesArt && address.Contains("/UI/Common/Library/Thumbnail/MT_", StringComparison.OrdinalIgnoreCase));
        static bool IncludeParty(string address) => PartyAddress(address);
        static bool IncludeEnemy(string address) => EnemyAddress(address);

        static string PackRoot(string category) => shippedFolder;

        // the bundled art is there: null or the error
        static string Build()
        {
            var error = BuildBuiltIn();
            if (error != null) return error;
            foreach (var category in new[] { "party", "enemies" })
                try { ExternalSnesArt.Prepare(PackRoot(category), category); }
                catch (Exception e) { Kit.Warn($"[snes art] imported {category}: {e.Message}"); }
            return null;
        }

        static string BuildBuiltIn()
        {
            if (!bundled && !AdditionalArtOffered) return $"the bundled SNES art is missing ({folder})";
            Status = bundled ? "bundled art" : "external art";
            return null;
        }

        // bo snes bodies: every sprite renderer drawing one of our textures (named after its PNG) or a battle character:
        // its material's shader, colours and floats (why one draws tinted)
        internal static string DescribeBodies()
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (var r in UnityEngine.Object.FindObjectsOfType<UnityEngine.Renderer>())
            {
                var m = r?.sharedMaterial;
                if (m == null) continue;
                string tex = null;
                try { tex = m.mainTexture?.name; } catch (Exception) { }
                try { var spr = r.TryCast<UnityEngine.SpriteRenderer>()?.sprite; if (spr != null) tex = $"{spr.name}/{spr.texture?.name}"; } catch (Exception) { }
                var go = r.gameObject.name ?? "";
                if (go == "BattleOptionsGlow") continue; // duplicate overlays are not character bodies
                bool ours = tex != null && tex.IndexOf(".png", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!ours && go.IndexOf("chara", StringComparison.OrdinalIgnoreCase) < 0 && go.IndexOf("player", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var sb = new System.Text.StringBuilder($"{go} tex {tex} shader '{m.shader?.name}' kw [{string.Join(",", m.shaderKeywords)}]");
                var sh = m.shader;
                int n = sh != null ? sh.GetPropertyCount() : 0;
                for (int i = 0; i < n; i++)
                {
                    string pn = sh.GetPropertyName(i);
                    var t = sh.GetPropertyType(i);
                    if (t == UnityEngine.Rendering.ShaderPropertyType.Color) sb.Append($" {pn}={m.GetColor(pn)}");
                    else if (t == UnityEngine.Rendering.ShaderPropertyType.Float || t == UnityEngine.Rendering.ShaderPropertyType.Range) sb.Append($" {pn}={m.GetFloat(pn)}");
                    else if (t == UnityEngine.Rendering.ShaderPropertyType.Texture) sb.Append($" {pn}={m.GetTexture(pn)?.name}");
                }
                parts.Add(sb.ToString());
                if (parts.Count >= 8) break;
            }
            return parts.Count == 0 ? "no character renderers" : string.Join(" | ", parts);
        }

        // bo snes cover: how field bodies and the layers over them are drawn (sorting, masks, shader, sprite rect and
        // pivot): what makes a covering tile hide a body
        internal static string DescribeCover()
        {
            var parts = new System.Collections.Generic.List<string>();
            int bodies = 0, layers = 0;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<UnityEngine.Renderer>())
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                var go = r.gameObject.name ?? "";
                var path = go;
                for (var t = r.transform.parent; t != null && path.Length < 160; t = t.parent) path = t.name + "/" + path;
                string type = r.GetIl2CppType().Name;
                var sr = r.TryCast<UnityEngine.SpriteRenderer>();
                var m = r.sharedMaterial;
                var sb = new System.Text.StringBuilder();
                if (sr != null && sr.sprite != null)
                {
                    var spr = sr.sprite;
                    bool body = path.IndexOf("chara", StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf("player", StringComparison.OrdinalIgnoreCase) >= 0
                                || path.IndexOf("entity", StringComparison.OrdinalIgnoreCase) >= 0 || (spr.texture?.name ?? "").EndsWith(".png", StringComparison.OrdinalIgnoreCase);
                    if (!body || bodies >= 12 || path.IndexOf("Shadow", StringComparison.Ordinal) >= 0 || path.IndexOf("Minimap", StringComparison.Ordinal) >= 0) continue;
                    bodies++;
                    var uv = spr.uv;
                    float v0 = 9, v1 = -9;
                    foreach (var q in uv) { v0 = Math.Min(v0, q.y); v1 = Math.Max(v1, q.y); }
                    string block = "";
                    try
                    {
                        var mpb = new UnityEngine.MaterialPropertyBlock();
                        r.GetPropertyBlock(mpb);
                        if (!mpb.isEmpty) block = $" MPB minV {mpb.GetFloat("_MinV")} maxV {mpb.GetFloat("_MaxV")}";
                    }
                    catch (Exception e) { block = " MPB? " + e.Message; }
                    sb.Append($"BODY {path} spr {spr.name} packed {spr.packed} texRect {spr.textureRect} uvV {v0:0.####}..{v1:0.####}{block} mat#{r.sharedMaterial?.GetInstanceID()} rect {spr.rect} pivot {spr.pivot} ppu {spr.pixelsPerUnit} tex {spr.texture?.name} {spr.texture?.width}x{spr.texture?.height}" +
                              $" bounds {spr.bounds} mask {sr.maskInteraction} sortPoint {sr.spriteSortPoint} draw {sr.drawMode} size {sr.size} flip {sr.flipX},{sr.flipY} color {sr.color}");
                }
                else if (type.IndexOf("Tilemap", StringComparison.Ordinal) >= 0 || type.IndexOf("Mask", StringComparison.Ordinal) >= 0 || go.IndexOf("Upper", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (layers >= 14) continue;
                    layers++;
                    sb.Append($"LAYER {type} {path}");
                }
                else continue;
                var p = r.transform.position;
                sb.Append($" pos ({p.x:0.##},{p.y:0.##},{p.z:0.###}) rot {r.transform.eulerAngles} scale {r.transform.lossyScale} layer {r.sortingLayerName}/{r.sortingLayerID} order {r.sortingOrder}" +
                          $" rq {(m != null ? m.renderQueue : -1)} shader '{m?.shader?.name}' kw [{(m != null ? string.Join(",", m.shaderKeywords) : "")}] mats {r.sharedMaterials?.Length}");
                var sh = m?.shader;
                int n = sh != null ? sh.GetPropertyCount() : 0;
                for (int i = 0; i < n; i++)
                {
                    string pn = sh.GetPropertyName(i);
                    var t = sh.GetPropertyType(i);
                    if (t == UnityEngine.Rendering.ShaderPropertyType.Float || t == UnityEngine.Rendering.ShaderPropertyType.Range) sb.Append($" {pn}={m.GetFloat(pn)}");
                    else if (t == UnityEngine.Rendering.ShaderPropertyType.Texture) sb.Append($" {pn}={m.GetTexture(pn)?.name}");
                    else if (t == UnityEngine.Rendering.ShaderPropertyType.Vector) sb.Append($" {pn}={m.GetVector(pn)}");
                }
                parts.Add(sb.ToString());
            }
            var cam = UnityEngine.Camera.main;
            if (cam != null) parts.Add($"CAMERA {cam.name} ortho {cam.orthographic} size {cam.orthographicSize} pos {cam.transform.position} rot {cam.transform.eulerAngles} sort {cam.transparencySortMode} axis {cam.transparencySortAxis} depthMode {cam.depthTextureMode}");
            return parts.Count == 0 ? "nothing drawn" : string.Join("\n", parts);
        }

        internal static string Describe() =>
            $"{GameFeatures.ArtSystem} Graphics: party {Settings.SnesParty?.Value}, enemies {Settings.SnesEnemies?.Value}, tiles {Settings.SnesTiles?.Value}, backgrounds {Settings.BackgroundMode}, offered {Offered}, layer {(partyApplied || enemyApplied ? "applied" : "off")}, {Status}; " +
            $"ArtSwap {ArtSwap.Count} entries, served {ArtSwap.Served} sprites / {ArtSwap.AtlasServed} atlas frames, field rows set {ArtSwap.RowsSet}; {EnemyArtKeep.Describe()}; " +
            $"additional packs {AdditionalArtOffered}, imported party {externalPartyApplied}, enemies {externalEnemyApplied}; " +
            (PackOffered ? BattleBackdropTextures.Describe() : "no background pack");
    }
}
