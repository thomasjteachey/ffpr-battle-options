# Guide references and coverage

The in-game guide gives short directions for the current save. **Reveal** shows the specific answer for one row. The following external references contain spoilers.

| Profile | Published references | Checks added or corrected |
| --- | --- | --- |
| I | [Achievement guide](https://steamcommunity.com/sharedfiles/filedetails/?id=2576296631) and [late-game walkthrough](https://www.glorbo.tv/post/final-fantasy-i-pixel-remaster-walkthrough-part-11-the-ancient-sky) | Ship puzzle, locked doors, two rare encounters, party and collection targets |
| II | [Achievement guide](https://steamcommunity.com/sharedfiles/filedetails/?id=2599601129) and [bestiary locations](https://progameguides.com/final-fantasy/final-fantasy-2-pixel-remaster-bestiary-locations/) | Keyword follow-ups, optional forest, skill targets and a rare late encounter |
| III | [Achievement guide](https://steamcommunity.com/sharedfiles/filedetails/?id=3258543619) and [RPG Site walkthrough](https://www.rpgsite.net/feature/11553-final-fantasy-iii-walkthrough-where-to-go-missable-bestiary-entries-and-chests-step-by-step-guide) | Riding circuit, map visits, submerged destinations, spell purchases, optional duel and mastery |
| IV | [Achievement guide](https://steamcommunity.com/sharedfiles/filedetails/?id=3422443935), [summon guide](https://steamcommunity.com/sharedfiles/filedetails/?id=2673130485) and [completion notes](https://note.com/chiyokogame/n/nb37c9b01bb62?hl=en) | Corrected optional fight and trade directions, rare drops, five trials and a rare exchange |
| V | [Achievement guide](https://steamcommunity.com/sharedfiles/filedetails/?id=3708754395) and [walkthrough](https://rpg-guides.co.uk/final-fantasy/ff5/) | Eight independent piano stops, return performance, additional songs, learning, optional fights and all twelve pedestals |
| VI | [Walkthrough and achievements](https://steamcommunity.com/sharedfiles/filedetails/?id=2762645480), [optional content](https://steamcommunity.com/sharedfiles/filedetails/?id=2766204543) and [missable choices](https://rpg-guides.co.uk/final-fantasy/ff6/missables/) | Cliff choice, time-limited skills, optional reaction, recruitment, purchases, training, challenges and one-way exchange |
| Brave New World | [RetroAchievements guide and walkthrough](https://github.com/RetroAchievements/guides/wiki/~Hack~-Final-Fantasy-VI%3A-Brave-New-World-%28SNES%29) | Optional challenge conditions, cliff choice, points and equipment. SNES challenge rules are suggestions, separate from in-game completion. |
| T-Edition | [Event and quest walkthrough](https://solairerocks.github.io/FF6T-EditionResources/events.html) | Job order, outstanding deliveries, collecting payment, later assignments, timed patrol and training |
| Beyond Chaos | [Mode guide](https://github.com/subtractionsoup/beyondchaos/blob/master/README) and [flag overview](https://kainetertainment.home.blog/2022/07/20/ff6-beyond-chaos-snes/) | Run-specific advice for commands, treasure, equipment, spell learning, terrain and difficulty. Mode determines the route and finish. |
| Worlds Collide | [Character-gated checklist](https://gametips.binarynova.com/snes/ff6wc.html) | Directional clues for 62 named checks. The installed check table supplies gates, current positions and completion marks. |
| Career Day | [Newcomer guide](https://www.bigbridge.studio/cdwiki/doku.php?id=newcomer_guide) and [world and vehicle rules](https://www.bigbridge.studio/cdwiki/doku.php?id=career_day_details) | Starting supplies, return travel and grouping by reachable world. Track supplies the current seed's requirements. |

## What the guide can verify

* A route step uses the latest matching milestone. Optional paths and tips have their own conditions. Each story profile owns its completion tips. A reference for another edition can suggest a check, but its reward, cutoff or achievement may differ.
* A closing reminder can describe a choice or skill without a reliable learned flag. It disappears after the opportunity and never increments the missed counter. Only tracked events and pickups contribute to that count. Tips about mastery and long-term totals can stay visible after completion.
* Collection totals count distinct pickup flags. Several maps can share a flag and some optional pickups have no achievement credit. Use the game’s achievement screen for platform credit.
* Seed profiles use the active run. The original randomizer references describe routing and options. A seed may change the destination, reward or goal. Unknown checks retain the generic live guidance. No spoiler log is required.

## Maintaining the data

Edit the profile JSON, then run `python tools/missables.py all build` with extracted game data and the supported story overlays. The generator validates condition syntax, referenced scenario setters, inventory and enemy IDs. Check the resulting changes under `plugin/BattleOptionsPlugin/Missables` and run `dotnet run -c Release --project plugin/BattleOptions.Tests`.

For IV, the optional fight victories are S1:75 and S1:91. S1:71 and S1:85 are earlier conversations. For V, S1:220 through S1:227 identify individual instruments, while S1:219 records the last proficiency step. For VI, S2:199 ends the castle detour and S2:200 records its follow-up. Check later assignments against the script that grants credit. Accepting a job, reaching a destination and collecting payment can all set separate flags.
