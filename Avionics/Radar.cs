using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using UnityEngine;

namespace SP2Avionics
{
    internal enum RadarMode { RWS, TWS, STT }

    internal sealed class RadarTrack
    {
        public Target Target;
        public Vector3 Abs;        // absolute (floating-origin corrected) position at last detection
        public Vector3 Velocity;   // at last detection
        public float LastSeen;     // Time.time of last detection
        public int Hits;           // detections since the track started
    }

    /// <summary>
    /// F-16 style fire-control radar model for the player's jet.
    ///
    /// RWS: wide scan, contacts ("bricks") only where the beam last saw them.
    /// TWS: narrower, faster scan that keeps track files (position + velocity) on everything it sees;
    ///      active-radar missiles (AIM-120) can be launched at a TWS track.
    /// STT: the beam stays on one target and tracks it continuously; needed by semi-active missiles.
    ///      The lock breaks if the target leaves the gimbal limits, hides behind terrain or notches.
    ///
    /// Detection: range (scaled by the target's radar signature), antenna gimbal limits, terrain masking,
    /// and the Doppler notch (a target flying beam-on to you, with ground behind it, is filtered out with the clutter).
    /// </summary>
    internal sealed class Radar
    {
        // settings
        public float DetectRange = 75000f;    // m, against a fighter-sized target
        /// <summary>Radar signature (the game's units) that counts as fighter-sized and gets DetectRange. Fixed, so the numbers don't depend on
        /// what else is flying: the F-16 is 169, Mirage F1 171, J-10 211, F-18C 231, F-22 381 before its stealth shaping.</summary>
        public const float FighterSignature = 200f;
        public float GimbalDeg = 60f;         // antenna azimuth/elevation limit
        public float RwsHalfDeg = 60f;        // RWS scan half-width
        public float TwsHalfDeg = 30f;        // TWS scan half-width
        public float BarSeconds = 1.5f;       // RWS time for one sweep across the full RWS width
        public float NotchSpeed = 25f;        // m/s: targets whose radial speed (vs. the ground) is below this are in the notch
        public float SttMemory = 1.0f;        // s: how long STT coasts through a missed detection before the lock breaks

        public RadarMode Mode { get; private set; } = RadarMode.RWS;
        public Target SttTarget { get; private set; }
        public float BeamAz { get; private set; }      // radians relative to the nose (for display)
        public float BeamDir { get; private set; } = 1f;
        public float ScanHalf => (Mode == RadarMode.TWS ? TwsHalfDeg : RwsHalfDeg) * Mathf.Deg2Rad;
        public float SweepPeriod => Mathf.Max(0.3f, BarSeconds * (Mode == RadarMode.TWS ? TwsHalfDeg / RwsHalfDeg : 1f));
        public string Event { get; private set; }

        /// <summary>Where the search beam was this many seconds ago (radians). The scan eases through its turnarounds
        /// like a real antenna instead of snapping back at the limits.</summary>
        public float BeamAzAgo(float seconds) => -ScanHalf * Mathf.Cos(Mathf.PI * (_sweepPhase - seconds / SweepPeriod));
        public float EventTime { get; private set; } = -99f;
        public string SttStatus { get; private set; } = "";   // why the STT lock is degrading ("NOTCH", "MASK", "GIMBAL", "RANGE")

        public readonly Dictionary<Target, RadarTrack> Tracks = new Dictionary<Target, RadarTrack>();
        /// <summary>Jammers the beam swept over without burning through: target -> time of the last strobe (bearing only).</summary>
        public readonly Dictionary<Target, float> JamStrobes = new Dictionary<Target, float>();
        /// <summary>How far a radar hears a noise jammer (well beyond its skin-paint range).</summary>
        public const float JamHearRange = 160000f;
        private readonly List<Target> _drop = new List<Target>();
        private RadarMode _modeBeforeStt = RadarMode.RWS;
        private float _sttBad;
        private float _sweepPhase;

        public void Reset()
        {
            Tracks.Clear();
            SttTarget = null;
            Mode = RadarMode.RWS;
            _modeBeforeStt = RadarMode.RWS;
            _sttBad = 0f;
            Event = null;
        }

        private void Say(string msg) { Event = msg; EventTime = Time.time; }

        // ------------------------------------------------------------------ commands
        public void CycleMode()
        {
            if (Mode == RadarMode.STT) { Unlock(); return; }
            Mode = Mode == RadarMode.RWS ? RadarMode.TWS : RadarMode.RWS;
            if (Mode == RadarMode.RWS)
            {
                // RWS keeps no track files
                foreach (RadarTrack tr in Tracks.Values) tr.Hits = Mathf.Min(tr.Hits, 1);
            }
            Say(Mode.ToString());
        }

