# Extra Options for the FINAL FANTASY Pixel Remaster

Battle and interface settings in the game's own **Config** menu for the FINAL FANTASY Pixel
Remasters on Steam: choose **Extra Options**, the first row of Configuration, to open them, sorted into
submenus (Back returns a level). Font Style stays among the game's own rows. The available options depend on the game. Extra Options installs beside the
unmodded game or other mods and changes no game data.

Extra Options was called **Battle Options** before 0.4.36. Its files keep their old names
(`BepInEx/plugins/BattleOptions`, `prmod.battleoptions.cfg`), so updating over an older install
keeps your settings.

On the in-game **Save** screen, highlight a manual file and use **Copy** (Left) or
**Delete** (Right) in the control bar at the bottom. For a copy, the hand moves to the next empty file
and a grey hand stays on the file being copied: move to the file to copy to, as anywhere in the list, and
press Confirm (Back stops copying). Both then ask in the game's own window, with the hand on the answer and a
grey hand on the file (0.5.112; before, a separate window with buttons). Deleting, and copying over a file,
start on **Cancel**. Turn the actions off with
**Save File Actions** under Config → Extra Options → Menus and Text.

The Extra Options page has eight submenus: Battle, Multipliers, Limits, EXP and Level Ups (Growth in FF II), Enemy Info, Exploration, Graphics, and Menus and Text. Each one shows only the rows your game and mods have.

### In the Config list itself

| Setting | Choices | What it does |
|---|---|---|
| **Battle Mode** | Wait / Active / **Pause** | Pause is Wait, and all of the battle's time also stops while you choose a command and while an action plays out: every ATB gauge (your party's and the enemies'), every chosen action's cast time and every status timer (Regen, Poison, Stop, Doom...). Time runs normally while you try to escape. If time stays stopped for 15 seconds, the BepInEx log says why (whose turn is waiting, what is playing, each gauge) every 30 seconds until it runs again (0.4.71). |
| **Font Style** | The game's own choices / fonts from the NES, SNES, GBA and DS releases | Adds the bundled faces to the game's existing Font Style setting. A bundled face is used for all of the game's text: menus, dialogue, battle messages, choices and key hints (0.4.60; before, only the menus). Dialogue in a bundled face is drawn at one size, as wide as the game's Classic font, so its lines stay inside the window (0.4.62); a line breaks where the bundled face ends it, never past the window's edge or a word early (0.5.65). Stat names too wide for their column under a bundled face are shortened (Str., Def., Eva., M.Def, M.Eva) rather than drawn at half size (0.4.63). Every choice, the game's own included, applies at once with no "Apply changes" prompt. [Font credits and licenses](plugin/BattleOptionsPlugin/Fonts/README.md). |

### Battle

