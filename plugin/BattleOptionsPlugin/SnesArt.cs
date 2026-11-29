using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using HarmonyLib;
using PrKit;

namespace BattleOptions
{
    // SNES Graphics (Config row, FINAL FANTASY VI only): the original SNES art in place of the Pixel Remaster's:
    // the cast's and townsfolk's field and battle sprites, portraits and monsters (tiles, battle backgrounds, effects
    // and menus are not done yet). The art can't ship (it's the ROM's): it is drawn from the player's own Final Fantasy III
    // (USA) SNES ROM, put in BepInEx/BattleOptions (any *.sfc / *.smc; 1.0 or 1.1, header or not), into
    // BepInEx/BattleOptions/snes_art the first time it's turned on (about a second, in the background; drawn again
    // when the ROM or the mod's map changes) and served through the kit's ArtSwap as a layer of its own, switched
    // on and off live: what's on screen changes at the next map or battle. No ROM, no row. See SnesArtBuild.cs.
    class SnesArt : Feature
    {
        const string Layer = "battleoptions.snes";
        const int Format = 2;                  // art.json's layout (2: preloaded sprites): a new one draws the folder again
        internal static bool Offered;          // FF6 with an FF6 ROM in the folder: the Config row shows
        internal static string RomPath, Status = "not started";
        static string folder;
        static Task<string> building;
        static bool applied;

        internal static string Dir => Path.Combine(Game.BepInExDir, "BattleOptions");

        public override void Apply(Harmony h)
        {
            if (!Game.Is(PrGame.FF6)) { Status = "not FF6"; return; }
            try
            {
                Directory.CreateDirectory(Dir);
                var note = Path.Combine(Dir, "PUT YOUR FF6 SNES ROM HERE.txt");
                if (!File.Exists(note))
                    File.WriteAllText(note, "Battle Options' SNES Graphics (Config menu) draws the original SNES sprites from your own copy of the\r\n" +
                        "Final Fantasy III (USA) SNES ROM (1.0 or 1.1). Put the .sfc or .smc file in this folder and restart the game.\r\n" +
                        "Nothing from the ROM leaves this folder: the art is drawn into snes_art here.\r\n");
                RomPath = FindRom();
            }
            catch (Exception e) { Kit.Warn($"[snes art] {e.Message}"); }
            if (RomPath == null) { Status = $"no FF6 SNES ROM in {Dir}"; Kit.Info($"[snes art] {Status}: the SNES Graphics row is hidden"); return; }
            Offered = true;
            folder = Path.Combine(Dir, "snes_art");
            ArtSwap.Install(h);
            Settings.SnesArt.SettingChanged += (_, __) => Kit.Info($"[snes art] {(Settings.SnesArt.Value ? "on" : "off")}");
            Status = $"ROM {Path.GetFileName(RomPath)}";
            Kit.Info($"[snes art] {Status}; {(Settings.SnesArt.Value ? "on" : "off")}");
        }

        public override void Update()
        {
            if (!Offered) return;
            bool want = Settings.SnesArt.Value;
            if (want && !applied)
            {
                if (building == null) { building = Task.Run(Build); return; }
                if (!building.IsCompleted) return;
                var err = building.Result;
                if (err != null) { Status = err; Settings.Set(Settings.SnesArt, false); building = null; return; }
                Kit.Info($"[snes art] {ArtSwap.SetLayer(Layer, folder)}");
                applied = true;
            }
            else if (!want && applied)
            {
                Kit.Info($"[snes art] {ArtSwap.SetLayer(Layer, null)}");
                applied = false;
            }
        }

        // the folder's art, drawn again unless its stamp says it was drawn from this ROM with this map: null or the error
        static string Build()
        {
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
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
                var rom = SnesArtBuild.Unheadered(File.ReadAllBytes(RomPath));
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
            $"SNES Graphics: {(Settings.SnesArt?.Value == true ? "on" : "off")}, offered {Offered}, layer {(applied ? "applied" : "off")}, {Status}; " +
            $"ArtSwap {ArtSwap.Count} entries, served {ArtSwap.Served} sprites / {ArtSwap.AtlasServed} atlas frames";
    }
}
