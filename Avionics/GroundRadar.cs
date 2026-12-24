using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat;
using HarmonyLib;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// The radar behind every ground and ship weapon: SAM launchers, SAM sites, AA tanks, APCs and warships.
    ///
    /// The game gives each of them a perfect view of every aircraft that isn't behind a hill. Here they have a radar: it sees a jet
    /// out to a range that depends on its radar cross section from where the radar stands (stealth, aspect, open bays, gear), loses
    /// it in the Doppler notch and to jamming (all in Rcs.GroundRadarSees), needs a few seconds to turn a contact into a track,
    /// and coasts for a moment after losing it. Without a track the turret doesn't follow you and nothing is fired, and a missile
    /// on its way needs the track too: break it and the missile flies on blind.
    ///
    /// Done by marking an unseen jet as hidden in the list the game's own weapons choose from, so all of them obey it.
    /// </summary>
    internal static class GroundRadar
    {
        public static float RangeFactor = 1.25f;      // of the weapon's range, against a fighter-sized target
        public static float AcquireSeconds = 3f, MemorySeconds = 2f;
        private const float GuidanceGrace = 1f;       // a missile without guidance steers on for this long
        private const float DefaultWeaponRange = 8000f;

        public static bool Active => Rcs.Enabled && !Shared.Multiplayer;

        internal sealed class Track
        {
            public bool Sees, Up, LineOfSight;
            public float Held, LastSeen, LastUsed;
        }

        internal sealed class Site
        {
            public float WeaponRange, LastUpdate = -100f, NextLook;
            public Vector3 Position;
            public bool Placed;                        // put there by the player or a mission
            public readonly List<Component> Emitters = new List<Component>();
            public readonly Dictionary<Target, Track> Tracks = new Dictionary<Target, Track>();

            public float Range => (WeaponRange > 0f ? WeaponRange : DefaultWeaponRange) * RangeFactor;
            public bool On => Time.time - LastUpdate < 0.5f;

            public Track TrackOf(Target t)
            {
                if (!Tracks.TryGetValue(t, out Track k)) Tracks[t] = k = new Track();
                k.LastUsed = Time.time;
                return k;
            }

            /// <summary>One working weapon that stands for this radar on the RWR, or null if they are all destroyed.</summary>
            public Component Emitter(Func<Component, bool> prefer = null)
            {
                Component first = null;
                foreach (Component c in Emitters)
                {
                    if (!Works(c)) continue;
                    if (prefer != null && prefer(c)) return c;
                    if (first == null) first = c;
                }
                return first;
            }
        }

        private static readonly ConditionalWeakTable<NpcTargetingSystem, Site> _sites = new ConditionalWeakTable<NpcTargetingSystem, Site>();
        private static readonly List<Site> _live = new List<Site>();
        private static readonly List<Target> _old = new List<Target>();

        /// <summary>Radars that are switched on right now.</summary>
        public static List<Site> Live()
        {
            _live.RemoveAll(s => Time.time - s.LastUpdate > 2f);
            return _live;
        }

        private static bool Works(Component c)
        {
            if (c == null) return false;
            switch (c)
            {
                case RotatingWeaponScript w: return !w.IsDisabled;
                case AntiAircraftTankScript t: return !t.IsDead;
                case ApcTurretScript a: return !a.IsDead;
                default: return true;
            }
        }

        private static void Register(NpcTargetingSystem sys, float weaponRange, Component weapon)
        {
            if (sys == null) return;
            Site s = _sites.GetValue(sys, _ => new Site());
            s.WeaponRange = Mathf.Max(s.WeaponRange, weaponRange);
            if (weapon is ITargetLockSource && !s.Emitters.Contains(weapon)) s.Emitters.Add(weapon);
            if (weapon.GetComponentInParent<GroundUnit>() != null) s.Placed = true;
        }

        /// <summary>How far away this radar sees the aircraft, seen from the side it shows it right now.</summary>
        public static float ReachNow(Site s, Target t)
        {
            float reach = s.Range * Rcs.RangeFactor(t, s.Position);
            return Mathf.Max(Jamming.IsJamming(t) ? reach * Jamming.BurnGround : reach, Rcs.VisualRange);
        }

        // ================================================================== patches
        [HarmonyPatch(typeof(NpcTargetingSystem), nameof(NpcTargetingSystem.Update))]
        internal static class LookPatch
        {
            private static void Postfix(NpcTargetingSystem __instance, Vector3 position)
            {
                if (!Active) return;
                try { Look(__instance, position); }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("ground radar", ex); }
            }
        }

        private static void Look(NpcTargetingSystem sys, Vector3 position)
        {
            Site s = _sites.GetValue(sys, _ => new Site());
            float now = Time.time;
            if (!_live.Contains(s)) _live.Add(s);
            s.LastUpdate = now;
            s.Position = position;
            bool look = now >= s.NextLook;             // ten looks a second are plenty
            float step = look ? Mathf.Min(now - s.NextLook + 0.1f, 0.5f) : 0f;
            if (look) s.NextLook = now + 0.1f;

            TrackedTarget best = null;
            foreach (TrackedTarget tt in sys.Targets)
            {
                if (tt.AggressionLevel != AggressionLevel.Hostile || tt.Target == null || tt.Target.IsDead) continue;
                AircraftScript ac = Rcs.AircraftOf(tt.Target);
                if (ac != null)
                {
                    Track k = s.TrackOf(tt.Target);
                    k.LineOfSight = !tt.Occluded;
                    if (look)
                    {
                        k.Sees = k.LineOfSight && Rcs.GroundRadarSees(tt.Target, ac, position, s.Range);
                        if (k.Sees)
                        {
                            k.LastSeen = now;
                            k.Held += step;
                            if (k.Held >= AcquireSeconds) k.Up = true;
                        }
                        else if (now - k.LastSeen > MemorySeconds) { k.Up = false; k.Held = 0f; }
                    }
                    if (!k.Up) tt.Occluded = true;
                }
                if (!tt.Occluded && (best == null || tt.Distance < best.Distance)) best = tt;
            }
            // the game sticks to the nearest aircraft even if it can't be shot at: take one the radar does see
            if (best != null && (sys.CurrentTarget == null || sys.CurrentTarget.Occluded)) sys.CurrentTarget = best;

            if (s.Tracks.Count > 24)
            {
                _old.Clear();
                foreach (var p in s.Tracks) if (now - p.Value.LastUsed > 10f) _old.Add(p.Key);
                foreach (Target t in _old) s.Tracks.Remove(t);
            }
        }

        private static readonly AccessTools.FieldRef<RotatingWeaponScript, float> WeaponRange = AccessTools.FieldRefAccess<RotatingWeaponScript, float>("_maxRange");
        private static readonly AccessTools.FieldRef<FlakCannonScript, float> FlakRange = AccessTools.FieldRefAccess<FlakCannonScript, float>("_maxRange");
        private static readonly AccessTools.FieldRef<ApcTurretScript, float> ApcRange = AccessTools.FieldRefAccess<ApcTurretScript, float>("_maxRange");

        [HarmonyPatch(typeof(RotatingWeaponScript), nameof(RotatingWeaponScript.InitializeTargetingSystem))]
        internal static class WeaponPatch
        {
            private static void Postfix(RotatingWeaponScript __instance, NpcTargetingSystem targetingSystem) => Register(targetingSystem, WeaponRange(__instance), __instance);
        }

        [HarmonyPatch(typeof(FlakCannonScript), nameof(FlakCannonScript.InitializeTargetingSystem))]
        internal static class FlakPatch
        {
            private static void Postfix(FlakCannonScript __instance, NpcTargetingSystem targetingSystem) => Register(targetingSystem, FlakRange(__instance), __instance);
        }

        [HarmonyPatch(typeof(AntiAircraftTankScript), "Start")]
        internal static class TankPatch
        {
            private static void Postfix(AntiAircraftTankScript __instance) => Register(__instance.TargetingSystem, DefaultWeaponRange, __instance);
        }

        [HarmonyPatch(typeof(ApcTurretScript), "Start")]
        internal static class ApcPatch
        {
            private static void Postfix(ApcTurretScript __instance) => Register(__instance.TargetingSystem, ApcRange(__instance), __instance);
        }

        // ------------------------------------------------------------------ missiles in flight
        private sealed class Guide { public Site Site; public float Lost; }
        private static readonly ConditionalWeakTable<AntiAircraftMissileScript, Guide> _guides = new ConditionalWeakTable<AntiAircraftMissileScript, Guide>();
        private static readonly AccessTools.FieldRef<AntiAircraftMissileScript, SignatureType> SeekerType = AccessTools.FieldRefAccess<AntiAircraftMissileScript, SignatureType>("_signatureType");

        /// <summary>Remembers which radar guides a missile, and makes it a radar missile: the game leaves its type empty, so chaff never worked on it.</summary>
        [HarmonyPatch(typeof(AntiAircraftPlaceholderMissileScript), nameof(AntiAircraftPlaceholderMissileScript.Fire))]
        internal static class FirePatch
        {
            private static void Postfix(AntiAircraftPlaceholderMissileScript __instance, AntiAircraftMissileScript __result)
            {
                if (!Active || __result == null) return;
                try
                {
                    SeekerType(__result) = SignatureType.Radar;
                    NpcTargetingSystem sys = __instance.GetComponentInParent<RotatingWeaponScript>(true)?.TargetingSystem
                        ?? __instance.GetComponentInParent<AntiAircraftTankScript>(true)?.TargetingSystem
                        ?? __instance.GetComponentInParent<ApcTurretScript>(true)?.TargetingSystem;
                    if (sys != null && _sites.TryGetValue(sys, out Site s)) _guides.GetValue(__result, _ => new Guide { Site = s });
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("sam launch", ex); }
            }
        }

        [HarmonyPatch(typeof(AntiAircraftMissileScript), "FixedUpdate")]
        internal static class GuidePatch
        {
            private static void Prefix(AntiAircraftMissileScript __instance)
            {
                if (!Active || __instance.Target == null) return;
                try
                {
                    Target t = __instance.Target.Target;
                    if (Rcs.AircraftOf(t) == null || !_guides.TryGetValue(__instance, out Guide g)) return;
                    if (g.Site.On && g.Site.TrackOf(t).Up) { g.Lost = 0f; return; }
                    g.Lost += Time.deltaTime;
                    if (g.Lost > GuidanceGrace) __instance.Target = null;
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("sam guidance", ex); }
            }
        }
    }
}
