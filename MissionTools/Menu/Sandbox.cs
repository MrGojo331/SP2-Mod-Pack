using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Environment;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using HarmonyLib;
using UnityEngine;

namespace SP2Avionics.Menu
{
    /// <summary>
    /// The mod menu's sandbox pages: Player (god mode, infinite fuel / ammo, repair, teleport, speed, freeze),
    /// World (time of day, weather, time speed, gravity) and Combat (clear the sky). Single player only.
    /// </summary>
    internal sealed class Sandbox
    {
        // switches read by the Harmony patches
        internal static bool God;
        internal static AircraftScript Player;

        public bool InfiniteFuel, InfiniteAmmo;
        private bool _frozen;
        private Vector3 _frozenVelocity;
        private float _speedKmh = 900f;
        private float _timeScale = 1f;
        private float _gravity = 1f;
        private Vector3? _baseGravity;
        private AircraftScript _ac;

        private static readonly MethodInfo TeleportMethod = AccessTools.Method(typeof(AircraftScript), "Teleport", new[] { typeof(Vector3) });

        // ---------------------------------------------------------------- per frame
        public void Update(AircraftScript ac)
        {
            if (ac != _ac)
            {
                _ac = ac;
                _frozen = false;
                _ammoCache.Clear();
                _ammoScan = 0f;
            }
            Player = ac;
            if (ac == null || Shared.Multiplayer) return;

            if (InfiniteFuel && ac.FuelCapacity > 0f && ac.Fuel < ac.FuelCapacity - 0.5f)
                ac.GiveFuel(ac.FuelCapacity - ac.Fuel);
            if (InfiniteAmmo) RefillAmmo(ac);

            // time speed: the game only sets Time.timeScale when its own pause / slow-mo state changes
            if (!Mathf.Approximately(_timeScale, 1f) && !PauseManager.Paused)
            {
                float baseDt = Assets.Scripts.Game.Instance.Settings.Quality.Physics.FixedDeltaTime;
                Time.timeScale = _timeScale;
                Time.fixedDeltaTime = baseDt * Mathf.Min(_timeScale, 1f);
            }
            if (_baseGravity.HasValue) Physics.gravity = _baseGravity.Value * _gravity;
        }

        // ---------------------------------------------------------------- ammo
        private readonly List<object> _ammoCache = new List<object>();
        private readonly Dictionary<CounterMeasureDispenserScript, int> _flareMax = new Dictionary<CounterMeasureDispenserScript, int>();
        private float _ammoScan;

        private void RefillAmmo(AircraftScript ac)
        {
            if (Time.unscaledTime > _ammoScan)
            {
                _ammoScan = Time.unscaledTime + 2f;
                _ammoCache.Clear();
                _ammoCache.AddRange(ac.GetComponentsInChildren<CannonScript>(true));
                foreach (CounterMeasureDispenserScript d in ac.GetComponentsInChildren<CounterMeasureDispenserScript>(true))
                {
                    _ammoCache.Add(d);
                    if (!_flareMax.ContainsKey(d)) _flareMax[d] = Mathf.Max(d.Ammo, 16);
                }
            }
            foreach (object o in _ammoCache)
            {
                try
                {
                    if (o is CannonScript gun && gun != null)
                    {
                        Traverse t = Traverse.Create(gun);
                        int max = ((IWeapon)gun).TotalAmmo;
                        if (t.Field<int>("_currentAmmo").Value < max) t.Field("_currentAmmo").SetValue(max);
                    }
                    else if (o is CounterMeasureDispenserScript d && d != null && _flareMax.TryGetValue(d, out int fm) && d.Ammo < fm)
                        d.Ammo = fm;
                }
                catch (Exception ex) { ModLog.LogOnce("infinite ammo", ex); }
            }
        }

        // ---------------------------------------------------------------- actions
        private void TeleportBy(Vector3 delta)
        {
            if (_ac == null) return;
            if (TeleportMethod == null) { ModLog.ShowToast("Teleport isn't available in this game version", 3f); return; }
            TeleportMethod.Invoke(_ac, new object[] { delta });
        }

