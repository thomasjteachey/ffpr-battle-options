using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using HarmonyLib;
using PrKit;

namespace BattleOptions
{
    // Graphics: game-specific art packs beside the plugin, served through ArtSwap.
    // FF6 retains its optional ROM rebuild. FF4/5 use bundled art only.
    // Switching refreshes sprites on the field. Newly loaded maps and battles use the selection.
    class SnesArt : Feature
    {
        const string PartyLayer = "battleoptions.snes.party", EnemyLayer = "battleoptions.snes.enemy";
        const string ExternalPartyLayer = "battleoptions.external.party", ExternalEnemyLayer = "battleoptions.external.enemy";
        const int Format = 9;                  // rebuild ROM caches for Sabin's and Mog's third down stride
        internal static bool Offered;          // a matching art pack, or an FF6 ROM: the Config row shows
        internal static bool PartyOffered, EnemiesOffered;
        internal static bool BackgroundsOffered;
        internal static bool TilesOffered;
        static bool AdditionalArtOffered => externalSprites || externalWorlds || ExternalTileBundles.Present;
        static bool bundled;                   // snes_art/art.json present at start (the zip's)
        internal static string RomPath, Status = "not started";
        static string folder;
        static string externalFolder, shippedFolder, externalWorldFolder;
        static bool externalSprites, externalWorlds;
        internal static string BattleArtFolder => folder;
        static Task<string> building;
        static bool partyApplied, enemyApplied, externalPartyApplied, externalEnemyApplied;

        internal static string Dir => Path.Combine(Game.BepInExDir, "BattleOptions");

        // Keep FF6's existing folder and optional ROM behavior. The other games need their own
        // art packs: loading FF6's folder in them would silently replace their sprites with FF6 art.
        internal static string ArtFolder(PrGame game) => Path.Combine(Dir,
            game <= PrGame.FF3 ? $"nes_art_ff{(int)game}" : game == PrGame.FF6 ? "snes_art" : $"snes_art_ff{(int)game}");

