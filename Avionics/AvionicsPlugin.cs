using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics
{
    [BepInPlugin(Guid, PluginName, Version)]
    [BepInDependency(CorePlugin.Guid)]
    public partial class AvionicsPlugin : BaseUnityPlugin
    {
        public const string Guid = "sp2.avionics";
        public const string PluginName = "SP2 Avionics";
        public const string Version = "1.2.2";

        internal static ManualLogSource Log;

        // ---------- config ----------
        private ConfigEntry<Key> _keyRadar, _keyRwr, _keyMap, _keyRadarRange, _keyMapRange, _keyHud;
        private ConfigEntry<bool> _hudEnabled, _hudMetric, _hudHelmet, _hudHelmetFull, _hudHelmetBlank;
        private bool _hudOn = true;            // toggled with the key for this session only; the config value is the default
        private ConfigEntry<float> _hudGunVelocity, _hudGlassTint;
        private ConfigEntry<bool> _hudPhysicalGlass;
        private ConfigEntry<string> _hudGlassName;
        private readonly Hud _hud = new Hud();
        private readonly CraftHudLabels _craftHud = new CraftHudLabels();
        private ConfigEntry<bool> _hudHideCraftLabels;
        private readonly MfdDisplays _mfds;
        private readonly PanelDisplays _lad;
        private readonly Radar _radar = new Radar();
        private ConfigEntry<Key> _keyRadarMode, _keyRadarLock, _keyRadarNext;
        private ConfigEntry<bool> _radarRealism;
        private ConfigEntry<float> _radarDetectKm, _radarNotch, _radarTwsDeg;
        private ConfigEntry<string> _stealthCrafts;
        private ConfigEntry<bool> _invertPitch, _invertRoll;
        private ConfigEntry<Key> _keyInvertPitch, _keyInvertRoll;
        private ConfigEntry<bool> _logBalance;
        private ConfigEntry<Key> _keyMark, _keyStptNext, _keyStptPrev, _keyHsd;
        private ConfigEntry<bool> _dlEnabled, _mapShowAll, _rcsEnabled, _rcsNotch;
        private ConfigEntry<float> _dlRangeKm;
        private ConfigEntry<string> _dlAwacs;
        private readonly Navigation _nav = new Navigation();
        private readonly DataLink _dl = new DataLink();
        private bool _mfdRefreshHsd, _showHsd;
        private static readonly float[] HsdRanges = { 10000f, 20000f, 40000f, 80000f, 160000f, 320000f };
        private int _hsdRangeIdx = 2;
        private ConfigEntry<float> _stealthClosed, _stealthOpen;
        private ConfigEntry<float> _samRange, _samAcquire, _samMemory;
        private ConfigEntry<bool> _samRings;
        private static AvionicsPlugin _self;
        private bool _mfdRefreshRadar, _mfdRefreshSms;
        private string _smsSignature = "";
        private DlzInfo _dlz;
        private RadarMode _lastRadarMode;
        private ConfigEntry<bool> _mfdEnabled;
        private ConfigEntry<string> _mfdPages;
        private ConfigEntry<float> _mfdHz;
        private float _mfdAttachAt = -1f, _comLogAt = -1f, _mfdAttachedAt = -1f, _mfdNextCheck;
        private readonly List<Hud.ThreatCue> _threatCues = new List<Hud.ThreatCue>();
        private ConfigEntry<bool> _radarConeOnly;
        private ConfigEntry<float> _radarConeDeg, _size, _volume, _mapTerrainRefresh, _sweepSeconds;
        private ConfigEntry<bool> _mapTerrain;
        private ConfigEntry<int> _mapTerrainRes;
        private MapTerrain _terrain;

        private bool _showRadar = true, _showRwr = true, _showMap = true;
        private static readonly float[] Ranges = { 5000f, 10000f, 20000f, 40000f, 80000f };
        private int _radarRangeIdx = 2, _mapRangeIdx = 2;

        // ---------- state ----------
        private AircraftScript _ac;
        private Target _subscribedTarget;
        private bool _multiplayerBlocked;
        private readonly Dictionary<ITargetLockSource, Threat> _threats = new Dictionary<ITargetLockSource, Threat>();
        private readonly List<ITargetLockSource> _expired = new List<ITargetLockSource>();
        private readonly List<Vector3> _trail = new List<Vector3>(); // absolute (floating-origin corrected) positions
        private float _trailTimer;
        private readonly HashSet<string> _loggedErrors = new HashSet<string>();

        // ---------- audio ----------
        private AudioSource _audio;
        private AudioClip _toneHigh, _toneLow, _chirp;
        private float _beepTimer;

        // ---------- ECM ----------
        private ConfigEntry<bool> _ecmEnabled;
        private ConfigEntry<Key> _keyEcm;
        private ConfigEntry<float> _ecmBurnAir, _ecmBurnGround, _ecmBreakSemi, _ecmBreakActive, _ecmEnemyChance;
        private ConfigEntry<string> _ecmEnemyNames;

        // ---------- movable floating panels ----------
        private ConfigEntry<string> _panelPos;
        private ConfigEntry<bool> _panelsLocked;
        private readonly Dictionary<string, Vector2> _panelCustom = new Dictionary<string, Vector2>(); // centres, fractions of the screen
        private readonly Dictionary<string, Rect> _panelGrab = new Dictionary<string, Rect>();         // title bars drawn last frame
        private readonly Dictionary<string, Vector2> _panelDrawn = new Dictionary<string, Vector2>();  // centres drawn last frame
        private string _dragPanel;
        private Vector2 _dragOffset;

        // ---------- radar sweep ----------

        private enum ThreatKind { Unknown, Fighter, Sam, Aaa, Missile }

        private class Threat
        {
            public ThreatKind Kind;
            public bool Locked;
            public bool Search, Radar;      // heard through GroundRadar: only looking for you / a ground radar at all
            public float LastAlert = -100f; // the game's own warning: about to fire, or a missile
            public float FirstSeen;
            public float LastSeen;
        }

        public AvionicsPlugin()
        {
            _mfds = new MfdDisplays(StepRange, cmd => RadarCommand(cmd), what => RadarLabel(what));
            _lad = new PanelDisplays(StepRange, cmd => RadarCommand(cmd), what => RadarLabel(what));
        }

        private void StepRange(MfdPage page, int dir)
        {
            int n = Ranges.Length;
            if (page == MfdPage.Hsd) _hsdRangeIdx = Mathf.Clamp(_hsdRangeIdx + dir, 0, HsdRanges.Length - 1);
            else if (page == MfdPage.Map) _mapRangeIdx = Mathf.Clamp(_mapRangeIdx + dir, 0, n - 1);
            else _radarRangeIdx = Mathf.Clamp(_radarRangeIdx + dir, 0, n - 1);
        }

        private void Awake()
        {
            Log = Logger;
            // Defaults use the Insert/Home/PageUp/End/PageDown cluster: none of these are bound by
            // SimplePlanes 2 (F1-F11 are all camera/screenshot/self-destruct keys, F12 is the Steam screenshot key).
            const string sec = "Keybinds";
            const string note = " (Unity Input System key name). Avoid F1-F12: the game uses them (F10 = self destruct).";
            _keyRadar = Config.Bind(sec, "ToggleRadar", Key.Insert, "Show/hide the radar scope" + note);
            _keyRwr = Config.Bind(sec, "ToggleRWR", Key.Home, "Show/hide the radar warning receiver" + note);
            _keyMap = Config.Bind(sec, "ToggleMap", Key.PageUp, "Show/hide the tactical map" + note);
            _keyRadarRange = Config.Bind(sec, "CycleRadarRange", Key.End, "Cycle radar range 5/10/20/40/80 km" + note);
            _keyMapRange = Config.Bind(sec, "CycleMapRange", Key.PageDown, "Cycle map range 5/10/20/40/80 km" + note);
            _keyRadarMode = Config.Bind(sec, "RadarMode", Key.Numpad8, "Radar mode: RWS <-> TWS (leaves STT)" + note);
            _keyRadarLock = Config.Bind(sec, "RadarLock", Key.Numpad5, "Radar STT lock on the selected target (or the nearest contact) / unlock" + note);
            _keyRadarNext = Config.Bind(sec, "RadarNextContact", Key.Numpad2, "Select the next radar contact as the target" + note);
            _keyHud = Config.Bind(sec, "ToggleHUD", Key.NumpadDivide, "Show/hide the HUD and helmet display" + note);
            if (_keyHud.Value == Key.J) // J was the old default, but it is the game's targeting-pod slew key
            {
                _keyHud.Value = Key.NumpadDivide;
                Log.LogInfo("ToggleHUD moved from J (targeting pod slew) to NumpadDivide.");
            }
            _keyMark = Config.Bind(sec, "Markpoint", Key.NumpadPeriod, "GPS markpoint: marks the selected target's position, or the ground under you if no target is selected" + note);
            _keyStptNext = Config.Bind(sec, "NextSteerpoint", Key.Equals, "GPS: next steerpoint" + note);
            _keyStptPrev = Config.Bind(sec, "PreviousSteerpoint", Key.Minus, "GPS: previous steerpoint" + note);
            _keyHsd = Config.Bind(sec, "ToggleHSD", Key.ScrollLock, "Show/hide the floating HSD panel (navigation + data link picture) outside the cockpit" + note);
            _dlEnabled = Config.Bind("DataLink", "Enabled", true, "Link 16 style data link: friendly aircraft share their positions and the aircraft their radars see");
            _dlRangeKm = Config.Bind("DataLink", "DonorRadarRangeKm", 60f, "Radar range of a friendly fighter feeding the data link (against a fighter-sized target)");
            _dlAwacs = Config.Bind("DataLink", "AwacsNames", "AWACS,E-3,E-2,E-7,Sentry,Hawkeye,Wedgetail", "Friendly craft whose names contain one of these see all round out to 250 km");
            _mapShowAll = Config.Bind("Map", "ShowAllContacts", false, "true = the map shows every aircraft in the world; false = only what your radar, the data link or your eyes (8 km) know about");
            _rcsEnabled = Config.Bind("RCS", "AspectDependent", true, "Realistic radar cross section: small nose-on, large broadside and from above/below; stealth jets tiny from the front. Affects your radar, the data link, every radar missile's lock, SAM sites and AA tanks. false = the game's single all-round value.");
            _samRange = Config.Bind("GroundRadar", "RangeFactor", 1.25f, "How far SAM sites, AA tanks, APCs and warships see a fighter-sized jet, as a multiple of their weapon's range. Stealth and aspect shorten it.");
            _samAcquire = Config.Bind("GroundRadar", "AcquireSeconds", 3f, "Seconds a ground radar must see you before it has a track and can shoot");
            _samMemory = Config.Bind("GroundRadar", "MemorySeconds", 2f, "Seconds a ground radar keeps its track after losing sight of you; after that, missiles on their way lose guidance");
            _samRings = Config.Bind("GroundRadar", "MapRings", true, "Show on the maps how far each ground radar sees you right now");
            _rcsNotch = Config.Bind("RCS", "GroundRadarNotch", true, "SAM sites and AA tanks lose you when you fly low (under 1 km above the ground) and beam-on to them (Doppler notch)");
            _hudEnabled = Config.Bind("HUD", "Enabled", true, "Draw the F-16 style HUD (cockpit view) and helmet display when the game starts (the toggle key switches it for the current session)");
            _hudOn = _hudEnabled.Value;
            _hudHelmet = Config.Bind("HUD", "HelmetDisplay", true, "Helmet-mounted display: boxes on aircraft in view, threat arrows, data block in external views");
            _hudHelmetFull = Config.Bind("HUD", "HelmetHud", true, "Full helmet HUD in the cockpit (speed, altitude, heading, weapon and target data that follow your head)");
            _hudHelmetBlank = Config.Bind("HUD", "HelmetBlankInHud", true, "Hide the helmet HUD while looking through the jet's own HUD");
            _hudMetric = Config.Bind("HUD", "Metric", false, "false = knots / feet / nautical miles (like the real F-16), true = km/h / metres / km");
            _hudGunVelocity = Config.Bind("HUD", "GunMuzzleVelocity", 1000f, "Bullet speed (m/s) used by the gun lead-computing pipper");
            _hudHideCraftLabels = Config.Bind("HUD", "HideCraftLabelHud", true, "Crafts with their own text-label HUD (like Nagi's 1PartHUD): true = hide it while the mod's HUD is on (shown again when you switch the mod's HUD off); false = keep the craft's HUD and don't draw the mod's HUD on the glass");
            _hudPhysicalGlass = Config.Bind("HUD", "UseCockpitHudGlass", true, "Draw the HUD on the plane's own HUD combiner glass (a transparent part whose name contains GlassPartName). Planes without one get a virtual HUD.");
            _hudGlassTint = Config.Bind("HUD", "GlassTint", 0.10f, "Strength of the green tint on the HUD glass (0 = none, 0.3 = strong)");
            _hudGlassName = Config.Bind("HUD", "GlassPartName", "HUD", "Text the HUD glass part's name must contain");
            _mfdEnabled = Config.Bind("MFD", "UseCockpitMfds", true, "In cockpit view, show the radar / map / RWR on the aircraft's own MFD screens instead of floating panels. Bezel buttons cycle RADAR, MAP, RWR, SMS, HSD, GAME (hold a button ~1 s on the GAME page to come back).");
            _mfdPages = Config.Bind("MFD", "DefaultPages", "RADAR,MAP,RWR", "Starting page for each MFD, left to right: RADAR, MAP, RWR, SMS, HSD or GAME (or a page another mod adds)");
            _mfdHz = Config.Bind("MFD", "RefreshRate", 20f, "How many times a second the MFD pages are redrawn");
            _mapTerrain = Config.Bind("Map", "ShowTerrain", true, "Render real terrain under the tactical map with a top-down camera");
            _mapTerrainRefresh = Config.Bind("Map", "TerrainRefreshSeconds", 0.5f, "How often the terrain image is re-rendered (lower = smoother, costs FPS)");
            _mapTerrainRes = Config.Bind("Map", "TerrainResolution", 512, "Terrain image size in pixels");
            _radarConeOnly = Config.Bind("Radar", "ConeOnly", true, "Only show contacts inside the radar antenna cone (like a real fighter radar)");
            _radarConeDeg = Config.Bind("Radar", "ConeHalfAngle", 60f, "Half-angle of the radar cone in degrees");
            _radarRealism = Config.Bind("Radar", "RealTracking", true, "Radar missiles need a real radar track: AIM-120 (active radar) needs a TWS track or STT, semi-active missiles need STT until impact. false = the game's own lock rules.");
            _radarDetectKm = Config.Bind("Radar", "DetectionRangeKm", 75f, "Detection range against a fighter-sized target (bigger/smaller radar signatures scale it)");
            _radarNotch = Config.Bind("Radar", "NotchSpeed", 25f, "m/s. A target whose speed along your line of sight is below this, with ground behind it, hides in the Doppler notch");
            _radarTwsDeg = Config.Bind("Radar", "TwsHalfAngle", 30f, "Half-width of the TWS scan in degrees (RWS uses ConeHalfAngle)");
            _invertPitch = Config.Bind("Controls", "InvertPitch", false,
                "Flip the pitch input for your jet (the game has no invert option for keyboard or gamepad). false = the game's normal direction.");
            _invertRoll = Config.Bind("Controls", "InvertRoll", false,
                "Flip the roll input for your jet. false = the game's normal direction.");
            _keyInvertPitch = Config.Bind("Controls", "ToggleInvertPitch", Key.NumpadMultiply, "Key that toggles InvertPitch in flight (saved)");
            _keyInvertRoll = Config.Bind("Controls", "ToggleInvertRoll", Key.Numpad0, "Key that toggles InvertRoll in flight (saved)");
            _logBalance = Config.Bind("Debug", "LogBalance", false, "Log where the centre of mass sits relative to each jet engine (for trimming craft designs)");
            _stealthCrafts = Config.Bind("Stealth", "Crafts", "YF-23 Black Widow,F-35,F-22,F22,F-117,Stealth",
                "Comma-separated craft names (or parts of names) that are stealth aircraft when you fly them");
            _stealthClosed = Config.Bind("Stealth", "RcsBaysClosed", 0.10f, "Radar signature multiplier with the weapon bays shut (0.1 = 10%)");
            _stealthOpen = Config.Bind("Stealth", "RcsBaysOpen", 0.40f, "Radar signature multiplier while a weapon bay is open");
            _sweepSeconds = Config.Bind("Radar", "SweepSeconds", 1.5f, "Seconds for the radar beam to sweep once across the cone (contacts only appear when the beam passes them)");
            _size = Config.Bind("Display", "ScopeRadius", 110f, "Radius of each scope in pixels");
            _panelPos = Config.Bind("Display", "PanelPositions", "", "Where the floating panels were dragged to (saved automatically; clear it, or right-click a title bar, to put them back)");
            _panelsLocked = Config.Bind("Display", "LockPanels", false, "Stop the floating panels from being dragged by their title bars");
            LoadPanelPositions();

            _ecmEnabled = Config.Bind("ECM", "Enabled", true, "Jamming: your built-in ECM (toggle key / SMS page) hides your range from enemy radars, SAMs and radar missiles until they burn through; some enemy jets jam your radar the same way. ECM on cancels your stealth.");
            _keyEcm = Config.Bind("ECM", "ToggleKey", Key.Pause, "Switch your ECM (jammer) on or off");
            _ecmBurnAir = Config.Bind("ECM", "BurnThroughAir", 0.35f, "Airborne radars and radar missiles see a jammer only inside this fraction of the range they would normally see it at");
            _ecmBurnGround = Config.Bind("ECM", "BurnThroughGround", 0.5f, "Same for ground radars (SAM sites, AA tanks), which are more powerful");
            _ecmBreakSemi = Config.Bind("ECM", "LockBreakSemiActive", 0.25f, "Chance per second that a semi-active radar missile guiding on a jammer beyond burn-through loses it");
            _ecmBreakActive = Config.Bind("ECM", "LockBreakActive", 0.10f, "Same for active radar missiles");
            _ecmEnemyChance = Config.Bind("ECM", "EnemyJammerChance", 0.35f, "Share of hostile jets that carry a jammer (0 = none, 1 = all)");
            _ecmEnemyNames = Config.Bind("ECM", "EnemyJammers", "Growler,EA-18,EF-111,Prowler,Su-34", "Comma-separated craft names (or parts of names) that always jam when hostile");
            _volume = Config.Bind("Audio", "Volume", 0.35f, "RWR tone volume (0-1)");

            _self = this;
            var harmony = new Harmony("sp2.avionics");
            try { harmony.CreateClassProcessor(typeof(MfdDisplays.ButtonPatch)).Patch(); }
            catch (Exception ex) { Log.LogWarning("MFD button patch failed, bezel buttons will not cycle pages: " + ex.Message); }
            try { harmony.CreateClassProcessor(typeof(PanelDisplays.ClickPatch)).Patch(); }
            catch (Exception ex) { Log.LogWarning("Panel display click patch failed, their buttons will not work: " + ex.Message); }
            Shared.Rcs = Rcs.Provider(() => _stealthCrafts.Value, v => _stealthCrafts.Value = v); // for the Mod Menu
            Shared.OpenMapPlacing = OpenMapPlacing;
            try
            {
                harmony.CreateClassProcessor(typeof(WeaponPatches.CanAcquirePatch)).Patch();
                harmony.CreateClassProcessor(typeof(WeaponPatches.MaintainLockPatch)).Patch();
                harmony.CreateClassProcessor(typeof(WeaponPatches.AcquisitionRatePatch)).Patch();
                WeaponPatches.Radar = _radar;
                WeaponPatches.PlayerAircraft = () => _ac;
                Stealth.PlayerAircraft = () => _ac;
                Rcs.PlayerAircraft = () => _ac;
                harmony.CreateClassProcessor(typeof(Stealth.SignaturePatch)).Patch();
                harmony.CreateClassProcessor(typeof(Rcs.LockRangePatch)).Patch();
                Jamming.PlayerAircraft = () => _ac;
                harmony.CreateClassProcessor(typeof(Jamming.LockBreakPatch)).Patch();
            }
            catch (Exception ex) { Log.LogWarning("Weapon patches failed, missiles keep the game's lock rules: " + ex.Message); }
            try
            {
                foreach (Type t in new[] { typeof(GroundRadar.WeaponPatch), typeof(GroundRadar.FlakPatch), typeof(GroundRadar.TankPatch), typeof(GroundRadar.ApcPatch),
                    typeof(GroundRadar.LookPatch), typeof(GroundRadar.FirePatch), typeof(GroundRadar.GuidePatch) })
                    harmony.CreateClassProcessor(t).Patch();
            }
            catch (Exception ex) { Log.LogWarning("Ground radar patches failed, SAMs and AA tanks see you at any aspect: " + ex.Message); }

            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _audio.ignoreListenerPause = false;
            _toneHigh = MakeTone("rwr_missile", 1400f, 0.07f);
            _toneLow = MakeTone("rwr_lock", 900f, 0.15f);
            _chirp = MakeTone("rwr_new", 1900f, 0.04f);

            const string me = "Avionics";
            Shared.RegisterKey(me, "Radar toggle", _keyRadar);
            Shared.RegisterKey(me, "RWR toggle", _keyRwr);
            Shared.RegisterKey(me, "Map toggle", _keyMap);
            Shared.RegisterKey(me, "Radar range", _keyRadarRange);
            Shared.RegisterKey(me, "Map range", _keyMapRange);
            BindFullMap(sec, note, me);
            BindPod(sec, note, me, harmony);
            Shared.RegisterKey(me, "HUD toggle", _keyHud);
            Shared.RegisterKey(me, "Radar mode", _keyRadarMode);
            Shared.RegisterKey(me, "Radar lock", _keyRadarLock);
            Shared.RegisterKey(me, "Radar next contact", _keyRadarNext);
            Shared.RegisterKey(me, "Toggle pitch invert", _keyInvertPitch);
            Shared.RegisterKey(me, "Toggle roll invert", _keyInvertRoll);
            Shared.RegisterKey(me, "GPS markpoint", _keyMark);
            Shared.RegisterKey(me, "Next steerpoint", _keyStptNext);
            Shared.RegisterKey(me, "Previous steerpoint", _keyStptPrev);
            Shared.RegisterKey(me, "HSD toggle", _keyHsd);
            Shared.RegisterKey(me, "ECM toggle", _keyEcm);

            Log.LogInfo($"{PluginName} {Version} loaded. Keys: radar {_keyRadar.Value}, RWR {_keyRwr.Value}, map {_keyMap.Value}, ranges {_keyRadarRange.Value}/{_keyMapRange.Value}");
        }

        private static AudioClip MakeTone(string name, float freq, float seconds)
        {
            const int rate = 44100;
            int n = Mathf.CeilToInt(rate * seconds);
            float[] data = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / rate;
                float env = Mathf.Min(1f, Mathf.Min(i, n - i) / (rate * 0.005f)); // 5 ms fade in/out
                data[i] = Mathf.Sin(2f * Mathf.PI * freq * t) * 0.6f * env;
            }
            AudioClip clip = AudioClip.Create(name, n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        internal static void LogOnceStatic(string key, Exception ex) => _self?.LogOnce(key, ex);

        /// <summary>Short message in the middle of the screen (used by the placer and wingmen).</summary>
        internal static void ShowToast(string text, float seconds) => Shared.ShowToast(text, seconds);

        // ---- per-subsystem fault breaker: something failing every frame is paused instead of throwing 60x a second
        private readonly Dictionary<string, float> _pausedUntil = new Dictionary<string, float>();
        private readonly Dictionary<string, float> _faultWindowStart = new Dictionary<string, float>();
        private readonly Dictionary<string, int> _faultCount = new Dictionary<string, int>();

        private bool Tripped(string key) => _pausedUntil.Count > 0 && _pausedUntil.TryGetValue(key, out float until) && Time.unscaledTime < until;

        private void Fault(string key, Exception ex)
        {
            LogOnce(key, ex);
            float now = Time.unscaledTime;
            if (!_faultWindowStart.TryGetValue(key, out float start) || now - start > 5f)
            {
                _faultWindowStart[key] = now;
                _faultCount[key] = 0;
            }
            int count = (_faultCount.TryGetValue(key, out int c) ? c : 0) + 1;
            _faultCount[key] = count;
            if (count >= 20)
            {
                _faultCount[key] = 0;
                _pausedUntil[key] = now + 10f;
                Log.LogWarning($"[{key}] kept failing ({count} errors in 5 s): paused for 10 s");
            }
        }

        private void LogOnce(string key, Exception ex)
        {
            if (_loggedErrors.Add(key + ex.GetType().Name + ex.Message))
                Log.LogError($"[{key}] {ex}");
        }

        // =====================================================================
        // Update
        // =====================================================================
        private void Update()
        {
            if (!Tripped("keys")) { try { HandleKeys(); } catch (Exception ex) { Fault("keys", ex); } }
            if (!Tripped("panel mouse")) { try { UpdatePanelMouse(); } catch (Exception ex) { Fault("panel mouse", ex); } }
            try
            {
                _multiplayerBlocked = Shared.Multiplayer;
                if (_multiplayerBlocked) Jamming.PlayerOn = false;
                AircraftScript ac = Shared.Player;
                if (ac != _ac) SwitchAircraft(ac);
                if (!Tripped("full map")) { try { FullMapUpdate(); } catch (Exception ex) { Fault("full map", ex); } }
                if (!Tripped("pod")) { try { PodUpdate(); } catch (Exception ex) { Fault("pod", ex); } }
                if (Shared.ExtraPage != null && Shared.ExtraPage.Dirty) { Shared.ExtraPage.Dirty = false; _mfds.Refresh(MfdPage.Extra); }
                if (_ac == null) return;
                if (_ac.Target != _subscribedTarget) Resubscribe();

                float now = Time.time;
                _expired.Clear();
                foreach (KeyValuePair<ITargetLockSource, Threat> kv in _threats)
                {
                    if (now - kv.Value.LastSeen > 1.0f || GetSourcePosition(kv.Key) == null && kv.Value.Kind == ThreatKind.Missile)
                        _expired.Add(kv.Key);
                }
                foreach (ITargetLockSource k in _expired) _threats.Remove(k);
                if (!Tripped("ground radar")) { try { HearGroundRadars(now); } catch (Exception ex) { Fault("ground radar", ex); } }

                _trailTimer += Time.deltaTime;
                if (_trailTimer >= 1f)
                {
                    _trailTimer = 0f;
                    _trail.Add(_ac.GlobalPosition);
                    if (_trail.Count > 1200) _trail.RemoveAt(0);
                }

                if (_showMap && _mapTerrain.Value)
                {
                    if (_terrain == null) _terrain = new MapTerrain();
                    float seaLevelWorldY = _ac.Position.y - _ac.Altitude;
                    _terrain.Update(_ac.Position, _ac.GlobalPosition, seaLevelWorldY, Ranges[_mapRangeIdx],
                        Mathf.Max(0.1f, _mapTerrainRefresh.Value), _mapTerrainRes.Value);
                }
                else if (_terrain != null && !_mapTerrain.Value)
                {
                    _terrain.Destroy();
                    _terrain = null;
                }

                _radar.DetectRange = Mathf.Max(1f, _radarDetectKm.Value) * 1000f;
                _radar.GimbalDeg = RadarConeMode ? Mathf.Clamp(_radarConeDeg.Value, 10f, 90f) : 90f;
                _radar.RwsHalfDeg = _radar.GimbalDeg;
                _radar.TwsHalfDeg = Mathf.Clamp(_radarTwsDeg.Value, 5f, _radar.GimbalDeg);
                _radar.BarSeconds = Mathf.Max(0.3f, _sweepSeconds.Value);
                _radar.NotchSpeed = Mathf.Max(0f, _radarNotch.Value);
                WeaponPatches.Enabled = _radarRealism.Value;
                _radar.Update(_ac, FlightSceneScript.Instance?.TargetRegistry?.Targets);
                if (_radar.Mode != _lastRadarMode) { _lastRadarMode = _radar.Mode; _mfdRefreshRadar = true; } // e.g. lock lost
                if (_mfdRefreshRadar) { _mfdRefreshRadar = false; _mfds.Refresh(MfdPage.Radar); }

                // GPS steerpoints and data link
                if (!Tripped("nav")) { try { _nav.Update(_ac); } catch (Exception ex) { Fault("nav", ex); } }
                _dl.Enabled = _dlEnabled.Value;
                _dl.DonorRange = Mathf.Max(1f, _dlRangeKm.Value) * 1000f;
                _dl.AwacsNames = _dlAwacs.Value ?? "";
                if (!Tripped("datalink")) { try { _dl.Update(_ac, FlightSceneScript.Instance?.TargetRegistry?.Targets, _radar); } catch (Exception ex) { Fault("datalink", ex); } }
                if (_mfdRefreshHsd) { _mfdRefreshHsd = false; _mfds.Refresh(MfdPage.Hsd); }

                if (!Tripped("craft hud")) { try { _craftHud.Update(_ac, _hudOn && _hudHideCraftLabels.Value); } catch (Exception ex) { Fault("craft hud", ex); } }
                Controls.InvertPitch = _invertPitch.Value;
                Controls.InvertRoll = _invertRoll.Value;
                Stealth.Update(_ac, _stealthCrafts.Value, _stealthClosed.Value, _stealthOpen.Value);
                Rcs.Enabled = _rcsEnabled.Value;
                Rcs.GroundNotch = _rcsNotch.Value;
                Rcs.NotchSpeed = _radar.NotchSpeed;
                GroundRadar.RangeFactor = Mathf.Clamp(_samRange.Value, 0.2f, 5f);
                GroundRadar.AcquireSeconds = Mathf.Max(0f, _samAcquire.Value);
                GroundRadar.MemorySeconds = Mathf.Max(0f, _samMemory.Value);
                Rcs.StealthNames = _stealthCrafts.Value;
                Rcs.StealthClosed = _stealthClosed.Value;
                Jamming.Enabled = _ecmEnabled.Value;
                Jamming.BurnAir = Mathf.Clamp(_ecmBurnAir.Value, 0.05f, 1f);
                Jamming.BurnGround = Mathf.Clamp(_ecmBurnGround.Value, 0.05f, 1f);
                Jamming.BreakSemiActive = _ecmBreakSemi.Value;
                Jamming.BreakActive = _ecmBreakActive.Value;
                Jamming.EnemyChance = Mathf.Clamp01(_ecmEnemyChance.Value);
                Jamming.EnemyNames = _ecmEnemyNames.Value ?? "";

                // stores + launch zone
                Weapons.Scan(_ac);
                TargetingSystem tsw = _ac.TargetingSystem;
                Target dlzTarget = tsw?.CurrentTarget;
                if (dlzTarget != null && _radarRealism.Value && !_radar.IsKnown(dlzTarget)) dlzTarget = null;
                _dlz = Weapons.ComputeDlz(Weapons.SelectedMissile(tsw), _ac, dlzTarget);
                string sig = SmsSignature(tsw);
                if (sig != _smsSignature) { _smsSignature = sig; _mfdRefreshSms = true; }
                if (_mfdRefreshSms) { _mfdRefreshSms = false; _mfds.Refresh(MfdPage.Sms); }

                if (_mfdAttachAt > 0f && Time.time > _mfdAttachAt)
                {
                    _mfdAttachAt = -1f;
                    if (_mfdEnabled.Value)
                    {
                        _mfds.Attach(_ac, MfdDisplays.ParsePages(_mfdPages.Value));
                        Log.LogInfo($"Cockpit MFDs found: {_mfds.Count}.");
                        // no MFD parts: look for screens built from labels between two button columns (F-15EX)
                        if (_mfds.Count == 0 && !Tripped("panel displays"))
                        {
                            try { _lad.Attach(_ac, MfdDisplays.ParsePages(_mfdPages.Value)); if (_lad.Count > 0) Log.LogInfo($"Panel displays found: {_lad.Count}."); }
                            catch (Exception ex) { Fault("panel displays", ex); }
                        }
                        _mfdAttachedAt = Time.time;
                        _mfdNextCheck = Time.time + 2f;
                    }
                }
                // MFDs that finish loading late, or whose program wasn't ready yet: attach again (every 2 s at first, then every 10 s)
                if (_mfdAttachedAt > 0f && _mfdEnabled.Value && Time.time > _mfdNextCheck)
                {
                    _mfdNextCheck = Time.time + (Time.time - _mfdAttachedAt < 20f ? 2f : 10f);
                    if (_mfds.NeedsReattach(_ac))
                    {
                        _mfds.Attach(_ac, MfdDisplays.ParsePages(_mfdPages.Value));
                        Log.LogInfo($"Cockpit MFDs changed, attached again: {_mfds.Count}.");
                    }
                }
                if (_comLogAt > 0f && Time.time > _comLogAt) { _comLogAt = -1f; LogBalance(); }

                UpdateAudio();
            }
            catch (Exception ex) { LogOnce("update", ex); }
        }

        private void HandleKeys()
        {
            Keyboard kb = Keyboard.current;
            if (kb == null) return;
            if (GUIUtility.keyboardControl != 0) return; // typing in the placer's search box
            if (kb[_keyRadar.Value].wasPressedThisFrame) _showRadar = !_showRadar;
            if (kb[_keyRwr.Value].wasPressedThisFrame) _showRwr = !_showRwr;
            if (kb[_keyMap.Value].wasPressedThisFrame) _showMap = !_showMap;
            if (kb[_keyFullMap.Value].wasPressedThisFrame) ToggleFullMap();
            PodKeys(kb);
            if (kb[_keyHsd.Value].wasPressedThisFrame) _showHsd = !_showHsd;
            if (kb[_keyEcm.Value].wasPressedThisFrame) RadarCommand("ecm:toggle");
            if (kb[_keyHud.Value].wasPressedThisFrame)
            {
                _hudOn = !_hudOn;
                Shared.ShowToast($"HUD {(_hudOn ? "ON" : "OFF")}  ({Draw.KeyName(_keyHud.Value)})", 2f);
            }
            if (kb[_keyInvertPitch.Value].wasPressedThisFrame)
            {
                _invertPitch.Value = !_invertPitch.Value;
                Shared.ShowToast($"PITCH {(_invertPitch.Value ? "INVERTED" : "NORMAL")}  ({Draw.KeyName(_keyInvertPitch.Value)})", 2.5f);
            }
            if (kb[_keyInvertRoll.Value].wasPressedThisFrame)
            {
                _invertRoll.Value = !_invertRoll.Value;
                Shared.ShowToast($"ROLL {(_invertRoll.Value ? "INVERTED" : "NORMAL")}  ({Draw.KeyName(_keyInvertRoll.Value)})", 2.5f);
            }
            if (kb[_keyRadarRange.Value].wasPressedThisFrame) _radarRangeIdx = (_radarRangeIdx + 1) % Ranges.Length;
            if (_ac != null)
            {
                if (kb[_keyRadarMode.Value].wasPressedThisFrame) RadarCommand("mode");
                if (kb[_keyRadarLock.Value].wasPressedThisFrame) RadarCommand("lock");
                if (kb[_keyRadarNext.Value].wasPressedThisFrame) RadarCommand("next");
                if (kb[_keyMark.Value].wasPressedThisFrame) RadarCommand("nav:mark");
                if (kb[_keyStptNext.Value].wasPressedThisFrame) RadarCommand("nav:next");
                if (kb[_keyStptPrev.Value].wasPressedThisFrame) RadarCommand("nav:prev");
            }
            if (kb[_keyMapRange.Value].wasPressedThisFrame) _mapRangeIdx = (_mapRangeIdx + 1) % Ranges.Length;
        }

        private bool RadarConeMode => _radarConeOnly.Value;

        private void SwitchAircraft(AircraftScript ac)
        {
            Unsubscribe();
            _ac = ac;
            _threats.Clear();
            _trail.Clear();
            if (_ac == null && _terrain != null) { _terrain.Destroy(); _terrain = null; }
            _mfds.Detach();
            _lad.Detach();
            _mfdAttachedAt = -1f;
            _radar.Reset();
            _dl.Reset();
            Stealth.Reset();
            if (_ac != null)
            {
                _mfdAttachAt = Time.time + 1f;
                _comLogAt = _logBalance.Value ? Time.time + 2f : -1f;
                Resubscribe();
                Log.LogInfo($"Tracking player aircraft (team {_ac.TeamId}).");
            }
        }

        /// <summary>
        /// Logs where the centre of mass sits relative to each jet engine's thrust line,
        /// in the engine's own frame (+z = thrust direction, +y = up). Used to trim craft designs.
        /// </summary>
        private void LogBalance()
        {
            try
            {
                foreach (MonoBehaviour mb in _ac.GetComponentsInChildren<MonoBehaviour>())
                {
                    if (mb == null || !mb.GetType().Name.Contains("JetEngine")) continue;
                    Rigidbody rb = mb.GetComponentInParent<Rigidbody>();
                    if (rb == null) continue;
                    Vector3 com = mb.transform.InverseTransformPoint(rb.worldCenterOfMass);
                    float angle = Mathf.Atan2(-com.y, com.z) * Mathf.Rad2Deg;
                    Log.LogInfo($"Balance: {mb.GetType().Name} on '{mb.gameObject.name}': CoM in engine frame x={com.x:0.000} y={com.y:0.000} z={com.z:0.000} m, " +
                                $"body mass {rb.mass:0} kg, fuel {_ac.InstrumentData.Fuel:0.###}. Tilt to put thrust through CoM: {angle:0.0} deg (positive = nose-down tilt).");
                }
            }
            catch (Exception ex) { LogOnce("balance", ex); }
        }

        private void Resubscribe()
        {
            Unsubscribe();
            _subscribedTarget = _ac?.Target;
            if (_subscribedTarget != null) _subscribedTarget.Locked += OnLocked;
        }

        private void Unsubscribe()
        {
            if (_subscribedTarget != null) _subscribedTarget.Locked -= OnLocked;
            _subscribedTarget = null;
        }

        private void OnDestroy()
        {
            CloseFullMap();
            PodSystem.Self = null;
            _pod.Dispose();
            Unsubscribe();
            Shared.Rcs = null;
            Shared.OpenMapPlacing = null;
        }


        // Called by the game whenever something tracks or locks the player's aircraft.
        // The event args are pooled, so copy what we need right away.
        private void OnLocked(object sender, TargetLockEventArgs e)
        {
            try
            {
                ITargetLockSource src = e.Source;
                if (src == null) return;
                float now = Time.time;
                if (!_threats.TryGetValue(src, out Threat t))
                {
                    t = new Threat { FirstSeen = now, Kind = Classify(src) };
                    _threats[src] = t;
                    if (_audio != null && t.Kind != ThreatKind.Missile)
                        _audio.PlayOneShot(_chirp, _volume.Value);
                }
                t.LastSeen = t.LastAlert = now;
                t.Search = false;
                t.Locked = e.Locked;
                if (t.Kind == ThreatKind.Fighter && src is MissileSeeker) t.Kind = Classify(src); // missile may have just been fired
            }
            catch (Exception ex) { LogOnce("onLocked", ex); }
        }

        /// <summary>
        /// Radar works both ways: your RWR hears a ground radar about twice as far away as it could see a normal jet, so in a stealth
        /// jet you know about it long before it knows about you.
        /// </summary>
        private void HearGroundRadars(float now)
        {
            Target me = _ac.Target;
            if (me == null || !GroundRadar.Active) return;
            foreach (GroundRadar.Site s in GroundRadar.Live())
            {
                if (!s.On || !s.Tracks.TryGetValue(me, out GroundRadar.Track k) || !k.LineOfSight) continue;
                float hear = s.Range * 2f;
                if ((s.Position - _ac.Position).sqrMagnitude > hear * hear) continue;
                // the launcher that is about to fire stands for the whole site
                var src = s.Emitter(c => _threats.TryGetValue((ITargetLockSource)c, out Threat a) && now - a.LastAlert < 1f) as ITargetLockSource;
                if (src == null) continue;
                bool search = !k.Up;
                if (!_threats.TryGetValue(src, out Threat t))
                {
                    _threats[src] = t = new Threat { FirstSeen = now, Kind = Classify(src), Search = search };
                    if (_audio != null) _audio.PlayOneShot(search ? _chirp : _toneLow, _volume.Value);
                }
                else if (t.Search && !search && _audio != null) _audio.PlayOneShot(_toneLow, _volume.Value);      // it has found you
                t.Radar = true;
                t.LastSeen = now;
                t.Search = search && now - t.LastAlert > 1f;
            }
        }

        /// <summary>Calls ring(centre in world, radius) for every ground radar you know about: inside the ring it sees you as you fly now.</summary>
        private void RadarRings(Action<Vector3, float, Color> ring)
        {
            Target me = _ac?.Target;
            if (me == null || !_samRings.Value || !GroundRadar.Active) return;
            foreach (GroundRadar.Site s in GroundRadar.Live())
            {
                Component e = s.On ? s.Emitter(c => _threats.ContainsKey((ITargetLockSource)c)) : null;
                if (e == null || !s.Placed && !_threats.ContainsKey((ITargetLockSource)e)) continue;
                bool up = s.Tracks.TryGetValue(me, out GroundRadar.Track k) && k.Up;
                ring(s.Position, GroundRadar.ReachNow(s, me), up ? new Color(1f, 0.25f, 0.2f, 0.85f) : new Color(1f, 0.75f, 0.3f, 0.6f));
            }
        }

        /// <summary>A circle cut off at the edges of a map.</summary>
        private static void ClippedCircle(Vector2 c, float radius, Rect area, Color col, float width)
        {
            const int n = 48;
            Vector2 prev = c + new Vector2(0f, radius);
            for (int i = 1; i <= n; i++)
            {
                float a = i * Mathf.PI * 2f / n;
                Vector2 q = c + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * radius, p0 = prev, p1 = q;
                if (ClipSegment(ref p0, ref p1, area)) Draw.Line(p0, p1, col, width);
                prev = q;
            }
        }

        // compiled once: this is called for every threat several times a frame (RWR, map, HUD)
        private static readonly Func<MissileSeeker, MissileScript> SeekerMissile =
            AccessTools.MethodDelegate<Func<MissileSeeker, MissileScript>>(AccessTools.PropertyGetter(typeof(MissileSeeker), "Missile"));

        private static MissileScript GetSeekerMissile(MissileSeeker seeker)
        {
            try { return SeekerMissile(seeker); } catch { return null; }
        }

        private static ThreatKind Classify(ITargetLockSource src)
        {
            switch (src)
            {
                case MissileSeeker seeker:
                    MissileScript m = GetSeekerMissile(seeker);
                    return m != null && m.Fired ? ThreatKind.Missile : ThreatKind.Fighter;
                case MissileScript ms:
                    return ms.Fired ? ThreatKind.Missile : ThreatKind.Fighter;
                case MissileWeaponSystem _:
                    return ThreatKind.Fighter;
                case AntiAircraftMissileScript _:
                    return ThreatKind.Missile;
                case RotatingMissileLauncherScript _:
                    return ThreatKind.Sam;
                case AntiAircraftTankScript _:
                case ApcTurretScript _:
                    return ThreatKind.Aaa;
                default:
                    return ThreatKind.Unknown;
            }
        }

        /// <summary>World (floating-origin) position of a lock source, or null if unknown / destroyed.</summary>
        private static Vector3? GetSourcePosition(ITargetLockSource src)
        {
            switch (src)
            {
                case MissileSeeker seeker:
                    MissileScript m = GetSeekerMissile(seeker);
                    return m != null ? m.transform.position : (Vector3?)null;
                case MissileWeaponSystem mws:
                    AircraftScript a = mws.TargetingSystem?.Aircraft;
                    return a != null ? a.Position : (Vector3?)null;
                case Component c:
                    return c != null ? c.transform.position : (Vector3?)null;
                default:
                    return null;
            }
        }

        private void UpdateAudio()
        {
            if (_audio == null) return;
            bool missile = false, locked = false;
            foreach (Threat t in _threats.Values)
            {
                if (t.Kind == ThreatKind.Missile) missile = true;
                if (t.Locked) locked = true;
            }
            _beepTimer -= Time.deltaTime;
            if (_beepTimer > 0f) return;
            if (missile) { _audio.PlayOneShot(_toneHigh, _volume.Value); _beepTimer = 0.12f; }
            else if (locked) { _audio.PlayOneShot(_toneLow, _volume.Value); _beepTimer = 0.3f; }
        }

        // =====================================================================
        // Drawing
        // =====================================================================
        private static readonly Color Green = new Color(0.35f, 1f, 0.45f, 0.95f);
        private static readonly Color DimGreen = new Color(0.3f, 0.8f, 0.4f, 0.35f);
        private static readonly Color Red = new Color(1f, 0.25f, 0.2f, 1f);
        private static readonly Color Yellow = new Color(1f, 0.9f, 0.3f, 1f);
        private static readonly Color Cyan = new Color(0.4f, 0.9f, 1f, 1f);
        private static readonly Color Grey = new Color(0.8f, 0.8f, 0.8f, 0.5f);

        private void OnGUI()
        {
            if (!Shared.BlockCameraMouse)
            {
                if (!Tripped("pod mouse")) { try { HandlePodMouse(Event.current); } catch (Exception ex) { Fault("pod mouse", ex); } }
                if (!Tripped("panel drag")) { try { HandlePanelMouse(Event.current); } catch (Exception ex) { Fault("panel drag", ex); } }
            }
            if (Event.current.type == EventType.Repaint)
            {
                DrawAvionics();
            }
            if (!Tripped("full map gui")) { try { FullMapGui(); } catch (Exception ex) { Fault("full map gui", ex); } }
        }

        private void DrawAvionics()
        {
            try
            {
                if (_multiplayerBlocked)
                {
                    Draw.TextLeft(new Rect(10, Screen.height - 24, 400, 20), "SP2 Avionics: disabled in multiplayer", Grey);
                    return;
                }
                if (_ac == null || _ac.MainCockpit == null) return;

                if (_hudOn && !_fmOpen) DrawHud();

                bool inCockpitView = CameraInCockpit();
                bool onMfds = _mfdEnabled.Value && _mfds.Count > 0 && inCockpitView;
                _mfds.SetShown(onMfds);
                bool onPanels = _mfdEnabled.Value && _lad.Count > 0 && inCockpitView;
                if (!Tripped("panel displays"))
                {
                    try
                    {
                        Camera pcam = Assets.Scripts.Flight.Cameras.CameraManagerScript.Instance?.MainCamera ?? Camera.main;
                        _lad.SetShown(onPanels, pcam);
                        if (onPanels && Event.current.type == EventType.Repaint)
                            _lad.Paint(DrawMfdPage, _lad.Showing(MfdPage.Radar) ? Mathf.Max(_mfdHz.Value, 90f) : _mfdHz.Value);
                    }
                    catch (Exception ex) { Fault("panel displays", ex); }
                }
                bool OnScreen(MfdPage pg) => (onMfds && _mfds.Showing(pg)) || (onPanels && _lad.Showing(pg));
                // the radar beam needs every frame to sweep smoothly; the other pages are fine at the set rate
                if (onMfds) _mfds.Paint(DrawMfdPage, _mfds.Showing(MfdPage.Radar) ? Mathf.Max(_mfdHz.Value, 90f) : _mfdHz.Value);
                _panelGrab.Clear();

                float r = _size.Value;
                const float pad = 20f;
                float bottomY = Screen.height - pad - Draw.FooterHeight;
                Vector2 radarC = new Vector2(pad + Draw.Margin + r, bottomY - r);
                float rr = r * 0.8f;
                Vector2 rwrC = new Vector2(radarC.x + r + 2 * Draw.Margin + 14f + rr, bottomY - rr);
                Vector2 mapC = new Vector2(Screen.width - pad - Draw.Margin - r, pad + Draw.TitleHeight + r);
                // In the cockpit, a page that isn't on one of the jet's MFDs (planes with one or two screens, or a screen
                // switched to a game page) still shows as a floating panel, so nothing goes missing.
                // the full map covers the screen: no floating panels under it
                bool radarOn = _showRadar && !OnScreen(MfdPage.Radar) && !_fmOpen;
                bool rwrOn = _showRwr && !OnScreen(MfdPage.Rwr) && !_fmOpen;
                bool mapOn = _showMap && !OnScreen(MfdPage.Map) && !_fmOpen;
                Vector2 hsdC = mapOn ? new Vector2(mapC.x, mapC.y + 2f * r + Draw.FooterHeight + Draw.TitleHeight + 12f) : mapC;
                if (radarOn) DrawRadar(PanelAt("RADAR", radarC, r), r);
                if (rwrOn) DrawRwr(PanelAt("RWR", rwrC, rr), rr);
                if (mapOn) DrawMap(PanelAt("MAP", mapC, r), r);
                if (_showHsd && !OnScreen(MfdPage.Hsd) && !_fmOpen) DrawHsd(PanelAt("HSD", hsdC, r), r);
                if (!Tripped("pod panel")) { try { DrawPod(); } catch (Exception ex) { Fault("pod panel", ex); } }
            }
            catch (Exception ex) { LogOnce("ongui", ex); }
        }

        // ---------------- movable floating panels ----------------
        /// <summary>Centre of a floating panel (radius r around it): where it was dragged to, else its default spot.
        /// Kept fully on screen, and its title bar is remembered for dragging.</summary>
        private Vector2 PanelAt(string id, Vector2 def, float r)
        {
            Vector2 c = _panelCustom.TryGetValue(id, out Vector2 f) ? new Vector2(f.x * Screen.width, f.y * Screen.height) : def;
            float m = Draw.Margin;
            c.x = Mathf.Clamp(c.x, r + m, Mathf.Max(r + m, Screen.width - r - m));
            c.y = Mathf.Clamp(c.y, r + Draw.TitleHeight, Mathf.Max(r + Draw.TitleHeight, Screen.height - r - Draw.FooterHeight));
            _panelGrab[id] = new Rect(c.x - r - m, c.y - r - Draw.TitleHeight, 2f * (r + m), Draw.TitleHeight - 3f);
            _panelDrawn[id] = c;
            if (_panelGrab[id].Contains(Event.current.mousePosition) || _dragPanel == id)
                Draw.Rect(_panelGrab[id], new Color(0.3f, 1f, 0.45f, _dragPanel == id ? 0.25f : 0.12f));
            return c;
        }

        /// <summary>Left-drag a title bar to move a floating panel, right-click it to put it back.</summary>
        private void HandlePanelMouse(Event e)
        {
            if (_panelsLocked.Value || _ac == null) { _dragPanel = null; return; }
            switch (e.type)
            {
                case EventType.MouseDown:
                    foreach (KeyValuePair<string, Rect> kv in _panelGrab)
                    {
                        if (!kv.Value.Contains(e.mousePosition)) continue;
                        if (e.button == 0)
                        {
                            _dragPanel = kv.Key;
                            _dragOffset = (_panelDrawn.TryGetValue(kv.Key, out Vector2 c) ? c : e.mousePosition) - e.mousePosition;
                        }
                        else if (e.button == 1 && _panelCustom.Remove(kv.Key)) SavePanelPositions();
                        e.Use();
                        return;
                    }
                    break;
                case EventType.MouseDrag:
                    if (_dragPanel == null) break;
                    Vector2 p = e.mousePosition + _dragOffset;
                    _panelCustom[_dragPanel] = new Vector2(p.x / Mathf.Max(1, Screen.width), p.y / Mathf.Max(1, Screen.height));
                    e.Use();
                    break;
                case EventType.MouseUp:
                    if (_dragPanel == null) break;
                    _dragPanel = null;
                    SavePanelPositions();
                    e.Use();
                    break;
            }
            if (e.rawType == EventType.MouseUp && _dragPanel != null) { _dragPanel = null; SavePanelPositions(); }
        }

        /// <summary>Is the mouse on a title bar (or dragging)? Read in Update so the camera patches can hold the view still.</summary>
        private void UpdatePanelMouse()
        {
            bool over = false, pod = false;
            Mouse mouse = Mouse.current;
            if (mouse != null && _ac != null)
            {
                Vector2 at = mouse.position.ReadValue();
                pod = PodMouseOver(new Vector2(at.x, Screen.height - at.y));
            }
            if (!_panelsLocked.Value && mouse != null && _ac != null)
            {
                if (_dragPanel != null && !mouse.leftButton.isPressed) { _dragPanel = null; SavePanelPositions(); }
                Vector2 mp = mouse.position.ReadValue();
                mp.y = Screen.height - mp.y;
                over = _dragPanel != null;
                foreach (Rect g in _panelGrab.Values) if (g.Contains(mp)) { over = true; break; }
            }
            Shared.PanelMouse = over || pod;
        }

        private void LoadPanelPositions()
        {
            _panelCustom.Clear();
            foreach (string entry in (_panelPos.Value ?? "").Split(';'))
            {
                string[] kv = entry.Split('=');
                if (kv.Length != 2) continue;
                string[] xy = kv[1].Split(',');
                if (xy.Length == 2 &&
                    float.TryParse(xy[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
                    float.TryParse(xy[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y))
                    _panelCustom[kv[0].Trim()] = new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
            }
        }

        private void SavePanelPositions()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            _panelPos.Value = string.Join(";", System.Linq.Enumerable.Select(_panelCustom, kv => $"{kv.Key}={kv.Value.x.ToString("0.0000", ci)},{kv.Value.y.ToString("0.0000", ci)}"));
        }

        /// <summary>Radar controls from keys and MFD buttons: "mode", "lock", "next".</summary>
        private void RadarCommand(string cmd)
        {
            if (_ac == null) return;
            TargetingSystem ts = _ac.TargetingSystem;
            if (cmd.StartsWith("sms:"))
            {
                if (int.TryParse(cmd.Substring(4), out int idx)) SelectStore(ts, idx);
                _mfdRefreshSms = true;
                return;
            }
            if (cmd.StartsWith("nav:"))
            {
                NavCommand(ts, cmd.Substring(4));
                return;
            }
            if (cmd.StartsWith("ext:"))
            {
                string what = cmd.Substring(4);
                Shared.ExtraMfdPage ext = Shared.ExtraPage;
                if (ext?.Press != null && what.StartsWith("b") && int.TryParse(what.Substring(1), out int bi)) ext.Press(bi);
                return;
            }
            if (cmd == "ecm:toggle")
            {
                if (!_ecmEnabled.Value) { Shared.ShowToast("ECM disabled in config", 2f); return; }
                Jamming.PlayerOn = !Jamming.PlayerOn;
                Shared.ShowToast(Jamming.PlayerOn ? (Stealth.IsStealthCraft ? "ECM ON - STEALTH LOST" : "ECM ON") : "ECM OFF", 2f);
                _mfdRefreshSms = true;
                return;
            }
            if (cmd == "dl:toggle")
            {
                _dlEnabled.Value = !_dlEnabled.Value;
                Shared.ShowToast($"DATA LINK {(_dlEnabled.Value ? "ON" : "OFF")}", 2f);
                _mfdRefreshHsd = true;
                return;
            }
            switch (cmd)
            {
                case "mode":
                    _radar.CycleMode();
                    break;
                case "lock":
                    if (_radar.Mode == RadarMode.STT) { _radar.Unlock(); break; }
                    Target want = ts?.CurrentTarget;
                    if (want == null || !_radar.IsKnown(want)) want = _radar.NextContact(_ac, null);
                    if (_radar.Lock(_ac, want) && ts != null && ts.CurrentTarget != want) TrySelect(ts, want);
                    break;
                case "next":
                    Target next = _radar.NextContact(_ac, ts?.CurrentTarget);
                    if (next != null && ts != null) TrySelect(ts, next);
                    if (_radar.Mode == RadarMode.STT && next != null) _radar.Lock(_ac, next);
                    break;
            }
            _mfdRefreshRadar = true; // relabel MFD buttons next frame (not from inside the MFD's own Lua call)
        }

        private void NavCommand(TargetingSystem ts, string cmd)
        {
            switch (cmd)
            {
                case "next": _nav.Next(1); break;
                case "prev": _nav.Next(-1); break;
                case "del": _nav.DeleteActive(); break;
                case "mark":
                    Target t = ts?.CurrentTarget;
                    _nav.Mark(_ac, t != null && !t.IsDead ? t.Position : (Vector3?)null);
                    break;
            }
            if (_nav.Event != null && Time.time - _nav.EventTime < 0.5f)
            {
                Shared.ShowToast(_nav.Event, 2f);
            }
        }

        private void TrySelect(TargetingSystem ts, Target t)
        {
            if (!Tripped("select")) { try { ts.CurrentTarget = t; } catch (Exception ex) { Fault("select", ex); } }
        }

        private string RadarLabel(string what)
        {
            if (what.StartsWith("sms:") && int.TryParse(what.Substring(4), out int si))
            {
                List<WeaponSystem> list = StoreSystems(_ac?.TargetingSystem);
                if (si < 1 || si > list.Count) return "";
                WeaponSystem ws = list[si - 1];
                return $"{StoreCode(ws)} {ws.Ammo}";
            }
            if (what.StartsWith("flag:sms:") && int.TryParse(what.Substring(9), out int fi))
            {
                TargetingSystem ts = _ac?.TargetingSystem;
                List<WeaponSystem> list = StoreSystems(ts);
                return fi >= 1 && fi <= list.Count && ts.SelectedWeaponSystem == list[fi - 1] ? "1" : "";
            }
            switch (what)
            {
                case "mode": return _radar.Mode == RadarMode.TWS ? "TWS" : _radar.Mode == RadarMode.STT ? "STT" : "RWS";
                case "lock": return _radar.Mode == RadarMode.STT ? "UNLK" : "LOCK";
                case "dl": return _dlEnabled.Value ? "DL ON" : "DL OFF";
                case "flag:dl": return _dlEnabled.Value ? "1" : "";
                case "ecm": return "ECM";
                case "flag:ext": return Shared.ExtraPage != null ? "1" : "";
                case "ext:short": return Shared.ExtraPage?.Short ?? "";
                case "ext:b1": case "ext:b2": case "ext:b3":
                    try { return Shared.ExtraPage?.ButtonLabel?.Invoke(what[5] - '0') ?? ""; } catch { return ""; }
                case "flag:ecm": return Jamming.PlayerJamming ? "1" : "";
                default: return "";
            }
        }

        // ---------------- stores (SMS) ----------------
        private const int MaxStoreButtons = 7;

        /// <summary>The selectable weapon systems (not the gun), in a stable order for the SMS buttons.</summary>
        private static List<WeaponSystem> StoreSystems(TargetingSystem ts)
        {
            var list = new List<WeaponSystem>();
            if (ts == null) return list;
            foreach (WeaponSystem ws in ts.WeaponSystemsReadOnly)
                if (ws != null && !(ws is GunWeaponSystem) && list.Count < MaxStoreButtons) list.Add(ws);
            return list;
        }

        private static string StoreCode(WeaponSystem ws)
        {
            foreach (Station st in Weapons.Stations)
                if (st.System == ws) return st.Short;
            return Weapons.ShortType(ws, null);
        }

        private string SmsSignature(TargetingSystem ts)
        {
            if (ts == null) return "";
            var sb = new System.Text.StringBuilder();
            foreach (WeaponSystem ws in StoreSystems(ts)) sb.Append(ws.GetHashCode()).Append(':').Append(ws.Ammo).Append(';');
            sb.Append(ts.SelectedWeaponSystem?.GetHashCode() ?? 0).Append('/').Append((int)ts.Mode);
            return sb.ToString();
        }

        private void SelectStore(TargetingSystem ts, int index)
        {
            List<WeaponSystem> list = StoreSystems(ts);
            if (index < 1 || index > list.Count) return;
            WeaponSystem ws = list[index - 1];
            try
            {
                ts.SelectWeaponSystem(ws);
                if (ts.SelectedWeaponSystem != ws)
                {
                    // the weapon doesn't match the master mode: switch A-A / A-G to suit it, like the real SMS
                    ts.Mode = (ws.WeaponFunction & WeaponFunction.AirToAir) != 0
                        ? TargetingSystem.TargetingSystemMode.AirToAir
                        : TargetingSystem.TargetingSystemMode.AirToGround;
                    ts.SelectWeaponSystem(ws);
                }
            }
            catch (Exception ex) { LogOnce("sms select", ex); }
        }

        private static string StoreStatus(TargetingSystem ts, MissileScript m, Radar radar, bool realism)
        {
            if (m == null) return "READY";
            TrackedTarget tt = ts?.CurrentTrackedTarget;
            if (tt != null && tt.IsLocked) return "LOCKED";
            if (realism && ts?.CurrentTarget != null)
            {
                if (m.Modifier.Seeker == SeekerType.SemiActiveRadar && !radar.IsStt(ts.CurrentTarget)) return "NEED STT";
                if (m.Modifier.Seeker == SeekerType.ActiveRadar && !radar.IsKnown(ts.CurrentTarget)) return "NO RADAR CONTACT";
            }
            if (tt != null && tt.LockPercentage > 0f) return $"LOCKING {tt.LockPercentage * 100f:0}%";
            return ts?.CurrentTarget == null ? "NO TGT" : "SEARCH";
        }

        /// <summary>F-16 style stores page: jet planform with stations, selected weapon data and launch zone.</summary>
        private void DrawSms(Rect area)
        {
            TargetingSystem ts = _ac.TargetingSystem;
            Draw.Panel(area, "SMS", ts == null ? "" : ModeShort(ts.Mode), out Rect f1, out Rect f2);
            WeaponSystem sel = ts?.SelectedWeaponSystem;

            // planform, nose up; scale from the stations' spread
            float span = 5f, aft = 6f, fwd = 2f;
            foreach (Station st in Weapons.Stations)
            {
                span = Mathf.Max(span, Mathf.Abs(st.Local.x) + 0.5f);
                aft = Mathf.Max(aft, -st.Local.z + 1f);
                fwd = Mathf.Max(fwd, st.Local.z + 1f);
            }
            Rect plan = new Rect(area.x + area.width * 0.12f, area.y + 14f, area.width * 0.76f, area.height * 0.46f);
            float sc = Mathf.Min(plan.width / (2f * span), plan.height / (aft + fwd + 2f));
            Vector2 origin = new Vector2(plan.center.x, plan.y + (fwd + 1f) * sc); // cockpit position
            Vector2 P(float x, float z) => origin + new Vector2(x * sc, -z * sc);
            // simple delta-ish outline: nose, wings, tails
            Vector2[] outline =
            {
                P(0, fwd + 0.8f), P(0.7f, fwd - 1f), P(0.8f, -aft * 0.25f), P(span - 0.3f, -aft * 0.55f), P(span - 0.3f, -aft * 0.7f),
                P(0.9f, -aft * 0.6f), P(1.8f, -aft * 0.95f), P(0.6f, -aft), P(-0.6f, -aft), P(-1.8f, -aft * 0.95f), P(-0.9f, -aft * 0.6f),
                P(-span + 0.3f, -aft * 0.7f), P(-span + 0.3f, -aft * 0.55f), P(-0.8f, -aft * 0.25f), P(-0.7f, fwd - 1f), P(0, fwd + 0.8f),
            };
            for (int i = 0; i < outline.Length - 1; i++) Draw.Line(outline[i], outline[i + 1], DimGreen, 1.2f);

            foreach (Station st in Weapons.Stations)
            {
                Vector2 p = P(st.Local.x, st.Local.z);
                bool isSel = st.System == sel;
                Color col = !st.Loaded ? Grey : isSel ? Cyan : Green;
                Draw.Square(p, 3.5f, col, isSel ? 1.8f : 1.2f);
                Draw.Text(p + new Vector2(0, st.Local.x >= 0 ? 10f : 10f), st.Loaded ? st.Short : "--", col, 9);
            }

            // selected weapon block
            float y = plan.yMax + 4f, lh = 13f, x = area.x + 4f, w = area.width - 8f;
            MissileScript m = Weapons.SelectedMissile(ts);
            if (sel != null)
            {
                string name = (sel.WeaponPartName ?? "").ToUpperInvariant();
                if (name.Length > 22) name = name.Substring(0, 22);
                Draw.TextLeft(new Rect(x, y, w, lh), $"{StoreCode(sel)}  {name}", Cyan, 11);
                Draw.TextRight(new Rect(x, y, w, lh), $"x{sel.Ammo}", Cyan, 11);
                y += lh;
                if (m != null)
                {
                    Draw.TextLeft(new Rect(x, y, w, lh), Weapons.SeekerName(m), Footer, 10);
                    string status = StoreStatus(ts, m, _radar, _radarRealism.Value);
                    Draw.TextRight(new Rect(x, y, w, lh), status, status == "LOCKED" ? Green : status.StartsWith("NEED") || status.StartsWith("NO ") ? Yellow : Footer, 10);
                    y += lh;
                    if (_dlz.Valid)
                    {
                        Draw.TextLeft(new Rect(x, y, w, lh), $"RMAX {RangeKm(_dlz.Rmax)}  RNE {RangeKm(_dlz.Rne)}  RMIN {RangeKm(_dlz.Rmin)}", Footer, 10);
                        y += lh;
                        string inRng = _dlz.Range < _dlz.Rmin ? "TOO CLOSE" : _dlz.NoEscape ? "NO ESCAPE" : _dlz.InRange ? "IN RANGE" : "OUT OF RANGE";
                        Color rc = _dlz.NoEscape ? Green : _dlz.InRange ? Green : Yellow;
                        Draw.TextLeft(new Rect(x, y, w, lh), $"RNG {RangeKm(_dlz.Range)}" + (_dlz.Tof > 0f ? $"  TOF {_dlz.Tof:0}s" : ""), Footer, 10);
                        Draw.TextRight(new Rect(x, y, w, lh), inRng, rc, 10);
                        y += lh;
                    }
                    else
                    {
                        Draw.TextLeft(new Rect(x, y, w, lh), $"MAX LOCK RANGE {RangeKm(m.Modifier.MaxRange)}", Footer, 10);
                        y += lh;
                    }
                }
            }
            else Draw.TextLeft(new Rect(x, y, w, lh), "NO WEAPON SELECTED", Yellow, 11);

            // own radar signature (stealth)
            float rcs = 0f;
            try { rcs = _ac.Target != null ? _ac.Target.GetSignature(SignatureType.Radar) : _ac.RadarSignature; } catch { }
            string rcsTxt;
            if (_rcsEnabled.Value)
            {
                // what a radar level with you sees from the nose, the side and the tail, in m² (5 m² = fighter-sized)
                Transform ck = _ac.MainCockpit.transform;
                Vector3 fl = new Vector3(ck.forward.x, 0f, ck.forward.z).normalized, rl = new Vector3(ck.right.x, 0f, ck.right.z).normalized;
                float raw = Rcs.RawSignature(_ac);
                string M(Vector3 dir) => Rcs.FormatM2(Rcs.ToM2(raw * Rcs.AspectMultiplier(_ac, ck.position + dir * 5000f)));
                rcsTxt = $"RCS m\u00B2 NOSE {M(fl)}  SIDE {M(rl)}  TAIL {M(-fl)}";
            }
            else
            {
                rcsTxt = $"RCS {rcs:0}";
                rcsTxt += $"  ({rcs / Rcs.Reference * 100f:0}% of a fighter)";
            }
            Color rcsCol = Footer;
            if (Jamming.PlayerJamming)
            {
                rcsTxt += Stealth.IsStealthCraft ? "  ECM: STEALTH LOST" : "  ECM ON";
                rcsCol = Stealth.IsStealthCraft ? Yellow : Green;
            }
            else if (Stealth.IsStealthCraft)
            {
                rcsTxt += Stealth.BaysOpen ? "  BAY OPEN" : "  STEALTH";
                rcsCol = Stealth.BaysOpen ? Yellow : Green;
            }
            Draw.TextLeft(new Rect(x, area.yMax - lh, w, lh), rcsTxt, rcsCol, 10);

            GunWeaponSystem gun = ts?.GunsWeaponSystem;
            string gunTxt = gun == null ? "GUN --" : gun.Ammo >= 100000 ? "GUN ∞" : $"GUN {gun.Ammo}";
            Draw.TextLeft(f1, $"{gunTxt}   CM {ts?.CountermeasureAmmo ?? 0}", Footer, 11);
            if (!Draw.Compact) Draw.TextLeft(f2, "Select weapons with the MFD side buttons", Hint, 10);
        }

        private static string RangeKm(float m) => m >= 10000f ? $"{m / 1000f:0}k" : $"{m / 1000f:0.0}k";

        private static string ModeShort(TargetingSystem.TargetingSystemMode mode)
        {
            switch (mode)
            {
                case TargetingSystem.TargetingSystemMode.AirToAir: return "A-A";
                case TargetingSystem.TargetingSystemMode.AirToGround: return "A-G";
                case TargetingSystem.TargetingSystemMode.Off: return "OFF";
                default: return mode.ToString().ToUpperInvariant();
            }
        }

        private bool CameraInCockpit()
        {
            Camera cam = Assets.Scripts.Flight.Cameras.CameraManagerScript.Instance?.MainCamera;
            if (cam == null) cam = Camera.main;
            return cam != null && Hud.IsInCockpit(cam, _ac);
        }

        /// <summary>One MFD page, drawn into a square of the given logical size (top-left origin).</summary>
        private void DrawMfdPage(MfdPage page, Vector2 size, bool bezelLabels)
        {
            float r;
            Vector2 c;
            if (bezelLabels)
            {
                // Keep the top and bottom button rows clear for the game's bezel labels (MENU, RDR, MAP, RWR, RNG-/+),
                // and the side columns (SMS, HSD, STP+, NEXT...) so the scope edge isn't hidden under them.
                float top = MfdDisplays.ButtonRow, bottom = MfdDisplays.ButtonRow;
                float sides = MfdDisplays.SideColumn;
                r = Mathf.Min((size.x - 2 * sides) / 2f, (size.y - top - bottom - Draw.FooterHeight) / 2f) - 1f;
                c = new Vector2(size.x / 2f, top + 1f + r);
            }
            else
            {
                // Panel box: 2r + 2*Margin wide, 2r + Title + Footer tall.
                r = Mathf.Min((size.x - 2 * Draw.Margin) / 2f, (size.y - Draw.TitleHeight - Draw.FooterHeight) / 2f) - 2f;
                c = new Vector2(size.x / 2f, Draw.TitleHeight + 2f + r);
            }
            Draw.Compact = bezelLabels;
            try
            {
                switch (page)
                {
                    case MfdPage.Radar: DrawRadar(c, r); break;
                    case MfdPage.Map: DrawMap(c, r); break;
                    case MfdPage.Rwr: DrawRwr(c, r); break;
                    case MfdPage.Hsd: DrawHsd(c, r); break;
                    case MfdPage.Extra:
                    {
                        float ms = bezelLabels ? MfdDisplays.SideColumn : Draw.Margin;
                        float mt = bezelLabels ? MfdDisplays.ButtonRow : Draw.TitleHeight;
                        float mb = bezelLabels ? MfdDisplays.ButtonRow : 0f;
                        Shared.ExtraPage?.Draw?.Invoke(new Rect(ms, mt, size.x - 2f * ms, size.y - mt - mb));
                        break;
                    }
                    case MfdPage.Sms:
                        // keep the side button labels clear too
                        float side = bezelLabels ? MfdDisplays.SideColumn : Draw.Margin;
                        float top = bezelLabels ? MfdDisplays.ButtonRow : Draw.TitleHeight;
                        float bottom = bezelLabels ? MfdDisplays.ButtonRow : 0f;
                        DrawSms(new Rect(side, top, size.x - 2f * side, size.y - top - bottom - Draw.FooterHeight));
                        break;
                }
            }
            finally { Draw.Compact = false; }
        }

        private float HeadingRad
        {
            get
            {
                Vector3 f = _ac.MainCockpit.transform.forward;
                return Mathf.Atan2(f.x, f.z);
            }
        }

        private static float BearingTo(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            return Mathf.Atan2(d.x, d.z);
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private Color ContactColor(Target t, FlightSceneScript fs)
        {
            AggressionLevel lvl = fs.TeamAggressionManager != null
                ? fs.TeamAggressionManager.GetAggressionLevel(_ac.TeamId, t.TeamId)
                : AggressionLevel.Unknown;
            switch (lvl)
            {
                case AggressionLevel.Hostile: return Red;
                case AggressionLevel.Friendly: return Green;
                default: return Yellow;
            }
        }

        /// <summary>Aircraft closer than this are "seen" by eye and shown on the helmet even without a radar track.</summary>
        private const float VisualRange = 8000f;

        /// <summary>Known to the pilot: own radar, the data link (tracks and friendly positions), or within visual range.</summary>
        private bool SensorKnown(Target t) =>
            _radar.IsKnown(t) || _dl.IsKnown(t) || _dl.IsFriendly(t) || Vector3.Distance(t.Position, _ac.Position) < VisualRange;

        private static string RangeLabel(float m) => m >= 1000f ? $"{m / 1000f:0} km" : $"{m:0} m";

        // ---------------- HUD / helmet display ----------------
        private void DrawHud()
        {
            Camera cam = Assets.Scripts.Flight.Cameras.CameraManagerScript.Instance?.MainCamera;
            if (cam == null) cam = Camera.main;
            if (cam == null) return;
            FlightSceneScript fs = FlightSceneScript.Instance;
            _threatCues.Clear();
            foreach (KeyValuePair<ITargetLockSource, Threat> kv in _threats)
            {
                if (kv.Value.Search) continue;
                Vector3? pos = GetSourcePosition(kv.Key);
                if (pos.HasValue) _threatCues.Add(new Hud.ThreatCue { Position = pos.Value, Missile = kv.Value.Kind == ThreatKind.Missile });
            }
            _hud.Metric = _hudMetric.Value;
            _hud.RadarText = _radar.Mode.ToString();
            _hud.Dlz = _dlz;
            _hud.Ecm = Jamming.PlayerJamming;
            Steerpoint sp = _nav.Current;
            _hud.Steer = sp == null ? default(Hud.SteerInfo) : new Hud.SteerInfo
            {
                Valid = true,
                World = sp.Abs - (_ac.GlobalPosition - _ac.Position),
                Label = $"STPT {_nav.Active + 1} {sp.Name}",
                Range = Navigation.HorizontalDistance(_ac.GlobalPosition, sp.Abs),
                Ete = Navigation.TimeToGo(_ac, sp.Abs),
            };
            _hud.HmdEnabled = _hudHelmet.Value;
            _hud.HelmetHud = _hudHelmetFull.Value;
            _hud.HelmetBlankInHud = _hudHelmetBlank.Value;
            _hud.GunMuzzleVelocity = _hudGunVelocity.Value;
            _hud.UsePhysicalGlass = _hudPhysicalGlass.Value;
            _hud.SuppressGlassHud = !_hudHideCraftLabels.Value && _craftHud.Found;
            _hud.GlassTint = Mathf.Clamp01(_hudGlassTint.Value);
            _hud.GlassPartName = string.IsNullOrEmpty(_hudGlassName.Value) ? "HUD" : _hudGlassName.Value;
            _hud.Render(_ac, cam, fs?.TargetRegistry?.Targets, t => ContactColor(t, fs), _threatCues,
                t => !_radarRealism.Value || SensorKnown(t),
                t => _radar.IsStt(t));
        }

        // ---------------- Radar (heading-up PPI with sweeping beam) ----------------
        private static readonly Color Footer = new Color(0.85f, 0.95f, 0.88f, 1f);
        private static readonly Color Hint = new Color(0.7f, 0.75f, 0.72f, 0.85f);

        private void DrawRadar(Vector2 c, float r)
        {
            float range = Ranges[_radarRangeIdx];
            RadarMode mode = _radar.Mode;
            Draw.Scope(c, r, "RADAR", $"{mode}  {RangeLabel(range)}", out Rect f1, out Rect f2);
            for (int i = 1; i < 4; i++) Draw.Circle(c, r * i / 4f, DimGreen, 1f, 48);
            float gimbal = _radar.GimbalDeg * Mathf.Deg2Rad;
            Draw.Line(c, Draw.Polar(c, -gimbal, r), DimGreen);
            Draw.Line(c, Draw.Polar(c, gimbal, r), DimGreen);
            if (mode == RadarMode.TWS)
            {
                // TWS scan limits
                float half = _radar.ScanHalf;
                Draw.Line(Draw.Polar(c, -half, r * 0.9f), Draw.Polar(c, -half, r), Green, 2f);
                Draw.Line(Draw.Polar(c, half, r * 0.9f), Draw.Polar(c, half, r), Green, 2f);
            }

            // beam: sweeping with an afterglow in RWS/TWS, fixed on the target in STT
            float beam = _radar.BeamAz;
            if (mode != RadarMode.STT)
            {
                // afterglow traced from where the beam really was, so it follows the beam through the turnarounds;
                // spokes close enough together (about a pixel apart at the rim) to read as one fading sector
                float glowSec = Mathf.Min(0.4f, _radar.SweepPeriod * 0.28f);
                float maxSpeed = _radar.ScanHalf * Mathf.PI / _radar.SweepPeriod;         // rad/s mid-scan
                float spacing = 1.8f / Mathf.Max(20f, r);                                 // rad between spokes
                int n = Mathf.Clamp(Mathf.CeilToInt(maxSpeed * glowSec / spacing), 10, 60);
                float inner = r * 0.05f;
                for (int i = n; i >= 1; i--)
                {
                    float k = (float)i / (n + 1);
                    float a = _radar.BeamAzAgo(glowSec * k);
                    float alpha = 0.22f * Mathf.Pow(1f - k, 1.6f);
                    Draw.Line(Draw.Polar(c, a, inner), Draw.Polar(c, a, r), new Color(0.35f, 1f, 0.45f, alpha), 3f);
                }
                Draw.Line(c, Draw.Polar(c, beam, r), new Color(0.6f, 1f, 0.65f, 0.95f), 2f);
            }
            else Draw.Line(c, Draw.Polar(c, beam, r), new Color(0.4f, 0.9f, 1f, 0.6f), 1.5f);
            Draw.Triangle(c, 0f, 7f, Cyan);

            FlightSceneScript fs = FlightSceneScript.Instance;
            Vector3 meAbs = _ac.GlobalPosition;
            Vector3 toAbs = _ac.GlobalPosition - _ac.Position;
            Transform ck = _ac.MainCockpit.transform;
            float hdg = HeadingRad;
            Target selected = _ac.TargetingSystem?.CurrentTarget;
            float now = Time.time;
            float fade = _radar.SweepPeriod * 2f;
            int shown = 0;

            foreach (RadarTrack tr in _radar.Tracks.Values)
            {
                Target t = tr.Target;
                if (t == null) continue;
                bool stt = _radar.IsStt(t);
                float age = now - tr.LastSeen;
                // TWS/STT tracks are extrapolated between hits; RWS contacts stay where they were painted
                Vector3 abs = stt ? t.Position + toAbs : (mode == RadarMode.TWS && tr.Hits >= 2 ? tr.Abs + tr.Velocity * age : tr.Abs);
                Vector3 d = abs - meAbs;
                float dist = Mathf.Sqrt(d.x * d.x + d.z * d.z);
                if (dist > range) continue;
                float rel = Mathf.Atan2(d.x, d.z) - hdg;
                Vector2 s = Draw.Polar(c, rel, dist / range * r);
                Color col = ContactColor(t, fs);
                if (!stt) col.a = Mathf.Lerp(1f, 0.25f, Mathf.Clamp01(age / fade));
                bool track = stt || _radar.IsTracked(t);
                if (track)
                {
                    // track file: symbol + velocity vector (aspect)
                    Draw.Square(s, 4f, col, 2f);
                    Vector3 v = stt ? t.Velocity : tr.Velocity;
                    if (v.sqrMagnitude > 25f) Draw.Line(s, Draw.Polar(s, Mathf.Atan2(v.x, v.z) - hdg, 12f), col, 1.5f);
                }
                else Draw.Rect(new Rect(s.x - 3f, s.y - 2f, 6f, 4f), col); // RWS "brick"
                float dAlt = d.y / 1000f;
                Draw.Text(s + new Vector2(0, 11), $"{(dAlt >= 0 ? "+" : "")}{dAlt:0.0}", col, 10);
                if (stt) Draw.Diamond(s, 9f, Cyan, 1.5f);
                else if (t == selected) Draw.Circle(s, 8f, Cyan, 1.2f, 16);
                shown++;
            }

            // data link: surveillance tracks from other jets (hollow circles) and friendly positions (small green circles)
            if (_dl.Enabled)
            {
                foreach (Target t in _dl.Tracks.Keys) if (_dl.IsKnown(t) && !_radar.IsKnown(t)) DlSymbolOnScope(c, r, range, meAbs, hdg, t, ContactColor(t, fs), false);
                foreach (Target t in _dl.Friendlies) DlSymbolOnScope(c, r, range, meAbs, hdg, t, Green, true);
            }

            // jam strobes: jammers the beam swept over but couldn't burn through (bearing only, fading over 2 s)
            foreach (KeyValuePair<Target, float> js in _radar.JamStrobes)
            {
                float age = now - js.Value;
                if (js.Key == null || js.Key.IsDead || age > 2f) continue;
                Vector3 jd = js.Key.Position + toAbs - meAbs;
                float jb = Mathf.Atan2(jd.x, jd.z) - hdg;
                Color jc = ContactColor(js.Key, fs);
                jc.a = Mathf.Lerp(0.9f, 0.15f, age / 2f);
                for (int k = 0; k < 8; k++)
                    Draw.Line(Draw.Polar(c, jb, r * (0.2f + k * 0.1f)), Draw.Polar(c, jb, r * (0.25f + k * 0.1f)), jc, 1.5f);
                Draw.Text(Draw.Polar(c, jb, r * 0.96f + 8f), "J", jc, 11);
            }

            // footer: STT data, or a contact count; radar events (LOCK LOST - NOTCH...) for 2.5 s
            Target stTgt = _radar.SttTarget;
            if (mode == RadarMode.STT && stTgt != null)
            {
                Vector3 me = _ac.Position, p = stTgt.Position;
                float d3 = Vector3.Distance(me, p);
                float closure = Vector3.Dot(stTgt.Velocity - _ac.Velocity, (me - p).normalized);
                string warn = _radar.SttStatus.Length > 0 ? "  " + _radar.SttStatus : "";
                string asp = Rcs.AspectWord(stTgt, me);
                if (asp.Length > 0) asp = "  " + asp;
                Draw.TextLeft(f1, $"STT {d3 / 1000f:0.0} km  {(p.y - me.y) / 1000f:+0.0;-0.0}  Vc {closure * 3.6f:0}{asp}{warn}", _radar.SttStatus.Length > 0 ? Yellow : Cyan, 11);
            }
            else if (_radar.Event != null && now - _radar.EventTime < 2.5f)
                Draw.TextLeft(f1, _radar.Event, _radar.Event.StartsWith("LOCK LOST") ? Red : Yellow, 11);
            else
                Draw.TextLeft(f1, shown == 1 ? "1 contact" : $"{shown} contacts", Footer, 11);
            Draw.TextLeft(f2, $"{Draw.KeyName(_keyRadarMode.Value)} mode  {Draw.KeyName(_keyRadarLock.Value)} lock  {Draw.KeyName(_keyRadarNext.Value)} next", Hint, 10);
        }

        private void DlSymbolOnScope(Vector2 c, float r, float range, Vector3 meAbs, float hdg, Target t, Color col, bool ppli)
        {
            if (t == null || t.IsDead) return;
            Vector3 d = t.Position + (_ac.GlobalPosition - _ac.Position) - meAbs;
            float dist = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            if (dist > range) return;
            Vector2 s = Draw.Polar(c, Mathf.Atan2(d.x, d.z) - hdg, dist / range * r);
            col.a = ppli ? 0.8f : 0.9f;
            Draw.Circle(s, ppli ? 3f : 4.5f, col, 1.5f, 12);
            Vector3 v = t.Velocity;
            if (v.sqrMagnitude > 25f) Draw.Line(Draw.Polar(s, Mathf.Atan2(v.x, v.z) - hdg, ppli ? 3f : 4.5f), Draw.Polar(s, Mathf.Atan2(v.x, v.z) - hdg, ppli ? 9f : 12f), col, 1.2f);
            if (!ppli) Draw.Text(s + new Vector2(0, 11), $"{d.y / 1000f:+0.0;-0.0}", col, 9);
        }

        // ---------------- HSD: GPS navigation + data link picture (heading up) ----------------
        private void DrawHsd(Vector2 c, float r)
        {
            float range = HsdRanges[_hsdRangeIdx];
            Draw.Scope(c, r, "HSD", $"{RangeLabel(range)}  {(_dl.Enabled ? "DL" : "DL OFF")}", out Rect f1, out Rect f2);
            float hdg = HeadingRad;
            Vector3 meAbs = _ac.GlobalPosition;
            Vector3 toAbs = _ac.GlobalPosition - _ac.Position;
            FlightSceneScript fs = FlightSceneScript.Instance;

            // compass rose and half-range ring
            for (int i = 0; i < 36; i++)
            {
                float rel = i * 10f * Mathf.Deg2Rad - hdg;
                bool major = i % 3 == 0;
                Draw.Line(Draw.Polar(c, rel, r * (major ? 0.9f : 0.95f)), Draw.Polar(c, rel, r), major ? Green : DimGreen, 1f);
                if (major)
                {
                    string lbl = i == 0 ? "N" : i == 9 ? "E" : i == 18 ? "S" : i == 27 ? "W" : i.ToString();
                    Draw.Text(Draw.Polar(c, rel, r * 0.82f), lbl, i % 9 == 0 ? Green : DimGreen, 10);
                }
            }
            Draw.Circle(c, r * 0.5f, DimGreen, 1f, 40);
            Draw.Text(Draw.Polar(c, Mathf.PI * 0.75f, r * 0.5f) + new Vector2(12, 0), RangeLabel(range / 2f), DimGreen, 9);

            Vector2 ToScope(Vector3 abs, out float dist)
            {
                Vector3 d = abs - meAbs;
                dist = Mathf.Sqrt(d.x * d.x + d.z * d.z);
                return Draw.Polar(c, Mathf.Atan2(d.x, d.z) - hdg, Mathf.Min(dist, range) / range * r);
            }

            // steerpoints: airfields (circle), carriers (square), markpoints (X); the active one is a cyan diamond with a line to it
            for (int i = 0; i < _nav.Points.Count; i++)
            {
                Steerpoint p = _nav.Points[i];
                Vector2 s = ToScope(p.Abs, out float dist);
                bool active = i == _nav.Active;
                if (dist > range && !active) continue;
                Color col = active ? Cyan : new Color(0.75f, 0.9f, 1f, 0.75f);
                if (active)
                {
                    Draw.Line(c, s, new Color(0.4f, 0.9f, 1f, 0.5f), 1.2f);
                    Draw.Diamond(s, 7f, Cyan, 2f);
                }
                switch (p.Kind)
                {
                    case SteerKind.Airfield: Draw.Circle(s, 4f, col, 1.5f, 12); break;
                    case SteerKind.Carrier: Draw.Square(s, 3.5f, col, 1.5f); break;
                    default:
                        Draw.Line(s + new Vector2(-4, -4), s + new Vector2(4, 4), col, 1.5f);
                        Draw.Line(s + new Vector2(-4, 4), s + new Vector2(4, -4), col, 1.5f);
                        break;
                }
                if (dist <= range) Draw.Text(s + new Vector2(0, -11), (i + 1).ToString(), col, 9);
            }

            // data link picture: surveillance tracks, friendly positions, and own radar tracks
            if (_dl.Enabled)
            {
                foreach (Target t in _dl.Friendlies) HsdContact(c, r, range, meAbs, hdg, t, Green, ppli: true);
                foreach (Target t in _dl.Tracks.Keys) if (_dl.IsKnown(t) && !_radar.IsKnown(t)) HsdContact(c, r, range, meAbs, hdg, t, ContactColor(t, fs), ppli: false);
            }
            foreach (RadarTrack tr in _radar.Tracks.Values)
                if (tr.Target != null && !tr.Target.IsDead && _radar.IsKnown(tr.Target))
                {
                    Vector2 s = ToScope(tr.Target.Position + toAbs, out float dist);
                    if (dist > range) continue;
                    Color col = ContactColor(tr.Target, fs);
                    Draw.Triangle(s, Mathf.Atan2(tr.Target.Velocity.x, tr.Target.Velocity.z) - hdg, 6f, col, 1.8f);
                }

            // RWR threats with a known position
            foreach (KeyValuePair<ITargetLockSource, Threat> kv in _threats)
            {
                Vector3? pos = GetSourcePosition(kv.Key);
                if (!pos.HasValue) continue;
                Vector2 s = ToScope(pos.Value + toAbs, out float dist);
                if (dist > range) continue;
                Color mark = kv.Value.Search ? Yellow : Red;
                Draw.Line(s + new Vector2(-5, -5), s + new Vector2(5, 5), mark, 2f);
                Draw.Line(s + new Vector2(-5, 5), s + new Vector2(5, -5), mark, 2f);
            }

            // ownship
            Draw.Triangle(c, 0f, 8f, Cyan, 2f);
            if (_dl.Enabled)
                Draw.TextLeft(new Rect(c.x - r, c.y - r, r, 14f), $"DL {_dl.Donors} FRND  {_dl.Tracks.Count} TRK", _dl.Donors > 0 ? Footer : Hint, 9);

            Steerpoint sp = _nav.Current;
            if (sp != null)
            {
                float dist = Navigation.HorizontalDistance(meAbs, sp.Abs);
                float brg = Navigation.Bearing(meAbs, sp.Abs);
                Draw.TextLeft(f1, $"{_nav.Active + 1} {sp.Name}  {brg:000}° {RangeLabel(dist)}  {Navigation.Clock(Navigation.TimeToGo(_ac, sp.Abs))}", Cyan, 11);
            }
            else Draw.TextLeft(f1, "NO STEERPOINT", Hint, 11);
            Draw.TextLeft(f2, "GPS " + Navigation.Coordinates(meAbs), Footer, 10);
        }

        private void HsdContact(Vector2 c, float r, float range, Vector3 meAbs, float hdg, Target t, Color col, bool ppli)
        {
            if (t == null || t.IsDead) return;
            Vector3 d = t.Position + (_ac.GlobalPosition - _ac.Position) - meAbs;
            float dist = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            if (dist > range) return;
            Vector2 s = Draw.Polar(c, Mathf.Atan2(d.x, d.z) - hdg, dist / range * r);
            float rad = ppli ? 4f : 5f;
            Draw.Circle(s, rad, col, 1.5f, 14);
            Vector3 v = t.Velocity;
            if (v.sqrMagnitude > 25f)
            {
                float a = Mathf.Atan2(v.x, v.z) - hdg;
                Draw.Line(Draw.Polar(s, a, rad), Draw.Polar(s, a, rad + 8f), col, 1.2f);
            }
            if (ppli) Draw.Text(s + new Vector2(0, 11), DataLink.Short(t.Name), col, 8);
        }

        // ---------------- RWR ----------------
        private void DrawRwr(Vector2 c, float r)
        {
            Draw.Scope(c, r, "RWR", null, out Rect f1, out Rect f2);
            Draw.Circle(c, r * 0.5f, DimGreen, 1f, 40);
            Draw.Circle(c, r * 0.15f, DimGreen, 1f, 20);
            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.PI / 6f;
                Draw.Line(Draw.Polar(c, a, r * 0.92f), Draw.Polar(c, a, r), DimGreen);
            }

            Vector3 me = _ac.Position;
            float hdg = HeadingRad;
            float now = Time.time;
            bool anyMissile = false, anyLock = false, anyTrack = false;

            foreach (KeyValuePair<ITargetLockSource, Threat> kv in _threats)
            {
                Threat t = kv.Value;
                Vector3? pos = GetSourcePosition(kv.Key);
                string sym;
                Color col;
                float ring;
                switch (t.Kind)
                {
                    case ThreatKind.Missile: sym = "M"; ring = 0.35f; anyMissile = true; break;
                    case ThreatKind.Fighter: sym = "F"; ring = 0.7f; break;
                    case ThreatKind.Sam: sym = "S"; ring = 0.75f; break;
                    case ThreatKind.Aaa: sym = "A"; ring = 0.75f; break;
                    default: sym = "U"; ring = 0.8f; break;
                }
                if (t.Locked) anyLock = true;
                bool flash = (now - t.FirstSeen) < 2f && Mathf.Repeat(now, 0.4f) < 0.2f;
                // a ground radar: green while it only searches, yellow once it tracks you
                if (t.Radar && !t.Search) anyTrack = true;
                col = t.Kind == ThreatKind.Missile || t.Locked ? Red : t.Search ? Green : Yellow;
                if (flash) col = Color.white;

                if (pos.HasValue)
                {
                    float rel = BearingTo(me, pos.Value) - hdg;
                    Vector2 s = Draw.Polar(c, rel, r * ring);
                    Draw.Text(s, sym, col, 14);
                    if (t.Locked || t.Kind == ThreatKind.Missile || t.Radar && now - t.LastAlert < 1f) Draw.Diamond(s, 10f, col, 1.5f);
                }
                else
                {
                    Draw.Text(c + new Vector2(0, r * 0.3f), sym + "?", col, 12);
                }
            }

            // enemy jammers: their noise shows as a J at their bearing on the outer ring
            IReadOnlyList<Target> all = FlightSceneScript.Instance?.TargetRegistry?.Targets;
            if (all != null && _ecmEnabled.Value)
                foreach (Target jt in all)
                {
                    if (jt == null || jt.IsDead || jt == _ac.Target || !Jamming.IsJamming(jt)) continue;
                    Vector2 js = Draw.Polar(c, BearingTo(me, jt.Position) - hdg, r * 0.88f);
                    Draw.Text(js, "J", Yellow, 13);
                }

            // Fall back to the game's own warning state if the lock event never fired for some source
            TargetingSystem ts = _ac.TargetingSystem;
            if (ts != null && _threats.Count == 0 && ts.CurrentWarningState != TargetingSystem.WarningState.None)
            {
                anyLock |= ts.CurrentWarningState == TargetingSystem.WarningState.Locked;
                Draw.Text(c, "U?", Yellow, 12);
            }

            string status = anyMissile ? "MISSILE" : anyLock ? "LOCK" : anyTrack ? "TRACKED" : _threats.Count > 0 ? "SEARCH" : "CLEAR";
            Color stCol = anyMissile || anyLock ? (Mathf.Repeat(now, 0.5f) < 0.25f ? Red : Color.white) : anyTrack ? Yellow : Grey;
            Draw.TextAligned(f1, status, stCol, anyMissile ? 15 : 12, TextAnchor.MiddleCenter);
            if (Jamming.PlayerJamming)
                Draw.TextAligned(f2, "ECM ON", Green, 11, TextAnchor.MiddleCenter);
            else
                Draw.TextAligned(f2, $"{Draw.KeyName(_keyRwr.Value)} hide  {Draw.KeyName(_keyEcm.Value)} ECM", Hint, 10, TextAnchor.MiddleCenter);
        }

        // ---------------- Tactical map (north-up, square) ----------------
        private void DrawMap(Vector2 c, float r)
        {
            float range = Ranges[_mapRangeIdx];
            Rect area = new Rect(c.x - r, c.y - r, 2f * r, 2f * r);
            Draw.Panel(area, "MAP", $"{RangeLabel(range)}  N-UP", out Rect f1, out Rect f2);

            // Real terrain underneath, shifted for how far we've moved since the last capture.
            if (_terrain != null && _terrain.HasImage && _terrain.Texture != null && _terrain.CaptureHalfSize > 0f)
            {
                Vector3 moved = _ac.GlobalPosition - _terrain.CaptureCenterAbs;
                float half = _terrain.CaptureHalfSize;
                float uvSize = range / half;
                Vector2 uvCenter = new Vector2(0.5f + moved.x / (2f * half), 0.5f + moved.z / (2f * half));
                Rect uv = new Rect(uvCenter.x - uvSize / 2f, uvCenter.y - uvSize / 2f, uvSize, uvSize);
                GUI.DrawTextureWithTexCoords(area, _terrain.Texture, uv, false);
                Draw.Rect(area, new Color(0f, 0f, 0f, 0.18f)); // slight darkening so symbols pop
            }

            Color ring = new Color(0.5f, 1f, 0.6f, 0.45f);
            for (int i = 1; i < 4; i++)
            {
                float rr = r * i / 4f;
                Draw.Circle(c, rr, ring, 1f, 48);
                Draw.Text(Draw.Polar(c, Mathf.PI * 0.75f, rr) + new Vector2(10, 0), RangeLabel(range * i / 4f), new Color(0.75f, 1f, 0.8f, 0.9f), 9);
            }
            Draw.Line(c + new Vector2(-r, 0), c + new Vector2(r, 0), ring, 1f);
            Draw.Line(c + new Vector2(0, -r), c + new Vector2(0, r), ring, 1f);
            Rect nBox = new Rect(c.x - 8, area.y + 2, 16, 15);
            Draw.Rect(nBox, new Color(0f, 0f, 0f, 0.6f));
            Draw.TextAligned(nBox, "N", Green, 12, TextAnchor.MiddleCenter);

            Vector3 meWorld = _ac.Position;
            Vector3 meAbs = _ac.GlobalPosition;
            float scale = r / range;
            bool Inside(Vector2 s) => Mathf.Abs(s.x - c.x) <= r && Mathf.Abs(s.y - c.y) <= r;

            // breadcrumb trail
            // (points closer than ~3 px on the map are merged: a long flight is 1200 points, one draw call each)
            Vector2? prev = null;
            Color trailCol = new Color(1f, 1f, 1f, 0.6f);
            for (int i = 0; i < _trail.Count; i++)
            {
                Vector3 d = _trail[i] - meAbs;
                Vector2 s = c + new Vector2(d.x, -d.z) * scale;
                bool inside = Inside(s);
                if (!inside) { prev = null; continue; }
                if (prev.HasValue)
                {
                    if ((s - prev.Value).sqrMagnitude < 9f && i < _trail.Count - 1) continue;
                    Draw.Line(prev.Value, s, trailCol, 1.5f);
                }
                prev = s;
            }

            FlightSceneScript fs = FlightSceneScript.Instance;
            if (fs?.TargetRegistry != null)
            {
                foreach (Target t in fs.TargetRegistry.Targets)
                {
                    if (t == null || t == _ac.Target || t.IsDead || !t.Visible) continue;
                    Vector3 d = t.Position - meWorld;
                    Vector2 s = c + new Vector2(d.x, -d.z) * scale;
                    if (!Inside(s)) continue;
                    Color col = ContactColor(t, fs);
                    if ((t.TargetType & TargetType.Air) != 0)
                    {
                        if (!_mapShowAll.Value && !SensorKnown(t)) continue;
                        Vector3 v = t.Velocity;
                        Draw.Triangle(s, Mathf.Atan2(v.x, v.z), 6f, col, 1.5f);
                        // ring = known only through the data link
                        if (!_radar.IsKnown(t) && (_dl.IsKnown(t) || _dl.IsFriendly(t))) Draw.Circle(s, 8f, new Color(col.r, col.g, col.b, 0.6f), 1f, 14);
                    }
                    else if ((t.TargetType & TargetType.Ground) != 0)
                    {
                        Draw.Square(s, 2.5f, col, 1.5f);
                    }
                }
            }

            // GPS steerpoints, the active one with a line from the jet
            for (int i = 0; i < _nav.Points.Count; i++)
            {
                Steerpoint p = _nav.Points[i];
                Vector3 d = p.Abs - meAbs;
                Vector2 s = c + new Vector2(d.x, -d.z) * scale;
                bool active = i == _nav.Active;
                if (!Inside(s))
                {
                    if (!active) continue;
                    // pull it to the map edge along the bearing
                    Vector2 dir = (s - c);
                    float k = r / Mathf.Max(Mathf.Abs(dir.x), Mathf.Abs(dir.y));
                    s = c + dir * k;
                }
                if (active)
                {
                    Draw.Line(c, s, new Color(0.4f, 0.9f, 1f, 0.55f), 1.2f);
                    Draw.Diamond(s, 6f, Cyan, 1.8f);
                }
                else Draw.Circle(s, 3f, new Color(0.75f, 0.9f, 1f, 0.7f), 1.2f, 10);
                Draw.Text(s + new Vector2(0, -10), (i + 1).ToString(), active ? Cyan : new Color(0.75f, 0.9f, 1f, 0.8f), 9);
            }

            // RWR threats with known positions
            foreach (KeyValuePair<ITargetLockSource, Threat> kv in _threats)
            {
                Vector3? pos = GetSourcePosition(kv.Key);
                if (!pos.HasValue) continue;
                Vector3 d = pos.Value - meWorld;
                Vector2 s = c + new Vector2(d.x, -d.z) * scale;
                if (!Inside(s)) continue;
                Color mark = kv.Value.Search ? Yellow : Red;
                Draw.Line(s + new Vector2(-5, -5), s + new Vector2(5, 5), mark, 2f);
                Draw.Line(s + new Vector2(-5, 5), s + new Vector2(5, -5), mark, 2f);
            }
            RadarRings((at, reach, col) => ClippedCircle(c + new Vector2(at.x - meWorld.x, meWorld.z - at.z) * scale, reach * scale, area, col, 1.2f));

            Draw.Triangle(c, HeadingRad, 8f, Cyan, 2f);
            Draw.Line(new Vector2(area.x, area.y), new Vector2(area.xMax, area.y), new Color(0.3f, 0.9f, 0.4f, 0.9f), 1.5f);
            Draw.Line(new Vector2(area.xMax, area.y), new Vector2(area.xMax, area.yMax), new Color(0.3f, 0.9f, 0.4f, 0.9f), 1.5f);
            Draw.Line(new Vector2(area.xMax, area.yMax), new Vector2(area.x, area.yMax), new Color(0.3f, 0.9f, 0.4f, 0.9f), 1.5f);
            Draw.Line(new Vector2(area.x, area.yMax), new Vector2(area.x, area.y), new Color(0.3f, 0.9f, 0.4f, 0.9f), 1.5f);

            float hdgDeg = Mathf.Repeat(HeadingRad * Mathf.Rad2Deg, 360f);
            float gs = new Vector3(_ac.Velocity.x, 0f, _ac.Velocity.z).magnitude * 3.6f;
            Draw.TextLeft(f1, $"HDG {hdgDeg:000}\u00B0   ALT {_ac.Altitude / 1000f:0.0} km   GS {gs:0} km/h", Footer, 11);
            Draw.TextLeft(f2, $"{Draw.KeyName(_keyMap.Value)} hide   {Draw.KeyName(_keyMapRange.Value)} range", Hint, 10);
        }
    }
}