        /// <summary>Try to go STT on a target. It must be a current radar contact (or be detectable right now).</summary>
        public bool Lock(AircraftScript ac, Target t)
        {
            if (t == null || t.IsDead) { Say("NO TARGET"); return false; }
            bool recent = Tracks.TryGetValue(t, out RadarTrack tr) && Time.time - tr.LastSeen < SweepPeriod * 2.2f;
            if (!recent && Detect(ac, t, out string why) == false) { Say("NO TRACK" + (why != null ? " (" + why + ")" : "")); return false; }
            if (Mode != RadarMode.STT) _modeBeforeStt = Mode;
            Mode = RadarMode.STT;
            SttTarget = t;
            _sttBad = 0f;
            SttStatus = "";
            Say("LOCK");
            return true;
        }

        public void Unlock(string why = null)
        {
            if (Mode != RadarMode.STT) return;
            Mode = _modeBeforeStt;
            SttTarget = null;
            _sttBad = 0f;
            SttStatus = "";
            Say(why != null ? "LOCK LOST - " + why : "UNLOCK");
        }

        /// <summary>Next contact to the right of the given one (by azimuth), wrapping around.</summary>
        public Target NextContact(AircraftScript ac, Target from)
        {
            if (ac?.MainCockpit == null) return null;
            Transform ck = ac.MainCockpit.transform;
            Vector3 toAbs = ac.GlobalPosition - ac.Position;
            var list = Tracks.Values
                .Where(tr => tr.Target != null && !tr.Target.IsDead && Time.time - tr.LastSeen < SweepPeriod * 2.2f)
                .Select(tr => new { tr.Target, Az = Azimuth(ck, tr.Abs - toAbs) })
                .OrderBy(x => x.Az).ToList();
            if (list.Count == 0) return null;
            int i = list.FindIndex(x => x.Target == from);
            return list[(i + 1) % list.Count].Target;
        }

        // ------------------------------------------------------------------ queries used by the weapon patches
        /// <summary>STT on this target right now.</summary>
        public bool IsStt(Target t) => Mode == RadarMode.STT && t != null && t == SttTarget;

        /// <summary>A firm track: STT, or a TWS track file that is fresh and confirmed.</summary>
        public bool IsTracked(Target t)
        {
            if (t == null) return false;
            if (IsStt(t)) return true;
            if (Mode != RadarMode.TWS) return false;
            return Tracks.TryGetValue(t, out RadarTrack tr) && tr.Hits >= 2 && Time.time - tr.LastSeen < SweepPeriod * 2.2f + 0.3f;
        }

        /// <summary>Seen by the radar recently (any mode): used to decide what the HUD/helmet/scope show.</summary>
        public bool IsKnown(Target t)
        {
            if (t == null) return false;
            if (IsStt(t)) return true;
            return Tracks.TryGetValue(t, out RadarTrack tr) && Time.time - tr.LastSeen < SweepPeriod * 3f;
        }

        // ------------------------------------------------------------------ update
        public void Update(AircraftScript ac, IReadOnlyList<Target> targets)
        {
            if (ac?.MainCockpit == null) return;
            Transform ck = ac.MainCockpit.transform;
            float now = Time.time;
            float prevAz = BeamAz;

            if (Mode == RadarMode.STT)
            {
                if (SttTarget == null || SttTarget.IsDead) { Unlock("TARGET DESTROYED"); }
                else
                {
                    BeamAz = Azimuth(ck, SttTarget.Position);
                    if (Detect(ac, SttTarget, out string why))
                    {
                        _sttBad = 0f;
                        SttStatus = "";
                        UpdateTrack(ac, SttTarget, now);
                    }
                    else
                    {
                        _sttBad += Time.deltaTime;
                        SttStatus = why ?? "";
                        if (_sttBad > SttMemory) Unlock(why);
                    }
                }
                if (Mode == RadarMode.STT) { PruneTracks(now); return; }
            }

            // search scan: ping-pong across the scan width
            float half = ScanHalf;
            _sweepPhase += Time.deltaTime / SweepPeriod;
            if (_sweepPhase > 2000f) _sweepPhase -= 2000f; // keep float precision (the scan repeats every 2)
            BeamAz = BeamAzAgo(0f);
            float delta = BeamAz - prevAz;
            if (Mathf.Abs(delta) > 1e-5f) BeamDir = Mathf.Sign(delta);
            if (Mathf.Abs(delta) > half) delta = 0f; // mode change jump

            if (targets != null)
            {
                foreach (Target t in targets)
                {
                    if (t == null || t == ac.Target || t.IsDead || !t.Visible) continue;
                    if ((t.TargetType & TargetType.Air) == 0) continue;
                    float az = Azimuth(ck, t.Position);
                    if (!SweptOver(az, prevAz, delta)) continue;
                    if (Detect(ac, t, out _)) UpdateTrack(ac, t, now);
                }
            }
            PruneTracks(now);
        }

