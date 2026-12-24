# SP2 Mod Menu

A sandbox mod menu for SimplePlanes 2: spawn aircraft and ground units, build formations, change your loadout, cheats, time / weather / gravity, and AI wingmen with a radio menu. Part of the SP2 Mod Pack; needs **SP2 Mod Core**. (Formerly *SP2 Mission Tools* and *SP2 Loadout Manager*, now one mod.)

## Install
Run **SP2ModPack-Setup.exe** and tick this mod, or copy this folder into `BepInEx/plugins/` in the game folder (BepInEx 5 and **SP2 Mod Core** are needed too).

**Single-player only.** It switches itself off in any online session, whether you host or join, even before anyone else arrives. Anything you spawned is removed and all cheats are switched off.

Settings: `BepInEx/config/sp2.missiontools.cfg`. Keys: **Numpad Enter** (mod menu), **Caps Lock** (mod menu on the Loadout page), **Delete** (wingman radio).

## The menu

In flight, press **Numpad Enter** (press it again, or the red **X**, to close). The game keeps running, the mouse cursor is free, and the plane and camera ignore the mouse while the menu is open. The pages are listed on the left:

| Group | Page | What it does |
|---|---|---|
| Spawn | **Aircraft**, **Ground units**, **Formations**, **Spawned** | The vehicle placer and formation editor (below). |
| My jet | **Loadout** | Change what hangs on each pylon, then respawn in place (below). |
| My jet | **Player** | Cheats, service, teleport and speed (below). |
| My jet | **Radar signature** | Your jet's radar cross section from every direction, as SP2 Avionics models it, with a stealth on/off switch (needs SP2 Avionics). |
| World | **Time & weather** | Time of day, weather, time speed and gravity. |
| World | **Combat** | Clear the sky. |

Whatever is switched on (god mode, infinite fuel, time speed...) is listed under the page list.

### Player
- **God mode:** your jet takes no damage and doesn't explode, even when it hits the ground.
- **Infinite fuel**, and **infinite gun ammo and flares**. Missiles and bombs still leave the jet; use **Repair + rearm** to get them back.
- **Freeze jet in place:** holds the jet still in the air (good for screenshots). Switching it off gives back the speed it had.
- **Repair + rearm:** respawns a fresh jet right where you are, at your speed. **Refuel** fills the tanks. **Back to start** restarts at the level's start point.
- **Teleport:** +1 km, +5 km, straight to 3 / 10 / 15 km, or 10 / 50 km ahead, keeping speed and heading. With SP2 Avionics, **Shift + right-click** on the full map (M) teleports you over the clicked point.
- **Speed:** set any speed from 0 to 2,500 km/h along the nose, or stop dead.

### Time & weather
- **Time of day** slider plus Dawn / Noon / Sunset / Night.
- **Weather:** Clear, Clouds, Overcast, Rain, Storm and Fog, and whether the weather changes by itself.
- **Time speed:** x0.25, x0.5, x1, x2, x4.
- **Gravity:** 0 to 2 g, with Moon, Mars, Earth and Heavy presets.
- Time speed and gravity go back to normal with x1 / Earth, and when you leave the flight.

### Combat
- **Destroy all hostile aircraft**, **destroy every AI aircraft** (they explode where they are) and **remove everything I spawned** (it just vanishes).

### Loadout
Lists every pylon and detacher on your jet as a station (STA 1 = far left), with what hangs there now. **Caps Lock** opens the menu straight on this page.
- Pick a station, then a store. Left/right twins change together (`[Loadout] MirrorPairs`).
- The store list is everything carried on that pylon type by any craft in your Crafts folder and the stock craft. To add a new store, build it onto any plane once and save that plane.
- **APPLY** respawns your jet in place, at the same speed, with the new stores. This works in sandbox levels only. Your craft file is not changed.
- **Save preset** / **Load preset** keep one loadout per craft in `BepInEx/config/SP2Avionics/loadouts`.

## Vehicle placer

The **Aircraft**, **Ground units**, **Formations** and **Spawned** pages.

