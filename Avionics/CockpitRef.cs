using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Where the pilot actually sits. Usually the main cockpit part, but some crafts make a flight computer in the
    /// nose the "main cockpit" and seat the pilot in a seat part metres behind it (the F-15EX: 2 m). Things that look
    /// for parts "in front of the pilot" (HUD glass, label HUDs) must measure from the seat in that case.
    /// </summary>
    internal static class CockpitRef
    {
        private sealed class Info
        {
            public Transform Pilot;
            public readonly List<Transform> Seats = new List<Transform>();
            public bool FromSeat;
        }

        private static readonly ConditionalWeakTable<AircraftScript, Info> Cache = new ConditionalWeakTable<AircraftScript, Info>();

        private static Info Get(AircraftScript ac)
        {
            if (ac?.MainCockpit == null) return null;
            if (Cache.TryGetValue(ac, out Info info) && info.Pilot != null) return info;
            Cache.Remove(ac);
            info = new Info { Pilot = ac.MainCockpit.transform };
            Transform ck = ac.MainCockpit.transform;
            Transform front = null;
            float frontZ = float.MinValue, nearest = float.MaxValue;
            foreach (SeatScript s in ac.GetComponentsInChildren<SeatScript>(true))
            {
                if (s == null) continue;
                info.Seats.Add(s.transform);
                Vector3 rel = ck.InverseTransformPoint(s.transform.position);
                nearest = Mathf.Min(nearest, rel.magnitude);
                if (rel.z > frontZ) { frontZ = rel.z; front = s.transform; }
            }
            // a seat right at the cockpit part (Cockpit-Empty + seat) is the same place; only a distant one moves the pilot
            if (front != null && nearest > 1.2f)
            {
                info.Pilot = front;
                info.FromSeat = true;
                AvionicsPlugin.Log?.LogInfo($"Cockpit: the main cockpit part is {nearest:0.0} m from the nearest seat; measuring the HUD and displays from the front seat.");
            }
            Cache.Add(ac, info);
            return info;
        }

        /// <summary>The pilot's reference transform (forward = the jet's nose): the main cockpit, or the front seat.</summary>
        public static Transform Pilot(AircraftScript ac) => Get(ac)?.Pilot;

        /// <summary>True when the pilot sits in a seat away from the main cockpit part.</summary>
        public static bool FromSeat(AircraftScript ac) => Get(ac)?.FromSeat ?? false;

        /// <summary>Is the point within range of any seat (or of the cockpit part when the pilot sits there)?</summary>
        public static bool NearPilot(AircraftScript ac, Vector3 p, float range)
        {
            Info info = Get(ac);
            if (info == null) return false;
            if (!info.FromSeat) return Vector3.Distance(p, info.Pilot.position) < range;
            foreach (Transform s in info.Seats)
                if (s != null && Vector3.Distance(p, s.position) < range) return true;
            return false;
        }
    }
}
