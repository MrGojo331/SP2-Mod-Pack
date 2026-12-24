using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using UnityEngine;

namespace SP2Avionics
{
    internal sealed class DlTrack
    {
        public Target Target;
        public Vector3 Abs;        // absolute position at the last report
        public Vector3 Velocity;
        public float LastSeen;
        public string Donor;       // who reported it
    }

    /// <summary>
    /// Link 16 style data link (single player).
    ///
    /// Every friendly aircraft is a network participant: its position is always shared (PPLI), and it reports
    /// the aircraft its own radar can see (surveillance tracks). A donor's radar is modelled simply: range scaled by
    /// the target's radar signature, a cone ahead of the donor (AWACS-type aircraft see all round, much further),
    /// and terrain masking. Tracks go stale a few seconds after the last report.
    /// </summary>
    internal sealed class DataLink
    {
        // settings
        public bool Enabled = true;
        public float DonorRange = 60000f;     // m, a donor fighter's radar against a fighter-sized target
        public float DonorConeDeg = 60f;
        public float AwacsRange = 250000f;
        public float NetworkRange = 400000f;  // donors further away than this are out of the net
        public string AwacsNames = "AWACS,E-3,E-2,E-7,Sentry,Hawkeye,Wedgetail";

        public readonly Dictionary<Target, DlTrack> Tracks = new Dictionary<Target, DlTrack>();
        public readonly List<Target> Friendlies = new List<Target>();   // PPLI: friendly aircraft in the net
        public int Donors => Friendlies.Count;

        private const float StaleSeconds = 4f;
        private const float ReportInterval = 0.5f;
        private float _nextReport;
        private readonly List<Target> _drop = new List<Target>();

        public void Reset()
        {
            Tracks.Clear();
            Friendlies.Clear();
            _nextReport = 0f;
        }

        /// <summary>A current surveillance track from another member of the net.</summary>
        public bool IsKnown(Target t) => Enabled && t != null && Tracks.TryGetValue(t, out DlTrack tr) && Time.time - tr.LastSeen < StaleSeconds;

        public bool IsFriendly(Target t) => Enabled && t != null && Friendlies.Contains(t);

        public void Update(AircraftScript ac, IReadOnlyList<Target> targets, Radar ownRadar)
        {
            if (!Enabled || ac == null || targets == null) { if (Tracks.Count > 0 || Friendlies.Count > 0) Reset(); return; }
            float now = Time.time;
            if (now < _nextReport) return;
            _nextReport = now + ReportInterval;

            TeamAggressionManager tam = FlightSceneScript.Instance?.TeamAggressionManager;
            Vector3 toAbs = ac.GlobalPosition - ac.Position;

            Friendlies.Clear();
            foreach (Target t in targets)
            {
                if (t == null || t == ac.Target || t.IsDead || (t.TargetType & TargetType.Air) == 0) continue;
                if (!IsFriendlyTeam(tam, ac.TeamId, t.TeamId)) continue;
                if (Vector3.Distance(t.Position, ac.Position) > NetworkRange) continue;
                Friendlies.Add(t);
            }

            foreach (Target donor in Friendlies)
            {
                bool awacs = IsAwacs(donor);
                float range = awacs ? AwacsRange : DonorRange;
                Vector3 dp = donor.Position;
                Vector3 fwd = donor.Velocity.sqrMagnitude > 400f ? donor.Velocity.normalized : Vector3.zero;
                foreach (Target t in targets)
                {
                    if (t == null || t == donor || t.IsDead || !t.Visible || (t.TargetType & TargetType.Air) == 0) continue;
                    if (t == ac.Target || Friendlies.Contains(t)) continue;
                    Vector3 d = t.Position - dp;
                    float dist = d.magnitude;
                    if (dist < 1f) continue;
                    float scale = ownRadar != null && ownRadar.DetectRange > 0f ? ownRadar.MaxRangeFor(t, dp) / ownRadar.DetectRange : 1f;
                    if (dist > range * scale) continue;
                    if (Jamming.Hides(t, dp, range * scale, false)) continue; // the donor can't burn through either
                    if (!awacs && fwd != Vector3.zero && Vector3.Angle(fwd, d) > DonorConeDeg) continue;
                    if (t.SupportsOcclusion && dist > 50f && Physics.Raycast(dp, d / dist, dist - 10f, 1 << 20)) continue;

                    if (!Tracks.TryGetValue(t, out DlTrack tr)) Tracks[t] = tr = new DlTrack { Target = t };
                    tr.Abs = t.Position + toAbs;
                    tr.Velocity = t.Velocity;
                    tr.LastSeen = now;
                    tr.Donor = Short(donor.Name);
                }
            }

            _drop.Clear();
            foreach (KeyValuePair<Target, DlTrack> kv in Tracks)
                if (kv.Key == null || kv.Key.IsDead || now - kv.Value.LastSeen > StaleSeconds * 2f) _drop.Add(kv.Key);
            foreach (Target t in _drop) Tracks.Remove(t);
        }

        private static bool IsFriendlyTeam(TeamAggressionManager tam, ushort me, ushort them)
        {
            if (tam == null) return me == them && me != 0;
            try { return tam.GetAggressionLevel(me, them) == AggressionLevel.Friendly; }
            catch { return me == them && me != 0; }
        }

        private bool IsAwacs(Target t)
        {
            string n = t.Name ?? "";
            if (n.Length == 0) return false;
            foreach (string part in AwacsNames.Split(','))
            {
                string p = part.Trim();
                if (p.Length > 0 && n.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        public static string Short(string name)
        {
            name = (name ?? "").Trim().ToUpperInvariant();
            return name.Length > 10 ? name.Substring(0, 10) : name;
        }
    }
}
