# Interface packs for Extra Options

FFI–VI Pixel Remaster offer the same **Configuration → Interface Style** choices. **Default** uses the game's own layout and windows. **FF4 SNES**, **FF5 SNES** and **FF6 SNES** adapt the window frames and panel arrangements to the current game's own commands and statistics. Bundled fonts appear in the game's **Font Style** setting alongside its original choices.

Copy `amber.example.json` into `BepInEx/config/BattleOptions/Interfaces` for the game you want, then start the game and select **Amber Windows**. To share an interface, distribute your own JSON file. The loader reads `.json` files at startup. A pack can omit properties it does not customize. Omitted values use the FFVI style. The `id` is saved across sessions, so choose a stable lowercase ID such as `yourname.amber`. IDs `pr`, `ff6`, `ff5` and `ff4` are reserved.

| Section | Properties |
| --- | --- |
| Root | `version` (1), `id` (2–48 characters), `name` (max 28 characters) |
| `frame` | `edge` (`Rounded` or `Pixel`); `top`, `bottom`, `highlight`, `shadow` (`#RRGGBB`); `radius` (0–36 for `Rounded`), `thickness` (4–18), `bands` (1–64; 1 means a flat fill) |
| `battle` | `layout` (true or false), `command` (`Inset`, `LeftOverlay`, `Raised` or `Center`), `enemyWidth` (0.30–0.48 of the HUD), `commandWidth` (0.44–0.62 for `Center`, 0.70–1.0 otherwise), `height` (1.0–1.3 times the native HUD) |
| `field` | `roster`, `splitCounters`, `wideItems`, `descriptionAboveItems`, `splitItemHeader`, `wideConfig` (true or false), `rail` (`Standard`, `Staggered` or `Jobs`), `configurationHeader` (`Inset`, `Centered` or `Corner`), `rosterWidth` (0.69–0.79), `railHeight` (0.57–0.72), `timeHeight` (0.11–0.19), `widePages` (true or false: every other submenu fills the screen without the command list), `titles` (page → `left` or `right` tab, pages `Equip`, `Status`, `Magic`, `Save`, `Job`, `Abilities`), `titleNames` (page → tab text, max 12 characters), `arrangement` (`ff4`, `ff5` or `ff6`: places Status, Equip and Save panels as that SNES game does, with its own tab; a panel is never sized below its text), `transition` (`None`, `Wipe`, `Cut` or `Fade`: how a submenu opens, as FF IV, V and VI do; input is never blocked) |

`layout`, `roster`, `wideItems` and `wideConfig` switch individual screens between the theme's layout and the original layout. The palette still applies. `LeftOverlay` and `Inset` cover the enemy list while choosing a command. `Raised` leaves that list visible. `Center` splits the left side between enemies and commands. `Staggered` widens the lower counters, and `Jobs` also puts Job and Ability in their own top-right panel when the game offers those commands.

Invalid packs are reported in `BepInEx/LogOutput.log`. If a selected pack is missing or invalid, the game uses Default until it is available again.
