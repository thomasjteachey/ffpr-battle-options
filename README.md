# Extra Options for the FINAL FANTASY Pixel Remaster

Battle and interface settings in the game's own **Config** menu for the FINAL FANTASY Pixel
Remasters on Steam. The available options depend on the game. Extra Options installs beside the
unmodded game or other mods and changes no game data.

Extra Options was called **Battle Options** before 0.4.36. Its files keep their old names
(`BepInEx/plugins/BattleOptions`, `prmod.battleoptions.cfg`), so updating over an older install
keeps your settings.

| Setting | Choices | What it does |
|---|---|---|
| **Battle Mode** | Wait / Active / **Pause** | Pause is Wait, and all of the battle's time also stops while you choose a command and while an action plays out: every ATB gauge (your party's and the enemies'), every chosen action's cast time and every status timer (Regen, Poison, Stop, Doom...). |
| **Cast Bars** | Off / On | While a character waits between a chosen command and its action (a spell's cast, an attack's wind-up, Jump's time in the air), their ATB gauge shows the wait left, draining. |
| **Enemy ATB** | Off / On | Each enemy's ATB gauge is shown under it, behind the battle menus. A defeated enemy's gauge stays until its death animation starts; one that escapes loses it at once. In FINAL FANTASY VI the fill turns red under Stop, yellow under Slow and green under Haste. |
| **Enemy HP** | Off / On | Each enemy's current HP, in red, under its sprite and above the ATB gauge when one is shown. A defeated enemy's number stays until its death animation starts. |
| **Enemy MP** | Off / On | Each enemy's current MP in light blue, on the same line after its HP (or alone with Enemy HP off). Enemies with no MP at all show none. |
| **Enemy Status** | Off / On | While the target cursor is on an enemy, a panel at the top right shows the status effects on it now (Poison, Slow, Protect...), updated as they change. |
| **Enemy Weaknesses** | Off / On | In the same panel: the elements it is weak to, resists, absorbs and is immune to, and the statuses that can't affect it, read live from the game (a mod's own data, and changes in battle such as Tools' "now weak against fire"). |
| **Enemy Steal/Drop** | Off / On | In the same panel: what the enemy can be stolen (the rare steal marked) and what it drops, from the active mod's own tables; after a successful steal, nothing left. |
| **Free EL Respec** | Off / On | Brave New World only (the row shows only with it installed): on the esper screen's EL row ("Unspent EL"), press Shortcut (Q on a keyboard; the button that opens the magicite list) twice to refund every EL that character has spent, for free, and spend them again. EP, EL and banked SP stay; current HP/MP drop to the new maximums if needed. |
| **SNES Party Sprites** | Off / On | Original SNES party battle and field sprites, plus portraits where available. |
| **SNES Enemy Sprites** | Off / On | Original SNES enemy sprites where available. |
| **SNES Tiles** | Off / On | The original tiles on the field maps and world maps of FF IV, V and VI, with the art bundled: no ROM needed ([see below](#snes-tiles)). |
| **SNES Battle Backgrounds** | Off / On | On draws the full SNES background as supplied. Battle participants move closer together. Scripted scenes without a faithful static match keep the Pixel Remaster art. |
| **NES Graphics** | Off / On | FF I, II and III offer separate switches for party sprites, enemy sprites, and battle backgrounds when the installed pack covers them. |
| **Interface Style** | Default / FF4 SNES / FF5 SNES / FF6 SNES | Changes the battle HUD and every field menu: roster, Items, Magic, Equip, Status, Save and Configuration, laid out and opened as that SNES game does. Any style works in any of the three games. [Create an interface pack](plugin/BattleOptionsPlugin/Interfaces/README.md). |
| **Font Style** | The game's own choices / fonts from the NES, SNES, GBA and DS releases | Adds the bundled faces to the game's existing Font Style setting. Every choice, the game's own included, applies at once with no "Apply changes" prompt. [Font credits and licenses](plugin/BattleOptionsPlugin/Fonts/README.md). |

SNES options automatically use available packs for their categories. Turning a sprite option Off restores Pixel Remaster sprites during play. FFIV includes Yoshitsune's party sprite pack.
In FF VI the SNES draws both steps of a walk up or down with the same feet, which limps at the Pixel
Remaster's pace; the SNES party and townsfolk sprites step with alternating legs instead (the second step
is the first one mirrored below the head). Flying dragons keep the SNES's own wing beats.

**Smooth walking** (a fix, always on, no Config row): the Pixel Remasters move the party a little more
than a pixel a frame, so every few frames a step jumps two pixels and walking stutters. With the mod every
field frame moves a whole number of pixels: walking 1 px a frame (the SNES's speed, about 10% slower than
the unmodded PR), dashing 2, ships and the chocobo evenly too; the time left at the end of a tile carries
into the next; on 60/120 Hz screens the game waits for the refresh (still 60 fps). Scripted moves keep
their timing.

The Enemy HP, MP, Status, Weaknesses, Steal/Drop, SNES options and Free EL Respec settings start off.
The choices are kept in `BepInEx/config/prmod.battleoptions.cfg`. With Pause enabled, the game
saves its own battle mode as Wait, so removing the mod leaves the game on Wait.

The FF IV, V and VI archives include `BepInEx/BattleOptions/snes_art*/source_map.json`, which
records where each replacement sprite, portrait, monster or battle background comes
from. Unmatched assets use Pixel Remaster art.
The same manifests are in this repository's `visual_sources/` folder.

### SNES Tiles

SNES Tiles needs no ROM: the tile art comes with the mod. A table (`snes_tiles.bin`) says which SNES
tile each cell of each Pixel Remaster field map and world map shows, and `snes_tiles_art.bin` beside
it holds those tiles with their palettes and their animation, drawn once from the SNES games. The
game keeps its room layouts, tile layers and scripted tiles (doors, chests).

- The tiles are those of the US FF VI (Final Fantasy III) and of the Japanese FF IV and FF V.
  Versions 0.4.40 to 0.4.42 read them from a ROM you put in `BepInEx/BattleOptions/`. Since 0.4.45
  Extra Options never reads a ROM, for any option: a ROM file (and the old "PUT YOUR FF6 SNES ROM
  HERE.txt" note) left in `BepInEx/BattleOptions/` can be deleted.
- A room keeps the Pixel Remaster's tiles where its SNES counterpart is not known for sure, and so does
  a map another mod has changed.
- Where the SNES drew part of a room as a backdrop that scrolls by itself and the Pixel Remaster drew
  it as tiles (the wall of the tower FF VI opens on), the Pixel Remaster's pixels stay behind the SNES
  tiles, so nothing shows through.
- FF VI's tiles are checked against the SNES game running in an emulator (0.4.48): what it loads into
  video memory and the colours it shows, for every map. A room the SNES recolours and the Pixel
  Remaster painted that way (the grey rooms of the ending, the sepia mine of Cyan's dream) is in the
  SNES's colours for it, and what lies past where the SNES stops its camera keeps the Pixel
  Remaster's tiles.
- World maps are the SNES ones tile for tile. Land that an event changes (FF VI's Floating Continent,
  FF IV's Damcyan) is in SNES tiles before and after. In FF V, a spot that an event turns to open
  water shows the Pixel Remaster's own water afterwards. The sea is drawn still.
- The Pixel Remaster's wider screen shows parts of a room the SNES screen never reached, where the
  SNES map often holds filler. Those cells get the tile's usual SNES picture, or keep the Pixel
  Remaster's tile; so does a backdrop the SNES scrolled by itself (Zozo's skyline).
- Torches and water: the SNES tile's own flame and water are shown, and the Pixel Remaster's flame
  objects and water highlights on those tiles are hidden while the option is on.

## Install

1. BepInEx 6 for Unity IL2CPP games, x64, in the game folder (a bleeding-edge build from
   builds.bepinex.dev; made with 6.0.0-be.697). Start the game once so BepInEx sets itself up.
2. Use the build for the game you're installing into. Put its `BattleOptions` folder (with
   `BattleOptions.PR.dll`) in `BepInEx/plugins`.

Steam Deck / Linux (Proton): BepInEx only starts with this in the game's Steam launch options:

    WINEDLLOVERRIDES="winhttp=n,b" %command%

Remove it by deleting `BepInEx/plugins/BattleOptions`.

### NES graphics packs for FF I, II and III

The GitHub release includes a separate plugin ZIP for each of FF I–III and the local art
converter under `ExtraOptions-Tools/`. Download your game's source archive from its original
Nexus page to build and install a graphics pack.

Use `tools/bo_import_nes.py` to convert a local download into a Extra Options ZIP. Extract the
result into the matching game's folder, alongside the game executable. The `--plugin` option
adds the Extra Options DLL built for that game. Otherwise, install the matching Extra Options
build separately. The converter reads the graphics from the archive and installs no Unity bundles.

| Game | Source archive | Converted artwork |
| --- | --- | --- |
| FF I | [FFI Pixel DEmaster](https://www.nexusmods.com/finalfantasypixelremaster/mods/36) | Party battle and field sprites, enemies, and battle backgrounds |
| FF II | [Classic Appearance Mod](https://www.nexusmods.com/finalfantasy2pixelremaster/mods/1) | Famicom-style party battle and field sprites and portraits from the main FFII variant |
| FF III | [FFIII Pixel Demaster](https://www.nexusmods.com/finalfantasy3pixelremaster/mods/65) | Party battle and field character sprites, enemies, bestiary thumbnails, and battle backgrounds |

    python -m pip install UnityPy
    python tools/bo_import_nes.py ff1 "path/to/FFI Pixel DEmaster.zip" Extra-Options-NES-ff1.zip

For FF III, Steam autodetection supplies the list of existing field sprite groups. Pass
`--game-dir` if the converter cannot find the install. The source's map tilesets, added NPC
groups, and optional interface art are available from the original mod.

Inside `BepInEx/BattleOptions/`, put your pack's `art.json` and PNGs in `nes_art_ff1` for FF I,
`nes_art_ff2` for FF II, or `nes_art_ff3` for FF III. The manifest's top level has a matching
`"game"` value such as `"ff1"` and can include `"sprites"` keyed by game asset address and
`"atlases"` keyed by atlas name, then frame name. Each replacement names a pack-relative
`"png"` and a top-down pixel rectangle `"rect": [x, y, width, height]`. Its optional
`"pivot": [x, y]` uses normalized Unity coordinates from the bottom left.

Addresses containing `/Chara/` and named atlas frames count toward party art. Monster addresses
and bestiary thumbnails count toward enemy art. Name battle backgrounds after their game sprite,
such as `g_bg_ff1_02.png`, and place them beside `art.json`. Restart to see the Config switches
for the categories the pack supplies. The game uses its own art for any missing replacement.

## Compatibility

- **FINAL FANTASY I, II and III PR** use turn based battles. Their game profiles omit Battle Mode,
  Cast Bars, Enemy ATB, and the SNES graphics controls. The NES graphics switches appear with
  a matching art pack. The SNES Interface Style presets and bundled Font Style choices are available as
  optional presentation choices, independent of sprite packs. Shared enemy HP, MP, and status
  settings depend on the game. Use a build for the specific title.
- **FINAL FANTASY VI PR**: checked headless with Worlds Collide installed (the rows in the in-game
  Config's battle page; Pause holding gauges while turns are up; a Fight's wait drained on
  the cast bar; saves untouched). Pause and the cast bars apply after Worlds Collide's SNES ATB rates
  and command waits; Worlds Collide 0.6.4's status clock waits with Pause. With Brave New World,
  Battle Mode offers Wait/Pause (BNW has no Active mode), and its Wait Gauge follows the Cast Bars setting.
- **FINAL FANTASY IV PR**: tested in the in-game Config and battle. Pause, Cast Bars and Enemy ATB
  load; enemy gauges track live ATB and disappear with the enemy. FF IV's cast bars measure the
  game's own countdown, since it has no separate wait-time table.
- **FINAL FANTASY V PR**: tested in the in-game Config and battle. Pause held enemy ATB, cast time
  and status timers while a command was open, and Enemy ATB tracked the enemy and disappeared with
  it. FF V intentionally has no Cast Bars row because its commands act immediately.

## Build

    cd plugin/BattleOptionsPlugin
    dotnet build -c Release -p:PrGame=ff1 -p:GameDir="<the game's folder>"

Set `PrGame` to `ff1`, `ff2`, `ff3`, `ff4`, `ff5`, or `ff6`, and point `GameDir` at that game's
installation. The selected folder needs the game's own generated BepInEx interop assemblies in
`BepInEx/interop`. Start that game's BepInEx installation once to create them. The plugin builds
against those assemblies and compiles in the shared code from `plugin/PrKit`.

## How it works

- `ConfigMenu.cs`: the Config menu's rows are `ConfigCommandController`s whose `ConfigCommandsData`
  names their setting. Battle Mode gets a third choice; Cast Bars and Enemy ATB are copies of an
  On/Off row with setting types of their own, handled by hooks on the game's row set-up, Left/Right
  and help-line methods.
- `PauseAtb.cs`: time is held while the game's queue of characters waiting for a command
  (`BattleProgressATB.battleATBOrderUiStack`) isn't empty or an action is being prepared, played or
  finished (`BattleActExection.GetStatingAct()`): every gauge increase (`ATBCalc`) is zero, the cast
  countdown (`UpdateChantTime`) and the status timers (`BattleConditionController.Update`, the part
  of the ATB update the game's own Wait skips in its menus) are skipped. A mod with a battle clock
  of its own can wait too: the held frame is in AppDomain data `pr.battle.timeHeldFrame` (Worlds
  Collide's SNES status clock reads it).
- `CastBars.cs`: the wait left on the character's chant (`BattleProgressATB.chantingInfo`) drawn on
  their ATB gauge (`BattlePlayerInfomationController.UpdateATB`).
- `EnemyAtb.cs`: each enemy's gauge (`gaugeStatusDictionary`) under its sprite, projected by the
  camera that draws it. The gauges are images in the battle UI's own canvas, just before the battle
  menus (`BattleUIManager.keyMenuParent`), so every menu window covers them. A defeated enemy keeps
  its gauge until its animator enters `DownStart` (the death animation).

No game files are in this repository.
