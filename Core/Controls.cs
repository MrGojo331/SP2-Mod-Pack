using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using HarmonyLib;

namespace SP2Avionics
{
    /// <summary>
    /// Optional pitch / roll flips for the player's jet. The game has invert options only for touch and
    /// mouse-joystick control, not for keyboard or gamepad. When a flip is on, that input is negated after the game
    /// reads it (W/S or A/D swap). Inputs driven by autopilot or scripts are left alone.
    /// </summary>
    public static class Controls
    {
        public static bool InvertPitch;
        public static bool InvertRoll;
        /// <summary>Optional autopilot for the player's jet (air refuelling). Returns true when it set the inputs.</summary>
        public static Func<AircraftControls, bool> Autopilot;

        private static readonly AccessTools.FieldRef<AircraftControls, AircraftScript> AircraftOf =
            AccessTools.FieldRefAccess<AircraftControls, AircraftScript>("_aircraft");
        private static readonly AccessTools.FieldRef<AircraftControls, Dictionary<string, Func<float?>>> OverridesOf =
            AccessTools.FieldRefAccess<AircraftControls, Dictionary<string, Func<float?>>>("_inputOverrides");

        // The game may leave an input unchanged on a frame (no input source). Keep the unflipped value so we never
        // flip twice: restore it before the game's update, flip again after.
        private static AircraftControls _last;
        private static float _rawPitch, _rawRoll;
        private static bool _pitchFlipped, _rollFlipped;

        private static bool IsPlayer(AircraftControls c)
        {
            AircraftScript ac = AircraftOf(c);
            return ac != null && ac.IsPrimaryLocalPlayer && ac.LoadContext == CraftLoadContext.Flight;
        }

        /// <summary>The input is being driven by something other than the player (autopilot, scripts).</summary>
        private static bool Overridden(AircraftControls c, string id)
        {
            if (id == null) return true;
            if (c.GetRawOverrideInput(id).HasValue) return true;
            Dictionary<string, Func<float?>> ov = OverridesOf(c);
            return ov != null && ov.ContainsKey(id);
        }

        [HarmonyPatch(typeof(AircraftControls), nameof(AircraftControls.Update))]
        public static class UpdatePatch
        {
            private static void Prefix(AircraftControls __instance)
            {
                if (!ReferenceEquals(__instance, _last)) return;
                if (_pitchFlipped) __instance.Pitch = _rawPitch;
                if (_rollFlipped) __instance.Roll = _rawRoll;
                _pitchFlipped = _rollFlipped = false;
            }

            private static void Postfix(AircraftControls __instance)
            {
                if (Shared.Multiplayer) return;     // single player only
                if (Autopilot != null)
                {
                    try { if (IsPlayer(__instance) && Autopilot(__instance)) return; }
                    catch { }
                }
                if (!InvertPitch && !InvertRoll) return;
                try
                {
                    if (!IsPlayer(__instance)) return;
                    var gi = Assets.Scripts.Input.GameInputs.Instance;
                    _last = __instance;
                    if (InvertPitch && !Overridden(__instance, gi?.Pitch?.Id))
                    {
                        _rawPitch = __instance.Pitch;
                        __instance.Pitch = -_rawPitch;
                        _pitchFlipped = true;
                    }
                    if (InvertRoll && !Overridden(__instance, gi?.Roll?.Id))
                    {
                        _rawRoll = __instance.Roll;
                        __instance.Roll = -_rawRoll;
                        _rollFlipped = true;
                    }
                }
                catch { }
            }
        }
    }
}
