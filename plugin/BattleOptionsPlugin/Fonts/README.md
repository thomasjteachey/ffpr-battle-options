# Extra Options menu fonts

- **FF6 SNES** uses [Tritoch Sans](https://fontstruct.com/fontstructions/show/2980901) by Yosituna, based on the U.S. FFVI SNES menus.
- **FF6 GBA** uses [Finest Fantasy Facelift Euro Pixel](https://fontstruct.com/fontstructions/show/2670088) by Yosituna, based on FlamePurge's work on the European FFIV, FFV, and FFVI Advance menus.
- **FF4 SNES** uses [Troia Pixel](https://fontstruct.com/fontstructions/show/2677465/troia-pixel) by Yosituna, based on FFIV's Japanese Super Famicom release.
- **FF5 SNES** uses [Final Fantasy V](https://fontstruct.com/fontstructions/show/2148391/final-fantasy-v-1) by Veika And Morie under [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/).
- **FF1 NES**, **FF2 NES**, and **FF3 NES** use [Coneria Pixel](https://fontstruct.com/fontstructions/show/2329508/coneria-pixel), [Palakia Pixel](https://fontstruct.com/fontstructions/show/2333773/palakia-pixel), and [Onion Pixel](https://fontstruct.com/fontstructions/show/2451457/onion-pixel) by Yosituna. Palakia is based on the English FFII prototype. Onion is based on the Chaos Rush FFIII fan translation.
- **Dawn of Souls** uses [Lifespring Euro Pixel](https://fontstruct.com/fontstructions/show/2677762/lifespring-euro-pixel) by Yosituna, based on the European GBA release of FFI+II.
- **Advance + DS** uses [Final Fantasy Advance & DS](https://fontstruct.com/fontstructions/show/1781197/final-fantasy-advance-ds) by Craig Frane, based on the FFIV DS face.
- The game's own **Modern** and **Classic** choices use its active fonts, including fonts supplied by installed font packs (`MenuFont = Current`). Like the bundled faces, they now apply as soon as they are chosen, without the game's "Apply changes" prompt.
- [Jersey 15](https://github.com/scfried/soft-type-jersey) and [Tiny5](https://github.com/google/fonts/tree/b2723573ff4dd21b37158d1d549269e21a559df9/ofl/tiny5) (both under the SIL Open Font License: [Jersey 15](jersey15-OFL.txt), [Tiny5](tiny5-OFL.txt)) are still inside the Unity bundle but are no longer offered, because they are not taken from a Final Fantasy release. `MenuFont = Snes` or `Gba` settings go back to the game's own font.

The faces by Yosituna and Craig Frane are available under [CC BY 3.0](https://creativecommons.org/licenses/by/3.0/). The original archives, readmes, licenses, and unmodified TrueType files are embedded alongside the Unity bundle. The plugin falls back to the current game font for labels that contain unsupported characters.

For more independently installed packs, see the [Pixel Remaster Font Modding Guide](https://steamcommunity.com/sharedfiles/filedetails/?id=2786311940).

To rebuild `retro-fonts.bundle`, put the two OFL TTFs and the TTF from each original `-source.zip` archive into `Assets` of an empty Unity 2019.4.26f1 project. Copy `BuildBattleOptionsFonts.cs` from the repository's `tools/unity` directory into `Assets/Editor`. Run Unity in batch mode with `-executeMethod BuildBattleOptionsFonts.Build` and copy `Build/retro-fonts.bundle` back here.
