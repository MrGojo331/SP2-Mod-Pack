using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>One weapon station (a missile, bomb, gun or pod on the jet).</summary>
    internal sealed class Station
    {
        public WeaponSystem System;
        public WeaponPart Part;
        public MissileScript Missile;   // null for non-missiles
        public Vector3 Local;           // position relative to the cockpit (x right, z forward)
        public bool Loaded;             // still on the jet
        public string Short;            // short type code shown on the stores page ("120", "9", "7", "BMB"...)
    }

    /// <summary>Missile launch envelope against the current target.</summary>
    internal struct DlzInfo
    {
        public bool Valid;
        public float Range;        // current range to target (m)
        public float Rmax;         // max kinematic range against the target as it flies now (capped by seeker lock range)
        public float Rne;          // no-escape range: target turns away and runs at full speed
        public float Rmin;         // minimum range (arming)
        public float Tof;          // predicted time of flight at the current range (s), < 0 if out of range
        public bool SeekerLimited; // Rmax is set by the seeker's lock range, not the missile's energy
        public bool InRange => Valid && Range >= Rmin && Range <= Rmax;
        public bool NoEscape => Valid && Range >= Rmin && Range <= Rne;
    }

    /// <summary>Stores inventory and launch-zone maths for the player's jet.</summary>
    internal static class Weapons
    {
        public static readonly List<Station> Stations = new List<Station>();
        private static float _nextScan;
        private static AircraftScript _scannedFor;

        public static void Invalidate() { _nextScan = 0f; }

        /// <summary>Refresh the station list (cheap, at most twice a second).</summary>
        public static void Scan(AircraftScript ac)
        {
            if (ac == _scannedFor && Time.unscaledTime < _nextScan) return;
            _scannedFor = ac;
            _nextScan = Time.unscaledTime + 0.5f;
            Stations.Clear();
            TargetingSystem ts = ac?.TargetingSystem;
            if (ts == null || ac.MainCockpit == null) return;
            Transform ck = ac.MainCockpit.transform;
            foreach (WeaponSystem ws in ts.WeaponSystemsReadOnly)
            {
                if (ws == null || ws is GunWeaponSystem) continue;
                foreach (WeaponPart wp in ws.Weapons)
                {
                    if (wp?.Part == null) continue;
                    MissileScript m = null;
                    try { m = wp.Part.GetModifier<MissileScript>(); } catch { }
                    var st = new Station
                    {
                        System = ws,
                        Part = wp,
                        Missile = m,
                        Loaded = wp.IsActive && (m == null || !m.Fired),
                        Short = ShortType(ws, m),
                    };
                    try { st.Local = ck.InverseTransformPoint(wp.Part.transform.position); } catch { }
                    Stations.Add(st);
                }
            }
        }

        public static string ShortType(WeaponSystem ws, MissileScript m)
        {
            if (m != null)
            {
                switch (m.Modifier.Seeker)
                {
                    case SeekerType.ActiveRadar: return "120";
                    case SeekerType.SemiActiveRadar: return "7";
                    case SeekerType.Infrared: return "9";
                    case SeekerType.AntiRadiation: return "88";
                    case SeekerType.Laser: return "LGB";
                    default: return "RKT";
                }
            }
            string n = (ws?.WeaponPartName ?? "").ToUpperInvariant();
            if (n.Contains("BOMB")) return "BMB";
            if (n.Contains("ROCKET")) return "RKT";
            return n.Length > 4 ? n.Substring(0, 4) : n;
        }

        public static string SeekerName(MissileScript m)
        {
            if (m == null) return "";
            switch (m.Modifier.Seeker)
            {
                case SeekerType.ActiveRadar: return "ACTIVE RADAR";
                case SeekerType.SemiActiveRadar: return "SEMI-ACTIVE";
                case SeekerType.Infrared: return "INFRARED";
                case SeekerType.AntiRadiation: return "ANTI-RAD";
                case SeekerType.Laser: return "LASER";
                default: return "UNGUIDED";
            }
        }

        /// <summary>The next missile that would be fired by the selected weapon system, if it is a missile system.</summary>
        public static MissileScript SelectedMissile(TargetingSystem ts)
        {
            WeaponSystem ws = ts?.SelectedWeaponSystem;
            if (ws == null) return null;
            foreach (WeaponPart wp in ws.Weapons)
            {
                if (wp?.Part == null || !wp.IsActive) continue;
                MissileScript m = null;
                try { m = wp.Part.GetModifier<MissileScript>(); } catch { }
                if (m != null && !m.Fired) return m;
            }
            return null;
        }

        // ------------------------------------------------------------------ launch zone
        /// <summary>
        /// Fly-out model: the motor accelerates the missile to its max speed over the burn, then drag slows it
        /// (less drag up high). A shot is valid while the missile is still faster than ~1.3x the target (and 250 m/s).
        /// </summary>
        public static DlzInfo ComputeDlz(MissileScript m, AircraftScript ac, Target target)
        {
            DlzInfo d = default;
            if (m == null || ac == null || target == null || target.IsDead) return d;
            MissileData md = m.Modifier;
            Vector3 me = ac.Position, tp = target.Position;
            Vector3 los = tp - me;
            float range = los.magnitude;
            if (range < 1f) return d;
            los /= range;

            float vLaunch = Mathf.Max(0f, Vector3.Dot(ac.Velocity, los));
            float vMax = Mathf.Max(md.MaxSpeed, vLaunch + 50f);
            float burn = Mathf.Max(0.5f, md.MaxFuelTime);
            float accel = (vMax - vLaunch) / burn;
            float alt = Mathf.Max(0f, (ac.Altitude + (tp.y - me.y) * 0.5f));
            float k = 1f / (10f * vMax) * Mathf.Exp(-alt / 8500f); // coast: halves speed in ~10 s at sea level
            float tSpeed = target.Velocity.magnitude;
            float vAway = Vector3.Dot(target.Velocity, los); // + = opening
            float vMin = Mathf.Max(250f, tSpeed * 1.3f);

            float v = vLaunch, s = 0f, t = 0f, dt = 0.1f;
            float rmax = 0f, rne = 0f, tof = -1f;
            for (int i = 0; i < 1800; i++)
            {
                if (t < burn) v = Mathf.Min(vMax, v + accel * dt);
                else v -= k * v * v * dt;
                s += v * dt;
                t += dt;
                if (v < vMin && t > burn) break;
                rmax = Mathf.Max(rmax, s - vAway * t);
                rne = Mathf.Max(rne, s - tSpeed * t);
                if (tof < 0f && s - vAway * t >= range) tof = t;
            }
            float lockRange = md.MaxRange > 0f ? md.MaxRange : float.MaxValue;
            d.SeekerLimited = rmax > lockRange;
            d.Rmax = Mathf.Min(rmax, lockRange);
            d.Rne = Mathf.Min(rne, d.Rmax);
            d.Rmin = Mathf.Max(md.MinRange, 300f);
            d.Range = range;
            d.Tof = range <= d.Rmax ? tof : -1f;
            d.Valid = d.Rmax > d.Rmin;
            return d;
        }
    }
}
