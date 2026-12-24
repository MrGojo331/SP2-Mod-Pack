# SP2 Graphics (experimental)

**Experimental:** new, and only tried on one PC so far. Part of the SP2 Mod Pack.

A better picture, and more fps if you want it, using effects that already ship with SimplePlanes 2 but are unused or turned low. It adds no shaders or textures. Needs only **SP2 Mod Core**.

## Install
Run **SP2ModPack-Setup.exe** and tick this mod, or copy this folder into `BepInEx/plugins/` in the game folder (BepInEx 5 and **SP2 Mod Core** are needed too).

## Use
Press **Backspace** in flight to open or close the Graphics window, and drag its title bar to move it. If the game uses that key, SP2 Mod Core picks a free one.

Only the picture changes, so it also works in multiplayer. It switches itself off in VR and in the targeting pod's view.

Settings: `BepInEx/config/sp2.graphics.cfg`.

## Picture
Pick **Natural**, **Vivid** or **Cinematic**, then move any slider: sharpness, contrast, color, warmth, glow, corner shadows, sun flare, light streaks, dark corners and film tone. Hold the compare button to see the game's own look. The HUD, helmet display and menus are drawn afterwards, so they aren't affected.

- Your brightness, saturation, bloom and ambient occlusion settings in the game still count: the mod adds to them.
- Corner shadows need Ambient Occlusion switched on in the game's settings.
- The sun flare is hidden behind solid things, at night, in fog and under thick cloud.

## Photo
**Blur the background** keeps your jet sharp and blurs what is far behind it. Outside cameras only.

## Performance
- **FSR upscaling** draws the world smaller (Quality 77%, Balanced 67%, Fast 59%) and sharpens it back up. It helps when the graphics card is the limit. While it is on it replaces the game's Resolution Scale, which comes back when you switch it off.
- **Sharper ground at shallow angles**: runways and terrain stay sharp into the distance.
- **Detail distance**: how far away objects keep their detailed models. Costs fps.
