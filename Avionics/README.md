# SP2 Avionics

Radar, RWR, tactical map, HUD and helmet display, cockpit MFD pages, realistic missile locks, radar cross-section and stealth, targeting pod with FLIR, ECM, GPS and data link for SimplePlanes 2.

A BepInEx 5 plugin for any aircraft you fly in single-player. Part of the SP2 Mod Pack; needs **SP2 Mod Core**.

| Display | Position | What it shows |
|---|---|---|
| **Radar** (heading-up) | bottom-left, or the left MFD | An F-16 style fire-control radar with three modes. **RWS** scans ±60° and shows contacts as bricks where the beam last saw them. **TWS** scans ±30°, faster, and keeps track files (position and heading) on what it sees. **STT** locks one target and tracks it continuously. The radar only sees what a real one would: targets within range (scaled by their radar signature), inside ±60° of the nose, not hidden behind terrain and not in the Doppler **notch** (flying beam-on to you with ground behind them). A diamond marks the STT target and a circle marks the selected target. The footer shows STT data or events such as LOCK LOST - NOTCH. |
| **RWR** | bottom, next to the radar | What is tracking or locking you, by direction. **F** = fighter radar, **S** = SAM launcher, **A** = AAA/APC, **M** = missile in flight, **U** = unknown. Ground radars show green while they only search, yellow once they track you, and with a diamond when they are about to fire. Status reads CLEAR, SEARCH, TRACKED, LOCK or MISSILE. It chirps on a new contact, beeps on a lock and beeps fast when a missile is inbound. |
| **Tactical map** (north-up, square) | top-right | Range rings with distance labels, and real terrain under you, from a top-down camera that refreshes twice a second. On top of it: your position and heading, a 20-minute breadcrumb trail, air contacts (triangles), ground targets (squares), GPS steerpoints (the active one is a cyan diamond with a line to it) and RWR threat positions (red X). Aircraft appear only when your radar, the data link or your eyes (8 km) know about them; a ring around a triangle means it is known only through the data link. Set `[Map] ShowAllContacts = true` to see every aircraft. Clouds are kept off the map. |
| **Full map** (press **M**) | full screen | A large map window in the game's own style.<br>• Real terrain under the same symbols as the tactical map, plus aircraft names and relative altitudes.<br>• Drag to pan, use the mouse wheel to zoom (2–200 km across) and right-click to drop a markpoint. Click a steerpoint to make it active.<br>• Side panel: your position, the bearing, range and coordinates under the cursor, view options and the steerpoint list (click one to jump to it).<br>• **Place ground units** (needs the SP2 Mod Menu): switch it on in the side panel, or press **Place on the map** on the Mod Menu's Ground units page. Pick a unit, heading and formation, then click the map to place the group (it previews where each unit will go). Right-click a unit to remove it. Units placed far away wait and appear when you get within range.<br>• The game camera ignores the mouse while the map is open. |
| **HSD** (heading-up) | cockpit MFD (**HSD** button), or Scroll Lock outside the cockpit | Horizontal situation display: GPS steerpoints (airfields = circles, carriers = squares, markpoints = X), a line to the active one with bearing, range and time to go, and your GPS position. It also shows the data link picture: friendly aircraft (green circles with their names), the tracks they share (hollow circles), your own radar tracks (triangles) and RWR threats. Ranges 10 to 320 km. |
| **Targeting pod** (**Up arrow**) | floating window | A better picture and controls for the game's targeting pod, on jets that carry one. Click in the window to look there and lock on, right-click to let go, mouse wheel to zoom. It tracks moving targets, points at the active steerpoint or your target, and shows FLIR (white hot or black hot) or color. Set `[TargetingPod] Improved = false` for the game's own pod. |
| **HUD** (F-16 style, green) | cockpit view, on the plane's own HUD glass | Pitch ladder that lines up with the real horizon, flight path marker, heading tape, airspeed and altitude tapes, Mach, G and max G, angle of attack, vertical speed, radar altitude, bank scale, master mode, selected weapon and ammo, chaff and flares, throttle and fuel. It shows a target box with lock progress and a SHOOT cue, a gun lead pipper, and GEAR, PULL UP and BINGO warnings. |
| **Helmet display** | anywhere you look | Brackets with range on aircraft in view. The current target gets a box, or an arrow when it is off screen. Red circles or arrows mark inbound missiles. In external camera views a small data block shows speed, altitude, heading, G and Mach. |
| **Cockpit MFDs** | the plane's own MFD screens, cockpit view | In cockpit view (F1) the radar, map and RWR draw on the cockpit's MFD screens (left to right: RADAR, MAP, RWR) and the floating panels hide. The pages are part of the MFD's own menu: the game's **MENU** page gets **RDR**, **MAP** and **RWR** buttons along the top, next to TGP, FLT, ACT and WPN. On a mod page the top buttons are **MENU** (back to the game's menu), **RDR**, **MAP** and **RWR**, the top right one is **SMS** and the top left one is **HSD** (the lit one is the current page), and on RADAR and MAP the bottom buttons **RNG-** / **RNG+** change the range. In outside views the floating panels return. |

## Install
Run **SP2ModPack-Setup.exe** and tick this mod, or copy this folder into `BepInEx/plugins/` in the game folder (BepInEx 5 and **SP2 Mod Core** are needed too).

**Single-player only.** It switches itself off in any online session, whether you host or join, even before anyone else arrives.

## Keys (change them in `BepInEx/config/sp2.avionics.cfg`)

| Key | Action |
|---|---|
| Insert | Show or hide the radar |
| Home | Show or hide the RWR |
| Page Up | Show or hide the map |
| End | Cycle radar range: 5, 10, 20, 40, 80 km |
| Page Down | Cycle map range: 5, 10, 20, 40, 80 km |
| M | Open or close the full map |
| Numpad 8 | Radar mode: RWS / TWS |
| Numpad 5 | Radar lock (STT) on the selected target, or unlock |
| Numpad 2 | Select the next radar contact |
| Numpad / | Show or hide the HUD and helmet display |
| Numpad . | GPS markpoint: marks the selected target, or the ground under you |
| = / - | Next / previous steerpoint |
| Scroll Lock | Show or hide the floating HSD panel |
| Up arrow | Show or hide the targeting pod window |
| Right arrow | Pod: lock on to what is in the middle, or let go |
| Down arrow | Pod: point at the steerpoint, then the target, then straight ahead |
| Left arrow | Pod picture: FLIR white hot, FLIR black hot, color |
| Pause | ECM (jammer) on or off (also the **ECM** button on the MFD SMS page) |
| Numpad * / Numpad 0 | Toggle pitch / roll inversion |

SimplePlanes 2 doesn't use any of these keys. **Don't use F1-F12.** The game binds F1-F11 to cameras, quicksave, screenshot mode, the damage view and **F10 = Self Destruct**, and F12 is the Steam screenshot key.

When you first fly, SP2 Mod Core checks every mod's keys against your live control bindings (remaps included) and against each other. A key that clashes is moved to a free one, saved in the config and shown on screen.

## GPS and data link

**GPS.** Every airfield on the map (the game's runway start locations) and every carrier is a steerpoint, and the nearest one is selected when you spawn. Step through them with **=** and **-**, or the HSD page's **STP+** / **STP-** buttons. **Numpad .** (or **MARK**) adds a markpoint. If a target is selected it marks the target's position (TGT MK), otherwise the ground under you. **DEL** removes the active markpoint; airfields can't be deleted. Markpoints are saved per map in `BepInEx/config/sp2.avionics.steerpoints.json`.

The active steerpoint shows as a diamond on the HUD and helmet over its real position. Its number, name, range and time to go show under the altitude data. The GPS position is shown in degrees and minutes. The game's world is flat, so these are distances north and east of the map's origin, at 1852 m per minute of arc.

**Data link.** Every friendly aircraft (for example wingmen spawned with the SP2 Mod Menu) joins the network:
- **Its position is always shared**, shown as green circles on the HSD and radar.
- **It reports the aircraft its own radar sees:** 60 km against a fighter-sized target, inside ±60° of its nose, blocked by terrain.
- **AWACS:** craft whose names contain AWACS, E-3, E-2, E-7, Sentry, Hawkeye or Wedgetail see all round out to 250 km.

Shared tracks appear as hollow circles on the radar scope and the HSD and get helmet boxes. Missiles still need your own radar (TWS or STT) to launch. Switch the link off with the HSD page's **DL** button or `[DataLink] Enabled`.

## ECM (jamming)

Every jet has a built-in jammer: press **Pause** (or the **ECM** button on the SMS page). While it is on:

- Enemy radars get your bearing but not your range until they **burn through**: airborne radars and radar missiles inside about 35% of the range they would normally see you at, ground radars (SAM sites, AA tanks) inside about 50%. SAMs hold fire, and enemy radar missiles can't lock until then.
- Radar missiles already guiding on you beyond burn-through can lose you (semi-active about 25% a second, active about 10%).
- A jammer is a beacon: **ECM cancels your stealth**. In a stealth jet you are usually better off with it off.
- The HUD and helmet show **ECM**, the RWR footer shows **ECM ON**, and the SMS page's RCS line says what it costs you.

Some enemy jets jam you too (a share of hostile jets set by `EnemyJammerChance`, plus any named in `EnemyJammers`), within 100 km. Your radar can't range them until you burn through: they show as a dashed **J strobe** at their bearing on the radar scope, the RWR shows a **J**, and the data link can't see them either. Close in and they become normal contacts. Settings are in `[ECM]`.

## Screens built from labels (F-15EX and similar)
Some crafts have no MFD parts. Their screens are text labels framed by two columns of cockpit buttons, like the F-15EX's large area display. The mod finds such screens from the button columns and puts its pages on them:
- A wide screen is split into two halves. Each half shows its own page; the defaults are the first two entries of `[MFD] DefaultPages`.
- **Choosing a page:** click the buttons on a half's outer edge. From the top: RDR, MAP, HSD, RWR, SMS (plus a page from another mod, if one adds one). The bottom button, OFF, gives that half back to the craft's own display.
- **Page controls:** each page's controls are touch keys along the bottom and top edges of the screen: RNG-/+, mode, lock, steerpoints, weapons and ECM.
- The craft's own labels under a page are hidden while the page shows. In outside views they show again.
- In a two-seater, each cockpit gets its own screen.
- If a craft's main cockpit part sits away from the pilot (the F-15EX's is a flight computer in the nose), the HUD glass and label HUD are found from the pilot's seat instead.

## More

- **Real radar tracking** (`[Radar] RealTracking`, on by default): your radar missiles depend on your radar. AIM-120 style active-radar missiles can lock any target your radar currently sees, in any mode, and anywhere inside the radar's scan limits (the radar cues the missile, so its own narrow seeker cone doesn't matter before launch). The lock is quickest from STT (about 0.5 s), then a TWS track (about 1.5 s), and slowest from a plain RWS contact (the game's normal rate). Semi-active missiles need STT before launch and all the way to impact: break the lock and the missile goes ballistic. IR missiles and guns are unchanged. The HUD and helmet only show aircraft your radar knows about, or ones within 8 km (visual range). On the RDR MFD page the bottom buttons are mode (RWS/TWS), RNG-, RNG+ and LOCK/UNLK, with NEXT on the right side. Tuning: `DetectionRangeKm`, `NotchSpeed`, `TwsHalfAngle`.
- **Helmet HUD** (`[HUD] HelmetHud`): in cockpit view, a JHMCS / F-35 style helmet display follows your head wherever you look. It shows speed and altitude boxes, heading tape, Mach / G / AoA / VS, master mode, weapon and countermeasures, target range and closure with LOCK / SHOOT cues, and a lock ring on the target. It also draws a world-locked horizon, the jet's nose cross and flight path marker, and a small attitude ball when you look more than 30° off the nose. Inbound missiles and threats still get boxes and edge arrows. With `HelmetBlankInHud` on, it hides while you look through the jet's own HUD; set it to `false` to keep it on all the time (handy in the F-35B).
- **Pitch / roll direction** (`[Controls]`): the game has no invert option for keyboard or gamepad, so the mod can flip either axis for your jet. In flight, **Numpad \*** toggles pitch and **Numpad 0** toggles roll; a message shows the new setting, and it's saved (`InvertPitch` / `InvertRoll`, both off by default). Autopilot and scripted inputs are left alone.
- **Radar cross section** (`[RCS]`): the game gives each aircraft one radar signature (total part drag plus wing area), the same from every direction. The mod treats that as the jet's average size and works out what each radar actually sees from where it is:
  - **Conventional jets** are smallest nose-on (about half the average) and biggest broadside (about 4×). The tail is bigger than the nose because of the engine exhaust, and the wing planform makes them large from above or below (3×). Lowered gear adds 50%.
  - **Stealth jets** (names in `[Stealth] Crafts`: `YF-23 Black Widow`, `F-35`, `F-22`, `F-117`, or anything with "Stealth") are about 1% of the average from the front. They spike about 45° off the nose and tail, where the wing and tail edges line up, and reach about 25% broadside. Open weapon bays multiply it by 6 and lowered gear by 4. A bay counts as open when the craft variable `WeaponBay` is on, or failing that any variable with "Bay" in its name (but not "Angle"); otherwise, when a weapon is selected. Enemy stealth jets get the same treatment.
  - **Detection range** follows the radar equation: range ∝ RCS^¼. A stealth jet nose-on is seen at about a third of the normal range.
  - **Who it affects:** your radar, the data link, every radar missile's lock rate and lock range (yours and the enemy's), and ground radars. SAM launchers, SAM sites, AA tanks, APCs and warships need about 3 seconds in sight of you to build a track. Without one they don't aim or fire, and a missile on its way loses its guidance about 3 seconds after the track is broken; chaff works on it too. Your RWR hears them about twice as far away as they see a normal jet. The full map and the tactical map draw a ring for each one: inside it, it sees you as you are flying now (stealth, aspect, bays, gear, ECM). Within 1 km the crew sees you by eye. Settings are in `[GroundRadar]`. Ground radars also lose you in the Doppler notch when you fly beam-on to them below 1 km above the ground (`GroundRadarNotch`).
  - **Displays:** the SMS page shows your own RCS in m² from the nose, side and tail (5 m² = a normal fighter). In STT the radar footer shows the target's aspect: HOT, FLANK, BEAM or DRAG.
  - **What isn't changed:** chaff and anything else that doesn't know where the radar is still use the all-round value, which is multiplied by `RcsBaysClosed` (0.10) or `RcsBaysOpen` (0.40) for stealth jets. IR missiles still see your engines.
  - **Turning it off:** `AspectDependent = false` goes back to the game's single value.
