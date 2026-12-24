using System;
using System.Collections.Generic;
using System.IO;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Multiplayer;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using InputKey = UnityEngine.InputSystem.Key;

namespace SP2Avionics
{
    /// <summary>
    /// State and helpers shared by every mod in the pack (SP2 Avionics, Air Refuelling, Mod Menu,
    /// Vapour...). Lives in SP2ModCore.dll so the mods can be installed in any mix.
    /// </summary>
    public static class Shared
    {
        internal static ManualLogSource Log;

        // ------------------------------------------------------------ mouse / keyboard ownership
        /// <summary>A mod window (mod menu, full map) is open: the game camera ignores the mouse.</summary>
        public static bool BlockCameraMouse;
        /// <summary>The mouse is on a floating panel's title bar (or dragging one): keep the game camera still.</summary>
        public static bool PanelMouse;
        /// <summary>Typing in a mod's text box: the game ignores the keyboard.</summary>
        public static bool BlockGameKeyboard;
        /// <summary>Name of the mod window that currently owns the mouse (null = none). Windows don't open over each other.</summary>
        public static string OpenWindow;

        // ------------------------------------------------------------ messages
        internal static string Toast;
        internal static float ToastUntil;

        /// <summary>Short message in the middle of the screen.</summary>
        public static void ShowToast(string text, float seconds)
        {
            Toast = text;
            ToastUntil = Time.unscaledTime + seconds;
        }

        // ------------------------------------------------------------ the player's aircraft
        private static int _frame = -1;
        private static AircraftScript _player;
        private static bool _multiplayer;

        /// <summary>The local player's aircraft; null in multiplayer (the mods are single-player only) or when not flying.</summary>
        public static AircraftScript Player { get { Refresh(); return _player; } }

        /// <summary>An online session (hosting or joined, even with nobody else in it yet): the gameplay mods are switched off.</summary>
        public static bool Multiplayer { get { Refresh(); return _multiplayer; } }

        private static void Refresh()
        {
            if (_frame == Time.frameCount) return;
            _frame = Time.frameCount;
            _player = null;
            _multiplayer = false;
            try
            {
                FlightSceneScript fs = FlightSceneScript.Instance;
                if (fs == null) return;
                if (Online()) { _multiplayer = true; return; }
                foreach (FlightScenePlayer p in fs.AllPlayers)
                    if (p != null && !p.IsLocal) { _multiplayer = true; return; }
                _player = fs.LocalPlayer?.Aircraft;
            }
            catch { _player = null; }
        }

        /// <summary>In a lobby, connected to someone else's game, or someone is connected to ours. (The flight UI's own
        /// MultiplayerState can't be used: a single-player flight runs on a local server and also reads as "Server".)</summary>
        private static bool Online()
        {
            NetworkGameManager net = Assets.Scripts.Game.Instance?.NetworkGameManager;
            if (net == null) return false;
            if (net.SteamLobbyManager != null && net.SteamLobbyManager.IsInLobby) return true;
            if (net.RemotePlayers != null && net.RemotePlayers.Count > 0) return true;
            return net.NetworkManager != null && net.NetworkManager.IsClientStarted && !net.NetworkManager.IsServerStarted;
        }

        /// <summary>The aircraft behind a radar / registry target, or null for ground targets.</summary>
        public static AircraftScript AircraftOf(Target t)
        {
            try { return (t as PlayerTarget)?.Player?.Aircraft; } catch { return null; }
        }

        // ------------------------------------------------------------ colours used by every mod's screens
        public static readonly Color Green = new Color(0.35f, 1f, 0.45f, 0.95f);
        public static readonly Color Yellow = new Color(1f, 0.9f, 0.3f, 1f);
        public static readonly Color Red = new Color(1f, 0.25f, 0.2f, 1f);
        public static readonly Color Cyan = new Color(0.4f, 0.9f, 1f, 1f);
        public static readonly Color Grey = new Color(0.8f, 0.8f, 0.8f, 0.5f);
        public static readonly Color Hint = new Color(0.75f, 0.85f, 0.75f, 0.75f);

