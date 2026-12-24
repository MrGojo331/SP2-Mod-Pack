using System;
using System.IO;
using System.Linq;
using Assets.Scripts.Craft;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics
{
    internal static class ModLog
    {
        internal static ManualLogSource Log;
        internal static FaultGuard Guard;
        internal static void ShowToast(string text, float seconds) => Shared.ShowToast(text, seconds);
        internal static void LogOnce(string key, Exception ex) => Guard?.LogOnce(key, ex);
    }

    /// <summary>SP2 Air Refuelling: tanker cues, capture assist, the refuelling autopilot and the boom tanker.</summary>
    [BepInPlugin(Guid, PluginName, Version)]
    [BepInDependency(CorePlugin.Guid)]
    public class RefuelPlugin : BaseUnityPlugin
    {
        public const string Guid = "sp2.refuel";
        public const string PluginName = "SP2 Air Refuelling";
        public const string Version = "1.0.1";

        private readonly Refuel _refuel = new Refuel();
        private FaultGuard _guard;
        private ConfigEntry<bool> _on;
        private ConfigEntry<float> _gain, _assist, _tankerSpeed;
        private ConfigEntry<string> _probe, _type;
        private ConfigEntry<Key> _key;
        private AircraftScript _ac;

        private void Awake()
        {
            ModLog.Log = Logger;
            _guard = ModLog.Guard = new FaultGuard(Logger);
            _on = Config.Bind("Refuel", "Enabled", true, "Air-refuelling assist (cues near a tanker) and autopilot");
            _gain = Config.Bind("Refuel", "Gain", 1f, "Autopilot control gain (lower if it wobbles, higher if it is sluggish)");
            _probe = Config.Bind("Refuel", "ProbeOffset", "0.4,0.15,0.6", "Virtual probe for jets without a refuelling probe: metres right, up and ahead of the nose tip");
            _assist = Config.Bind("Refuel", "CaptureAssist", 1f, "Within 4 m of the basket, gently pull a virtual probe into it and hold it there (0 = off, 1 = normal, 2 = strong)");
            _key = Config.Bind("Refuel", "Key", Key.Digit0, "No tanker near: call one in ahead of you. Tanker near: autopilot on / off (any stick input also takes over)");
            _type = Config.Bind("Refuel", "TankerType", "Auto", new ConfigDescription("Which tanker the key calls. Auto = by your jet: boom for USAF receptacle types (F-16, F-15, F-22, F-35A, A-10...), the game's hose-and-basket tanker for probe types (F-18, F-35B/C, Harrier, Rafale, Su-, MiG-...) and any jet with a refuelling probe; unknown jets get the boom", new AcceptableValueList<string>("Auto", "Boom", "Drogue")));
            _tankerSpeed = Config.Bind("Refuel", "BoomTankerSpeed", 150f, "Boom tanker airspeed, m/s indicated (90-190)");
            Shared.MigrateFromAllInOne(Config, "Refuel");
            if (_key.Value == Key.Numpad9) _key.Value = Key.Digit0; // Numpad 9 is the game's flaps
            Shared.RegisterKey("Air Refuelling", "Refuel / tanker", _key);
            Controls.Autopilot = c => _refuel.Fly(c);
            InstallBoomTanker();
            Logger.LogInfo($"{PluginName} {Version} loaded. Key: {_key.Value}");
        }

        private void OnDestroy() { Controls.Autopilot = null; }

        /// <summary>Writes the boom tanker craft (embedded in this DLL) into the game's Crafts folder. The
        /// double-underscore name keeps it out of the player's craft list, like the game's own AI craft.</summary>
        private void InstallBoomTanker()
        {
            try
            {
                byte[] data;
                using (Stream s = typeof(RefuelPlugin).Assembly.GetManifestResourceStream("SP2Avionics.BoomTanker.xml"))
                {
                    if (s == null) { Logger.LogWarning("Boom tanker craft missing from the DLL."); return; }
                    data = new byte[s.Length]; int o = 0; while (o < data.Length) { int n = s.Read(data, o, data.Length - o); if (n <= 0) break; o += n; }
                }
                string dir = Path.Combine(Application.persistentDataPath, "Crafts");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, Refuel.BoomCraftId);
                if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(data)) return;
                File.WriteAllBytes(path, data);
                Logger.LogInfo("Boom tanker craft installed: " + path);
            }
            catch (Exception ex) { Logger.LogWarning("Could not install the boom tanker craft: " + ex.Message); }
        }

        private void FixedUpdate()
        {
            if (_ac == null || Shared.Multiplayer) return;
            _guard.Run("refuel assist", () => _refuel.FixedStep());
        }

        private bool _wasMultiplayer;

        private void Update()
        {
            bool mp = Shared.Multiplayer;
            if (mp && !_wasMultiplayer) _guard.Run("leave single player", () => _refuel.LeaveSinglePlayer());
            _wasMultiplayer = mp;
            _ac = Shared.Player;
            if (_ac == null) { _guard.Run("refuel", () => _refuel.Update(null)); return; }
            Keyboard kb = Keyboard.current;
            if (kb != null && GUIUtility.keyboardControl == 0 && kb[_key.Value].wasPressedThisFrame && _on.Value)
                _guard.Run("refuel key", () => _refuel.KeyPressed(_ac));
            _guard.Run("refuel", () =>
            {
                _refuel.Enabled = _on.Value;
                _refuel.Gain = Mathf.Clamp(_gain.Value, 0.2f, 3f);
                _refuel.AssistStrength = Mathf.Clamp(_assist.Value, 0f, 3f);
                _refuel.ProbeOffset = Shared.ParseV3(_probe.Value, _refuel.ProbeOffset);
                _refuel.TankerMode = _type.Value;
                _refuel.BoomTankerSpeed = _tankerSpeed.Value;
                _refuel.Update(_ac);
            });
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || _ac == null || _ac.MainCockpit == null || Shared.Multiplayer) return;
            _guard.Run("refuel draw", () => _refuel.Draw(Assets.Scripts.Flight.Cameras.CameraManagerScript.Instance?.MainCamera ?? Camera.main, Shared.Green, Shared.Yellow));
        }
    }
}
