using System.Linq;
using System;
using System.Collections.Generic;
using Rewired;
using UnityEngine;
using InputKey = UnityEngine.InputSystem.Key;

namespace SP2Avionics
{
    /// <summary>
    /// Checks the mod's keys against the player's live Rewired keyboard bindings (including
    /// any remaps they made in the game's Controls menu) plus keys the game reads directly.
    /// </summary>
    public static class KeyConflicts
    {
        // Keys SimplePlanes 2 / Steam read without going through Rewired.
        private static readonly Dictionary<KeyCode, string> Hardcoded = new Dictionary<KeyCode, string>
        {
            { KeyCode.F9, "fly-by camera reposition" },
            { KeyCode.F12, "Steam screenshot" },
            { KeyCode.BackQuote, "developer console" },
        };

        /// <summary>Returns null when Rewired isn't ready yet, otherwise a list of conflict descriptions.</summary>
        public static List<string> Check(IEnumerable<KeyValuePair<string, InputKey>> modKeys)
        {
            if (!ReInput.isReady) return null;

            // KeyCode -> list of game actions bound to it without modifiers
            Dictionary<KeyCode, List<string>> bound = new Dictionary<KeyCode, List<string>>();
            foreach (Player player in ReInput.players.AllPlayers)
            {
                foreach (ControllerMap map in player.controllers.maps.GetAllMaps(ControllerType.Keyboard))
                {
                    if (IsDesignerOnly(ReInput.mapping.GetMapCategory(map.categoryId)?.name)) continue; // mods only run in flight
                    foreach (ActionElementMap aem in map.AllMaps)
                    {
                        KeyCode code = (KeyCode)(int)aem.keyCode; // Rewired's KeyboardKeyCode uses Unity KeyCode values
                        if (code == KeyCode.None || aem.modifierKey1 != ModifierKey.None) continue;
                        InputAction action = ReInput.mapping.GetAction(aem.actionId);
                        if (action != null && IsDesignerOnly(ReInput.mapping.GetActionCategory(action.categoryId)?.name)) continue;
                        if (action != null && ($"{action.name} {action.descriptiveName}".Contains("UIHorizontal") || $"{action.name} {action.descriptiveName}".Contains("UIVertical"))) continue; // menu navigation, not flight
                        string name = action != null ? (string.IsNullOrEmpty(action.descriptiveName) ? action.name : action.descriptiveName) : "#" + aem.actionId;
                        if (!bound.TryGetValue(code, out List<string> list)) bound[code] = list = new List<string>();
                        if (!list.Contains(name)) list.Add(name);
                    }
                }
            }

            _lastBound = bound;
            Shared.Log?.LogInfo("Key check: game key map categories: " + string.Join(", ",
                ReInput.mapping.MapCategories.Select(c => c.name)) + " (designer ones ignored)");
            List<string> conflicts = new List<string>();
            foreach (KeyValuePair<string, InputKey> mk in modKeys)
            {
                if (!TryToKeyCode(mk.Value, out KeyCode kc)) continue;
                if (bound.TryGetValue(kc, out List<string> actions))
                    conflicts.Add($"{mk.Key} key {mk.Value} is also the game's {string.Join(" / ", actions)}");
                if (Hardcoded.TryGetValue(kc, out string what))
                    conflicts.Add($"{mk.Key} key {mk.Value} is also {what}");
            }
            return conflicts;
        }

        private static Dictionary<KeyCode, List<string>> _lastBound;

        private static bool IsDesignerOnly(string category) =>
            !string.IsNullOrEmpty(category) && category.IndexOf("design", System.StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Candidate keys (from the list) that nothing in the game uses. Call after Check.</summary>
        public static List<InputKey> FreeKeys(IEnumerable<InputKey> candidates)
        {
            List<InputKey> free = new List<InputKey>();
            if (_lastBound == null) return free;
            foreach (InputKey k in candidates)
                if (TryToKeyCode(k, out KeyCode kc) && !_lastBound.ContainsKey(kc) && !Hardcoded.ContainsKey(kc)) free.Add(k);
            return free;
        }

        /// <summary>Is this key bound in the game (or read directly by it)? Call after Check.</summary>
        public static bool IsTaken(InputKey k)
        {
            if (_lastBound == null || !TryToKeyCode(k, out KeyCode kc)) return false;
            return _lastBound.ContainsKey(kc) || Hardcoded.ContainsKey(kc);
        }

        /// <summary>Input System key -> legacy KeyCode (the names differ for digits, numpad and a few others).</summary>
        public static bool TryToKeyCode(InputKey k, out KeyCode kc)
        {
            string n = k.ToString();
            if (n.StartsWith("Digit")) n = "Alpha" + n.Substring(5);
            else if (n.StartsWith("Numpad")) n = "Keypad" + n.Substring(6);
            else switch (k)
            {
                case InputKey.Backquote: n = "BackQuote"; break;
                case InputKey.Enter: n = "Return"; break;
                case InputKey.LeftCtrl: n = "LeftControl"; break;
                case InputKey.RightCtrl: n = "RightControl"; break;
                case InputKey.Quote: n = "Quote"; break;
                case InputKey.Semicolon: n = "Semicolon"; break;
                case InputKey.LeftBracket: n = "LeftBracket"; break;
                case InputKey.RightBracket: n = "RightBracket"; break;
            }
            return Enum.TryParse(n, out kc) && kc != KeyCode.None;
        }
    }
}