        private void UpdateTrack(AircraftScript ac, Target t, float now)
        {
            if (!Tracks.TryGetValue(t, out RadarTrack tr)) Tracks[t] = tr = new RadarTrack { Target = t };
            // a track file needs consecutive hits; a long gap restarts it
            if (now - tr.LastSeen > SweepPeriod * 2.5f) tr.Hits = 0;
            tr.Abs = t.Position + (ac.GlobalPosition - ac.Position);
            tr.Velocity = t.Velocity;
            tr.LastSeen = now;
            tr.Hits = Mode == RadarMode.RWS ? 1 : tr.Hits + 1;
        }

        private void PruneTracks(float now)
        {
            float keep = SweepPeriod * 3f + 0.5f;
            _drop.Clear();
            foreach (KeyValuePair<Target, RadarTrack> kv in Tracks)
                if (kv.Key == null || kv.Key.IsDead || (now - kv.Value.LastSeen > keep && kv.Key != SttTarget)) _drop.Add(kv.Key);
            foreach (Target t in _drop) Tracks.Remove(t);
            _drop.Clear();
            foreach (KeyValuePair<Target, float> kv in JamStrobes)
                if (kv.Key == null || kv.Key.IsDead || now - kv.Value > 5f) _drop.Add(kv.Key);
            foreach (Target t in _drop) JamStrobes.Remove(t);
        }

        /// <summary>Would the radar see this target if the beam were on it now? why = reason if not.</summary>
        public bool Detect(AircraftScript ac, Target t, out string why)
        {
            why = null;
            Transform ck = ac.MainCockpit.transform;
            Vector3 radarPos = ck.position;
            Vector3 d = t.Position - radarPos;
            float dist = d.magnitude;
            if (dist < 1f) return true;
            Vector3 local = ck.InverseTransformDirection(d);
            float az = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            float el = Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg;
            if (Mathf.Abs(az) > GimbalDeg || Mathf.Abs(el) > GimbalDeg) { why = "GIMBAL"; return false; }

            bool masked = t.SupportsOcclusion && dist > 50f && Physics.Raycast(radarPos, d / dist, dist - 10f, 1 << 20);
            if (masked) { why = "MASK"; return false; }

            float normal = MaxRangeFor(t, radarPos);
            // a noise jammer is heard far beyond skin-paint range; until burn-through it shows as a bearing strobe only
            if (dist < JamHearRange && Jamming.Hides(t, radarPos, normal, false))
            {
                JamStrobes[t] = Time.time;
                why = "JAM";
                return false;
            }
            if (dist > normal) { why = "RANGE"; return false; }

            // Doppler notch: the target's speed along the line of sight (relative to the ground) is about zero,
            // and the radar is looking down at it (ground clutter behind it), so it is filtered out with the clutter.
            Vector3 los = d / dist;
            float radial = Vector3.Dot(t.Velocity, los);
            bool lookDown = d.y < 0f || TargetAgl(t, ac) < 1500f; // ground behind (or just below) the target
            if (lookDown && Mathf.Abs(radial) < NotchSpeed && t.Velocity.magnitude > NotchSpeed * 1.5f) { why = "NOTCH"; return false; }
            return true;
        }

        private static float TargetAgl(Target t, AircraftScript ac)
        {
            // rough: altitude above sea level (the radar can't know the ground height under the target)
            float seaLevelY = ac.Position.y - ac.Altitude;
            return t.Position.y - seaLevelY;
        }

        /// <summary>
        /// Detection range for a target seen from viewerWorld, scaled by the fourth root of its radar cross section
        /// (radar equation). The RCS depends on the target's aspect to the viewer (see Rcs).
        /// </summary>
        public float MaxRangeFor(Target t, Vector3 viewerWorld)
        {
            float sig = Rcs.Signature(t, viewerWorld);
            if (sig <= 0f) return DetectRange;
            return DetectRange * Mathf.Clamp(Mathf.Pow(sig / FighterSignature, 0.25f), 0.15f, 1.6f);
        }

        private static float Azimuth(Transform ck, Vector3 worldPos)
        {
            Vector3 local = ck.InverseTransformPoint(worldPos);
            return Mathf.Atan2(local.x, local.z);
        }

        private static bool SweptOver(float az, float from, float delta)
        {
            const float margin = 0.75f * Mathf.Deg2Rad;
            float a = az - from;
            return delta >= 0f ? a >= -margin && a <= delta + margin : a <= margin && a >= delta - margin;
        }
    }
}