        public static Vector3 ParseV3(string s, Vector3 fallback)
        {
            string[] a = (s ?? "").Split(',');
            if (a.Length != 3) return fallback;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var st = System.Globalization.NumberStyles.Float;
            if (float.TryParse(a[0], st, ci, out float x) && float.TryParse(a[1], st, ci, out float y) && float.TryParse(a[2], st, ci, out float z)) return new Vector3(x, y, z);
            return fallback;
        }

        // ------------------------------------------------------------ keys
        internal sealed class ModKey
        {
            public string Mod, Label;
            public ConfigEntry<InputKey> Entry;
        }
        internal static readonly List<ModKey> Keys = new List<ModKey>();

        /// <summary>Every mod registers its keys here, so clashes with the game, and between the mods, are found and fixed in one place.</summary>
        public static void RegisterKey(string mod, string label, ConfigEntry<InputKey> entry)
        {
            if (entry == null) return;
            Keys.Add(new ModKey { Mod = mod, Label = label, Entry = entry });
            CorePlugin.KeysChanged();
        }

        // ------------------------------------------------------------ one extra MFD page from another mod
        /// <summary>
        /// One extra page another mod can add to the cockpit MFDs (shown by SP2 Avionics, if installed):
        /// a page button, three bezel buttons and the page picture.
        /// </summary>
        public sealed class ExtraMfdPage
        {
            public string Id = "EXT";        // page name in [MFD] DefaultPages
            public string Short = "EXT";     // page button label (3-4 letters)
            public Action<Rect> Draw;        // draws the page into this rectangle (IMGUI, during Repaint)
            public Func<int, string> ButtonLabel; // bezel buttons 1-3
            public Action<int> Press;
            public bool Dirty;               // set to redraw the MFD's button labels
        }

        public static ExtraMfdPage ExtraPage;

        // ------------------------------------------------------------ radar cross section, from SP2 Avionics
        /// <summary>
        /// SP2 Avionics' aspect-dependent radar cross section, for other mods to show (null if Avionics isn't installed).
        /// Directions are in the jet's own frame: x right, y up, z forward (nose).
        /// </summary>
        public sealed class RcsProvider
        {
            public Func<bool> Ready;                              // false until the radar has a reference size
            public Func<AircraftScript, Vector3, float> M2;       // m² seen by a radar in that direction
            public Func<AircraftScript, float> GameM2;            // the game's own all-aspect value (what AI radars use), m²
            public Func<AircraftScript, bool> IsStealth;          // uses the stealth profile ([Stealth] Crafts)
            public Action<AircraftScript, bool> SetStealth;       // add / remove this craft in [Stealth] Crafts
            public Func<AircraftScript, string> Notes;            // what is raising it right now (gear, bays, ECM)
        }

        public static RcsProvider Rcs;

        // ------------------------------------------------------------ placing ground units on the full map
        /// <summary>A ground unit the Mod Menu placed. Abs is the absolute (map) position.</summary>
        public struct PlacedUnit { public Vector3 Abs; public string Name; public bool Waiting; }

        /// <summary>
        /// The Mod Menu's ground-unit spawner, for SP2 Avionics' full map (null if the Mod Menu isn't installed).
        /// Positions are absolute (map) positions; heights are ignored.
        /// </summary>
        public sealed class GroundPlacer
        {
            public Action Begin;                                    // call when placing starts (loads the lists)
            public Action DrawPanel;                                // unit picker (GUILayout, in the caller's area)
            public Action<Vector3> Place;
            public Func<Vector3, IEnumerable<Vector3>> Preview;     // where each unit of the formation would go
            public Func<string> Label;                              // the selected unit
            public Func<float> SpawnRange;                          // farther than this from the jet, a unit waits
            public Func<IEnumerable<PlacedUnit>> Units;
            public Func<Vector3, float, bool> RemoveNear;           // position, radius in metres: true if one was removed
        }

        public static GroundPlacer MapPlacer;
        /// <summary>Opens the full map ready to place ground units (null if SP2 Avionics isn't installed).</summary>
        public static Action OpenMapPlacing;

        /// <summary>The island generator's Mod Menu page: draws with GUILayout, given the page width (null if that mod isn't installed).</summary>
        public static Action<float> MapGenPage;

