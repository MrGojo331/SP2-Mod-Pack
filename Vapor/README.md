# SP2 Vapour (experimental)

**Experimental:** still being tuned. The vapour shape is worked out from each jet's model and drag, and on some jets it sits in the wrong place or looks too thin. Part of the SP2 Mod Pack; needs **SP2 Mod Core**.

## Install
Run **SP2ModPack-Setup.exe** and tick this mod, or copy this folder into `BepInEx/plugins/` in the game folder (BepInEx 5 and **SP2 Mod Core** are needed too).

**Single-player only.** It switches itself off in any online session, whether you host or join, even before anyone else arrives.

Settings: `BepInEx/config/sp2.vapor.cfg`.

## What it does
The clouds are drawn with the game's own smoke plume:
- Transonic cone: a burst from behind the canopy between about Mach 0.88 and 1.03 (strongest near 0.97).
- Clouds over the wings and at the wing roots: from 2 g, full at 3.5 g. The wing clouds go away above about 18° angle of attack.
- Wingtip trails: above 3 g.

Craft that already have vapour built from exhaust pipes keep their own. Set `GamePlumes = false` for the older style.

Vapour is thickest in humid low air: full strength below 3 km, fading to none by 9 km. Other jets within 3 km get it too. Tune it in `[Vapor]` (Strength, GamePlumes, AiJets, MaxParticles).