        private void SetAltitude(float metres)
        {
            if (_ac == null) return;
            TeleportBy(Vector3.up * (metres - _ac.Altitude));
            ModLog.ShowToast($"Teleported to {metres:0} m", 2f);
        }

        private void SetSpeed(float ms)
        {
            if (_ac == null || _ac.MainCockpit == null) return;
            Vector3 fwd = _ac.MainCockpit.transform.forward;
            _ac.SetVelocity(fwd * ms);
            foreach (BodyScript b in _ac.Bodies) if (b != null && b.RigidBody != null && !b.RigidBody.isKinematic) b.RigidBody.angularVelocity = Vector3.zero;
            ModLog.ShowToast($"Speed set to {ms * 3.6f:0} km/h", 2f);
        }

        private void SetFrozen(bool on)
        {
            if (_ac == null || on == _frozen) return;
            if (on) _frozenVelocity = _ac.Velocity;
            foreach (BodyScript b in _ac.Bodies)
            {
                if (b == null || b.RigidBody == null) continue;
                b.RigidBody.isKinematic = on;
            }
            _frozen = on;
            if (!on) _ac.SetVelocity(_frozenVelocity);
            ModLog.ShowToast(on ? "Jet frozen in place" : "Jet released", 2f);
        }

        private void SetTimeScale(float s)
        {
            _timeScale = s;
            if (Mathf.Approximately(s, 1f))
            {
                // hand the time scale back to the game
                PauseManager.SetSlowMotion(false);
                PauseManager.SetFastForward(false);
            }
            ModLog.ShowToast($"Time x{s:0.##}", 2f);
        }

        private void SetGravity(float g)
        {
            if (!_baseGravity.HasValue) _baseGravity = Physics.gravity;
            _gravity = g;
            Physics.gravity = _baseGravity.Value * g;
            if (Mathf.Approximately(g, 1f)) { Physics.gravity = _baseGravity.Value; _baseGravity = null; }
        }

        private static IEnvironment Env => FlightSceneScript.Instance?.Environment;

        private static void SetTimeOfDay(float h)
        {
            IEnvironment env = Env;
            if (env == null) return;
            if (env is VolumetricEnvironment v) v.UpdateTimeOfDay(h, 1f); else env.TimeOfDay = h;
        }

        private static void SetWeather(float w)
        {
            IEnvironment env = Env;
            if (env == null) return;
            env.WeatherValue = w;
            if (env.DynamicWeatherEnabled && env is VolumetricEnvironment v) v.TargetWeatherValue = w;
        }

        private int DestroyAircraft(bool hostileOnly)
        {
            FlightSceneScript fs = FlightSceneScript.Instance;
            int n = 0;
            foreach (AircraftScript a in UnityEngine.Object.FindObjectsByType<AircraftScript>(FindObjectsSortMode.None))
            {
                if (a == null || a == _ac || a.MainCockpit == null || a.RemoteAircraft) continue;
                if (hostileOnly)
                {
                    AggressionLevel lvl = fs?.TeamAggressionManager != null ? fs.TeamAggressionManager.GetAggressionLevel(_ac.TeamId, a.TeamId) : AggressionLevel.Unknown;
                    if (lvl != AggressionLevel.Hostile) continue;
                }
                try { a.QueueExplosion(a.MainCockpit, 100f); n++; }
                catch (Exception ex) { ModLog.LogOnce("destroy aircraft", ex); }
            }
            return n;
        }

        /// <summary>Every cheat off and the world back to normal (the session went online).</summary>
        public void AllOff()
        {
            God = InfiniteFuel = InfiniteAmmo = false;
            if (_frozen) SetFrozen(false);
            ResetWorldTweaks();
        }

        /// <summary>Puts everything back when the jet changes or the menu is turned off.</summary>
        public void ResetWorldTweaks()
        {
            if (!Mathf.Approximately(_timeScale, 1f)) SetTimeScale(1f);
            if (_baseGravity.HasValue) SetGravity(1f);
        }

