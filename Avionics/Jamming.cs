using System;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using HarmonyLib;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Self-protection jamming (ECM) with burn-through.
    ///
    /// A jamming aircraft floods a radar with noise, so the radar gets its bearing but not its range: no track, no
    /// lock, no shot. As the radar closes, its own return grows faster than the jamming (1/R^4 against 1/R^2), and
    /// inside the burn-through range it sees the jet normally again. Burn-through is a fraction of the range the
    /// radar would normally see this jet at (aspect RCS included): ~35% for airborne radars, ~50% for the bigger
    /// ground radars. Radar missiles already guiding beyond burn-through can be decoyed off (lock-break chance per second).
    ///
    /// The player's jet jams while ECM is on (built in, toggled by a key or the SMS page). Some enemy jets jam too:
    /// craft names in [ECM] EnemyJammers, or a fixed share of hostile jets, switched on within 100 km of the player.
    /// A jammer is a beacon, so ECM cancels the player's stealth (Stealth.SignaturePatch / Rcs).
    /// </summary>
    internal static class Jamming
    {
        /// <summary>Switched on in the settings, and in single player.</summary>
        public static bool Enabled { get => _enabled && !Shared.Multiplayer; set => _enabled = value; }
        private static bool _enabled = true;
        public static bool PlayerOn;
        public static float BurnAir = 0.35f, BurnGround = 0.5f;
        public static float BreakSemiActive = 0.25f, BreakActive = 0.10f;
        public static float EnemyChance = 0.35f;
        public static string EnemyNames = "";
        public const float EnemyActiveRange = 100000f;
        public static Func<AircraftScript> PlayerAircraft;

        /// <summary>The player's ECM is on (and the system enabled): stealth is cancelled.</summary>
        public static bool PlayerJamming => Enabled && PlayerOn;

        private sealed class Info { public string List; public float Chance = -1f; public bool Jammer; }
        private static readonly ConditionalWeakTable<AircraftScript, Info> _info = new ConditionalWeakTable<AircraftScript, Info>();

        /// <summary>Is this (non-player) aircraft one that carries a jammer?</summary>
        public static bool IsJammerAircraft(AircraftScript ac)
        {
            if (ac == null) return false;
            Info info = _info.GetValue(ac, _ => new Info());
            if (!ReferenceEquals(info.List, EnemyNames) || !Mathf.Approximately(info.Chance, EnemyChance))
            {
                info.List = EnemyNames;
                info.Chance = EnemyChance;
                string name = "";
                try { name = ac.Aircraft?.Name ?? ""; } catch { }
                bool listed = false;
                foreach (string entry in (EnemyNames ?? "").Split(','))
                {
                    string n = entry.Trim();
                    if (n.Length > 0 && name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) { listed = true; break; }
                }
                // a stable per-aircraft roll, so a jet is either a jammer or not for its whole life
                uint h = unchecked((uint)ac.GetInstanceID() * 2654435761u);
                float roll = (h >> 8) / 16777216f;
                info.Jammer = listed || roll < EnemyChance;
            }
            return info.Jammer;
        }

        /// <summary>Is this aircraft jamming right now?</summary>
        public static bool IsJamming(AircraftScript ac)
        {
            if (!Enabled || ac == null) return false;
            AircraftScript me = PlayerAircraft?.Invoke();
            if (ReferenceEquals(ac, me)) return PlayerOn;
            if (me == null || !IsJammerAircraft(ac) || !IsHostile(me, ac)) return false;
            return (ac.Position - me.Position).sqrMagnitude < EnemyActiveRange * EnemyActiveRange;
        }

        public static bool IsJamming(Target t) => t != null && IsJamming(Rcs.AircraftOf(t));

        private static bool IsHostile(AircraftScript me, AircraftScript other)
        {
            try
            {
                TeamAggressionManager tam = FlightSceneScript.Instance?.TeamAggressionManager;
                if (tam != null) return tam.GetAggressionLevel(me.TeamId, other.TeamId) == AggressionLevel.Hostile;
            }
            catch { }
            return me.TeamId != other.TeamId;
        }

        /// <summary>
        /// Does jamming hide this target from a radar at radarPos that would normally see it out to normalRange?
        /// True when the target is jamming and beyond burn-through.
        /// </summary>
        public static bool Hides(Target t, Vector3 radarPos, float normalRange, bool ground)
        {
            if (!Enabled || t == null || normalRange <= 0f || !IsJamming(t)) return false;
            float burn = normalRange * (ground ? BurnGround : BurnAir);
            return (t.Position - radarPos).sqrMagnitude > burn * burn;
        }

        // ================================================================== patches
        private static readonly Func<MissileSeeker, MissileScript> GetMissile =
            AccessTools.MethodDelegate<Func<MissileSeeker, MissileScript>>(AccessTools.PropertyGetter(typeof(MissileSeeker), "Missile"));

        /// <summary>Radar missiles guiding on a jammer beyond burn-through can be decoyed off the target.</summary>
        [HarmonyPatch(typeof(MissileSeeker), nameof(MissileSeeker.MaintainLock))]
        internal static class LockBreakPatch
        {
            private static void Postfix(MissileSeeker __instance, ref bool __result)
            {
                if (!__result || !Enabled || !(__instance is RadarSeeker)) return;
                try
                {
                    MissileScript m = GetMissile(__instance);
                    Target t = m?.CurrentTarget?.Target;
                    if (t == null || !IsJamming(t)) return;
                    float range = m.MaxRange;
                    if (range <= 0f || !Hides(t, m.transform.position, range, false)) return;
                    float rate = m.Modifier.Seeker == SeekerType.SemiActiveRadar ? BreakSemiActive : BreakActive;
                    float p = 1f - Mathf.Exp(-Mathf.Max(0f, rate) * Time.deltaTime);
                    if (UnityEngine.Random.value < p) __result = false;
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("ecm lock break", ex); }
            }
        }
    }
}
