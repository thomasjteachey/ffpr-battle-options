# External SNES graphics for Battle Options

The **SNES Party Sprites**, **SNES Enemy Sprites**, and **SNES Tiles** switches automatically use available imported packs for their categories. Turning sprites Off restores PR art on screen; newly loaded maps and battles use the current selection. With an imported tileset selected, maps outside its coverage use Pixel Remaster textures.

Download and extract each pack into its own folder. The importer uses Python 3. Close the game before importing. From the Battle Options install folder, run the importer with the game ID and the extracted folders.

```powershell
python BattleOptions-Tools/bo_import_snes.py ff6 "C:/Mods/FFVI SNES Custom Tileset" "C:/Mods/FFVI SNES Sprites"
```

The importer locates the Steam install and writes the art under `BepInEx/BattleOptions/external_snes_ff6`. Use `--game-dir` to specify another install. In the development source checkout, the importer is under `pr/tools`. Restart the game after importing to make the in-game option available.

FFIV also ships Yoshitsune's SNES party sprite pack. A local imported pack takes precedence for the same category.

- **FFIV** [SNES Sprites](https://www.nexusmods.com/finalfantasy4pixelremaster/mods/96?tab=files) covers party map and battle sprites. The built-in pack supplies terrain and battle enemies.
- **FFV** [SNES Battle Sprites](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/11?tab=files) has a Magicite download. [SNES Overworld Sprites](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/14?tab=files) supplies field frames, [SNES Enemy Sprites Redux](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/80?tab=files) supplies enemies, and [SNES Overworld Tileset](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/15?tab=files) supplies five world and seafloor maps.
- **FFVI** [SNES Overworld and Battle Sprites for Magicite](https://www.nexusmods.com/finalfantasy6pixelremaster/mods/129?tab=files) supplies field and battle sprites. [SNES Custom Tileset](https://www.nexusmods.com/finalfantasy6pixelremaster/mods/10?tab=files) supplies the World of Balance and the World of Ruin.

Battle Options loads the packs’ sprite data, atlas definitions, and resource keys as live art layers. The FFVI Custom Tileset uses the author’s original bundles, including ocean shading and world map art. Reimport the downloaded archive to add its bundle profile. With that profile installed, changes to **SNES Tiles** apply after restarting. Older archives with compatible textures use live swaps. Pixel Remaster still supplies the map layouts, events, and animation timing. The import folder is local to each game and can be copied to the same location on Steam Deck.
