# External SNES graphics for Battle Options

Use the **External SNES Packs** switch in Config to prefer imported graphics. The **SNES Party Sprites**, **SNES Enemy Sprites**, and **SNES Tiles** switches control their own categories. Restart after changing a sprite pack setting so Magicite can load the new selection. The overworld selection applies during play. Areas and sprites outside the imported pack’s coverage use the built-in art while their category is on.

Download and extract each pack into its own folder. The importer uses Python 3. Install [Magicite](https://github.com/Silvris/Magicite) to use the sprite packs, then close the game. From the Battle Options install folder, run the importer with the game ID and the extracted folders.

```powershell
python BattleOptions-Tools/bo_import_snes.py ff6 "C:/Mods/FFVI SNES Custom Tileset" "C:/Mods/FFVI SNES Sprites"
```

The importer locates the Steam install and writes the art under `BepInEx/BattleOptions/external_snes_ff6`. Use `--game-dir` to specify another install. In a source checkout, the importer is under `pr/tools`. Restart the game after importing to make the in-game option available.

- **FFIV** [SNES Sprites](https://www.nexusmods.com/finalfantasy4pixelremaster/mods/96?tab=files) covers party map and battle sprites. The built-in pack supplies terrain and battle enemies.
- **FFV** [SNES Battle Sprites](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/11?tab=files) has a Magicite download. [SNES Overworld Sprites](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/14?tab=files) supplies field frames, [SNES Enemy Sprites Redux](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/80?tab=files) supplies enemies, and [SNES Overworld Tileset](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/15?tab=files) supplies five world and seafloor maps.
- **FFVI** [SNES Overworld and Battle Sprites for Magicite](https://www.nexusmods.com/finalfantasy6pixelremaster/mods/129?tab=files) supplies field and battle sprites. [SNES Custom Tileset](https://www.nexusmods.com/finalfantasy6pixelremaster/mods/10?tab=files) supplies the World of Balance and the World of Ruin.

Magicite loads the packs’ own sprite data, atlas definitions, and resource keys. For older bundle packs, the importer copies compatible terrain textures and field atlas frames into formats the current install can load. Pixel Remaster still supplies the map layouts, events, and animation timing. The import folder is local to each game and can be copied to the same location on Steam Deck.
