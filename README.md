# SP2 Mod Pack

Fighter-jet avionics and sandbox tools for **SimplePlanes 2**: a working radar, HUD and helmet display, cockpit screens, a targeting pod, a full-screen map, air refuelling, a spawner and mod menu, and optional graphics and vapour effects. One installer, and you tick only the parts you want.

### [Download the latest installer](https://github.com/MrGojo331/SP2-Mod-Pack/releases/latest)

![An F-16 low over the sea, with the map, RWR and radar panels on the right](docs/images/graphics-and-panels.jpg)

## What's in it

| Mod | What it adds |
|---|---|
| **SP2 Avionics** | Radar, radar warning receiver (RWR), maps, HUD and helmet display, cockpit screens, targeting pod with FLIR, stealth and radar cross-section, jamming, GPS and data link |
| **SP2 Air Refuelling** | Calls a tanker, guides you in, or flies the whole refuelling for you |
| **SP2 Mod Menu** | Spawner, formations, loadout editor, cheats, time / weather / gravity, AI wingmen |
| **SP2 Graphics** (experimental) | Sharper picture, color and light settings, photo background blur, FSR upscaling for more fps |
| **SP2 Vapour** (experimental) | Vapour cones near Mach 1, clouds over the wings, wingtip trails |
| **SP2 Mod Core** | Shared code the others need. Installed automatically |

They work with stock and custom jets, and they are for **single-player only**: they switch themselves off in any online session, whether you host or join. The one exception is SP2 Graphics, which only changes your own picture.

## Install

You need SimplePlanes 2 on Windows. The installer adds the mod loader (BepInEx 5) for you if you don't have it.

