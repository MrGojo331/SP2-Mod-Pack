using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assets.Scripts.Flight.Cameras;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using InputKey = UnityEngine.InputSystem.Key;

namespace SP2Avionics
{
    /// <summary>
    /// SP2 Mod Core: the shared library every mod in the pack depends on. It owns the patches more than one mod
    /// needs (stick/throttle hook, camera and keyboard blocks), checks every mod's keys against the game's
    /// controls and against each other, and draws the pop-up messages.
    /// </summary>
    [BepInPlugin(Guid, PluginName, Version)]
    public class CorePlugin : BaseUnityPlugin
    {
        public const string Guid = "sp2.core";
        public const string PluginName = "SP2 Mod Core";
        public const string Version = "1.2.2";

        private static CorePlugin _self;
        private bool _keysChecked;
        private float _checkAt;
        private string _keyWarning;
        private float _keyWarningUntil;

        private void Awake()
        {
            _self = this;
            Shared.Log = Logger;
            var harmony = new Harmony(Guid);
            Patch(harmony, typeof(Controls.UpdatePatch), "stick hook (control inversion, refuel autopilot)");
            Patch(harmony, typeof(CameraInputBlockPatch), "camera mouse block");
            Patch(harmony, typeof(CameraScrollBlockPatch), "camera scroll block");
            Patch(harmony, typeof(CameraPinchBlockPatch), "camera pinch block");
            Patch(harmony, typeof(MouseJoystickBlockPatch), "mouse-as-joystick block under mod windows");
            Patch(harmony, typeof(PointerInsideBlockPatch), "camera look/zoom block under mod windows");
            Patch(harmony, typeof(MouseLookBlockPatch), "mouse-look block under mod windows");
            Patch(harmony, typeof(CursorLockBlockPatch), "cursor lock block under mod windows");
            Patch(harmony, typeof(KeyboardBlockPatch), "keyboard block for text boxes");
            Logger.LogInfo($"{PluginName} {Version} loaded.");
        }

        private void Patch(Harmony h, Type t, string what)
        {
            try { h.CreateClassProcessor(t).Patch(); }
            catch (Exception ex) { Logger.LogWarning($"Patch failed ({what}): {ex.Message}"); }
        }

        /// <summary>A mod registered a key after the check ran (mods loaded late): check again.</summary>
        internal static void KeysChanged()
        {
            if (_self == null) return;
            _self._keysChecked = false;
            _self._checkAt = Time.unscaledTime + 1f;
        }

