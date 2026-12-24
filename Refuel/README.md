# SP2 Air Refuelling

Tanker cues, a capture assist and a full air-refuelling autopilot for SimplePlanes 2. Part of the SP2 Mod Pack; needs **SP2 Mod Core**.

## Install
Run **SP2ModPack-Setup.exe** and tick this mod, or copy this folder into `BepInEx/plugins/` in the game folder (BepInEx 5 and **SP2 Mod Core** are needed too).

**Single-player only.** It switches itself off in any online session, whether you host or join, even before anyone else arrives.

Settings: `BepInEx/config/sp2.refuel.cfg`. Key: **0** (top row).

**Tanker.** With no tanker within 30 km, the 0 key calls a tanker in 1 km ahead of you. Which kind depends on your jet (`[Refuel] TankerType = Auto`):
- **Boom** for USAF receptacle types: F-16 (and the Adder), F-15, F-22, F-35A, A-10, F-117, F-4, bombers and transports. Jets the mod doesn't recognise also get the boom, since its virtual receptacle fits anything.
- **Hose and basket** for probe types: F/A-18 (and the Super Wasp), F-35B/C, Harrier, F-14, Rafale, Typhoon, Gripen, Tornado, Su-, MiG-, helicopters, and any jet that carries a refuelling-probe part.
- The type is read from the craft's name and file name. The log says which one it chose ("takes fuel by boom/hose"). Set `TankerType` to `Boom` or `Drogue` to force one.
- If the tanker nearby is the wrong kind for your jet, the 0 key calls the right one, and the assist and autopilot use it.

The two tankers:
- The mod's **boom tanker**: the game's tanker with four jet engines and a flying boom under the tail. It flies at `[Refuel] BoomTankerSpeed` (default 150 m/s indicated, range 90-190). Its propliner airframe tops out near 115 m/s on four jets alone, so the mod gently pushes it along its flight path (up to about 0.25 g) to hold that speed. It spawns at least 1500 m above the ground under you. Fuel goes through a virtual receptacle on top of your jet's spine, about a third of the way back from the nose, so you fly under the boom tip. This works for every jet, with or without a probe.
- The mod writes the boom tanker to the game's Crafts folder as `__sp2avBoomTanker__.xml` when the game starts. The double-underscore name keeps it out of your craft list.
- The **hose tanker** is the game's own. It flies at 55-125 m/s, so slow down to its speed.

**Assist.** Near the tanker you get:
- a marker on the basket and on your probe;
- UP/DOWN, LEFT/RIGHT and FWD/AFT cues, with distance and closure;
- CONTACT, fuel flow and percent full.

Jets without a refuelling probe get a virtual one just right of the nose (`[Refuel] ProbeOffset`).

**Autopilot.** Within about 4 m of the basket, a gentle capture assist pulls the probe into the basket. Within 1.5 m (5 ft) it locks on: the jet is held on the basket and matches the tanker until the autopilot disconnects, you take the stick, or (flying yourself) you pull the throttle to idle. While the autopilot closes on the tanker, the same setting also gives a virtual speedbrake (up to about 0.15 g, only while the throttle is at idle and the jet is closing too fast), because jets at idle slow down too gently to stop behind the basket (`[Refuel] CaptureAssist`, 0 = off).

Press 0 again for the autopilot. It runs the whole sequence:
1. A short pitch/roll check (once per jet).
2. Join-up behind and below the tanker.
3. Pre-contact.
4. Contact and refuelling until full.
5. Disconnect, then it gives you control back.

Any stick input also takes over. If any part of the jet gets within 3 m of the tanker, or the probe overruns the basket, it breaks away back and down, then tries again. Lower `[Refuel] Gain` if it wobbles.