1. **Close SimplePlanes 2.**
2. Download **SP2ModPack-Setup-1.2.1.exe** from the [latest release](https://github.com/MrGojo331/SP2-Mod-Pack/releases/latest).
3. Run it. It finds the game in your Steam libraries; if it doesn't, press **Browse** and pick the folder that holds `SimplePlanes 2.exe`.
4. Tick the mods you want. Graphics and Vapour are experimental, so they start unticked.
5. Press **Install**, then start the game.

> **Windows may say it "protected your PC".** The installer isn't code-signed, so Windows doesn't recognise it. If you downloaded it from this page and want to go ahead, choose **More info**, then **Run anyway**. If you'd rather not run it, use the manual install below or build it yourself from the source.

**Change, update or remove:** run the installer again. It shows what's installed: tick to add, untick to remove, then press **Apply changes**. To update, run the newer installer. **Uninstall everything** removes all the mods, and BepInEx too if nothing else uses it. Your settings are kept.

### Manual install
1. Install [BepInEx 5 (x64)](https://github.com/BepInEx/BepInEx/releases) into the game folder, and run the game once.
2. Download **SP2ModPack-1.2.1-manual.zip** from the [latest release](https://github.com/MrGojo331/SP2-Mod-Pack/releases/latest) and unzip it into the game folder, so its `BepInEx` folder merges with yours.
3. In `BepInEx/plugins`, delete the folders of any mods you don't want (`SP2Graphics` and `SP2Vapor` are the experimental ones). Keep `SP2ModCore`.

## A closer look

**Cockpit screens.** The jet's own screens get radar, map, RWR, weapons and navigation pages, picked with the buttons around each screen. The HUD is drawn on the HUD glass.
![F-16 cockpit on the runway with radar, map and RWR pages](docs/images/cockpit-displays.jpg)

**Targets on the HUD.** Launchers and tanks ahead are boxed, with their range.
![Cockpit view with enemy ground units boxed on the HUD](docs/images/hud-targets.jpg)

**Helmet display.** Speed, altitude and heading stay in view wherever you look.
![Looking to the side with the helmet display on](docs/images/helmet-display.jpg)

**Full-screen map (M).** Set markpoints, and place SAM sites, tanks and convoys by clicking the map. Stealthy jets can get closer before a SAM radar sees them.
![Full-screen map with the list of ground units to place](docs/images/map-placing.jpg)

**Mod Menu (Numpad Enter).** Spawn any craft as friend or enemy, change your weapons, teleport, set the weather and more.
![Mod Menu open on the aircraft spawner](docs/images/mod-menu.jpg)

**Vapour (experimental).** Clouds form over the wings in hard turns, with a cone near Mach 1.
![F-16 with vapour over the wing](docs/images/vapour.jpg)

Each mod has its own page with every feature and setting: [Avionics](Avionics/README.md), [Air Refuelling](Refuel/README.md), [Mod Menu](MissionTools/README.md), [Graphics](Graphics/README.md), [Vapour](Vapor/README.md), [Core](Core/README.md).

## Default keys
| Key | Mod | Action |
|---|---|---|
| Insert / Home / Page Up | Avionics | Radar / RWR / map |
| End / Page Down | Avionics | Radar range / map range |
| Numpad 8 / 5 / 2 | Avionics | Radar mode / lock / next contact |
| Numpad / | Avionics | HUD and helmet display |
| Numpad . / = / - | Avionics | GPS markpoint / next / previous steerpoint |
| Scroll Lock | Avionics | HSD panel |
| M | Avionics | Full-screen map |
| Pause | Avionics | ECM |
| Up / Right / Down / Left arrow | Avionics | Targeting pod: show or hide / lock / point at target / FLIR or color |
| Numpad * / Numpad 0 | Avionics | Invert pitch / roll |
| 0 (top row) | Air Refuelling | Call a tanker / autopilot on-off |
| Numpad Enter | Mod Menu | Mod menu |
| Delete | Mod Menu | Wingman radio |
| Caps Lock | Mod Menu | Mod menu, Loadout page |
| Backspace | Graphics | Graphics window |

When you first fly, SP2 Mod Core checks all of them against your game controls and against each other, and moves any clashing key to a free one.

To change a key or any other setting, close the game and edit the mod's file in `BepInEx/config`: `sp2.avionics.cfg`, `sp2.refuel.cfg`, `sp2.missiontools.cfg`, `sp2.graphics.cfg` or `sp2.vapor.cfg`.

## If something goes wrong
- **No mods in the game:** run the installer again and check that it shows them as installed, in the right game folder.
- **A key does nothing:** the key check may have moved it. The message on screen when you first fly says where, and the mod's settings file has the current key.
- **The targeting pod window is empty:** your jet needs the game's targeting pod fitted.
- **A game update broke something:** the mods hook into the game, so an update can break them until they are updated too. Unticking a mod in the installer removes it.
- **Anything else:** [open an issue](https://github.com/MrGojo331/SP2-Mod-Pack/issues) and say what you did, which jet you flew and which mods you have. Attaching `BepInEx/LogOutput.log` helps a lot, but check it for anything private first, such as folder names with your name in them.

## Known bugs
- **New in 1.2.1, barely tested:** the single-player lock hasn't been tried in a real online session yet, and the wingman takeoff fix hasn't had much flying. Please report it if a mod stays on online, or if wingmen still crash.
- **Vapour** (experimental): on some jets the cone, wing clouds or trails sit in the wrong place or look too thin.
- **Graphics** (experimental): only tried on one PC so far. FSR upscaling and the sun flare have had the least testing.
- **Backspace does two things in the wingman radio menu:** it goes back a step and also opens the Graphics window, if you have both mods. To avoid it, change `OpenKey` in `sp2.graphics.cfg`.
- **Custom jets:** not every craft has been tried. On some, the HUD or cockpit screen pages may be missing or out of place.
- **SAM radar and FLIR** are new and still being tuned. FLIR heat is an estimate, because the game has no real temperatures.
- **Refuelling autopilot:** it can wobble or need more than one try on some jets. Lowering `Gain` in `sp2.refuel.cfg` helps with wobble.
- **Lots of AI jets** slow the game down and can crash it. The spawner stops at 24 (`MaxAircraft` in `sp2.missiontools.cfg`); lower it if you have trouble.
- **Changing your loadout in flight** works in sandbox levels only.

Found another one? [Open an issue](https://github.com/MrGojo331/SP2-Mod-Pack/issues).

## What's new
### 1.2.1
- **Single-player only, properly:** every mod except SP2 Graphics now switches off in any online session, whether you host or join, even if you're alone in the lobby. Before, some parts (stealth, jamming, missile changes) could keep working online. If a session goes online while you fly, spawned jets and units are removed and cheats are switched off.
- **Fixed: wingmen crashed when you spawned them from the runway.** They now start overhead, circle, and join you after takeoff. When you land, they go back to circling.
- "Orbit here" and spawned aircraft keep clear of hills.
- Added a list of known bugs.

### 1.2.0
- **SP2 Graphics** (new, experimental, unticked in the installer): Backspace opens a window with picture settings, ready-made looks and FSR upscaling.
- **SP2 Vapour** (still experimental, unticked in the installer): redone with the game's own smoke plume, for a cone near Mach 1, clouds over the wings and wingtip trails.
- **Targeting pod** with FLIR: a pod window with zoom, tracking, and white-hot, black-hot and color views.
- **SAM sites use radar**: they search, track and then fire, and a stealthy jet gets closer before they see it.
- The **Radar signature** page works without any other aircraft around.
- Fixed: placing ground units from the map spawned nothing.
- Fixed: the key check now also catches two mods using the same key.

### 1.1.0
- **Mod Menu** (replaces the spawner and the separate Loadout Manager): spawner, formations, loadout editor, cheats, time / weather / gravity, and a **Radar signature** page that shows your jet's radar cross section from every direction, with a stealth on/off switch.
- **Full-screen map** (M): real terrain, pan and zoom, markpoints, steerpoint list. With the Mod Menu installed, place ground units by clicking the map; units far away appear when you get close.
- The mod windows have a new look that matches the game. The plane and the camera ignore the mouse while a window is open.
- Fixed: menu text could show the wrong words; the key check no longer warns about keys that only work in the designer.

## Build it yourself
You need the .NET SDK (8 or later) and the game with BepInEx 5 installed, because the mods compile against the game's own DLLs.

```
dotnet build Installer -c Release         # every mod + the installer -> dist\SP2ModPack-Setup-<version>.exe
dotnet build Avionics -c Release          # one mod, copied straight into your game
```

If your game isn't in the default Steam folder, add `-p:GameDir="D:\path\to\SimplePlanes 2"`, or set `GameDir` in a `Local.props` file next to `Mods.props`.

| Folder | Contents |
|---|---|
| `Core`, `Avionics`, `Refuel`, `MissionTools`, `Vapor`, `Graphics` | the mods, one project each |
| `Mods.props` | shared build settings and game references |
| `Installer` | the installer; `ThirdParty/BepInEx` is the bundled mod loader with its licences |

## Licence and credits
- The mods and the installer are under the [MIT licence](LICENSE).
- The installer bundles [BepInEx](https://github.com/BepInEx/BepInEx) 5.4.23 (LGPL-2.1) with HarmonyX, Harmony, MonoMod and Mono.Cecil (MIT). Their licences are in `Installer/ThirdParty/BepInEx/BepInEx/licenses` and are installed to `BepInEx/licenses`.
- `Refuel/Craft/__sp2avBoomTanker__.xml` is an edited copy of the tanker craft that comes with SimplePlanes 2. It isn't covered by the MIT licence; the original belongs to Jundroo.
- This is an unofficial fan project. It isn't made or endorsed by Jundroo, the developers of SimplePlanes 2.