        private void Update()
        {
            if (!_keysChecked && Time.unscaledTime >= _checkAt && Shared.Player != null)
            {
                try { CheckKeyConflicts(); } catch (Exception ex) { _keysChecked = true; Logger.LogWarning("Key check failed: " + ex.Message); }
            }
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            try
            {
                if (Shared.Toast != null && Time.unscaledTime < Shared.ToastUntil)
                    Draw.Text(new Vector2(Screen.width / 2f, Screen.height * 0.22f), Shared.Toast, Shared.Green, 16);
                if (_keyWarning != null && Time.unscaledTime < _keyWarningUntil)
                {
                    Rect wr = new Rect(Screen.width / 2f - 300f, 60f, 600f, 130f);
                    Draw.Rect(wr, new Color(0.3f, 0f, 0f, 0.8f));
                    Draw.TextLeft(new Rect(wr.x + 10, wr.y + 5, wr.width - 20, wr.height - 10), _keyWarning, Shared.Yellow, 13);
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ key conflicts
        /// <summary>Keys tried, in order, when one of the mods' keys turns out to clash with the game.</summary>
        private static readonly InputKey[] SpareKeys =
        {
            InputKey.Pause, InputKey.Delete, InputKey.CapsLock, InputKey.Digit0, InputKey.Digit9, InputKey.Numpad4, InputKey.Numpad6, InputKey.Numpad7, InputKey.Numpad9,
            InputKey.NumpadPlus, InputKey.NumpadMinus, InputKey.Numpad1, InputKey.Numpad3, InputKey.F5, InputKey.F6, InputKey.F7, InputKey.F8, InputKey.F10, InputKey.F11,
            InputKey.RightCtrl, InputKey.RightAlt, InputKey.Semicolon, InputKey.LeftBracket, InputKey.RightBracket, InputKey.Slash, InputKey.Comma, InputKey.Period, InputKey.LeftArrow, InputKey.UpArrow, InputKey.DownArrow, InputKey.RightArrow, InputKey.Minus, InputKey.Equals, InputKey.Backspace,
        };

        private void CheckKeyConflicts()
        {
            List<Shared.ModKey> keys = Shared.Keys;
            List<KeyValuePair<string, InputKey>> Current() =>
                keys.Select(k => new KeyValuePair<string, InputKey>($"{k.Label} ({k.Mod})", k.Entry.Value)).ToList();

            List<string> conflicts = KeyConflicts.Check(Current());
            if (conflicts == null) return; // Rewired not ready yet; try again next frame
            _keysChecked = true;

            // Move any clashing key to the first spare key that neither the game nor any mod uses, and save it.
            var moved = new List<string>();
            foreach (Shared.ModKey k in keys)
            {
                InputKey old = k.Entry.Value;
                if (old == InputKey.None) continue;
                bool game = KeyConflicts.IsTaken(old);
                Shared.ModKey other = keys.TakeWhile(o => o != k).FirstOrDefault(o => o.Entry.Value == old); // the mod that registered it first keeps it
                if (!game && other == null) continue;
                InputKey pick = SpareKeys.FirstOrDefault(s => !KeyConflicts.IsTaken(s) && keys.All(o => o.Entry.Value != s));
                if (pick == InputKey.None) continue;
                k.Entry.Value = pick;
                string file = Path.GetFileName(k.Entry.ConfigFile.ConfigFilePath);
                moved.Add($"{k.Label}: {Draw.KeyName(old)} -> {Draw.KeyName(pick)}");
                Logger.LogWarning($"Key conflict: {k.Label} ({k.Mod}) key {old} is used by {(game ? "the game" : $"{other.Label} ({other.Mod})")}; moved to {pick} (saved in {file})");
            }
            if (moved.Count > 0) conflicts = KeyConflicts.Check(Current()) ?? new List<string>();
            foreach (var g in keys.Where(k => k.Entry.Value != InputKey.None).GroupBy(k => k.Entry.Value).Where(g => g.Count() > 1)) // no spare key was left
                conflicts.Add($"key {g.Key} is used by {string.Join(" and ", g.Select(k => $"{k.Label} ({k.Mod})"))}");

            List<InputKey> free = KeyConflicts.FreeKeys(SpareKeys.Concat(new[] { InputKey.NumpadDivide, InputKey.NumpadMultiply, InputKey.Numpad0, InputKey.Numpad2,
                InputKey.Numpad5, InputKey.Numpad8, InputKey.NumpadPeriod, InputKey.NumpadEnter, InputKey.Insert, InputKey.Home, InputKey.End, InputKey.PageUp,
                InputKey.PageDown, InputKey.ScrollLock, InputKey.Minus, InputKey.Equals }).Distinct());
            Logger.LogInfo($"Keys checked for {keys.Count} mod key(s). Keys the game does not use: " + string.Join(", ", free));
            if (conflicts.Count == 0 && moved.Count == 0)
            {
                Logger.LogInfo("Key check: no conflicts with the game's controls or between the mods.");
                return;
            }
            foreach (string c in conflicts) Logger.LogWarning("Key conflict: " + c);
            var msg = new List<string>();
            if (moved.Count > 0) msg.Add("SP2 mods moved keys that clash:\n" + string.Join("\n", moved));
            if (conflicts.Count > 0) msg.Add("Still clashing (edit the mod's file in BepInEx/config):\n" + string.Join("\n", conflicts));
            _keyWarning = string.Join("\n", msg);
            _keyWarningUntil = Time.unscaledTime + 20f;
        }

        // ------------------------------------------------------------------ keep the camera still under mod windows
        [HarmonyPatch(typeof(CameraManagerScript), nameof(CameraManagerScript.HandleInput))]
        internal static class CameraInputBlockPatch
        {
            private static bool Prefix() => !Shared.BlockCameraMouse && !Shared.PanelMouse;
        }

        [HarmonyPatch(typeof(CameraManagerScript), nameof(CameraManagerScript.HandleScroll))]
        internal static class CameraScrollBlockPatch
        {
            private static bool Prefix() => !Shared.BlockCameraMouse && !Shared.PanelMouse;
        }

        [HarmonyPatch(typeof(CameraManagerScript), nameof(CameraManagerScript.HandlePinch))]
        internal static class CameraPinchBlockPatch
        {
            private static bool Prefix() => !Shared.BlockCameraMouse && !Shared.PanelMouse;
        }

        /// <summary>A mod window (map, placer, loadout) or a floating panel's title bar has the mouse.</summary>
        internal static bool MouseOwned => Shared.BlockCameraMouse || Shared.PanelMouse;

        // The game's "Mouse as Joystick" is toggled with a right-click and then flies the plane with the cursor;
        // under a mod window neither the toggle nor the cursor stick may reach the plane.
        [HarmonyPatch(typeof(Assets.Scripts.Flight.UI.FlightUIScript), "UpdateMouseAsJoystick")]
        internal static class MouseJoystickBlockPatch
        {
            private static bool Prefix()
            {
                if (!MouseOwned) return true;
                try { var c = Shared.Player?.Controls; if (c != null) c.MouseAxis = Vector2.zero; } catch { }
                return false;
            }
        }

        // Camera look / zoom axes are only read while the pointer is "inside the game view".
        [HarmonyPatch(typeof(Assets.Scripts.Flight.UI.FlightUIScript), nameof(Assets.Scripts.Flight.UI.FlightUIScript.IsPointerInsideGameView), MethodType.Getter)]
        internal static class PointerInsideBlockPatch
        {
            private static void Postfix(ref bool __result) { if (MouseOwned) __result = false; }
        }

        // Mouse-look turns the view with every mouse movement and locks the cursor: hold both off under a window
        // (the player's mouse-look setting is kept and comes back when the window closes).
        [HarmonyPatch(typeof(InteractiveCameraController), nameof(InteractiveCameraController.Update))]
        internal static class MouseLookBlockPatch
        {
            private static void Prefix(InteractiveCameraController __instance, out bool __state)
            {
                __state = false;
                if (!MouseOwned) return;
                Traverse f = Traverse.Create(__instance).Field("_mouseLook");
                if (f.FieldExists() && f.GetValue<bool>()) { __state = true; f.SetValue(false); }
            }

            private static void Postfix(InteractiveCameraController __instance, bool __state)
            {
                if (__state) Traverse.Create(__instance).Field("_mouseLook").SetValue(true);
            }
        }

        [HarmonyPatch(typeof(InteractiveCameraController), nameof(InteractiveCameraController.UpdateCursor))]
        internal static class CursorLockBlockPatch
        {
            private static bool Prefix()
            {
                if (!Shared.BlockCameraMouse) return true;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                return false;
            }
        }

        // ------------------------------------------------------------------ keep the game from reacting to typing
        [HarmonyPatch(typeof(Assets.Scripts.UI.UserInterface), nameof(Assets.Scripts.UI.UserInterface.AllowKeyboardInputs), MethodType.Getter)]
        internal static class KeyboardBlockPatch
        {
            private static void Postfix(ref bool __result)
            {
                if (Shared.BlockGameKeyboard) __result = false;
            }
        }
    }
}