        /// <summary>One line listing what is switched on (shown under the menu's page list).</summary>
        public string ActiveSummary()
        {
            var on = new List<string>();
            if (God) on.Add("God mode");
            if (InfiniteFuel) on.Add("Inf. fuel");
            if (InfiniteAmmo) on.Add("Inf. ammo");
            if (_frozen) on.Add("Frozen");
            if (!Mathf.Approximately(_timeScale, 1f)) on.Add($"Time x{_timeScale:0.##}");
            if (_baseGravity.HasValue) on.Add($"Gravity {_gravity:0.00} g");
            return on.Count == 0 ? "" : "ON: " + string.Join(", ", on);
        }

        // ---------------------------------------------------------------- pages
        public void PlayerPage()
        {
            if (_ac == null) return;
            GUILayout.Label("CHEATS", GameUi.Section);
            God = GameUi.Switch("God mode (no damage, no crashes)", God);
            InfiniteFuel = GameUi.Switch("Infinite fuel", InfiniteFuel);
            InfiniteAmmo = GameUi.Switch("Infinite gun ammo and flares", InfiniteAmmo);
            bool fr = GameUi.Switch("Freeze jet in place", _frozen);
            if (fr != _frozen) SetFrozen(fr);

            GUILayout.Label("SERVICE", GameUi.Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Repair + rearm", GUILayout.Height(30f))) FlightSceneScript.Instance?.FlightUI?.RestartHere();
            if (GUILayout.Button("Refuel", GUILayout.Height(30f))) { _ac.GiveFuel(_ac.FuelCapacity - _ac.Fuel); ModLog.ShowToast("Tanks full", 2f); }
            if (GUILayout.Button("Back to start", GUILayout.Height(30f))) FlightSceneScript.Instance?.FlightUI?.Restart();
            GUILayout.EndHorizontal();
            GUILayout.Label("Repair + rearm respawns you right here, at your speed, with a fresh jet.", GameUi.Small);

            GUILayout.Label("TELEPORT", GameUi.Section);
            GUILayout.Label($"Altitude now {_ac.Altitude:0} m", GameUi.Small);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+1 km")) TeleportBy(Vector3.up * 1000f);
            if (GUILayout.Button("+5 km")) TeleportBy(Vector3.up * 5000f);
            if (GUILayout.Button("3 km")) SetAltitude(3000f);
            if (GUILayout.Button("10 km")) SetAltitude(10000f);
            if (GUILayout.Button("15 km")) SetAltitude(15000f);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("10 km ahead")) TeleportBy(Flat(_ac.MainCockpit.transform.forward) * 10000f);
            if (GUILayout.Button("50 km ahead")) TeleportBy(Flat(_ac.MainCockpit.transform.forward) * 50000f);
            GUILayout.EndHorizontal();
            GUILayout.Label("On the full map (M), Shift + right-click teleports you to the cursor.", GameUi.Small);

            GUILayout.Label("SPEED", GameUi.Section);
            GUILayout.BeginHorizontal();
            _speedKmh = GUILayout.HorizontalSlider(_speedKmh, 0f, 2500f);
            GUILayout.Label($"{_speedKmh:0} km/h", GameUi.Label, GUILayout.Width(80f));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Set speed", GUILayout.Height(28f))) SetSpeed(_speedKmh / 3.6f);
            if (GUILayout.Button("Stop", GUILayout.Height(28f))) SetSpeed(0f);
            GUILayout.EndHorizontal();
        }

