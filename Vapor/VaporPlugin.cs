using System;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace SP2Avionics
{
    internal static class ModLog
    {
        internal static ManualLogSource Log;
        internal static FaultGuard Guard;
        internal static void ShowToast(string text, float seconds) => Shared.ShowToast(text, seconds);
        internal static void LogOnce(string key, Exception ex) => Guard?.LogOnce(key, ex);
    }

    /// <summary>SP2 Vapour (experimental): vapour cones, LEX vortices, wingtip vapour and wing-surface flashes.</summary>
    [BepInPlugin(Guid, PluginName, Version)]
    [BepInDependency(CorePlugin.Guid)]
    public class VaporPlugin : BaseUnityPlugin
    {
        public const string Guid = "sp2.vapor";
        public const string PluginName = "SP2 Vapour (experimental)";
        public const string Version = "0.10.2";

        private readonly Vapor _vapor = new Vapor();
        private FaultGuard _guard;
        private ConfigEntry<bool> _on, _ai, _plumes;
        private ConfigEntry<float> _strength;
        private ConfigEntry<int> _max;
        private AircraftScript _ac;

        private void Awake()
        {
            ModLog.Log = Logger;
            _guard = ModLog.Guard = new FaultGuard(Logger);
            _on = Config.Bind("Vapor", "Enabled", true, "Vapour cones near Mach 1, LEX / wing-root vortices at high angle of attack, wingtip vapour and wing-surface flashes in hard pulls (more in humid low air)");
            _plumes = Config.Bind("Vapor", "GamePlumes", true, "Draw the clouds with the game's own smoke plume (soft clouds over the wings from 2 g, a burst near Mach 1). false = the older style");
            _strength = Config.Bind("Vapor", "Strength", 1f, "How thick the vapour is (0.2-3)");
            _ai = Config.Bind("Vapor", "AiJets", true, "Also draw vapour on other aircraft within 3 km of you");
            _max = Config.Bind("Vapor", "MaxParticles", 6000, "Most vapour particles per aircraft (lower if the game slows down)");
            Shared.MigrateFromAllInOne(Config, "Vapor");
            Logger.LogInfo($"{PluginName} {Version} loaded.");
        }

        private void Update()
        {
            AircraftScript ac = Shared.Player;
            if (ac != _ac) { if (ac == null || _ac == null) _vapor.Clear(); _ac = ac; }
            if (_ac == null || _guard.Tripped("vapor")) return;
            try
            {
                _vapor.Enabled = _on.Value;
                _vapor.Strength = Mathf.Clamp(_strength.Value, 0f, 3f);
                _vapor.AiJets = _ai.Value;
                _vapor.GamePlumes = _plumes.Value;
                _vapor.MaxParticles = Mathf.Clamp(_max.Value, 200, 50000);
                _vapor.Update(_ac, FlightSceneScript.Instance?.TargetRegistry?.Targets);
            }
            catch (Exception ex) { _guard.Fault("vapor", ex); _vapor.Clear(); }
        }

        private void OnDestroy() => _vapor.Clear();
    }
}