- **Aircraft page:** every craft in your library. Filter by **Search**, **Source** (all / my crafts / stock), **Folder** and **Tag**, and sort by name or newest. Choose **Enemy** or **Friendly** and a behaviour. **Combat** attacks the other side. **Cruise** just flies. **Buzz** makes close passes at you. **Kamikaze** tries to ram you. **Wander** flies to random points near you. **Land** heads for a runway. Set the altitude above ground and the speed.
- **Ground units page:** the game's own world objects: SAM launchers, SAM sites (three launchers and a laser turret), laser turrets that shoot down your bombs and missiles, AA tanks, APCs, a parked convoy, cars and trucks, trains, ships and carriers, the map's background aircraft, and structures. Filter by category, by **Armed only**, or by search. Ground units are hostile to every aircraft. Anything that can't be spawned on its own is dropped from the list the first time you try it.
- **Placing:** pick a heading (**Face me**, **My heading** or **Random**) and a **Formation** (the `<` `>` buttons; click the name to edit it). **Spawn ahead** puts the group the chosen distance in front of your jet. With **Click to place**, click the ground or sea in any camera view; hold Shift to keep placing and right-click to stop. **Place on the map** (with SP2 Avionics) opens the full-screen map to place ground units anywhere: click to place, right-click a unit to remove it. The game only keeps world objects near you, so units placed far away wait (shown faint on the map, "waiting" on the Spawned page) and appear when you get within range. Ground units use the same formations, so a Ring makes a SAM site and a Column makes a convoy.
- **Formations page:** there are 13 built-in shapes: Single, Pair, Vic, Finger four, Echelon right/left, Line abreast, Trail, Diamond, Box, Wedge, Column and Ring. The grid is a top view with forward pointing up and the leader marked LEAD. Click empty space to add a slot, drag a slot to move it, and right-click to remove it; the sliders set a slot's exact position and height (for stepped-down trail or slot positions). **Air spacing** and **Gnd spacing** set the size of one grid square. Editing a built-in shape makes a copy. **Save as new**, **Save**, **Delete** and **Mirror** manage your own shapes, which are kept in `BepInEx/config/sp2.avionics.formations.json`.
- **Formation flying:** with **Hold formation** on, wingmen fly their slots on the leader and work the throttle to stay there. **Form on my wing** (friendly only) puts the wingmen on *your* jet; slot 1 is you, and the button becomes **Join on me**. If you are still on the ground, they start overhead, circle, and join up once you are airborne; when you land, they go back to circling. Combat formations hold until the fight is close (**Break range** on the Spawned page, 10 km by default), a jet is hit, or the leader is lost. Then everyone breaks to engage. Each formation on the Spawned page has **Engage/Break**, **Rejoin** and delete buttons.
- **Spawned page:** everything you placed, with its distance. Delete one at a time, or delete all, all aircraft or all ground units. Units that are shot down drop off the list. While the panel is open, spawned units are marked on screen (red = enemy, blue = friendly).
- With SP2 Avionics installed, the radar, RWR, HUD and SMS work on spawned aircraft like any other AI, and friendly jets join the data link.

## Wingmen

Jets spawned with **Form on my wing** in the mod menu are your flight (Two, Three, Four...). Press **Delete** to open the radio menu, pick who (1 = whole flight, 2 = Two, ...; skipped with a single wingman), then the order:

1. **Attack my target**: they go after your selected target (air or ground) and rejoin when it is destroyed.
2. **Engage bandits**: free hunt.
3. **Cover me**: they stay on your wing but break on any hostile aircraft within 15 km of you, then come back.
4. **Rejoin**
5. **Change formation**: the next shape from the formation editor.
6. **Spread out** / 7. **Close up**: formation spacing.
8. **Orbit here**: circle 3 km around where you are now, high enough to clear the ground.
9. **RTB**: fly to an airfield and land (they leave the game once stopped).

Backspace goes back, Esc closes, and the menu closes by itself after 8 s. While it is open the number keys don't fire activation groups. Wingmen answer on the radio ("Two, engaging", "Two is hit!", "Two, Winchester"). Once you give an order, the flight stops breaking on its own and follows your calls.