        public void WorldPage()
        {
            IEnvironment env = Env;
            GUILayout.Label("TIME OF DAY", GameUi.Section);
            if (env != null)
            {
                float tod = env.TimeOfDay;
                GUILayout.BeginHorizontal();
                float nt = GUILayout.HorizontalSlider(tod, 0f, 24f);
                int hh = Mathf.FloorToInt(tod) % 24, mm = Mathf.FloorToInt((tod - Mathf.Floor(tod)) * 60f);
                GUILayout.Label($"{hh:00}:{mm:00}", GameUi.Label, GUILayout.Width(50f));
                GUILayout.EndHorizontal();
                if (Mathf.Abs(nt - tod) > 0.05f) env.TimeOfDay = nt;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Dawn")) SetTimeOfDay(6f);
                if (GUILayout.Button("Noon")) SetTimeOfDay(12f);
                if (GUILayout.Button("Sunset")) SetTimeOfDay(18.6f);
                if (GUILayout.Button("Night")) SetTimeOfDay(23f);
                GUILayout.EndHorizontal();

                GUILayout.Label("WEATHER", GameUi.Section);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Clear")) SetWeather(0f);
                if (GUILayout.Button("Clouds")) SetWeather(0.6f);
                if (GUILayout.Button("Overcast")) SetWeather(1.8f);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Rain")) SetWeather(2.4f);
                if (GUILayout.Button("Storm")) SetWeather(2.9f);
                if (GUILayout.Button("Fog")) SetWeather(-0.8f);
                GUILayout.EndHorizontal();
                env.DynamicWeatherEnabled = GameUi.Switch("Weather changes by itself", env.DynamicWeatherEnabled);
            }
            else GUILayout.Label("No environment in this scene.", GameUi.Small);

            GUILayout.Label("TIME SPEED", GameUi.Section);
            GUILayout.BeginHorizontal();
            foreach (float s in new[] { 0.25f, 0.5f, 1f, 2f, 4f })
                if (GUILayout.Toggle(Mathf.Approximately(_timeScale, s), $"x{s:0.##}", GUI.skin.button) && !Mathf.Approximately(_timeScale, s)) SetTimeScale(s);
            GUILayout.EndHorizontal();

            GUILayout.Label("GRAVITY", GameUi.Section);
            GUILayout.BeginHorizontal();
            float ng = GUILayout.HorizontalSlider(_gravity, 0f, 2f);
            GUILayout.Label($"{_gravity:0.00} g", GameUi.Label, GUILayout.Width(60f));
            GUILayout.EndHorizontal();
            if (Mathf.Abs(ng - _gravity) > 0.005f) SetGravity(ng);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Moon")) SetGravity(0.165f);
            if (GUILayout.Button("Mars")) SetGravity(0.38f);
            if (GUILayout.Button("Earth")) SetGravity(1f);
            if (GUILayout.Button("Heavy")) SetGravity(1.5f);
            GUILayout.EndHorizontal();
            GUILayout.Label("Time speed and gravity go back to normal when you close the game or pick x1 / Earth.", GameUi.Small);
        }

        public void CombatPage(Action deleteSpawned)
        {
            GUILayout.Label("CLEAR THE SKY", GameUi.Section);
            if (GUILayout.Button("Destroy all hostile aircraft", GUILayout.Height(30f)))
                ModLog.ShowToast($"Splash {DestroyAircraft(true)}", 2.5f);
            if (GUILayout.Button("Destroy every AI aircraft", GUILayout.Height(30f)))
                ModLog.ShowToast($"Splash {DestroyAircraft(false)}", 2.5f);
            if (GUILayout.Button("Remove everything I spawned", GUILayout.Height(30f))) deleteSpawned?.Invoke();
            GUILayout.Label("Destroyed aircraft explode where they are; removed ones just vanish.", GameUi.Small);
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }

        // ---------------------------------------------------------------- god mode patches
        [HarmonyPatch(typeof(PartScript), nameof(PartScript.OnDamaged))]
        internal static class NoDamagePatch
        {
            private static bool Prefix(PartScript __instance) => !(God && Player != null && __instance != null && __instance.Aircraft == Player);
        }

        [HarmonyPatch(typeof(AircraftScript), nameof(AircraftScript.QueueExplosion))]
        internal static class NoExplosionPatch
        {
            private static bool Prefix(AircraftScript __instance) => !(God && Player != null && __instance == Player);
        }
    }
}
