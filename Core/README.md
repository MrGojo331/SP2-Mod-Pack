# SP2 Mod Core

The shared library for the SP2 Mod Pack. Every mod in the pack needs it, and the installer adds it automatically.

What it does:
- **Key check:** when you first fly, it checks every SP2 mod's keys against your game controls (remaps included) and against each other. A key that clashes is moved to a free key, saved in that mod's config and shown on screen.
- **Stick hook:** used by SP2 Avionics' pitch/roll inversion and by the SP2 Air Refuelling autopilot.
- **Camera and keyboard:** keeps the camera still while a mod window (mod menu, full map) or a floating panel is under the mouse, and stops the game reacting while you type in a mod's search box.
- **Messages:** the short messages in the middle of the screen.
- **Settings move:** the first time each mod runs, it copies its settings from the old all-in-one `sp2.avionics.cfg`.

It has no settings or keys of its own.
