using System;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight.Combat;
using HarmonyLib;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Makes the game's missiles depend on the player's radar (part 1 of "real weapon systems"):
    ///  - AIM-120 style active-radar missiles lock a target the radar can see (any mode). The radar cues the
    ///    missile, so it can lock anywhere inside the radar's scan limits, and the lock builds much faster from a
    ///    TWS track or STT than from a plain RWS contact.
    ///  - Semi-active radar missiles need STT on the target, before launch and all the way to impact:
    ///    drop the lock and the missile goes ballistic.
    /// Only the local player's missiles are affected. Everything else keeps the game's rules.
    /// </summary>
    internal static class WeaponPatches
    {
        /// <summary>Switched on in the settings, and in single player.</summary>
        public static bool Enabled { get => _enabled && !Shared.Multiplayer; set => _enabled = value; }
        private static bool _enabled = true;
        public static Radar Radar;
        public static Func<AircraftScript> PlayerAircraft;

        private static readonly Func<MissileSeeker, MissileScript> GetMissile =
            AccessTools.MethodDelegate<Func<MissileSeeker, MissileScript>>(AccessTools.PropertyGetter(typeof(MissileSeeker), "Missile"));

        private static MissileScript PlayerRadarMissile(MissileSeeker seeker)
        {
            if (!Enabled || Radar == null || !(seeker is RadarSeeker)) return null;
            MissileScript m = GetMissile(seeker);
            AircraftScript me = PlayerAircraft?.Invoke();
            if (m == null || me == null || m.PartScript?.Aircraft != me) return null;
            return m;
        }

        /// <summary>Can the radar support this missile against this target right now?</summary>
        private static bool RadarSupports(MissileScript m, Target t)
        {
            if (t == null) return false;
            SeekerType st = m.Modifier.Seeker;
            if (st == SeekerType.SemiActiveRadar) return Radar.IsStt(t);
            if (st == SeekerType.ActiveRadar) return Radar.IsKnown(t);
            return true;
        }

        [HarmonyPatch(typeof(MissileSeeker), "CanAcquireTarget")]
        internal static class CanAcquirePatch
        {
            private static void Postfix(MissileSeeker __instance, TrackedTarget trackedTarget, ref bool __result)
            {
                try
                {
                    MissileScript m = PlayerRadarMissile(__instance);
                    if (m == null || m.Fired || trackedTarget == null) return;
                    if (__result)
                    {
                        __result = RadarSupports(m, trackedTarget.Target);
                        return;
                    }
                    // Radar handoff: an active-radar missile cued by the radar can lock outside its own seeker cone,
                    // as long as the target is inside the radar's scan limits and the missile's range.
                    if (m.Modifier.Seeker == SeekerType.ActiveRadar && !trackedTarget.IsFriendly
                        && trackedTarget.Angle <= Radar.GimbalDeg
                        && trackedTarget.Distance >= m.Modifier.MinRange && trackedTarget.Distance <= m.Modifier.MaxRange
                        && Radar.IsKnown(trackedTarget.Target))
                        __result = true;
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("canacquire", ex); }
            }
        }

        /// <summary>Radar-supported lock builds fast: STT ~0.5 s, TWS track ~1.5 s, plain RWS contact at the game's rate.</summary>
        [HarmonyPatch(typeof(MissileSeeker), "GetAcquisitionRate")]
        internal static class AcquisitionRatePatch
        {
            private static void Postfix(MissileSeeker __instance, TrackedTarget trackedTarget, ref float __result)
            {
                try
                {
                    // every radar missile: the lock builds with the RCS the seeker sees from where it is
                    __result = Rcs.ScaleAcquisition(__instance, trackedTarget, __result);
                    MissileScript m = PlayerRadarMissile(__instance);
                    if (m == null || m.Fired || trackedTarget?.Target == null) return;
                    // a jammer the radar can't burn through gives no range: no radar-cued fast lock
                    if (Jamming.IsJamming(trackedTarget.Target) && !Radar.IsKnown(trackedTarget.Target)) return;
                    if (Radar.IsStt(trackedTarget.Target)) __result = Mathf.Max(__result, 2f);
                    else if (m.Modifier.Seeker == SeekerType.ActiveRadar && Radar.IsTracked(trackedTarget.Target)) __result = Mathf.Max(__result, 0.7f);
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("acqrate", ex); }
            }
        }

        [HarmonyPatch(typeof(MissileSeeker), nameof(MissileSeeker.MaintainLock))]
        internal static class MaintainLockPatch
        {
            private static void Postfix(MissileSeeker __instance, ref bool __result)
            {
                if (!__result) return;
                try
                {
                    MissileScript m = PlayerRadarMissile(__instance);
                    if (m == null || m.CurrentTarget == null) return;
                    // semi-active: the missile homes on your radar's reflection, so it needs STT the whole way
                    if (m.Modifier.Seeker == SeekerType.SemiActiveRadar && !Radar.IsStt(m.CurrentTarget.Target)) __result = false;
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("maintainlock", ex); }
            }
        }
    }
}
