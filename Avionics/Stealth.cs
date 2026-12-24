using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Stealth for the player's jet. The game's radar signature is just total part drag plus wing area, so a big
    /// stealth jet is "louder" than a small F-16. For crafts listed in [Stealth] Crafts, the mod scales the player's
    /// radar signature down (more when the weapon bays are shut). The game uses that signature for how fast enemy
    /// radar missiles lock and for SAM/AI radar detection. Enemy radar-missile lock range also shrinks with the
    /// radar-equation fourth root of the reduction.
    /// </summary>
    internal static class Stealth
    {
        public static Func<AircraftScript> PlayerAircraft;

        /// <summary>Current multiplier on the player's radar signature (1 = not stealthy).</summary>
        public static float Factor = 1f;
        public static bool IsStealthCraft;
        public static bool BaysOpen;

        private static readonly List<AircraftVariable> _bayVars = new List<AircraftVariable>();
        private static AircraftScript _varsFor;
        private static float _rescanAt;

        public static void Update(AircraftScript ac, string craftList, float closed, float open)
        {
            IsStealthCraft = false;
            BaysOpen = false;
            Factor = 1f;
            if (ac == null) return;
            string name = "";
            try { name = ac.Aircraft?.Name ?? ""; } catch { }
            foreach (string entry in (craftList ?? "").Split(','))
            {
                string n = entry.Trim();
                if (n.Length > 0 && name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) { IsStealthCraft = true; break; }
            }
            if (!IsStealthCraft) return;
            BaysOpen = AreBaysOpen(ac);
            Factor = Mathf.Clamp(BaysOpen ? open : closed, 0.01f, 1f);
        }

        /// <summary>Bays are open if any craft variable with "Bay" in its name is on; otherwise if a weapon is selected.</summary>
        private static bool AreBaysOpen(AircraftScript ac)
        {
            // scan again every few seconds until bay variables turn up (a craft's variables can appear after spawn)
            if (_varsFor != ac || (_bayVars.Count == 0 && Time.unscaledTime > _rescanAt))
            {
                _varsFor = ac;
                _rescanAt = Time.unscaledTime + 3f;
                _bayVars.Clear();
                try
                {
                    // a craft variable named "WeaponBay" wins; otherwise any "...Bay..." variable that isn't a door angle
                    foreach (AircraftVariable v in ac.VariableSystem.Variables)
                        if (v?.Name != null && v.Name.Equals("WeaponBay", StringComparison.OrdinalIgnoreCase)) _bayVars.Add(v);
                    if (_bayVars.Count == 0)
                        foreach (AircraftVariable v in ac.VariableSystem.Variables)
                            if (v?.Name != null && v.Name.IndexOf("Bay", StringComparison.OrdinalIgnoreCase) >= 0
                                && v.Name.IndexOf("Angle", StringComparison.OrdinalIgnoreCase) < 0) _bayVars.Add(v);
                }
                catch { }
            }
            if (_bayVars.Count > 0)
            {
                foreach (AircraftVariable v in _bayVars)
                    if (Mathf.Abs(v.Value) > 0.5f) return true;
                return false;
            }
            return ac.TargetingSystem?.SelectedWeaponSystem != null;
        }

        public static void Reset() { _varsFor = null; _bayVars.Clear(); Factor = 1f; IsStealthCraft = false; BaysOpen = false; }

        private static bool IsPlayerTarget(Target t)
        {
            AircraftScript me = PlayerAircraft?.Invoke();
            return me != null && t != null && ReferenceEquals(me.Target, t);
        }

        [HarmonyPatch(typeof(PlayerTarget), nameof(PlayerTarget.GetSignature))]
        internal static class SignaturePatch
        {
            // The all-aspect value (used by chaff and anything that doesn't know where the radar is). Radars that do
            // know (the player's radar, missile seekers, SAMs) use the aspect-dependent RCS from Rcs instead.
            private static void Postfix(PlayerTarget __instance, SignatureType signatureType, ref float __result)
            {
                if (signatureType != SignatureType.Radar || Shared.Multiplayer) return;
                try
                {
                    if (IsPlayerTarget(__instance)) { if (Factor < 0.999f && !Jamming.PlayerJamming) __result *= Factor; }
                    else if (Rcs.IsStealth(__instance.Player?.Aircraft)) __result *= Mathf.Clamp(Rcs.StealthClosed, 0.01f, 1f);
                }
                catch { }
            }
        }
    }
}