- **SMS (stores) page**: press **SMS** (top-right bezel button, on the MENU page and on every mod page). It shows a top view of the jet with each station's weapon (120 = active radar, 7 = semi-active, 9 = IR, BMB, RKT…). The selected weapon is cyan and empty stations are grey. The side buttons select the weapon (the lit one is selected). If a weapon doesn't match the master mode, A-A or A-G switches to suit it. Below the planform: seeker type, lock status (NEED STT, NO RADAR CONTACT, LOCKING %, LOCKED), launch zone (RMAX / RNE / RMIN), range and time of flight, plus gun rounds and countermeasures.
- **Launch zone (DLZ)**: with a missile selected and a radar-known target, the HUD shows an F-16 style range scale left of the altitude tape. The top tick is Rmax, the thick bracket runs from Rne (no-escape range) down to Rmin, and the caret is the target's range, with closure speed and time of flight. **SHOOT** flashes only when the missile is locked *and* the target is inside the zone; it flashes faster inside Rne. The zone comes from a fly-out estimate using the missile's speed, burn time, lock range and altitude, so treat it as a guide.

- **MFDs on any plane:** the pages work on every craft with the game's MFD part, stock or custom . Every MFD runs the same game program, so RDR / MAP / RWR / SMS always appear on its MENU page. MFDs that finish loading late are picked up again, screens destroyed in combat are dropped, and if every MFD is lost the floating panels come back. Planes without MFDs use the floating panels.
- **Moving the floating panels:** drag a panel (radar, RWR, map, HSD) by its title bar to put it anywhere on screen; right-click the title bar to send it back. Positions are saved in `[Display] PanelPositions` (clear it to reset them all); `LockPanels = true` stops dragging. The game camera holds still while the mouse is on a title bar.
- MFD settings are in `[MFD]`: `UseCockpitMfds` (set false to keep the floating panels in the cockpit too), `DefaultPages` and `RefreshRate`. A plane with no MFD parts keeps the floating panels.

