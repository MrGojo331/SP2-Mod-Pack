using System;
using Assets.Scripts.Craft;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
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

    /// <summary>
    /// SP2 Mod Menu (formerly Mission Tools + Loadout Manager): spawn aircraft and ground units, formations,
    /// the loadout editor, player cheats, time / weather / gravity, combat tools, and wingmen with a radio menu.
    /// </summary>
    [BepInPlugin(Guid, PluginName, Version)]
    [BepInDependency(CorePlugin.Guid)]
    public class MissionToolsPlugin : BaseUnityPlugin
    {
        public const string Guid = "sp2.missiontools";
        public const string PluginName = "SP2 Mod Menu";
        public const string Version = "1.3.1";

        private readonly Placer.VehiclePlacer _placer = new Placer.VehiclePlacer();
        private FaultGuard _guard;
        private ConfigEntry<Key> _keyPlacer, _keyRadio, _keyLoadout;
        private ConfigEntry<bool> _loadoutOn, _mirror;
        private ConfigEntry<int> _maxAircraft;
        private AircraftScript _ac;

        private void Awake()
        {
            ModLog.Log = Logger;
            _guard = ModLog.Guard = new FaultGuard(Logger);
            _keyPlacer = Config.Bind("Placer", "ToggleKey", Key.NumpadEnter, "Opens / closes the mod menu");
            _keyLoadout = Config.Bind("Loadout", "Key", Key.CapsLock, "Opens the mod menu on the Loadout page");
            _loadoutOn = Config.Bind("Loadout", "Enabled", true, "Loadout page: change what hangs on each pylon, then respawn in place (sandbox levels)");
            _mirror = Config.Bind("Loadout", "MirrorPairs", true, "A change to a left station also changes its right-hand twin, and the other way round");
            _maxAircraft = Config.Bind("Placer", "MaxAircraft", 24, "Most AI aircraft the vehicle placer keeps up at once (each is a full physics craft; too many slow the game down or crash it). 0 = no limit");
            _keyRadio = Config.Bind("Wingmen", "RadioKey", Key.Delete, "Open the wingman radio menu (then number keys 1-9 pick who and the order)");
            Shared.MigrateFromAllInOne(Config, "Placer", "Wingmen", "Loadout");
            Placer.VehiclePlacer.MaxAircraft = _maxAircraft.Value;
            Shared.RegisterKey("Mod Menu", "Mod menu", _keyPlacer);
            Shared.RegisterKey("Mod Menu", "Loadout page", _keyLoadout);
            Shared.RegisterKey("Mod Menu", "Wingman radio", _keyRadio);
            _placer.Loadout.BeforeRespawn = () => _placer.Close();
            Shared.MapPlacer = _placer.MapHook(); // ground units on SP2 Avionics' full map
            var harmony = new Harmony(Guid);
            foreach (Type t in new[] { typeof(Menu.Sandbox.NoDamagePatch), typeof(Menu.Sandbox.NoExplosionPatch) })
            {
                try { harmony.CreateClassProcessor(t).Patch(); }
                catch (Exception ex) { Logger.LogWarning($"God mode patch {t.Name} failed: {ex.Message}"); }
            }
            try { harmony.CreateClassProcessor(typeof(Placer.VehiclePlacer.RadioActivationBlockPatch)).Patch(); }
            catch (Exception ex) { Logger.LogWarning("Radio menu key patch failed, number keys will also fire activation groups while picking orders: " + ex.Message); }
            Logger.LogInfo($"{PluginName} {Version} loaded. Keys: menu {_keyPlacer.Value}, loadout {_keyLoadout.Value}, radio {_keyRadio.Value}");
        }

        private bool _wasMultiplayer;

        private void Update()
        {
            bool mp = Shared.Multiplayer;
            if (mp && !_wasMultiplayer) _guard.Run("leave single player", () => _placer.LeaveSinglePlayer());
            _wasMultiplayer = mp;
            AircraftScript ac = Shared.Player;
            if (ac != _ac) { _placer.Loadout.Close(); if (ac == null) _guard.Run("sandbox reset", () => _placer.Sandbox.ResetWorldTweaks()); }
            _ac = ac;
            _placer.Loadout.Enabled = _loadoutOn.Value;
            _placer.Loadout.MirrorPairs = _mirror.Value;
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb[_keyPlacer.Value].wasPressedThisFrame && GUIUtility.keyboardControl == 0)
                {
                    if (_placer.IsOpen) _placer.Close();
                    else if (_ac != null && !mp && !Shared.BlockCameraMouse) _placer.Open(_ac); // not over another mod's window
                }
                if (kb[_keyLoadout.Value].wasPressedThisFrame && GUIUtility.keyboardControl == 0 && _ac != null && !mp)
                {
                    if (_placer.IsOpen) _placer.Close();
                    else if (!Shared.BlockCameraMouse) _placer.Open(_ac, Placer.VehiclePlacer.Tab.Loadout);
                }
                if (GUIUtility.keyboardControl == 0 && kb[_keyRadio.Value].wasPressedThisFrame && !_placer.IsOpen && !mp)
                    _guard.Run("radio key", () => _placer.ToggleRadio());
            }
            _guard.Run("placer", () => _placer.Update(_ac));
            _guard.Run("sandbox", () => _placer.Sandbox.Update(mp ? null : _ac));
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.Repaint && !Shared.Multiplayer && _ac != null)
                _guard.Run("radio gui", () => _placer.RadioOnGUI());
            if (_placer.IsOpen)
                _guard.Run("placer gui", () => _placer.OnGUI());
        }
    }
}
