using System.Collections.Generic;

namespace SP2ModPackSetup
{
    /// <summary>One thing the installer can put in (or take out of) the game folder.</summary>
    internal sealed class Component
    {
        public string Id;          // payload.<Id>.zip in this exe
        public string Name;
        public string Folder;      // BepInEx\plugins\<Folder> (empty for BepInEx itself)
        public string Dll;         // the file that shows it is installed
        public string Summary;     // one line next to the checkbox
        public string Details;     // the description box
        public bool Experimental;  // unchecked by default
        public bool IsCore;        // needed by every mod: follows the others
        public bool IsLoader;      // BepInEx
        public string[] Replaces = new string[0];   // older plugin folders this one takes over (deleted on install)

        public static readonly List<Component> All = new List<Component>
        {
            new Component
            {
                Id = "bepinex", Name = "BepInEx 5.4.23 (mod loader)", IsLoader = true,
                Summary = "Loads the mods. Installed automatically if the game doesn't have it yet.",
                Details = "BepInEx is the mod loader the SP2 mods run in (LGPL-2.1, github.com/BepInEx/BepInEx).\r\n\r\n" +
                          "If your game already has BepInEx 5, it is left alone. Tick this to repair or reinstall it. " +
                          "Your other BepInEx mods and settings are kept.",
            },
            new Component
            {
                Id = "core", Name = "SP2 Mod Core", Folder = "SP2ModCore", Dll = "SP2ModCore.dll", IsCore = true,
                Summary = "Shared library every mod below needs (installed with any of them).",
                Details = "Shared code for the pack: drawing, on-screen messages, the stick hook used by the control inversion " +
                          "and the refuelling autopilot, keeping the camera still under mod windows, and one key-conflict check " +
                          "across every mod (keys that clash with the game's controls are moved to free keys and saved).",
            },
            new Component
            {
                Id = "avionics", Name = "SP2 Avionics", Folder = "SP2Avionics", Dll = "SP2Avionics.dll",
                Summary = "Radar, RWR, map, HUD/helmet display, MFD pages, targeting pod, weapons, ECM, data link.",
                Details = "Fighter avionics for every jet:\r\n" +
                          "- radar with RWS / TWS / STT, contacts only where the beam sweeps\r\n" +
                          "- RWR with threat tones, tactical map with real terrain, HSD with GPS steerpoints and a data link\r\n" +
                          "- F-16 style HUD on the jet's own HUD glass, helmet display with target boxes and threat arrows\r\n" +
                          "- pages on the cockpit MFD screens (RADAR, MAP, RWR, SMS, HSD) picked with the MFD's own buttons\r\n" +
                          "- realistic missile locks (AIM-120 needs a track), aspect-dependent radar cross-section, stealth, ECM jamming\r\n" +
                          "- targeting pod window with FLIR (white hot / black hot), point track and slew to target\r\n" +
                          "- SAM sites search, track and fire by radar, so a stealthy jet can get closer before they see it\r\n" +
                          "- control inversion keys and flight fixes",
            },
            new Component
            {
                Id = "refuel", Name = "SP2 Air Refuelling", Folder = "SP2AirRefuel", Dll = "SP2AirRefuel.dll",
                Summary = "Tanker cues, capture assist and a full refuelling autopilot. Boom and hose tankers.",
                Details = "Press 0 to call a tanker 1 km ahead, press it again for the autopilot: join-up, contact, refuel, disconnect.\r\n\r\n" +
                          "The tanker fits your jet: a fast jet boom tanker for USAF types (F-16, F-15, F-22, F-35A...), " +
                          "the game's hose-and-basket tanker for probe jets (F/A-18, F-35B/C, Harrier, Rafale...). " +
                          "Jets without a probe get a virtual one. Flying it yourself, you get director cues and a gentle capture assist.\r\n\r\n" +
                          "Puts a hidden craft file (__sp2avBoomTanker__.xml) in your Crafts folder for the boom tanker.",
            },
            new Component
            {
                Id = "missiontools", Name = "SP2 Mod Menu", Folder = "SP2MissionTools", Dll = "SP2MissionTools.dll",
                Replaces = new[] { "SP2Loadout" },
                Summary = "Spawner, formations, loadout editor, cheats, time / weather / gravity, AI wingmen.",
                Details = "Numpad Enter opens the mod menu (sandbox, single player):\r\n" +
                          "- Spawn: any craft or ground unit from a searchable, filtered list, friendly or hostile, in formations you design\r\n" +
                          "- Place ground units by clicking the full-screen map (needs SP2 Avionics)\r\n" +
                          "- Loadout (Caps Lock): change what hangs on each pylon, then respawn in place\r\n" +
                          "- Player: god mode, infinite fuel and ammo, freeze, repair + rearm, teleport, set speed\r\n" +
                          "- World: time of day, weather, slow motion / fast forward, low gravity; Combat: clear the sky\r\n" +
                          "- Wingmen that form on you, with a Delete-key radio menu (attack my target, cover me, rejoin, orbit, RTB...)\r\n\r\n" +
                          "Replaces the separate SP2 Loadout Manager from earlier versions (it is removed when this is installed).",
            },
            new Component
            {
                Id = "vapor", Name = "SP2 Vapour", Folder = "SP2Vapor", Dll = "SP2Vapor.dll", Experimental = true,
                Summary = "EXPERIMENTAL - vapour cones near Mach 1, wing clouds and wingtip trails.",
                Details = "EXPERIMENTAL: still being tuned. On some jets the vapour can sit in the wrong place or look too thin.\r\n\r\n" +
                          "Drawn with the game's own smoke plume:\r\n" +
                          "- a vapour cone as you pass through Mach 0.88 to 1.03\r\n" +
                          "- clouds over the wings and at the wing roots in hard turns (from 2 g)\r\n" +
                          "- trails from the wingtips above 3 g\r\n\r\n" +
                          "Thickest in humid low air, gone by 9 km. Other jets nearby get it too. Single-player only.",
            },
            new Component
            {
                Id = "graphics", Name = "SP2 Graphics", Folder = "SP2Graphics", Dll = "SP2Graphics.dll", Experimental = true,
                Summary = "EXPERIMENTAL - sharper picture, richer light and color, FSR upscaling for more fps.",
                Details = "EXPERIMENTAL: new, and not tried on many PCs yet.\r\n\r\n" +
                          "Press Backspace in flight to open its window:\r\n" +
                          "- Natural, Vivid and Cinematic looks, or your own mix of sharpness, contrast, color, glow, sun flare and more\r\n" +
                          "- hold a button to compare with the game's own picture\r\n" +
                          "- blurred background for photos\r\n" +
                          "- FSR upscaling for more fps, sharper ground textures, detail distance\r\n\r\n" +
                          "Uses effects that already ship with the game. Works in multiplayer; off in VR.",
            },
        };
    }
}