- HUD settings are in the `[HUD]` section of the config: `Metric` (false = knots, feet and nautical miles, like the real F-16), `HelmetDisplay`, and `GunMuzzleVelocity` for the gun pipper.
- The HUD is drawn on the plane's own HUD combiner glass: a transparent part whose name contains "HUD" (the stock Adder has one). The glass gets a faint green tint, and the symbology stays lined up with the outside world as you move your head, like a real collimated HUD. Planes without a HUD glass get a virtual one. Settings: `[HUD] UseCockpitHudGlass`, `GlassTint`, `GlassPartName`.
- The HUD appears only when the camera is in the cockpit (F1). The game's own HUD still shows underneath, so some readouts may overlap.

- **Single-player only.** In an online session everything is off, including the radar signature, stealth and jamming rules.
- **IR missiles** don't show on the RWR until they are fired. That matches the game: only radar seekers send a warning while they are locking.
- **Missile locking is the game's own.** Select a target and a missile, keep the target inside the seeker cone, and the lock builds automatically. You can fire once it's locked. Countermeasures can break a lock. The mod only displays locks.
- **Terrain map:** set `[Map] ShowTerrain = false` to turn it off, or raise `TerrainRefreshSeconds` if it costs FPS.
- **Settings** in the same config file: radar cone on or off and its angle, sweep speed (`[Radar] SweepSeconds`), scope size and tone volume.