        // ------------------------------------------------------------ places other mods want on the map
        /// <summary>A named place another mod offers as a steerpoint (absolute map position). Shown by SP2 Avionics while it is in the list.</summary>
        public sealed class MapPoint { public string Name; public Vector3 Abs; }
        public static readonly List<MapPoint> MapPoints = new List<MapPoint>();
        /// <summary>Set to one of MapPoints to make it the active steerpoint; SP2 Avionics clears it again.</summary>
        public static MapPoint WantedMapPoint;

        // ------------------------------------------------------------ settings from the old all-in-one mod
        /// <summary>
        /// Call after a mod has bound all its settings: the first time, copies the values of these sections
        /// from the old all-in-one BepInEx/config/sp2.avionics.cfg, so splitting the mod keeps your settings.
        /// </summary>
        public static void MigrateFromAllInOne(ConfigFile cfg, params string[] sections)
        {
            try
            {
                ConfigEntry<bool> done = cfg.Bind("Internal", "SettingsCopiedFromAllInOne", false,
                    "Set once this mod's settings were copied from the old all-in-one sp2.avionics.cfg (set false to copy them again)");
                if (done.Value) return;
                done.Value = true;
                string old = Path.Combine(Paths.ConfigPath, "sp2.avionics.cfg");
                if (!File.Exists(old) || string.Equals(Path.GetFullPath(old), Path.GetFullPath(cfg.ConfigFilePath), StringComparison.OrdinalIgnoreCase)) return;
                var want = new HashSet<string>(sections, StringComparer.OrdinalIgnoreCase);
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string section = null;
                foreach (string raw in File.ReadAllLines(old))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                    int eq = line.IndexOf('=');
                    if (section == null || eq <= 0 || !want.Contains(section)) continue;
                    values[section + "\n" + line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                int n = 0;
                foreach (ConfigDefinition def in new List<ConfigDefinition>(cfg.Keys))
                {
                    if (!values.TryGetValue(def.Section + "\n" + def.Key, out string v)) continue;
                    try { cfg[def].SetSerializedValue(v); n++; } catch { }
                }
                if (n > 0) Log?.LogInfo($"Copied {n} setting(s) from sp2.avionics.cfg into {Path.GetFileName(cfg.ConfigFilePath)}.");
            }
            catch (Exception ex) { Log?.LogWarning("Could not copy the old settings: " + ex.Message); }
        }
    }

    /// <summary>
    /// Per-feature fault breaker: something failing every frame is paused for 10 s instead of throwing 60 times a
    /// second, and each different error is logged once.
    /// </summary>
    public sealed class FaultGuard
    {
        private readonly ManualLogSource _log;
        private readonly Dictionary<string, float> _pausedUntil = new Dictionary<string, float>();
        private readonly Dictionary<string, float> _windowStart = new Dictionary<string, float>();
        private readonly Dictionary<string, int> _count = new Dictionary<string, int>();
        private readonly HashSet<string> _logged = new HashSet<string>();

        public FaultGuard(ManualLogSource log) { _log = log; }

        public bool Tripped(string key) => _pausedUntil.Count > 0 && _pausedUntil.TryGetValue(key, out float until) && Time.unscaledTime < until;

        public void Fault(string key, Exception ex)
        {
            LogOnce(key, ex);
            float now = Time.unscaledTime;
            if (!_windowStart.TryGetValue(key, out float start) || now - start > 5f)
            {
                _windowStart[key] = now;
                _count[key] = 0;
            }
            int c = (_count.TryGetValue(key, out int k) ? k : 0) + 1;
            _count[key] = c;
            if (c < 20) return;
            _count[key] = 0;
            _pausedUntil[key] = now + 10f;
            _log?.LogWarning($"[{key}] kept failing ({c} errors in 5 s): paused for 10 s");
        }

        public void LogOnce(string key, Exception ex)
        {
            if (ex != null && _logged.Add(key + ex.GetType().Name + ex.Message)) _log?.LogError($"[{key}] {ex}");
        }

        /// <summary>Runs one guarded step: skipped while paused, faults counted.</summary>
        public void Run(string key, Action step)
        {
            if (Tripped(key)) return;
            try { step(); } catch (Exception ex) { Fault(key, ex); }
        }
    }
}
