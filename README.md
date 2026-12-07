<p align="center"><img src="images/icon.png" width="96" alt="GardenMinimal icon"></p>

# GardenMinimal

A [Dalamud](https://github.com/goatcorp/Dalamud) plugin for FINAL FANTASY XIV that tracks and tends your
**Deluxe Garden Patches** from one small window.

## Features
- **Every patch at a glance:** the Free Company and private house patches, with each plant's stage, thirst, time left
  before it wilts and when it can be fertilized again. The last known state is kept while you are away.
- **One-click care:** tend, fertilize or harvest a whole patch (crossbred seeds included). The plugin walks there
  with vnavmesh, leaves the house or
  teleports to the estate first when needed.
- **Planting:** the same seed everywhere, A/B pairs for crossbreeding, or your own presets of 8 beds, picked by the seed
  you want to obtain. Beds are planted in the order that gives the most crosses. Replacing crops always asks first.
- **Overlay:** a small always-on line per watched patch, with quick tend, fertilize and harvest buttons.
- **Harvest while tending** (optional): the drop also picks the ready plants.
- **Chat reminders** before a plant wilts and when a plant is ready.
- **Restock from retainers:** missing seeds, soil and fish meal are withdrawn at a Summoning Bell (needs Allagan Tools).

## Installation
1. In game, open `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, add:
   ```
   https://raw.githubusercontent.com/YasWorks/GardenMinimal/main/repo.json
   ```
3. Tick the checkbox next to it and press **Save**.
4. Open `/xlplugins`, search for **GardenMinimal** and install it.

### Recommended plugins
| Plugin | Needed for |
| --- | --- |
| [vnavmesh](https://github.com/awgil/ffxiv_navmesh) | Walking to patches, the house exit and the Summoning Bell (required for automation) |
| Allagan Tools | Item counts on retainers and saddlebags, and restocking from retainers (optional) |

## Usage
- `/garden` or `/gm` opens the window.
- `/garden overlay` shows or hides the overlay.
- `/garden water` walks to your patches and tends every plant; `/garden tend` tends the patches within reach.
- `/garden stop` stops any running action (also the Stop button in the window and the overlay).

Automation stops on combat, zone changes it did not expect, errors or `/garden stop`.
It never removes a crop unless you ask for it with Shift/Ctrl+click or confirm a replacement.

## Status
Tested on the English client with Deluxe Garden Patches. Other client languages read the game's own texts and should
work, but they are not tested yet.

## Disclaimer
Third-party tools are against the FINAL FANTASY XIV Terms of Service, and this plugin automates game actions.
Use it at your own risk. This project is not affiliated with Square Enix.

## License
[AGPL-3.0](LICENSE). Crossbreeding data comes from a third-party MIT project; see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Gardening timings are community data from ffxivgardening.com.