| Setting | Choices | What it does |
|---|---|---|
| **Cast Bars** | Off / On | While a character waits between a chosen command and its action (a spell's cast, an attack's wind-up, Jump's time in the air), their ATB gauge shows the wait left, draining. |
| **Turn Order** | Off / On | FF IV, V and VI: a column of small pictures down the right edge of the battle, the party's and the enemies' own battle sprites, in the order they are expected to act, soonest at the top. Whoever is acting now leads, framed in yellow; then the actions already waiting to play; then characters whose turn is up (white frames); then everyone else by the time left on their chosen action's wait (violet bar) or on their ATB gauge (yellow bar unless a status changes its color), at the speed each is really running at, so Haste, Slow and a mod's own ATB rules count. Fighters who can't take a turn (Stop, Sleep, Petrify) come last, dimmed. Party frames are blue and enemy frames red; the enemy under the target cursor gets a white frame. It is an estimate: a character still filling their gauge is placed by when it fills, since their command isn't chosen yet. It starts below the enemy info strip while that is up, and is hidden with the battle menus and once the battle is decided. |
| **Combat Log** | Off / On | Timestamped actions show who acted, what they used, and the targets. Results include damage, critical hits, misses, healing, MP costs, status changes, and KOs. Identical enemies get letter suffixes. In battle, choose **Combat Log** on the Row page of the commands (where Row is), or in FF I, II and III on the second page (Left or Right, with Defend and Flee). A finger moves entry by entry with the D-pad; the right stick, mouse wheel and scrollbar scroll, Page Up / Page Down move a screenful, Home and End jump to the oldest or newest entry. While it is open the battle menu's finger is grey and waits. Cancel closes the log. The window follows the selected interface, font, and window color; its text is a little larger since 0.5.67. |
| **Battle Summary** | Off / On | With the victory screen, a small window lists each party member with four totals for that battle: **Damage** dealt to enemies, **Healing** (HP they restored to the party, themselves included), damage **Taken**, and their **Top Hit**. The numbers are the ones the battle showed, so a hit for more than an enemy had left counts in full; poison, Regen and other numbers nobody caused count only as damage taken. The window uses the game's window frame and font (Interface Style and Window Color included), sits at the bottom left clear of the game's own result windows, and closes with the victory screen. It works with Combat Log off. |
| **Tag In** | Off / On | FF VI only, the one game that lets you choose your party. While the story lets you change the party (after you first pick one in Narshe, then once you have an airship), the Defend page of the battle commands also has **Tag In**: it uses the character's turn to trade them for someone outside the party. The one who leaves jumps off the screen and the other jumps in, with an empty ATB gauge. The window shows each one's sprite and HP; while you choose, time stands still if Battle Mode is Wait or Pause. The trade is for that battle only: afterwards your party is as it was, and everyone keeps the HP, MP and lasting status effects they ended with. The experience goes to those still standing in the fight at its end. Not in the Colosseum, Cyan's dream, the final battle, or while riding Magitek armor; characters who are KO'd or petrified can't come in. |
| **Smart Auto-Battle** | A page for each character | All six games: simple rules for what a character does in auto-battle, such as healing anyone under 40% HP. See [Smart Auto-Battle](#smart-auto-battle). Nothing is set at first, and then auto-battle is the game's own. |

**Retry Battle** is always there and has no setting. The battle's pause menu has it above Return to Title Screen, and so does the window that asks **Start from recent save data?** after a lost battle, beside Yes and No. It starts the same battle again, with your party, HP, MP, items, gil and any event countdown as they were when it began, as often as you like. FF VI opens that window right after a lost battle and skips its game over scene. It isn't offered in Career Day, whose events run differently, or for Colosseum bets.

In FF IV, V and VI, party and visible enemy ATB gauges change color with a fighter's status. Haste is green, Slow is yellow, and Stop is red. Stop takes priority over Slow, then Haste. These colors also apply with Cast Bars and Enemy Status Glow turned off.

#### Smart Auto-Battle

**Extra Options → Battle → Smart Auto-Battle** has an **On / Off** switch at the top, and your party below it. **Off** gives
everyone the game's own auto-battle and keeps the rules you have set for when you turn it back on. Choose a character to set
their rules:

| Setting | Choices | What it does in auto-battle |
|---|---|---|
| **Revive** | Off / On | Raises a fallen ally. |
| **Heal Below** | Off / 25% / 40% / 60% / 80% | Heals anyone under that share of their HP, with the cheapest spell that brings them well above it. |
| **Cure Statuses** | Off / On | Removes statuses like Petrify, Confusion, Silence, Blind or Poison, the worst first. |
| **Attack Weakness** | Off / On | Casts the strongest spell an enemy is weak to. It knows every enemy's weaknesses, with no Scan or Libra needed. |
| **Keep MP** | Off / 25% / 50% / 75% | Fights instead of casting attack spells below that share of MP. Healing may still use it. In FF I and III it counts each spell level's charges. |
| **Use Items** | Off / On | Lets the first three rules also use potions, Phoenix Downs and cures from the bag, when no spell will do. |

The rules are checked from the top, and the first that applies decides the turn. When none does, the character does what
the game's auto-battle would: repeat the last command you gave them, or Fight. That last command stays yours; a rule's
action doesn't replace it. Characters only use spells and items they could choose themselves at that moment, and two
healers don't spend their turns on the same wound. Rules are kept for each character in all your save files. Elixirs
and other items that also restore MP are never used up.

### Multipliers

Everything that scales the game is here, in four submenus: **Party**, **Enemies**, **Rewards**, and **Speed and Encounters**.
Only the settings that apply to your game appear.

#### Party and Enemies

Each row starts at **100%**. Use Left and Right to choose a percentage from 25% to 1000%.

| Party | Enemies | Effect |
| --- | --- | --- |
| Party Max HP | Enemy Max HP | Scales maximum and current HP. A KO stays a KO. |
| Party Max MP | Enemy Max MP | Scales maximum and current MP. Spell costs stay the same. FF I and III use spell charges for the party. |
| Party Damage | Enemy Damage | Scales damage dealt by that side, leaving healing alone. |
| Party ATB Speed | Enemy ATB Speed | Changes how fast that side’s gauges fill in FF IV, V and VI. |

The party’s HP and MP are scaled in the whole game: in battle, in the menus and on the field. At 200% HP
a character with 60/100 has 120/200 everywhere, and an inn restores all 200. A Potion still heals its usual
amount. Changing a percentage scales current HP and MP with it. Save files keep the normal numbers, so
every save works at any percentage and without Extra Options.

#### Rewards

These rows also start at **100%** and add a 0% choice.

**EXP Gain**, **ABP Gain** (FF V), **Magic AP Gain** (FF VI) and **Gil Gain** change battle
rewards. EXP is scaled before the game shares it among party members. FF II has no EXP row.
Gil Gain applies to the battle payout and the victory screen. In Worlds Collide, Magic AP Gain
scales the seed's spell learning points and leaves its Morph gauge gain unchanged.

#### Speed and Encounters

| Setting | Choices | What it does |
|---|---|---|
| **Extra Battle Speed** | 1x / 1.5x / 2x / 4x | Speeds up every battle, auto-battle or not: animations, ATB gauges, cast times, status timers and sound together. Holding a direction or Confirm in battle menus still repeats at normal speed. It multiplies with Auto-Battle Speed: 2x here with auto-battle at 1.5x plays at 3x. 1x (the default) is the game's own speed. This is not the game's own Battle Speed row, which only changes how fast ATB gauges fill. All six games (0.5.16). |
| **Auto-Battle Speed** | 1x / 1.5x / 2x / 4x | How fast a battle plays while the game's auto-battle is on. The Pixel Remaster runs auto-battles at 1.5x (the default); the faster choices speed up everything in the battle together (animations, ATB gauges, cast times, status timers, sound), and 1x turns the speed-up off. Battles without auto-battle are unchanged. 3x was dropped in 0.5.16 (a saved 3x becomes 2x). |
| **Encounter Frequency** | 0x / 0.25x / 0.5x / 1x / 2x / 4x / 10x / Every Step | 0x disables random battles, and Every Step starts a random battle on each eligible step. The setting reflects the main Config's Encounters switch if it was already off. |

### Limits

Each row starts **On**, the game's own limit. Off lifts it.

| Setting | Off allows | What it does |
|---|---|---|
| **Damage Cap** | 999,999 | The most one hit can do, for the party and for the enemies. The games stop at 9,999, except FF I's spells, which go to 99,999. |
| **Healing Cap** | 999,999 | The most one heal can restore. |
| **Max HP Cap** | 99,999 | The highest a character's maximum HP can go: 999 in FF I and 9,999 in the others. |
| **Max MP Cap** | 9,999 | The highest a character's maximum MP can go, 999 in the games. FF I and III use spell charges and have no such row. |

These rows only move the limit. A character's maximum HP and MP grow as they always did, and the games keep
what was gained past the limit in the save, so turning a cap off can show more at once. Turning it on again
holds the character to the game's maximum and loses nothing that was earned. A save made with the caps off
loads with them on, and without Extra Options.

Damage Cap and Healing Cap are not offered in a mod that works out damage with rules of its own.

### EXP and Level Ups

Every row starts as the games work. In FF II, which has no EXP, the submenu is **Growth**.

| Setting | Choices | What it does |
|---|---|---|
| **Level-Up Recovery** (**Growth Recovery** in FF II) | None / Full / Percentage | What a level gained in battle does to current HP and MP (spell charges in FF I and III). None, the games' own: they stay as they are. Full: they are refilled. Percentage: they stay as full as they were, so 50 of 100 becomes 60 of 120. In FF II it follows a gain in maximum HP or MP. |
| **Split EXP** | On / Off | On, the games' own: a battle's EXP is divided among the characters who earn it. Off: each of them gets all of it. Not in FF II. |
| **Split ABP** (FF V), **Split Magic AP** (FF VI) | Off / On | Off, the games' own: each character who earns it gets all of it. On: it is divided among them. |
| **KO'd Allies Earn** (**KO'd Allies Grow** in FF II) | Off / On | On: characters who end the battle KO'd or petrified earn too. |
| **Benched Allies Earn** | Off / On | FF VI only. On: recruited characters who are outside the party earn EXP and Magic AP from every battle. |

With a split on, everyone who earns counts: a benched or KO'd character who earns makes each share smaller.

### Enemy Info

| Setting | Choices | What it does |
|---|---|---|
| **Enemy HP** | Off / On | Each enemy's current HP, in red, under its sprite and above the ATB gauge when one is shown. In supported mods, a gold `x2` counts the enemy's remaining lives, including its current life. A defeated enemy's number stays until its death animation starts. A hit the enemy absorbs (green numbers) raises it (0.4.67). |
| **Enemy MP** | Off / On | Each enemy's current MP in light blue, on the same line after its HP (or alone with Enemy HP off). A spell's MP cost comes off as soon as the game takes it (0.4.68). Enemies with no MP at all show none. |
| **Enemy ATB** | Off / On | Each enemy's ATB gauge is shown under it, behind the battle menus. A defeated enemy's gauge stays until its death animation starts; one that escapes loses it at once. Once the battle is won, lost or fled, every gauge and HP/MP number is put away, so none shows over the result windows (0.5.2). In FINAL FANTASY VI the fill turns red under Stop, yellow under Slow and green under Haste. |
| **Enemy Status** | Off / On | While the target cursor is on an enemy, a strip across the top of the battle shows the status effects on it now (Poison, Slow, Protect...), updated as they change. |
| **Enemy Status Glow** | Off / On | Outlines an enemy under Haste, Stop, Slow, Protect, Shell or Reflect in the party's status colours. |
| **Enemy Weaknesses** | Off / On | In the same panel: the elements it is weak to, resists, absorbs and is immune to, and the statuses that can't affect it, read live from the game (a mod's own data, and changes in battle such as Tools' "now weak against fire"). |
| **Enemy Steal/Drop** | Off / On | In the same panel: what the enemy can be stolen (the rare steal marked) and what it drops, from the active mod's own tables; after a successful steal, nothing left. |

### Exploration

| Setting | Choices | What it does |
|---|---|---|
| **Smooth Walking** | On / Off | On by default. The party moves the same number of pixels every frame on the field, so walking doesn't stutter (more below). Off: the game's own movement, for playing with another mod that sets the walking speed. |
| **Always Walk Animation** | Off / On | All six games: everyone on the field keeps stepping in place while they stand still, as in the early Dragon Quest games, and at the same steady pace while they walk or dash. The leader, Party Followers and townspeople pause their extra steps throughout events, even between lines of dialogue. Stepping resumes once the event ends and any dialogue or choice window closes. Poses, sleepers, animals and objects keep their own animations, and nobody's movement or timing changes. |
| **Party Followers** | Off / On | All six games: the rest of the party walks behind the leader on the field, one tile apart, in party order. They walk the exact path you walked. A poisoned member flashes green themselves, instead of the leader flashing for them. Any dialogue, chest, shop or event puts them back inside the leader, so a scene's own party members never appear twice, and so do vehicles and riding; they file out again as you walk on. Nobody can bump into them, and they change nothing else on the map. |
| **Guide** | Off / On | Press Shortcut on the main menu for a spoiler-free next step, optional detours and a collection record. Missables about to close come first. Confirm reveals details for just the selected entry when the prompt says so. [Guide controls and coverage](#guide) |
| **New Game+** | Off / On (on by default) | All six games: once you have a file saved after the ending, New Game on the title asks whether to start a plain new game or a New Game+ from one of those files. Carried over: gil, items and equipment (not key items), and each character's level, stats, abilities, magic, job levels and weapon skills, given back when that character joins. The story, key items, espers and jobs start over. ([details](#new-game-1)) |
| **High Contrast Map** | Off / On | The world map's minimap drawn solid instead of see-through, in stronger colours (darker sea, brighter land), with a larger marker for the party, so locations are easier to pick out. From Worlds Collide's high contrast world minimap flag. All six games (0.5.8). |

### Graphics

| Setting | Choices | What it does |
|---|---|---|
| **SNES Party Sprites** | Off / On | Original SNES party battle and field sprites, plus portraits where available. |
| **SNES Enemy Sprites** | Off / On | Original SNES enemy sprites where available, in every battle (until 0.5.133, only in the first battle with a monster after starting the game). |
| **SNES Tiles** | Off / On | FF VI: the original tiles on the field maps and world maps. FF V: metalliguy's SNES Overworld Tileset and the original SNES tiles in towns and dungeons ([see below](#snes-tiles)). No ROM needed. FF IV: not offered for now. |
| **SNES Battle Backgrounds** | Off / On (FF IV: Off / SNES / SNES Extended; FF V: Off / SNES / Metalliguy SNES) | **SNES Extended** (FF IV): each SNES background at its own pixel size, untouched in the middle of the remaster's widescreen picture, with the rest built from that background's own SNES tiles (no seams, nothing repeated), on the remaster's own layout, in the colours the SNES gives each place (its alternate palettes included), the way metalliguy's FF V pack is drawn; the scripted scene BG_FF4_23 stays the remaster's. **Metalliguy SNES** (FF V): [metalliguy's SNES backgrounds](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/12), redrawn to fill the remaster's widescreen picture, on the remaster's own layout and with its animations (water, waterfalls); everyone stands where the remaster puts them. The one background it has no picture for (BG_FF5_37) stays the remaster's. On / SNES draws the full SNES background as supplied. Battle participants move closer together. In FF IV, V and VI the picture is drawn whole at the sprites' own size, its bottom against the battle window as on the SNES, with black around it; with the CRT Filter on, battles use the largest whole scale that fits (3x on a Steam Deck), so every pixel is the same size. Monsters stand where the SNES puts them in front attacks, first strikes, back attacks, pincers and side attacks (FF VI), for the game's own parties and for a mod's that ship `snes_party_feet.json` in their Magicite folder. The backgrounds that move on the SNES move here too, line for line and at its speed (0.5.114): the Lethe River's water, waterfalls, heat and underwater waves, the trains' and mine cart's scenery, torches, sea and crystals, and FF IV's starfield. The others stand still on the SNES as well. Scripted scenes without a faithful static match keep the Pixel Remaster art. A character cured of Petrify, or moved by the Row command, walks back to their own spot in this closer layout (0.5.20). |
| **NES Party Sprites** | Off / On | FF I, II and III: the original NES party in battle and on the map, the townspeople and vehicles, and FF II's faces. In FF I and FF III's menus the party stands at half the size of the remaster's picture there (0.5.121). Bundled art ([see below](#nes-graphics-for-ff-i-ii-and-iii)). |
| **NES Enemy Sprites** | Off / On | FF I, II and III: the original NES monsters in battle and in the bestiary, on black as the NES showed them. In every battle since 0.5.133 (before, only the first one with a monster). Bundled art. |
| **NES Tiles** | Off / On | FF I, II and III: the original NES tiles on the world maps and on the rooms that are the NES rooms cell for cell. Bundled art, no ROM needed. |
| **NES Battle Backgrounds** | Off / On | FF I, II and III: the original NES battle backgrounds, a strip of scenery over black, for every background of the game ([see below](#nes-graphics-for-ff-i-ii-and-iii)). Everyone stands where the remaster puts them. Bundled art, no ROM needed (0.5.118). |
| **Display** | Modern / Pixel Perfect / CRT | Called CRT Filter (Off / On) before 0.5.0. Pixel Perfect: every pixel of the field, world map and battle the same size on screen, and in the menus the party's portraits, the hand, the window frames and the console menu fonts on whole pixels too (the remaster's own Modern and Classic fonts have no pixels to line up, and stay as they are). Dialogue breaks its lines for the size those fonts are drawn at, so a long line stays inside its window (0.5.127). CRT: the same with scanlines and an aperture-grille mask. While it is offered, the game's own Graphic Display row (Standard / Classic) is left out of Config (0.5.0). Every game, FF I to FF VI, since 0.5.1 (FF VI only before). In FF I to FF V the world map is drawn like the field and shares its grid. FF VI (0.4.60): The world map's characters are drawn at the field's pixel size too, so no row of theirs is doubled (0.4.72). Battles use the field's pixel size (their edges cropped); cursors, gauges and damage numbers stay on their targets. Menus, text and damage numbers share the grid and scanlines. Fine-tuning (the menus' cell size, scanline and mask strength, brightness) is in the [CRT] section of `BepInEx/config/prmod.battleoptions.cfg`. |
| **Reduce Flashes** | Off / Worst / Most | For light sensitivity. Worst removes the bright full-screen flashes of spells and events; Most removes nearly all screen flashes, critical hits included. |

### Menus and Text

| Setting | Choices | What it does |
|---|---|---|
| **Interface Style** | Default / FF4 SNES / FF5 SNES / FF6 SNES | Changes the battle HUD and every field menu: roster, Items, Magic, Equip, Status, Save and Configuration, laid out and opened as that SNES game does. Any style works in any of the three games. In FINAL FANTASY IV the SNES styles' main menu shows each member's SNES portrait, as the SNES game does, not a walking sprite (0.5.3). In FINAL FANTASY V the roster's ABP (current / needed) moves with the Next column, so the needed ABP is no longer hidden under the command list (0.5.4). In FINAL FANTASY the box with the four crystals is left out of the SNES styles' main menu, where the time and gil boxes stand in its place; Default keeps it (0.5.120). Under the SNES styles the battle's key hints are hidden, but Sabin's Blitz bar keeps its button icons (0.4.58). The blue bar on a targeted enemy's name sits under that name and its count (0.4.65). Under the FF4 style, Status closes as on the SNES: the page wipes up and its tab drops back into the command window (0.4.66). The Items page's Sort list opens over the description in the style's window (0.4.69, 0.4.70). In FINAL FANTASY VI, item equipment details open below the description so the item name, page controls and stats remain visible (0.5.38). Shops open in the style's windows, and the Save page shows each file's window whole at either end of the list (0.5.65). [Create an interface pack](plugin/BattleOptionsPlugin/Interfaces/README.md). A window another mod draws over the main menu gets a place of its own under the SNES styles: the right-hand column makes room for it below the gil, and it takes the style's frame, the display filter and the menu's fade. The FFPR Restoration Project's moon phase in The After Years (FINAL FANTASY IV) shows there as the moon, its name and the commands it makes stronger or weaker. Under Default such windows are left as their mod draws them (0.5.123). |
| **Window Color** / **Window Red** / **Green** / **Blue** | Default / Custom; 0-31 each | Menu, battle and message windows in a colour of your own, mixed from red, green and blue as on the SNES Config screens. Under the Default interface the remaster's own window fill takes the colour and keeps its shading and frame; the SNES styles draw their windows in it. Changing a colour value turns Window Color to Custom; Default (the default) keeps each style's own colour. All six games (0.5.19). |
| **Typewriter Text** | Off / Slow / Normal / Fast | Message windows type their text out letter by letter, as the original releases do, instead of showing each page at once: 20, 40 or 80 letters a second. Lines wrap where they end up, so nothing moves as letters appear; the page-turn arrow waits for the last letter, and so does a choice (Yes/No or a list) under the page (0.5.65). A button press shows the rest of the page (it doesn't also turn the page); text after a mid-page stop types on from where it was. Off (the default) is the game's own. All six games (0.5.14). |
| **Save File Actions** | Off / On | On the Save screen, copy the highlighted file with Left or delete it with Right. Both ask first. |

### Notes

More Save Files keeps File 21 to 100 and the two older autosaves in a folder called `Extra Files` beside your normal saves (Worlds Collide and Career Day: in the seed's own save folder).
Steam Cloud syncs only the normal saves and stops at 100 files, so the added ones stay on the machine you made them on. To take one to another machine, use Copy Save to put it in File 1 to 20.
Without Extra Options the game shows its own 20 files as before.

SNES options automatically use available packs for their categories. Turning a sprite option Off restores Pixel Remaster sprites during play. FFIV includes Yoshitsune's party sprite pack.
In FF VI the SNES draws both steps of a walk up or down with the same feet, which limps at the Pixel
Remaster's pace; the SNES party and townsfolk sprites step with alternating legs instead (the second step
is the SNES's own, with only its feet mirrored: since 0.4.56 the face and arms are never flipped). Flying
dragons keep the SNES's own wing beats. Walking left or right, a character no longer holds the standing
pose longer than the stride: each step is half standing, half stride, as on the SNES (0.4.58). A walking character's head and body always show the same frame: walking down, Mog's lower half no longer vanishes on every second step (0.4.59). The remaster's shadow under the characters is not drawn under the SNES sprites, as on the SNES (Mog showed two, 0.4.61).
FF V's SNES party walks with the SNES's own poses in all four directions (0.4.57; before, the down and
up walks showed side and back views). In battle and in the menus a Freelancer shows the SNES Freelancer and a Knight
the SNES Knight (0.4.90; before, the two were swapped, so a new party looked like Knights). Casting, getting hit, victory and being
knocked out show the SNES's own poses; a knocked-out character lies down (0.4.91). The victory pose stands 1 pixel
higher than the standing pose it alternates with, and no remaster shadow is drawn under the party in battle, as on
the SNES. Story scenes on the map (surprise, laughing, arms raised, waving, kicking, lying down, looking down or
aside) show the SNES's own poses too, from the SNES's frame table; before, those poses switched to the remaster's
art in the middle of a scene (0.5.64). Townspeople keep the remaster's art in FF V.

**Smooth Walking** (on by default): the Pixel Remasters move the party a little more
than a pixel a frame, so every few frames a step jumps two pixels and walking stutters. With the mod every
field frame moves a whole number of pixels: walking 1 px a frame (the SNES's speed, slower than the
unmodded PR), dashing and ships 2, the chocobo evenly too, and in FF IV the airships 4; the time left at the end
of a tile carries into the next; on 60/120 Hz screens the game waits for the refresh (still 60 fps). Scripted
moves keep their timing. Turn it off in the Config menu to use another mod that sets the walking speed: Extra
Options then leaves the walking speed and vsync alone.

**More Save Files** (always on, no Config row; all six games): 100 save files instead of 20, and the last three autosaves instead of one. The Save and Load lists show them in five pages of 20 files: the Scroll Page buttons turn the page, and so does moving past the last or first file; the bar at the bottom says which page you are on. The lists open on the page of your latest save, and the autosaves and the quick save are on the Load list's first page. Each new autosave moves the one before it to Autosave 2, and that one to Autosave 3, in the Load list. **Steam Cloud doesn't sync the added files**, see [Notes](#notes).

**Equipment progress** (always on, no Config row; FF V and VI): the Chicken Knife's and Brave Blade's
descriptions show their current attack and how many escapes or wins are left to full power; the Cursed
Shield's shows how many wins are left to lift its curse, in the unmodded game too and following mods or
seeds that change the count (Worlds Collide, Beyond Chaos).

**Status glows cycle** (always on, no Config row; FF IV, V and VI, 0.5.23): a party member with two or more
outline statuses (Haste, Stop, Slow, Protect, Shell, Reflect) shows each colour in turn, one per pulse, where the
game holds only one. Enemy Status Glow cycles the same way. In FF VI, it also gives enemies with Image a flashing afterimage like the party's.

The Enemy HP, MP, Status, Weaknesses, Steal/Drop and SNES options settings start off.
The choices are kept in `BepInEx/config/prmod.battleoptions.cfg`. With Pause enabled, the game
saves its own battle mode as Wait, so removing the mod leaves the game on Wait.

The FF IV, V and VI archives include `BepInEx/BattleOptions/snes_art*/source_map.json`, which
records where each replacement sprite, portrait, monster or battle background comes
from. Unmatched assets use Pixel Remaster art.
The same manifests are in this repository's `visual_sources/` folder.

### SNES Tiles

Extra Options provides the shared NES/SNES tile renderer for FF I–VI. A mod layout pack can
supply a tile table compiled against that mod’s map edits. Install it under the game’s bundled
art folder at `tile_layouts/<BepInEx plugin GUID>/snes_tiles.bin`. The add-on selects the pack
when the mod is loaded and checks the layout before changing tiles. A pack can include its own
`snes_tiles_art.bin` or share the matching art shipped with Extra Options.

Beside a mod that colors or redraws rooms itself (T-Edition), those rooms keep the mod's look with SNES Tiles on, and
the game's other rooms get the SNES tiles as always. In the same way, an SNES battle background takes the mod's colors
in a place the mod recolored (0.5.91).

In FF VI, 0.5.95 restores the floor in front of Terra as she falls in the Narshe mines.
If you use a separate layout pack, update that pack too.

SNES Tiles needs no ROM: the tile art comes with the mod. A table (`snes_tiles.bin`) says which SNES
tile each cell of each Pixel Remaster field map and world map shows, and `snes_tiles_art.bin` beside
it holds those tiles with their palettes and their animation, drawn once from the SNES games. The
game keeps its room layouts, tile layers and scripted tiles (doors, chests).

FF IV, V and VI repaint instead (FF V 0.5.69, FF IV and VI 0.5.70): `snes_repaint.bin` holds, for each of the Pixel Remaster's own map
textures, the SNES picture each of its tiles shows, and SNES Tiles paints those pictures into a copy of
the texture the game loaded. Nothing on the map moves: every cell, layer, door, chest, event and the
remaster's own water stay the game's, so a map another mod has re-laid keeps its SNES look too. Each tile
takes the SNES picture its cells show most often across every map that uses it, cut to the remaster's
own outline (a coast's foam is the SNES's), and the SNES's animated tiles move at the SNES's pace. No
Pixel Remaster pixel ships in the file. Only rooms matched to their SNES map for sure vote, and a tile
hidden under the layers drawn over it doesn't.

0.5.71 and 0.5.72 ran the cell table on top of the repaint (the hybrid). It showed new faults on the Deck
(Zozo's tiles cycling, false passages in the void, a scrambled wall). Current modes by game:

- **FF VI**: the cell table alone, as up to 0.5.69 (`snes_tiles.bin`, no repaint).
- **FF V**: Metalliguy's SNES Overworld Tileset supplies the world-map textures. The texture swap preserves their
  original transparency, while Pixel Remaster supplies the map layouts, events and animation. Towns and dungeons
  use the SNES cell table. [SNES Overworld Tileset](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/15)
- **FF IV**: off for now (no SNES Tiles row).

In 0.5.74, the FF VI cell table restores foreground cover from the original game's sprite overlays, including the railing between cars on the Phantom Train.

A data file shipped empty withdraws its mode: players unzip over the old version, and a file left out of a
zip would stay behind.

In FF VI, the doors behind Owzer's paintings and the clock-operated passage in South Figaro keep
their separate reveal and opening animations with SNES Tiles enabled (0.5.36).

In FF VI, SNES Tiles preserves the original foreground cover on railings such as the stairs in
Owzer’s Mansion and the exterior deck of the Blackjack (0.5.37).

In FF V, SNES Tiles uses the original field overlays so terrain such as the slopes on North
Mountain can cover the party correctly (0.5.39).

In FF V, a gate, door or chest that opens shows the SNES game's own opened tile, also when you come back to the
room (0.5.129): the paving behind Castle Tycoon's gate, for one. The pit and hidden passage on level 4 of Ronka Ruins,
the bridge in the Rift and the beds pushed together follow since 0.5.130. In a few places the remaster's art still shows
once something has changed: quicksand and other slow scenes, and rooms the remaster laid out differently.

In FF VI, Zone Eater's ceiling stays raised until the room's timer drops it (0.5.41).

In FF VI, the floor switches of the Phoenix Cave stay the SNES game's grey plates once stepped on, as the SNES game
draws them (0.5.131). Before, a pressed switch became the Pixel Remaster's red button.

In FF V and FF VI, SNES Tiles keeps the foreground cover of stairs and railings on every
layer above the party, including the lower landings of the Cultists' Tower (0.5.42).

In FF VI, the party draws behind foreground cover throughout a step onto a lower level
with SNES Tiles enabled (0.5.43).

In FF V, SNES Tiles plays the original animated water, waterfalls and flowing water, and the world maps
no longer show blocks of lighter water around the party. The dark around a room, a hidden passage's
darkness, the dark between the Great Forest of Moore's trees and the screen's edges outside small rooms
are the SNES's own dark, and Tule's roofs cover the party again (0.5.66).

- The tiles are those of the US FF VI (Final Fantasy III) and of the Japanese FF IV and FF V.
  Versions 0.4.40 to 0.4.42 read them from a ROM you put in `BepInEx/BattleOptions/`. Since 0.4.45
  Extra Options never reads a ROM, for any option: a ROM file (and the old "PUT YOUR FF6 SNES ROM
  HERE.txt" note) left in `BepInEx/BattleOptions/` can be deleted.
- A room keeps the Pixel Remaster's tiles where its SNES counterpart is not known for sure, and so does
  a map another mod has changed.
- A SNES tile hides a character exactly where the Pixel Remaster's own tile does (0.4.56): a shopkeeper
  stands behind the counter, and someone below a bush has the head in front of it and the legs behind.
- Doors, chests, switches and tiles a story event changes show the SNES picture while they rest
  (0.4.56). Once the event plays (a chest is opened, a house burns), that tile is the Pixel
  Remaster's. A door the party walks into opens too (0.4.73; before, the SNES door stayed shut). A door opens in SNES pictures: its frame and the arch above stay, the door itself swings open (0.4.77).
  Since 0.4.81, the bundled tile tables reserve the original tiles on every layer of an
  animated doorway so the floor or wall behind the door appears when it opens.
- Where the SNES draws a town's river or lake on a layer of its own (Kohlingen, Mobliz), the Pixel
  Remaster's water stays over the SNES's river bed (0.4.58; before, the river looked dry).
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
- In FFVI 0.4.84, shoreline masks keep animated water within the banks at Dragon's Neck Cabin,
  Kohlingen, Mobliz and the other maps that retain the remaster's water. Doma Castle's tower tops
  now cover characters with the original SNES silhouettes.

## Credits

- **Metalliguy SNES** battle backgrounds (FF V): art by metalliguy ([metalliguyAU](https://www.nexusmods.com/finalfantasy5pixelremaster/mods/12) on Nexus Mods), bundled in `BepInEx/BattleOptions/snes_art_ff5/bg_pack` with its own [CREDITS.txt](packs/snes_art_ff5/bg_pack/CREDITS.txt). Not covered by this repository's MIT license.
- Fonts: see [the font credits](plugin/BattleOptionsPlugin/Fonts/README.md).
- [BepInEx](https://github.com/BepInEx/BepInEx) (LGPL 2.1), included unchanged in the FirstInstall zips: its license, source and the
  projects it carries are in [BepInEx-LICENSE.txt](tools/BepInEx-LICENSE.txt), which is in those zips too.

## Install

**No BepInEx in the game folder yet?** Download your game's `ExtraOptions-FF<number>-FirstInstall-<version>.zip` from the
[latest release](../../releases/latest). It has BepInEx in it already.

1. Extract the zip into the game folder, the one with the game's exe, keeping its folders. `winhttp.dll`,
   `doorstop_config.ini` and the `dotnet` folder must end up right beside the exe.
2. Steam Deck and Linux only: in Steam, right-click the game > Properties > General and put this in Launch Options, or
   BepInEx doesn't start:

       WINEDLLOVERRIDES="winhttp=n,b" %command%

3. Start the game. The first start takes a few minutes and needs the internet, since BepInEx sets itself up.
   The settings are in the game's Config menu, under Configuration > Extra Options.

**BepInEx is there already, or you're updating?** Take the smaller zip for your game (`ExtraOptions-PR-<version>.zip` is
FF VI's, `ExtraOptions-FF<number>-PR-<version>.zip` the others') and extract it into the game folder, over the old version.

**Installing BepInEx yourself?** Take the **win-x64** build of BepInEx 6 for Unity IL2CPP, on Steam Deck and Linux too. The game is a
Windows program there as well (Proton runs it), so BepInEx's linux-x64 build can't load into it. The mod is made with
[6.0.0-be.697 win-x64](https://builds.bepinex.dev/projects/bepinex_be/697/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.697%2B5362580.zip).

Remove the mod by deleting `BepInEx/plugins/BattleOptions`.

### Guide

Turn on **Guide** under **Exploration** and press **Shortcut** on the main menu. If you already used Missables, your setting carries over.
The guide reads your current save. It works in FF I through VI and selects a matching profile for supported mods. It never writes to your save.

- **Next step** gives one route hint based on story flags. **Optional paths** suggests detours as they become relevant.
- **Missable** marks limited opportunities. Gold rows and a field notice warn when a deadline is close. Grey rows are already out of reach. FF I has no permanent missables.
- **Places visited** lists remaining pickups in areas you know. Check the current area for approximate directions on the present map. Some rooms require a later visit. Random encounters on the current map are listed separately from missables. A world map covers multiple regions.
- **Collection record** counts distinct treasure flags, Bestiary entries and tracked missables. The Bestiary uses the game's defeat record. These are separate counts, not an achievement percentage or a checklist of every possible challenge.

Use Up and Down to select a row and Left and Right to page. The guide keeps names of undiscovered places, opponents and rewards out of its hints.
**Confirm** reveals the full answer only when the footer says **reveal spoilers**. Confirm again to read on or hide the answer. Moving to another entry or closing the guide with Cancel hides it too.

[Guides](guides) contains the route and short hints. [Missables](missables) contains the opening and closing conditions, full answers and evidence.
Run `python tools/missables.py all build` with extracted game files to validate and embed them alongside pickup locations, encounter tables and visit flags.
[T-Edition](missables/ted.json) uses the FF VI route with its own [hints](guides/ted.json) and tracks the seven World of Balance pub jobs and the banquet Ribbon. It keeps its own New Game+.

For a randomized run, the Guide adapts to the active mod. New Game+ stays hidden in these three randomizers.

- **Worlds Collide** shows completed checks, recruit progress and approximate map regions for open checks. Character gates and moving map markers follow the run. Confirm reveals the check name.
- **Career Day** uses the active port's Track data. It groups reachable checks by destination and marks uncertain pickups on older saves with a question mark. Confirm reveals the location and check names. Randomized rewards stay hidden.
- **Beyond Chaos** uses story hints and missable treasure flags in normal and short story runs. Shuffled contents, enemy locations and event rewards stay hidden. Cave runs and alternate starts get mode-specific advice. Dragon Hunt counts victories.

Randomizer guidance does not assume every original deadline still applies. Mixed or unknown save tags leave the Guide off.

### New Game+

The finished file is only read, never changed. What it holds goes into a small file beside your saves
(`ExtraOptions_newgameplus_<number>.json`), which the new game uses for characters who join later. If you move a
save to another machine, take that file along; without it the save still loads, and characters who haven't joined yet start as in a plain game.

- FF I: you pick the party again. A class the finished party had gets that character back; any other class gets the
  experience of whoever stood in that place.
- FF IV: Cecil keeps his level when he changes class.
- FF V: Galuf gets back his own progress or Krile's, whichever went further.

### NES graphics for FF I, II and III

The FF I, II and III zips carry the original NES art in `BepInEx/BattleOptions/nes_art_ff1` (`_ff2`,
`_ff3`): nothing else to download, no ROM, no tool to run. Extra Options never reads a ROM. Each of
the four switches is Off until you turn it on, and Off gives the Pixel Remaster's art back during play.

| Game | NES Party Sprites and NES Enemy Sprites | NES Tiles |
| --- | --- | --- |
| FF I | 450 pictures and 59 map-character sets: the 12 classes, 128 monsters with their bestiary pictures, townspeople, ship, canoe and airship | The world map. Towns and dungeons keep the Pixel Remaster's tiles: the remaster laid those rooms out anew, so the NES maps do not fit them. |
| FF II | 677 pictures and 60 map-character sets: the party with its small and toad forms, faces, 128 monsters with their bestiary pictures, townspeople and vehicles | The world map and 212 of 338 rooms |
| FF III | 969 pictures and 80 map-character sets: the 22 jobs with their small and toad forms, the monsters with their bestiary pictures, townspeople and vehicles | The four world maps and 201 of 344 rooms |

- A picture the NES game does not have keeps the Pixel Remaster's: scenes and poses the remaster
  added, shopkeepers of FF I (its shops were menus), a few townspeople whose NES counterpart is not
  known for sure.
- NES Battle Backgrounds (0.5.118) draws all 16 NES pictures of FF I, 16 of FF II and 24 of FF III. Which one a
  place gets comes from the NES game's own tables: the picture its rooms and terrain fight on there. The strip is
  drawn at the monsters' own pixel size and its pattern goes on to the edges of the wider screen; the rest is
  black, as on the NES. Places that share one background in the remaster but had two on the NES get their own
  (the Cyclone's upper floors in FF II; Tozus Tunnel, Dragon Spire and Bahamut's Lair in FF III).
- NES Tiles works as [SNES Tiles](#snes-tiles) does: a table (`snes_tiles.bin`) names the NES tile of
  each cell and an art file (`snes_tiles_art.bin`) holds the tiles. A room gets NES tiles only where
  it is the NES room cell for cell: the cells the party can stand on have to be the NES room's, and
  the tiles have to agree with them. A room the remaster laid out anew (most towns of FF II, all of
  FF I's towns and dungeons) keeps the Pixel Remaster's tiles whole: no room is a patchwork.
- Doors, chests and secret passages show the NES picture closed and open, and a hidden passage looks like the
  wall the NES drew there. Where the remaster's event changes a tile the NES leaves alone, that cell keeps
  its NES picture. The castles, towers and towns the remaster stands on a world map
  as objects are hidden while the option is on: the NES world's own tiles draw them. So is the haze the
  remaster slides over its caves. NES water is drawn still, and the party is drawn over every tile
  (the NES hid its legs in tall grass and forest).
- The earlier converter for third-party packs (`tools/bo_import_nes.py`) is no longer shipped in the
  zips. A pack in the same folder still loads: its `art.json` names sprites by game asset address
  and atlases by name and frame, each with a pack-relative `"png"`, a top-down pixel rectangle
  `"rect": [x, y, width, height]` and an optional `"pivot": [x, y]` from the bottom left; battle
  backgrounds are `g_bg_ffN_XX.png` files beside it, named after the remaster's (`g_bg_ff3_12@map_30051.png`: for
  that map only).

## Compatibility

- **FINAL FANTASY I, II and III PR** use turn based battles. Their game profiles omit Battle Mode,
  Cast Bars, Enemy ATB, and the SNES graphics controls. The NES graphics switches appear with
  a matching art pack. The SNES Interface Style presets and bundled Font Style choices are available as
  optional presentation choices, independent of sprite packs. Shared enemy HP, MP, and status
  settings depend on the game. Use a build for the specific title.
- **FINAL FANTASY VI PR**: checked headless with Worlds Collide installed (the rows in the in-game
  Config's battle page; Pause holding gauges while turns are up; a Fight's wait drained on
  the cast bar; saves untouched). Pause and the cast bars apply after Worlds Collide's SNES ATB rates
  and command waits; Worlds Collide 0.6.4's status clock waits with Pause.
- **A mod can decide the gameplay settings** (0.5.125), so that everyone on one randomizer seed plays the same game.
  Worlds Collide seeds do, by flags. The rows are still there, but Left and Right do nothing on one the
  seed has decided, and its help line says so. Your own choices are kept and are back as soon as another
  game is played. Pause, fonts, graphics and everything else that only changes the look stays yours. For
  mod authors: the kit's `OptionRules.cs` is how a mod says what it decides, `RunRules.cs` lists the settings it can.
- **FINAL FANTASY IV PR**: tested in the in-game Config and battle. Pause, Cast Bars and Enemy ATB
  load; enemy gauges track live ATB and disappear with the enemy. FF IV's cast bars measure the
  game's own countdown, since it has no separate wait-time table.
- **FINAL FANTASY V PR**: tested in the in-game Config and battle. Pause held enemy ATB, cast time
  and status timers while a command was open, and Enemy ATB tracked the enemy and disappeared with
  it. FF V intentionally has no Cast Bars row because its commands act immediately.

## Build

Needs the .NET SDK (8 or newer): the plugin runs on .NET 6 (BepInEx's runtime), but its source is C# 12, so the
.NET 6 and 7 SDKs can't build it.

    cd plugin/BattleOptionsPlugin
    dotnet build -c Release -p:PrGame=ff1 -p:GameDir="<the game's folder>"

Set `PrGame` to `ff1`, `ff2`, `ff3`, `ff4`, `ff5`, or `ff6`, and point `GameDir` at that game's
installation. The selected folder needs the game's own generated BepInEx interop assemblies in
`BepInEx/interop`. Start that game's BepInEx installation once to create them. The plugin builds
against those assemblies and compiles in the shared code from `plugin/PrKit`.

`plugin/PrKit` is a copy of the modding kit ([ffpr-kit](https://github.com/thomasjteachey/ffpr-kit)'s
`pr/plugin/PrKit`) at the commit `kit.json` names. Don't edit it here: change the kit with a kit pull
request, then copy the new kit commit in with `python tools/kit_sync.py <kit commit>`.
`python tools/kit_sync.py --check` (also run on every push and pull request) fails when the folder
differs from that commit.

What another mod could use belongs in the kit. This repository holds only what is Extra Options' own, and never uses another
mod's code: see the kit's [three levels](https://github.com/thomasjteachey/ffpr-kit/blob/main/pr/docs/layers.md). CI checks it, and so
does `python <ffpr-kit>/pr/tools/layer_check.py --repo . --base origin/main`.

## How it works

- `ConfigMenu.cs`: the Config menu's rows are `ConfigCommandController`s whose `ConfigCommandsData`
  names their setting. Battle Mode gets a third choice; Cast Bars and Enemy ATB are copies of an
  On/Off row with setting types of their own, handled by hooks on the game's row set-up, Left/Right
  and help-line methods. They sit under one Extra Options row at the top of the list, in submenus
  (`Group` in the row table says which): Confirm swaps `commandList` for the submenu rows and again for a
  submenu's own, and Cancel swaps back a level. Setting types 7200-7399 are left to other mods' rows: until 0.5.132,
  Smart Auto-Battle's numbers were also another mod's, and the Extra Options row was missing beside it.
- `Limits.cs`: the limits are rows of the games' master table `game_constant_int` (`MAX_HIT_VALUE`, `MAX_HP`, `MAX_MP`), and
  9999 is also written into some damage calculators (`PrKit.NativeLiterals`). The kit's `WideNumbers` gives a damage number its
  fifth and sixth digit and writes HP and MP that don't fit their field smaller. With every cap on, nothing is changed.
- `BattleRewards.cs`: the games' result builder (`Genelate`) divides the EXP and levels the characters who end the battle
  standing. The options tell it a total that makes its shares the wanted ones, and level the others the same way after it.
- `PauseAtb.cs`: time is held while the game's queue of characters waiting for a command
  (`BattleProgressATB.battleATBOrderUiStack`) isn't empty or an action is being prepared, played or
  finished (`BattleActExection.GetStatingAct()`): every gauge increase (`ATBCalc`) is zero, the cast
  countdown (`UpdateChantTime`) and the status timers (`BattleConditionController.Update`, the part
  of the ATB update the game's own Wait skips in its menus) are skipped. A mod with a battle clock
  of its own can wait too: the held frame is in AppDomain data `pr.battle.timeHeldFrame` (Worlds
  Collide's SNES status clock reads it).
- `PrKit/AutoBattleSpeed.cs`: every frame `BattleController.UpdateBattle` sets `Time.timeScale` to the
  battle's game speed (`BattleOption.GetGameSpeed()`) times 1.5 while `BattleUIManager.IsAuto()`, and to 0
  while the battle is paused; a postfix puts the chosen multiplier in place of the 1.5 in the same frame,
  times Extra Battle Speed's multiplier in every battle, auto or not.
- `CastBars.cs`: the wait left on the character's chant (`BattleProgressATB.chantingInfo`) drawn on
  their ATB gauge (`BattlePlayerInfomationController.UpdateATB`).
- `EnemyAtb.cs`: each enemy's gauge (`gaugeStatusDictionary`) under its sprite, projected by the
  camera that draws it. The gauges are images in the battle UI's own canvas, just before the battle
  menus (`BattleUIManager.keyMenuParent`), so every menu window covers them. A defeated enemy keeps
  its gauge until its animator enters `DownStart` (the death animation).

No game files are in this repository.
