using System;
using System.Runtime.CompilerServices;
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
    /// Aspect-dependent radar cross section.
    ///
    /// The game gives each aircraft one number (total part drag + wing area), the same from every direction.
    /// Here that number is the jet's average size, and the RCS a particular radar sees depends on where the radar is,
    /// in the target's own frame:
    ///  - conventional jets are smallest nose-on, peak broadside (flat fuselage sides, tail fins), the engine
    ///    exhaust makes the tail bigger than the nose, and the planform seen from above or below is large;
    ///  - stealth jets (names in [Stealth] Crafts) are tiny from the front, with spikes where the wing and tail
    ///    edges are aligned (about 45 deg off the nose and tail), and open weapon bays or lowered gear wreck it.
    ///
    /// Used by the player's radar and the data link (detection range ∝ RCS^¼, the radar equation), by every radar
    /// missile's lock rate and lock range, and by ground radars (GroundRadar), which can't fire at a jet they can't see
    /// and lose it in the Doppler notch when it flies low and beam-on to them.
    /// </summary>
    internal static class Rcs
    {
        /// <summary>Switched on in the settings, and in single player.</summary>
        public static bool Enabled { get => _enabled && !Shared.Multiplayer; set => _enabled = value; }
        private static bool _enabled = true;
        public static bool GroundNotch = true;
        public static float NotchSpeed = 25f;
        /// <summary>Game signature that counts as fighter-sized (the player's radar's reference); shown as 5 m².</summary>
        public const float Reference = Radar.FighterSignature;
        public const float ReferenceM2 = 5f;
        public static string StealthNames = "";
        public static float StealthClosed = 0.1f;   // viewer-less average for stealth jets (chaff, etc.)
        public static Func<AircraftScript> PlayerAircraft;

        // azimuth from the nose, degrees -> multiplier on the game's signature
        private static readonly float[] Az = { 0f, 15f, 30f, 45f, 60f, 75f, 90f, 105f, 120f, 135f, 150f, 165f, 180f };
        private static readonly float[] Conventional = { 0.5f, 0.55f, 0.75f, 1.0f, 1.4f, 2.2f, 4.0f, 2.2f, 1.4f, 1.0f, 0.9f, 1.1f, 1.5f };
        private const float ConventionalPlan = 3.0f;
        private static readonly float[] StealthTable = { 0.01f, 0.012f, 0.02f, 0.12f, 0.03f, 0.05f, 0.25f, 0.05f, 0.03f, 0.12f, 0.04f, 0.06f, 0.15f };
        private const float StealthPlan = 0.3f;
        public const float VisualRange = 1000f;
        private const float BayOpenMult = 6f, StealthGearMult = 4f, GearMult = 1.5f;

        private sealed class Info { public bool Stealth; public string List; }
        private static readonly ConditionalWeakTable<AircraftScript, Info> _info = new ConditionalWeakTable<AircraftScript, Info>();

        public static AircraftScript AircraftOf(Target t)
        {
            try { return (t as PlayerTarget)?.Player?.Aircraft; } catch { return null; }
        }

        public static bool IsStealth(AircraftScript ac)
        {
            if (ac == null) return false;
            Info info = _info.GetValue(ac, _ => new Info { List = null });
            if (!ReferenceEquals(info.List, StealthNames))
            {
                info.List = StealthNames;
                string name = "";
                try { name = ac.Aircraft?.Name ?? ""; } catch { }
                info.Stealth = false;
                foreach (string entry in (StealthNames ?? "").Split(','))
                {
                    string n = entry.Trim();
                    if (n.Length > 0 && name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) { info.Stealth = true; break; }
                }
            }
            return info.Stealth;
        }

        /// <summary>RCS multiplier (vs the game's own value) for a radar at viewerWorld looking at this aircraft.</summary>
        public static float AspectMultiplier(AircraftScript ac, Vector3 viewerWorld)
        {
            Transform tr = ac.MainCockpit != null ? ac.MainCockpit.transform : ac.transform;
            Vector3 d = tr.InverseTransformDirection(viewerWorld - tr.position);
            if (d.magnitude < 1f) return 1f;
            return AspectMultiplierLocal(ac, d);
        }

        /// <summary>RCS multiplier for a radar in this direction in the jet's own frame (x right, y up, z nose).</summary>
        public static float AspectMultiplierLocal(AircraftScript ac, Vector3 d)
        {
            float mag = d.magnitude;
            if (mag < 1e-4f) return 1f;
            float az = Mathf.Atan2(Mathf.Abs(d.x), d.z) * Mathf.Rad2Deg;          // 0 = nose, 180 = tail
            float sinEl = Mathf.Clamp(d.y / mag, -1f, 1f);
            // ECM on: the jammer is a beacon, so the player's stealth shaping stops helping
            bool stealth = IsStealth(ac) && !(Jamming.PlayerJamming && ReferenceEquals(ac, PlayerAircraft?.Invoke()));
            float side = Lookup(stealth ? StealthTable : Conventional, az);
            float plan = stealth ? StealthPlan : ConventionalPlan;
            float w = sinEl * sinEl;                                               // looking down on / up at the planform
            float m = side * (1f - w) + plan * w;
            bool gear = false;
            try { gear = ac.Controls != null && ac.Controls.LandingGearDown; } catch { }
            if (gear) m *= stealth ? StealthGearMult : GearMult;
            if (stealth && Stealth.BaysOpen && ReferenceEquals(ac, PlayerAircraft?.Invoke())) m *= BayOpenMult;
            return m;
        }

        /// <summary>Hooks the Mod Menu's radar-signature page up to this model.</summary>
        public static Shared.RcsProvider Provider(Func<string> getList, Action<string> setList) => new Shared.RcsProvider
        {
            Ready = () => Enabled,
            M2 = (ac, dir) => ac == null ? 0f : ToM2(RawSignature(ac) * AspectMultiplierLocal(ac, dir)),
            GameM2 = ac =>
            {
                if (ac == null) return 0f;
                try { return ToM2(ac.Target != null ? ac.Target.GetSignature(SignatureType.Radar) : ac.RadarSignature); } catch { return 0f; }
            },
            IsStealth = IsStealth,
            SetStealth = (ac, on) =>
            {
                string name = "";
                try { name = ac?.Aircraft?.Name ?? ""; } catch { }
                if (name.Length == 0) return;
                var list = new System.Collections.Generic.List<string>();
                foreach (string e in (getList() ?? "").Split(','))
                {
                    string n = e.Trim();
                    if (n.Length == 0) continue;
                    // turning it off drops every entry that matches this craft's name
                    if (!on && name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    list.Add(n);
                }
                if (on && !IsStealth(ac)) list.Add(name);
                setList(string.Join(",", list));
            },
            Notes = ac =>
            {
                if (ac == null) return "";
                var n = new System.Collections.Generic.List<string>();
                bool stealth = IsStealth(ac);
                bool me = ReferenceEquals(ac, PlayerAircraft?.Invoke());
                try { if (ac.Controls != null && ac.Controls.LandingGearDown) n.Add($"Gear down x{(stealth ? StealthGearMult : GearMult):0.#}"); } catch { }
                if (stealth && me && Stealth.BaysOpen) n.Add($"Weapon bays open x{BayOpenMult:0}");
                if (stealth && me && Jamming.PlayerJamming) n.Add("ECM on: jamming gives you away, stealth shaping doesn't count");
                return string.Join("\n", n);
            },
        };

        private static float Lookup(float[] table, float az)
        {
            az = Mathf.Clamp(az, 0f, 180f);
            int i = Mathf.Min((int)(az / 15f), Az.Length - 2);
            return Mathf.Lerp(table[i], table[i + 1], (az - Az[i]) / 15f);
        }

        /// <summary>Radar signature (game units) of a target as seen from viewerWorld.</summary>
        public static float Signature(Target t, Vector3 viewerWorld)
        {
            if (t == null) return 0f;
            AircraftScript ac = Enabled ? AircraftOf(t) : null;
            if (ac == null)
            {
                try { return t.GetSignature(SignatureType.Radar); } catch { return 0f; }
            }
            return RawSignature(ac) * AspectMultiplier(ac, viewerWorld);
        }

        /// <summary>The game's own (all-aspect) value, before the stealth scaling.</summary>
        public static float RawSignature(AircraftScript ac)
        {
            try { return ac.RadarSignature; } catch { return 0f; }
        }

        /// <summary>Square metres, taking the reference (fighter-sized) signature as 5 m².</summary>
        public static float ToM2(float sig) => sig / Reference * ReferenceM2;

        public static string FormatM2(float m2) => m2 >= 10f ? $"{m2:0}" : m2 >= 0.1f ? $"{m2:0.0}" : m2 >= 0.01f ? $"{m2:0.00}" : $"{m2:0.000}";

        /// <summary>Radar-equation range factor (RCS / reference)^¼, capped so a big target never beats the radar's own limit.</summary>
        public static float RangeFactor(Target t, Vector3 viewer)
        {
            float rel = Signature(t, viewer) / Reference;
            return Mathf.Clamp(Mathf.Pow(Mathf.Max(rel, 1e-6f), 0.25f), 0.15f, 1f);
        }

        /// <summary>Would a ground radar at radarPos with this maximum range see the aircraft (range vs RCS, Doppler notch)?</summary>
        public static bool GroundRadarSees(Target t, AircraftScript ac, Vector3 radarPos, float maxRange)
        {
            Vector3 d = t.Position - radarPos;
            float dist = d.magnitude;
            if (dist < VisualRange) return true;      // the crew sees it with their own eyes
            if (maxRange > 0f && dist > maxRange * RangeFactor(t, radarPos)) return false;
            // jamming: bearing only until the radar burns through
            if (maxRange > 0f && Jamming.Hides(t, radarPos, maxRange * RangeFactor(t, radarPos), true)) return false;
            if (GroundNotch)
            {
                // low and beam-on: the target's Doppler shift matches the ground clutter around it
                float radial = Vector3.Dot(t.Velocity, d / dist);
                float agl = 9999f;
                try { agl = ac.AltitudeAgl; } catch { }
                if (agl < 1000f && Mathf.Abs(radial) < NotchSpeed && t.Velocity.magnitude > NotchSpeed * 1.5f) return false;
            }
            return true;
        }

        /// <summary>The target's aspect as the radar at viewer sees it: HOT (nose-on) / FLANK / BEAM / DRAG (tail-on).</summary>
        public static string AspectWord(Target t, Vector3 viewer)
        {
            Vector3 v = t.Velocity;
            if (v.sqrMagnitude < 100f) return "";
            float a = Vector3.Angle(v, viewer - t.Position); // 0 = flying straight at you
            return a < 30f ? "HOT" : a < 70f ? "FLANK" : a < 110f ? "BEAM" : "DRAG";
        }

        // ================================================================== patches
        private static readonly Func<MissileSeeker, MissileScript> GetMissile =
            AccessTools.MethodDelegate<Func<MissileSeeker, MissileScript>>(AccessTools.PropertyGetter(typeof(MissileSeeker), "Missile"));

        private static bool IsPlayerMissile(MissileScript m)
        {
            AircraftScript me = PlayerAircraft?.Invoke();
            return m != null && me != null && m.PartScript?.Aircraft == me;
        }

        /// <summary>The game's lock rate is signature / distance: use the RCS the seeker actually sees.</summary>
        internal static float ScaleAcquisition(MissileSeeker seeker, TrackedTarget tt, float rate)
        {
            if (!Enabled || !(seeker is RadarSeeker) || tt?.Target == null) return rate;
            AircraftScript ac = AircraftOf(tt.Target);
            MissileScript m = GetMissile(seeker);
            if (ac == null || m == null) return rate;
            float game = tt.Target.GetSignature(SignatureType.Radar);
            if (game <= 0f) return rate;
            rate = Mathf.Clamp(rate * Signature(tt.Target, m.transform.position) / game, 0f, 2f);
            // a jammer beyond burn-through: the seeker only gets angle, the lock builds slowly
            if (m.MaxRange > 0f && Jamming.Hides(tt.Target, m.transform.position, m.MaxRange * RangeFactor(tt.Target, m.transform.position), false))
                rate *= 0.3f;
            return rate;
        }

        /// <summary>Radar missiles (other than the player's, which follow the player's radar) can't lock beyond
        /// their maximum range scaled by the target's RCS from where they are.</summary>
        [HarmonyPatch(typeof(MissileSeeker), "CanAcquireTarget")]
        internal static class LockRangePatch
        {
            private static void Postfix(MissileSeeker __instance, TrackedTarget trackedTarget, ref bool __result)
            {
                if (!__result || !Enabled || !(__instance is RadarSeeker) || trackedTarget?.Target == null) return;
                try
                {
                    MissileScript m = GetMissile(__instance);
                    if (m == null || IsPlayerMissile(m) || AircraftOf(trackedTarget.Target) == null) return;
                    float maxRange = m.MaxRange;
                    float reach = maxRange * RangeFactor(trackedTarget.Target, m.transform.position);
                    if (maxRange > 0f && trackedTarget.Distance > reach) __result = false;
                    // the player's ECM: no lock until the seeker burns through
                    else if (maxRange > 0f && Jamming.Hides(trackedTarget.Target, m.transform.position, reach, false)) __result = false;
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("rcs lock range", ex); }
            }
        }
    }
}