        public override void Apply(Harmony h)
        {
            if (GameFeatures.HasNesArt)
            {
                folder = ArtFolder(Game.Current);
                (PartyOffered, EnemiesOffered, BackgroundsOffered, Status) = NesArtPack.Inspect(folder, Game.Current);
                Offered = PartyOffered || EnemiesOffered || BackgroundsOffered;
                if (PartyOffered || EnemiesOffered) ArtSwap.Install(h);
                if (BackgroundsOffered) SnesBattleBg.Install(h);
                Kit.Info($"[nes art] {Status}");
                return;
            }
            try
            {
                Directory.CreateDirectory(Dir);
                folder = ArtFolder(Game.Current);
                bundled = File.Exists(Path.Combine(folder, "art.json"));
                externalFolder = Path.Combine(Dir, $"external_snes_ff{(int)Game.Current}");
                shippedFolder = Path.Combine(Dir, $"bundled_snes_ff{(int)Game.Current}");
                externalWorldFolder = Path.Combine(externalFolder, "world_tiles");
                externalSprites = NativeSnesPacks.Offered(externalFolder) || NativeSnesPacks.Offered(shippedFolder);
                externalWorlds = Directory.Exists(externalWorldFolder) &&
                    Directory.GetFiles(externalWorldFolder, "*.png").Length > 0;
                ExternalTileBundles.Install(h, externalFolder, Settings.SnesTiles.Value);
                // Remove old Battle Options Magicite mounts before Magicite scans them. The imported
                // files are served by ArtSwap now, so switching Off can restore the game's assets live.
                NativeSnesPacks.UnmountLegacy();
                RomPath = Game.Is(PrGame.FF6) ? FindRom() : null;
            }
            catch (Exception e) { Kit.Warn($"[snes art] {e.Message}"); }
            if (RomPath == null && !bundled && !AdditionalArtOffered) { Status = $"no SNES art in {folder}"; Kit.Info($"[snes art] {Status}: the SNES Graphics row is hidden"); return; }
            Offered = true;
            PartyOffered = EnemiesOffered = true;
            BackgroundsOffered = RomPath != null || (Directory.Exists(folder) && Directory.GetFiles(folder, $"g_bg_ff{(int)Game.Current}_*.png").Length > 0);
            TilesOffered = externalWorlds || ExternalTileBundles.Present || File.Exists(Path.Combine(folder, SnesMaps.PackName));
            var fieldAtlasPrefix = $"MO_FF{(int)Game.Current}_";
            ArtSwap.Install(h, name => name.StartsWith(fieldAtlasPrefix, StringComparison.OrdinalIgnoreCase));
            if (TilesOffered) SnesMaps.Install(h);
            if (BackgroundsOffered) SnesBattleBg.Install(h);
            Status = RomPath != null ? $"ROM {Path.GetFileName(RomPath)}" : bundled ? "bundled art" : "external art";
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
            if (enemies != enemyApplied)
            {
                Kit.Info($"[snes art] enemies: {ArtSwap.SetLayer(EnemyLayer, enemies ? folder : null, IncludeEnemy,
                    _ => false)}");
                enemyApplied = enemies;
            }
            string enemyRoot = PackRoot("enemies");
            bool externalEnemy = enemies && File.Exists(Path.Combine(ExternalSnesArt.Folder(enemyRoot, "enemies"), "art.json"));
            if (externalEnemy != externalEnemyApplied)
            {
                Kit.Info($"[snes art] imported enemies: {ArtSwap.SetLayer(ExternalEnemyLayer,
                    externalEnemy ? ExternalSnesArt.Folder(enemyRoot, "enemies") : null)}");
                externalEnemyApplied = externalEnemy;
            }
            if (TilesOffered)
                SnesMaps.Update(tiles && !ExternalTileBundles.Present, folder,
                    externalWorlds ? externalWorldFolder : null, externalWorlds);
            SnesBattleBg.Mode = backgroundMode;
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
            }
        }

        internal static bool PartyAddress(string address) => address.Contains("/Chara/", StringComparison.OrdinalIgnoreCase);
        internal static bool EnemyAddress(string address) => address.Contains("/Battle/Monster/", StringComparison.OrdinalIgnoreCase) ||
            (GameFeatures.HasNesArt && address.Contains("/UI/Common/Library/Thumbnail/MT_", StringComparison.OrdinalIgnoreCase));
        static bool IncludeParty(string address) => PartyAddress(address);
        static bool IncludeEnemy(string address) => EnemyAddress(address);

        static string PackRoot(string category) =>
            File.Exists(Path.Combine(externalFolder, category + "-magicite", ".battle-options-external"))
                ? externalFolder : shippedFolder;

        // the folder's art, drawn again unless its stamp says it was drawn from this ROM with this map: null or the error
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
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                if (RomPath == null)
                {
                    if (!bundled && !AdditionalArtOffered) return $"the bundled SNES art is missing ({folder})";
                    Status = bundled ? "bundled art" : "external art";
                    return null;
                }
                string json;
                using (var s = typeof(SnesArt).Assembly.GetManifestResourceStream("snes_art.json"))
                using (var r = new StreamReader(s)) json = r.ReadToEnd();
                using var doc = JsonDocument.Parse(json);
                var info = new FileInfo(RomPath);
                var stamp = $"{Format} {doc.RootElement.GetProperty("fingerprint").GetString()} {info.Length} {info.LastWriteTimeUtc.Ticks}";
                var stampFile = Path.Combine(folder, "stamp.txt");
                if (File.Exists(stampFile) && File.Exists(Path.Combine(folder, "art.json")) && File.ReadAllText(stampFile) == stamp)
                {
                    Status = $"ROM {info.Name}: art drawn before";
                    return null;
                }
                var rom = SnesArtBuild.Unheadered(File.ReadAllBytes(RomPath));   // (read twice the first time: once for the maps)
                var res = SnesArtBuild.Build(rom, doc.RootElement, folder);
                File.WriteAllText(stampFile, stamp);
                Status = $"ROM {info.Name}: drew {res.Battle} battle frames, {res.Field} field frames, {res.Faces} portraits, {res.Monsters} monsters ({res.Pngs} PNGs) in {clock.ElapsedMilliseconds} ms";
                Kit.Info($"[snes art] {Status}");
                return null;
            }
            catch (Exception e)
            {
                Kit.Warn($"[snes art] {e.Message}");
                return $"can't draw the SNES art: {e.Message}";
            }
        }

        static string FindRom()
        {
            foreach (var pattern in new[] { "*.sfc", "*.smc" })
                foreach (var f in Directory.GetFiles(Dir, pattern))
                {
                    try
                    {
                        if (new FileInfo(f).Length > 8 << 20) continue;
                        if (SnesArtBuild.LooksLikeFf6(SnesArtBuild.Unheadered(File.ReadAllBytes(f)))) return f;
                    }
                    catch (Exception) { }
                }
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

        internal static string Describe() =>
            $"{GameFeatures.ArtSystem} Graphics: party {Settings.SnesParty?.Value}, enemies {Settings.SnesEnemies?.Value}, tiles {Settings.SnesTiles?.Value}, backgrounds {Settings.BackgroundMode}, offered {Offered}, layer {(partyApplied || enemyApplied ? "applied" : "off")}, {Status}; " +
            $"ArtSwap {ArtSwap.Count} entries, served {ArtSwap.Served} sprites / {ArtSwap.AtlasServed} atlas frames; " +
            $"additional packs {AdditionalArtOffered}, imported party {externalPartyApplied}, enemies {externalEnemyApplied}";
    }
}
