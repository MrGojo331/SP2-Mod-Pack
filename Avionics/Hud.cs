using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight.Combat;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// F-16 style HUD (fixed to the aircraft, conformal with the outside world) plus a
    /// JHMCS-style helmet display (fixed to the view) built from the game's live telemetry.
    /// </summary>
    internal class Hud
    {
        public struct ThreatCue
        {
            public Vector3 Position;
            public bool Missile;
        }

        /// <summary>Active GPS steerpoint (set by the plugin each frame).</summary>
        public struct SteerInfo
        {
            public bool Valid;
            public Vector3 World;   // floating-origin position
            public string Label;    // e.g. "STPT 2 HOME"
            public float Range;     // m, horizontal
            public float Ete;       // s, -1 if not closing
        }

        // settings (set by the plugin from config)
        public bool Metric;
        public bool HmdEnabled = true;
        /// <summary>Full head-fixed helmet HUD in the cockpit (F-35 HMDS / JHMCS style), not just target boxes.</summary>
        public bool HelmetHud = true;
        /// <summary>Hide the helmet HUD while you look through the jet's own HUD (it already shows the same data).</summary>
        public bool HelmetBlankInHud = true;
        public float GunMuzzleVelocity = 1000f;
        public string RadarText = "";
        /// <summary>Launch zone of the selected missile against the current target (set by the plugin each frame).</summary>
        public DlzInfo Dlz;
        public SteerInfo Steer;
        /// <summary>The player's ECM is jamming (shown as "ECM" in the HUD, helmet and outside data block).</summary>
        public bool Ecm;
        public bool UsePhysicalGlass = true;
        /// <summary>The craft's own label HUD is kept on the glass: don't draw the mod's HUD over it (helmet still works).</summary>
        public bool SuppressGlassHud;
        public float GlassTint = 0.10f;
        public string GlassPartName { get => _glass.NameFilter; set { if (_glass.NameFilter != value) { _glass.NameFilter = value; _glass.Reset(); } } }

        private readonly HudGlass _glass = new HudGlass();
        private Func<Target, bool> _known = _ => true, _isStt = _ => false;
        private static List<Vector2> _clip;   // physical glass outline (GUI coords) while drawing the HUD, else null
        private static float _fs = 1f;        // text / symbol scale for the current HUD size
        private static int F(int size) => Mathf.Max(8, Mathf.RoundToInt(size * _fs));
        private static float S(float px) => px * _fs;

        private static readonly Color HudGreen = new Color(0.35f, 1f, 0.45f, 0.95f);
        private static readonly Color HudDim = new Color(0.35f, 1f, 0.45f, 0.55f);
        private static readonly Color Warn = new Color(1f, 0.3f, 0.25f, 1f);

        private AircraftScript _last;
        private float _maxG, _gSmooth = 1f;

        // ------------------------------------------------------------------ telemetry
        private struct Telemetry
        {
            public Vector3 Fwd, Up, Right, Pos, Vel, Air;
            public float HeadingDeg, PitchDeg, RollDeg, Ias, Tas, Mach, Aoa, G, Alt, Agl, Vs, Fuel, Throttle;
            public bool GearDown;
        }

        private Telemetry Sample(AircraftScript ac)
        {
            Transform ck = ac.MainCockpit.transform;
            Telemetry t = new Telemetry
            {
                Fwd = ck.forward,
                Up = ck.up,
                Right = ck.right,
                Pos = ck.position,
                Vel = ac.Velocity,
            };
            t.Air = ac.Velocity - ac.WindVelocity;
            t.HeadingDeg = Mathf.Repeat(Mathf.Atan2(t.Fwd.x, t.Fwd.z) * Mathf.Rad2Deg, 360f);
            t.PitchDeg = Mathf.Asin(Mathf.Clamp(t.Fwd.y, -1f, 1f)) * Mathf.Rad2Deg;
            t.RollDeg = Mathf.Atan2(-t.Right.y, t.Up.y) * Mathf.Rad2Deg;
            t.Ias = ac.GetSpeed(AircraftScript.SpeedType.IAS);
            t.Tas = ac.GetSpeed(AircraftScript.SpeedType.TAS);
            float sos = ac.AtmosphereSample.SpeedOfSound;
            t.Mach = sos > 1f ? t.Tas / sos : 0f;
            Vector3 body = ck.InverseTransformDirection(t.Air);
            t.Aoa = body.z > 1f ? -Mathf.Atan2(body.y, body.z) * Mathf.Rad2Deg : 0f;
            float g = Vector3.Dot(ac.Acceleration - Physics.gravity, t.Up) / 9.81f;
            if (float.IsNaN(g) || float.IsInfinity(g)) g = 1f;
            _gSmooth = Mathf.Lerp(_gSmooth, g, 0.25f);
            t.G = _gSmooth;
            if (t.G > _maxG && t.Ias > 20f) _maxG = t.G;
            t.Alt = ac.Altitude;
            t.Agl = ac.AltitudeAgl;
            t.Vs = t.Vel.y;
            t.Fuel = ac.InstrumentData.Fuel;
            t.Throttle = ac.Controls != null ? ac.Controls.Throttle : 0f;
            t.GearDown = ac.Controls != null && ac.Controls.LandingGearDown;
            return t;
        }

        // ------------------------------------------------------------------ units
        private float Spd(float ms) => Metric ? ms * 3.6f : ms * 1.943844f;
        private float AltU(float m) => Metric ? m : m * 3.28084f;
        private float VsU(float ms) => Metric ? ms : ms * 196.8504f;
        private float RngU(float m) => Metric ? m / 1000f : m / 1852f;
        private string SpdUnit => Metric ? "KMH" : "KT";
        private string AltUnit => Metric ? "M" : "FT";
        private string RngUnit => Metric ? "KM" : "NM";

        /// <summary>True when the camera sits in the pilot's seat (cockpit view).</summary>
        public static bool IsInCockpit(Camera cam, AircraftScript ac)
        {
            if (cam == null || ac?.MainCockpit == null) return false;
            // The game's own view mode decides: the pilot's eye can sit metres away from the cockpit part's origin
            // on big jets, so a distance test alone hides the MFD pages there.
            object ctl = null;
            try { ctl = Assets.Scripts.Flight.Cameras.CameraManagerScript.Instance?.Controller; } catch { }
            if (ctl is Assets.Scripts.Flight.Cameras.CockpitCameraController) return true;
            // Cockpit-Empty + seat crafts fly from the pilot avatar's eyes (FirstPersonCharacterCameraController), and
            // camera parts set to first person use FirstPersonCameraController: both are cockpit views when the eye is
            // in the cockpit area (not a first-person camera part out on a wing or the tail).
            // Crafts that seat the pilot away from the main cockpit part (a flight computer in the nose): in the
            // cockpit means the eye is at one of the seats, not out at a targeting-pod camera.
            if (CockpitRef.FromSeat(ac))
                return (!(ctl is Assets.Scripts.Flight.Cameras.CameraController c2) || c2.IsFirstPerson) && CockpitRef.NearPilot(ac, cam.transform.position, 1.5f);
            if (ctl is Assets.Scripts.Flight.Cameras.CameraController cc)
                return cc.IsFirstPerson && Vector3.Distance(cam.transform.position, ac.MainCockpit.transform.position) < 10f;
            return Vector3.Distance(cam.transform.position, ac.MainCockpit.transform.position) < 4f;
        }

        // ------------------------------------------------------------------ entry point
        /// <param name="known">Is this aircraft known to the pilot (radar track or within visual range)? Unknown ones aren't drawn.</param>
        /// <param name="isStt">Is the radar locked (STT) on this target?</param>
        public void Render(AircraftScript ac, Camera cam, IReadOnlyList<Target> targets, Func<Target, Color> colorOf, List<ThreatCue> threats,
            Func<Target, bool> known = null, Func<Target, bool> isStt = null)
        {
            _known = known ?? (_ => true);
            _isStt = isStt ?? (_ => false);
            if (cam == null || ac?.MainCockpit == null) return;
            if (ac != _last) { _last = ac; _maxG = 1f; _gSmooth = 1f; }
            Telemetry t = Sample(ac);
            TargetingSystem ts = ac.TargetingSystem;
            Target current = ts?.CurrentTarget;
            if (current != null && (current.IsDead || !_known(current))) current = null;

            bool inCockpit = IsInCockpit(cam, ac);
            float ppd = PixelsPerDegree(cam);
            Vector2? bore = Project(cam, cam.transform.position + t.Fwd * 3000f);
            bool hudVisible = false;

            if (inCockpit && !SuppressGlassHud && bore.HasValue && Vector3.Angle(cam.transform.forward, t.Fwd) < 50f)
            {
                Rect screen = new Rect(0, 0, Screen.width, Screen.height);
                List<Vector2> poly = UsePhysicalGlass ? _glass.ScreenPolygon(ac, cam) : null;
                Rect? glass;
                glass = null;
                if (poly != null)
                {
                    // the plane's own HUD combiner glass: tint it and lay the symbology out inside it
                    glass = InnerRect(poly);
                    // A combiner too small or too thin to hold a readable HUD (the Super Wasp's is a ~4 cm strip):
                    // use the standard-size virtual HUD instead of cramming the symbology into it.
                    float hDeg = glass.Value.height / Mathf.Max(ppd, 0.01f), wDeg = glass.Value.width / Mathf.Max(ppd, 0.01f);
                    if (hDeg < 11f || wDeg < 14f || wDeg > hDeg * 2.6f)
                    {
                        if (_glassTooSmallFor != ac)
                        {
                            _glassTooSmallFor = ac;
                            AvionicsPlugin.Log?.LogInfo($"HUD glass: the combiner is only {wDeg:0} x {hDeg:0} deg from the pilot's eye; drawing the standard-size HUD instead.");
                        }
                        poly = null;
                        glass = null;
                    }
                }
                if (poly == null)
                {
                    // no glass part: a virtual ~28 x 24 deg HUD, centred 3 deg below the boresight (like the F-16).
                    // Corners are projected in the aircraft's frame so the glass stays fixed to the jet.
                    glass = GlassRect(cam, t, 14f, 12f, 3f);
                }
                if (glass.HasValue && glass.Value.width > 20f && glass.Value.height > 20f)
                {
                    hudVisible = glass.Value.Overlaps(screen);
                    if (hudVisible)
                    {
                        float layout = Mathf.Min(glass.Value.width / 28f, glass.Value.height / 24f); // layout px per "HUD degree"
                        _fs = Mathf.Clamp(layout / 15f, 0.65f, 1.4f);
                        if (poly != null) _glass.Fill(poly, new Color(0.25f, 1f, 0.35f, GlassTint));
                        _clip = poly;
                        try { DrawHud(ac, cam, t, ts, current, glass.Value, bore.Value, layout); }
                        finally { _clip = null; _fs = 1f; }
                    }
                }
            }

            if (HmdEnabled && HelmetHud && inCockpit)
            {
                float lookOff = Vector3.Angle(cam.transform.forward, t.Fwd);
                if (!HelmetBlankInHud || !hudVisible || lookOff > 20f)
                {
                    float oldFs = _fs;
                    _fs = Mathf.Clamp(Screen.height / 1080f, 0.7f, 1.6f);
                    try { DrawHelmet(cam, t, ts, current, ac, hudVisible, lookOff); }
                    finally { _fs = oldFs; }
                }
            }
            if (HmdEnabled) DrawHmd(cam, t, targets, colorOf, current, threats, inCockpit, hudVisible, ac);
        }

        // ================================================================== HUD
        private void DrawHud(AircraftScript ac, Camera cam, Telemetry t, TargetingSystem ts, Target current, Rect glass, Vector2 bore, float ppd)
        {
            Vector3 camPos = cam.transform.position;

            // --- pitch ladder, centred on the flight-path azimuth and conformal with the world
            Vector3 airDir = t.Air.sqrMagnitude > 4f ? t.Air.normalized : t.Fwd;
            float hv = Mathf.Atan2(airDir.x, airDir.z);
            Vector3 rightH = new Vector3(Mathf.Cos(hv), 0f, -Mathf.Sin(hv));
            float rung = 4.2f * ppd, gap = 1.4f * ppd;
            for (int p = -85; p <= 85; p += 5)
            {
                float pr = p * Mathf.Deg2Rad;
                Vector3 dir = new Vector3(Mathf.Sin(hv) * Mathf.Cos(pr), Mathf.Sin(pr), Mathf.Cos(hv) * Mathf.Cos(pr));
                Vector2? c = Project(cam, camPos + dir * 5000f);
                Vector2? rr = Project(cam, camPos + (dir + rightH * 0.02f) * 5000f);
                if (!c.HasValue || !rr.HasValue) continue;
                Vector2 u = (rr.Value - c.Value).normalized;
                Vector2 n = new Vector2(-u.y, u.x); // screen "down" relative to the rung
                if (!InGlass(glass, c.Value) && p != 0) continue;
                if (p == 0)
                {
                    ClippedLine(c.Value - u * rung * 3f, c.Value - u * gap, glass, HudGreen, 1.5f);
                    ClippedLine(c.Value + u * gap, c.Value + u * rung * 3f, glass, HudGreen, 1.5f);
                    continue;
                }
                float tick = 0.6f * ppd * (p > 0 ? 1f : -1f);
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector2 a = c.Value + u * gap * side, b = c.Value + u * rung * side;
                    if (p > 0) ClippedLine(a, b, glass, HudGreen, 1.5f);
                    else Dashed(a, b, glass, HudGreen, 3);
                    ClippedLine(b, b + n * tick, glass, HudGreen, 1.5f);
                    Vector2 lbl = b + u * side * 0.9f * ppd;
                    if (InGlass(glass, lbl)) Draw.Text(lbl, Mathf.Abs(p).ToString(), HudGreen, F(11));
                }
            }

            // --- waterline / boresight "W"
            if (InGlass(glass, bore))
            {
                Vector2[] w = { new Vector2(-14, 0), new Vector2(-7, 0), new Vector2(-3.5f, 6), new Vector2(0, 0), new Vector2(3.5f, 6), new Vector2(7, 0), new Vector2(14, 0) };
                for (int i = 0; i < w.Length - 1; i++) Draw.Line(bore + w[i] * _fs, bore + w[i + 1] * _fs, HudGreen, 1.5f);
            }

            // --- flight path marker
            Vector2? fpm = Project(cam, camPos + airDir * 3000f);
            if (fpm.HasValue)
            {
                Vector2 f = ClampToRect(fpm.Value, glass, 10f);
                Color fc = f == fpm.Value ? HudGreen : HudDim; // dimmed when caged at the edge
                Draw.Circle(f, S(6f), fc, 1.5f, 16);
                Draw.Line(f + new Vector2(-S(6), 0), f + new Vector2(-S(15), 0), fc, 1.5f);
                Draw.Line(f + new Vector2(S(6), 0), f + new Vector2(S(15), 0), fc, 1.5f);
                Draw.Line(f + new Vector2(0, -S(6)), f + new Vector2(0, -S(12)), fc, 1.5f);
            }

            // --- heading tape (top of glass)
            HeadingTape(new Vector2(glass.center.x, glass.y + 0.9f * ppd), t.HeadingDeg, 9f * ppd);

            // --- speed tape (left) and altitude tape (right)
            float tapeH = 9f * ppd;
            float spd = Spd(t.Ias);
            float alt = AltU(t.Alt);
            Vector2 spdC = new Vector2(glass.x + 2.2f * ppd, glass.center.y - 1f * ppd);
            Vector2 altC = new Vector2(glass.xMax - 2.2f * ppd, glass.center.y - 1f * ppd);
            Tape(spdC, spd, Metric ? 20f : 10f, Metric ? 100f : 50f, tapeH, Metric ? 0.6f : 1.6f, leftSide: true);
            Tape(altC, alt, Metric ? 50f : 100f, Metric ? 250f : 500f, tapeH, Metric ? 0.22f : 0.07f, leftSide: false);
            ValueBox(spdC, $"{spd:0}", true);
            ValueBox(altC, alt >= 1000f ? $"{Mathf.Floor(alt / 1000f):0},{Mathf.Repeat(Mathf.Round(alt), 1000f):000}" : $"{alt:0}", false);

            // --- launch zone scale, just inside the altitude tape
            if (Dlz.Valid && current != null) DlzScale(new Vector2(altC.x - 4.2f * ppd, altC.y), tapeH * 0.8f, current, t);

            // --- left data block: Mach, G, AoA, max G
            float lx = glass.x + 0.4f * ppd, y0 = spdC.y + tapeH / 2f + 0.8f * ppd, lh = S(16f);
            Draw.TextLeft(new Rect(lx, y0, S(140), lh), $"M {t.Mach:0.00}", HudGreen, F(12));
            Draw.TextLeft(new Rect(lx, y0 + lh, S(140), lh), $"G {t.G:0.0}", t.G > 8.5f ? Warn : HudGreen, F(12));
            Draw.TextLeft(new Rect(lx, y0 + 2 * lh, S(140), lh), $"\u03B1 {t.Aoa:0.0}", t.Aoa > 25f ? Warn : HudGreen, F(12));
            Draw.TextLeft(new Rect(lx, y0 + 3 * lh, S(140), lh), $"{_maxG:0.0}", HudDim, F(11));
            if (Ecm) Draw.TextLeft(new Rect(lx, y0 + 4 * lh, S(140), lh), "ECM", HudGreen, F(12));

            // --- right data block: VS, radar altimeter
            float rx = glass.xMax - 0.4f * ppd - S(140f);
            Draw.TextRight(new Rect(rx, y0, S(140), lh), $"VS {VsU(t.Vs):+0;-0}", HudGreen, F(12));
            float aglLimit = Metric ? 500f : 1500f;
            if (AltU(t.Agl) < aglLimit)
                Draw.TextRight(new Rect(rx, y0 + lh, S(140), lh), $"R {AltU(t.Agl):0}", HudGreen, F(12));

            // --- GPS steerpoint: diamond over its position and range / time to go under the right data block
            if (Steer.Valid)
            {
                Draw.TextRight(new Rect(rx - S(80), y0 + 2 * lh, S(220), lh), Steer.Label, HudGreen, F(11));
                Draw.TextRight(new Rect(rx - S(80), y0 + 3 * lh, S(220), lh), $"{RngU(Steer.Range):0.0} {RngUnit}  {Navigation.Clock(Steer.Ete)}", HudGreen, F(11));
                Vector2? sp = Project(cam, Steer.World);
                if (sp.HasValue && InGlass(glass, sp.Value)) Draw.Diamond(sp.Value, S(7f), HudGreen, 1.5f);
            }

            // --- bank scale (bottom)
            BankScale(new Vector2(glass.center.x, glass.yMax - 2.2f * ppd), 3.5f * ppd, t.RollDeg);

            // --- bottom left: master mode / weapon / countermeasures
            float by = glass.yMax - 3.2f * ppd;
            string mode = ts == null ? "NAV" : ModeName(ts.Mode);
            if (RadarText.Length > 0 && ts != null && ts.Mode == TargetingSystem.TargetingSystemMode.AirToAir) mode += "  " + RadarText;
            string weapon = "";
            if (ts != null)
            {
                if (ts.SelectedWeaponSystem != null) weapon = $"{Short(ts.SelectedWeaponSystem.WeaponPartName)} {ts.SelectedWeaponSystem.Ammo}";
                if (ts.GunsActive && ts.GunsWeaponSystem != null)
                    weapon += (weapon.Length > 0 ? "  " : "") + (ts.GunsWeaponSystem.Ammo >= 100000 ? "GUN" : $"GUN {ts.GunsWeaponSystem.Ammo}");
            }
            Draw.TextLeft(new Rect(lx, by, S(200), lh), mode, HudGreen, F(12));
            if (weapon.Length > 0) Draw.TextLeft(new Rect(lx, by + lh, S(220), lh), weapon, HudGreen, F(12));
            if (ts != null) Draw.TextLeft(new Rect(lx, by + 2 * lh, S(200), lh), $"CM {ts.CountermeasureAmmo}", HudDim, F(11));

            // --- bottom right: target range/closure, fuel, throttle
            Vector3 me = t.Pos;
            if (current != null)
            {
                float d = Vector3.Distance(me, current.Position);
                float vc = Vector3.Dot(current.Velocity - t.Vel, (me - current.Position).normalized);
                Draw.TextRight(new Rect(rx, by, S(140), lh), $"{RngU(d):0.0} {RngUnit}", HudGreen, F(12));
                Draw.TextRight(new Rect(rx, by + lh, S(140), lh), $"Vc {Spd(vc):0}", HudGreen, F(12));
            }
            string thr = t.Throttle > 0.95f ? "AB" : $"{t.Throttle * 100f:0}%";
            Draw.TextRight(new Rect(rx, by + 2 * lh, S(140), lh), $"THR {thr}  FUEL {t.Fuel * 100f:0}%", t.Fuel < 0.15f ? Warn : HudDim, F(11));

            // --- cautions
            float now = Time.time;
            bool blink = Mathf.Repeat(now, 0.6f) < 0.35f;
            if (t.GearDown) Draw.Text(new Vector2(glass.center.x, glass.yMax - 5f * ppd), "GEAR", HudGreen, F(12));
            float timeToImpact = t.Vs < -1f ? t.Agl / -t.Vs : 999f;
            if (!t.GearDown && t.Agl < 600f && timeToImpact < 5f && blink)
                Draw.Text(new Vector2(glass.center.x, glass.center.y + 2f * ppd), "PULL UP", Warn, F(20));
            if (t.Fuel < 0.1f && blink) Draw.Text(new Vector2(glass.center.x, glass.y + 3f * ppd), "BINGO FUEL", Warn, F(13));

            // --- target designator box, lock ring and gun pipper
            if (current != null) TargetSymbology(cam, t, ts, current, glass, bore, ppd);
            else if (ts != null && ts.GunsActive && InGlass(glass, bore))
                Draw.Circle(bore + new Vector2(0, 2f * ppd), 0.5f * ppd, HudGreen, 1.5f, 24); // fixed gun cross, no target
        }

        /// <summary>
        /// F-16 style DLZ: a vertical scale (0 at the bottom) with Rmin, Rne (bracket) and Rmax ticks,
        /// and a caret at the current range labelled with closure.
        /// </summary>
        private void DlzScale(Vector2 c, float h, Target current, Telemetry t)
        {
            DlzInfo d = Dlz;
            float top = Mathf.Max(d.Rmax * 1.25f, 1000f);
            float x = c.x, y0 = c.y + h / 2f; // bottom = 0 range
            float Y(float r) => y0 - Mathf.Clamp01(r / top) * h;
            float tick = S(6f);
            Draw.Line(new Vector2(x, Y(d.Rmin)), new Vector2(x, Y(d.Rmax)), HudGreen, 1.5f);
            Draw.Line(new Vector2(x, Y(d.Rmax)), new Vector2(x + tick, Y(d.Rmax)), HudGreen, 1.5f);      // Rmax
            Draw.Line(new Vector2(x, Y(d.Rmin)), new Vector2(x + tick, Y(d.Rmin)), HudGreen, 1.5f);      // Rmin
            // Rne bracket
            Draw.Line(new Vector2(x + tick, Y(d.Rne)), new Vector2(x + tick, Y(d.Rmin)), HudGreen, 2.5f);
            Draw.Line(new Vector2(x, Y(d.Rne)), new Vector2(x + tick, Y(d.Rne)), HudGreen, 1.5f);
            Draw.Text(new Vector2(x + tick, Y(d.Rmax) - S(8f)), d.SeekerLimited ? "LCK" : "", HudDim, F(9));
            // target caret
            float ry = Y(d.Range);
            Vector2 tip = new Vector2(x - S(2f), ry);
            Draw.Line(tip, tip + new Vector2(-S(7f), -S(4f)), HudGreen, 1.5f);
            Draw.Line(tip, tip + new Vector2(-S(7f), S(4f)), HudGreen, 1.5f);
            float vc = Vector3.Dot(current.Velocity - t.Vel, (t.Pos - current.Position).normalized);
            Draw.TextRight(new Rect(tip.x - S(68f), ry - S(8f), S(58f), S(16f)), $"{Spd(vc):0}", HudGreen, F(10));
            if (d.Tof > 0f) Draw.TextRight(new Rect(tip.x - S(68f), ry + S(6f), S(58f), S(16f)), $"{d.Tof:0}s", HudDim, F(10));
        }

        private void TargetSymbology(Camera cam, Telemetry t, TargetingSystem ts, Target current, Rect glass, Vector2 bore, float ppd)
        {
            Vector2? tp = Project(cam, current.Position);
            TrackedTarget tt = ts.CurrentTrackedTarget;
            bool locked = tt != null && tt.IsLocked;
            float lockPct = tt != null ? Mathf.Clamp01(tt.LockPercentage) : 0f;

            if (tp.HasValue && InGlass(glass, tp.Value))
            {
                Vector2 p = tp.Value;
                Draw.Square(p, S(9f), HudGreen, 1.8f); // TD box
                if (ts.SelectedWeaponSystem is MissileWeaponSystem)
                {
                    // missile seeker circle: closes to a full ring as the lock builds
                    Arc(p, S(16f), -90f, -90f + 360f * lockPct, locked ? HudGreen : HudDim, 2f);
                    bool inZone = !Dlz.Valid || Dlz.InRange;
                    float flash = Dlz.NoEscape ? 0.25f : 0.5f; // faster flash inside the no-escape zone
                    if (locked && inZone && Mathf.Repeat(Time.time, flash) < flash * 0.6f)
                        Draw.Text(new Vector2(glass.center.x, glass.center.y + 4.5f * ppd), "SHOOT", HudGreen, F(16));
                    else if (!locked && lockPct > 0f)
                        Draw.Text(p + new Vector2(0, -24), "LOCKING", HudDim, F(10));
                }
            }
            else
            {
                // target locator line from the boresight towards the target, with angle off nose
                Vector3 toT = (current.Position - t.Pos).normalized;
                float off = Vector3.Angle(t.Fwd, toT);
                Vector3 local = cam.transform.InverseTransformDirection(toT);
                Vector2 dir2 = new Vector2(local.x, -local.y).normalized;
                Vector2 end = bore + dir2 * 4f * ppd;
                Draw.Line(bore, end, HudGreen, 1.5f);
                Draw.Text(end + dir2 * 14f, $"{off:0}", HudGreen, F(11));
            }

            // gun lead-computing pipper
            if (ts.GunsActive || ts.SelectedWeaponSystem is GunWeaponSystem)
            {
                float d = Vector3.Distance(t.Pos, current.Position);
                float tof = d / Mathf.Max(100f, GunMuzzleVelocity);
                Vector3 lead = current.Position + (current.Velocity - t.Vel) * tof - Physics.gravity * 0.5f * tof * tof;
                Vector2? lp = Project(cam, lead);
                if (lp.HasValue && InGlass(glass, lp.Value))
                {
                    float rad = 0.75f * ppd;
                    Draw.Circle(lp.Value, rad, HudGreen, 1.5f, 28);
                    Draw.Rect(new Rect(lp.Value.x - 1.5f, lp.Value.y - 1.5f, 3f, 3f), HudGreen);
                    // range arc inside the pipper: full ring = 1.5 km
                    Arc(lp.Value, rad - 3f, -90f, -90f + 360f * Mathf.Clamp01(d / 1500f), HudGreen, 2f);
                    if (d < 1200f && Mathf.Repeat(Time.time, 0.5f) < 0.3f)
                        Draw.Text(new Vector2(glass.center.x, glass.center.y + 4.5f * ppd), "IN RNG", HudGreen, F(14));
                }
            }
        }

        // ================================================================== HMD
        private void DrawHmd(Camera cam, Telemetry t, IReadOnlyList<Target> targets, Func<Target, Color> colorOf,
            Target current, List<ThreatCue> threats, bool inCockpit, bool hudVisible, AircraftScript ac)
        {
            Rect screen = new Rect(0, 0, Screen.width, Screen.height);

            // boxes on aircraft in view
            if (targets != null)
            {
                foreach (Target tg in targets)
                {
                    if (tg == null || tg == ac.Target || tg.IsDead || !tg.Visible || !_known(tg)) continue;
                    if ((tg.TargetType & TargetType.Air) == 0) continue;
                    float d = Vector3.Distance(t.Pos, tg.Position);
                    if (d > 40000f || d < 30f) continue;
                    Vector2? p = Project(cam, tg.Position);
                    if (!p.HasValue || !screen.Contains(p.Value)) continue;
                    Color c = colorOf(tg);
                    c.a = 0.85f;
                    float s = Mathf.Lerp(12f, 7f, d / 40000f);
                    Brackets(p.Value, s, c);
                    if (tg != current) Draw.Text(p.Value + new Vector2(0, s + 9f), $"{RngU(d):0.0}", c, 10);
                }
            }

            // current target always gets a helmet TD box with range, even off the HUD
            if (current != null && !hudVisible)
            {
                Vector2? p = Project(cam, current.Position);
                if (p.HasValue && screen.Contains(p.Value))
                {
                    Draw.Square(p.Value, 10f, HudGreen, 1.8f);
                    Draw.Text(p.Value + new Vector2(0, -20f), $"{RngU(Vector3.Distance(t.Pos, current.Position)):0.0} {RngUnit}", HudGreen, 11);
                }
                else EdgeArrow(cam, current.Position, HudGreen, "TGT");
            }

            // inbound missiles / threats: box if visible, edge arrow if not
            if (threats != null)
            {
                foreach (ThreatCue th in threats)
                {
                    Vector2? p = Project(cam, th.Position);
                    bool blink = Mathf.Repeat(Time.time, 0.4f) < 0.25f;
                    if (p.HasValue && screen.Contains(p.Value))
                    {
                        if (th.Missile)
                        {
                            Draw.Circle(p.Value, 14f, Warn, 2f, 20);
                            if (blink) Draw.Text(p.Value + new Vector2(0, -24f), "MSL", Warn, 12);
                        }
                        else Draw.Diamond(p.Value, 12f, Warn, 1.5f);
                    }
                    else if (th.Missile || blink) EdgeArrow(cam, th.Position, Warn, th.Missile ? "MSL" : "THR");
                }
            }

            // data block for outside views (in the cockpit the full helmet HUD shows this)
            if (!hudVisible && !(inCockpit && HelmetHud))
            {
                float cx = Screen.width / 2f, y = Screen.height - 150f;
                string line1 = $"{Spd(t.Ias):0} {SpdUnit}    {AltU(t.Alt):0} {AltUnit}    HDG {t.HeadingDeg:000}";
                string line2 = $"M {t.Mach:0.00}   G {t.G:0.0}   \u03B1 {t.Aoa:0}   VS {VsU(t.Vs):+0;-0}";
                Draw.Text(new Vector2(cx, y), line1, HudGreen, 14);
                Draw.Text(new Vector2(cx, y + 18f), line2 + (Ecm ? "   ECM" : ""), HudGreen, 12);
                if (Steer.Valid)
                    Draw.Text(new Vector2(cx, y + 34f), $"{Steer.Label}   {RngU(Steer.Range):0.0} {RngUnit}   {Navigation.Clock(Steer.Ete)}", HudDim, 12);
            }
        }

        // ================================================================== helmet HUD
        /// <summary>
        /// Head-fixed helmet symbology, drawn wherever you look in the cockpit: speed and altitude boxes, heading,
        /// G / Mach / AoA, weapon and target data, plus world-locked horizon, nose cross and flight path marker,
        /// and a small attitude cue when you look far off the nose.
        /// </summary>
        private void DrawHelmet(Camera cam, Telemetry t, TargetingSystem ts, Target current, AircraftScript ac, bool hudVisible, float lookOff)
        {
            float cx = Screen.width / 2f, cy = Screen.height / 2f;
            Vector3 camPos = cam.transform.position;
            Rect screen = new Rect(0, 0, Screen.width, Screen.height);

            // helmet line-of-sight reticle
            Draw.Circle(new Vector2(cx, cy), S(6f), HudDim, 1.2f, 16);
            for (int i = 0; i < 4; i++)
            {
                Vector2 d = i == 0 ? Vector2.up : i == 1 ? Vector2.down : i == 2 ? Vector2.left : Vector2.right;
                Draw.Line(new Vector2(cx, cy) + d * S(10f), new Vector2(cx, cy) + d * S(18f), HudDim, 1.2f);
            }

            // speed (left) and altitude (right) boxes with small data stacks
            Vector2 spdC = new Vector2(cx - S(330f), cy), altC = new Vector2(cx + S(330f), cy);
            float spd = Spd(t.Ias), alt = AltU(t.Alt), lh = S(18f);
            ValueBox(spdC, $"{spd:0}", true);
            ValueBox(altC, alt >= 1000f ? $"{Mathf.Floor(alt / 1000f):0},{Mathf.Repeat(Mathf.Round(alt), 1000f):000}" : $"{alt:0}", false);
            Draw.Text(spdC + new Vector2(0, -S(24f)), SpdUnit, HudDim, F(10));
            Draw.Text(altC + new Vector2(0, -S(24f)), AltUnit, HudDim, F(10));
            Draw.TextLeft(new Rect(spdC.x - S(32f), spdC.y + S(16f), S(120f), lh), $"M {t.Mach:0.00}", HudGreen, F(12));
            Draw.TextLeft(new Rect(spdC.x - S(32f), spdC.y + S(16f) + lh, S(120f), lh), $"G {t.G:0.0}", t.G > 8.5f ? Warn : HudGreen, F(12));
            Draw.TextLeft(new Rect(spdC.x - S(32f), spdC.y + S(16f) + 2 * lh, S(120f), lh), $"\u03B1 {t.Aoa:0.0}", t.Aoa > 25f ? Warn : HudGreen, F(12));
            if (Ecm) Draw.TextLeft(new Rect(spdC.x - S(32f), spdC.y + S(16f) + 3 * lh, S(120f), lh), "ECM", HudGreen, F(12));
            Draw.TextRight(new Rect(altC.x - S(88f), altC.y + S(16f), S(120f), lh), $"VS {VsU(t.Vs):+0;-0}", HudGreen, F(12));
            if (AltU(t.Agl) < (Metric ? 500f : 1500f))
                Draw.TextRight(new Rect(altC.x - S(88f), altC.y + S(16f) + lh, S(120f), lh), $"R {AltU(t.Agl):0}", HudGreen, F(12));
            if (Steer.Valid)
            {
                Draw.TextRight(new Rect(altC.x - S(148f), altC.y + S(16f) + 2 * lh, S(180f), lh), Steer.Label, HudGreen, F(11));
                Draw.TextRight(new Rect(altC.x - S(148f), altC.y + S(16f) + 3 * lh, S(180f), lh), $"{RngU(Steer.Range):0.0} {RngUnit}  {Navigation.Clock(Steer.Ete)}", HudGreen, F(11));
                if (!hudVisible)
                {
                    Vector2? sp = Project(cam, Steer.World);
                    if (sp.HasValue && screen.Contains(sp.Value)) Draw.Diamond(sp.Value, S(7f), HudGreen, 1.5f);
                }
            }

            // heading tape across the top
            HeadingTape(new Vector2(cx, cy - S(300f)), t.HeadingDeg, S(170f));
            Draw.Text(new Vector2(cx, cy - S(268f)), $"{t.HeadingDeg:000}", HudGreen, F(12));

            // world-locked horizon line in the direction you are looking (dashed, gap in the middle)
            Vector3 look = cam.transform.forward; look.y = 0f;
            if (look.sqrMagnitude > 0.01f)
            {
                look.Normalize();
                Vector2? hl = Project(cam, camPos + Quaternion.AngleAxis(-25f, Vector3.up) * look * 5000f);
                Vector2? hr = Project(cam, camPos + Quaternion.AngleAxis(25f, Vector3.up) * look * 5000f);
                if (hl.HasValue && hr.HasValue)
                {
                    Vector2 a = hl.Value, b = hr.Value, m = (a + b) / 2f, u = (b - a).normalized;
                    for (int k = 0; k < 2; k++)
                    {
                        Vector2 from = k == 0 ? a : m + u * S(60f), to = k == 0 ? m - u * S(60f) : b;
                        float len = (to - from).magnitude;
                        for (float q = 0f; q < len; q += S(22f))
                            Draw.Line(from + u * q, from + u * Mathf.Min(q + S(12f), len), HudDim, 1.5f);
                    }
                }
            }

            // nose (boresight) cross and flight path marker, when the jet's HUD isn't showing them
            if (!hudVisible)
            {
                Vector2? nose = Project(cam, camPos + t.Fwd * 3000f);
                if (nose.HasValue && screen.Contains(nose.Value))
                {
                    float x = S(8f);
                    Draw.Line(nose.Value + new Vector2(-x, -x), nose.Value + new Vector2(x, x), HudGreen, 1.5f);
                    Draw.Line(nose.Value + new Vector2(-x, x), nose.Value + new Vector2(x, -x), HudGreen, 1.5f);
                }
                Vector3 airDir = t.Air.sqrMagnitude > 4f ? t.Air.normalized : t.Fwd;
                Vector2? fpm = Project(cam, camPos + airDir * 3000f);
                if (fpm.HasValue && screen.Contains(fpm.Value))
                {
                    Vector2 f = fpm.Value;
                    Draw.Circle(f, S(6f), HudGreen, 1.5f, 16);
                    Draw.Line(f + new Vector2(-S(6), 0), f + new Vector2(-S(15), 0), HudGreen, 1.5f);
                    Draw.Line(f + new Vector2(S(6), 0), f + new Vector2(S(15), 0), HudGreen, 1.5f);
                    Draw.Line(f + new Vector2(0, -S(6)), f + new Vector2(0, -S(12)), HudGreen, 1.5f);
                }
            }

            // off-boresight attitude cue: a small horizon ball when looking well away from the nose
            if (lookOff > 30f)
            {
                Vector2 bc = new Vector2(cx + S(230f), cy + S(190f));
                float br = S(38f);
                Draw.Circle(bc, br, HudDim, 1.2f, 32);
                float roll = t.RollDeg * Mathf.Deg2Rad;
                // right bank (+roll) tilts the horizon's right end up; nose up (+pitch) moves it down (GUI y is down)
                Vector2 dir = new Vector2(Mathf.Cos(roll), -Mathf.Sin(roll));
                Vector2 off = new Vector2(Mathf.Sin(roll), Mathf.Cos(roll)) * Mathf.Clamp(t.PitchDeg / 90f, -1f, 1f) * br * 0.9f;
                float half = Mathf.Sqrt(Mathf.Max(0f, br * br - off.sqrMagnitude));
                Draw.Line(bc + off - dir * half, bc + off + dir * half, HudGreen, 1.5f);
                Draw.Line(bc + new Vector2(-S(14f), 0), bc + new Vector2(-S(5f), 0), HudGreen, 1.5f); // ownship wings
                Draw.Line(bc + new Vector2(S(5f), 0), bc + new Vector2(S(14f), 0), HudGreen, 1.5f);
                Draw.Text(bc + new Vector2(0, br + S(10f)), $"{t.PitchDeg:+0;-0}\u00B0", HudDim, F(10));
            }

            // bottom left: master mode, weapon, countermeasures
            float by = cy + S(250f);
            float lx = cx - S(360f), rx = cx + S(360f) - S(220f);
            string mode = ts == null ? "NAV" : ModeName(ts.Mode);
            if (RadarText.Length > 0 && ts != null && ts.Mode == TargetingSystem.TargetingSystemMode.AirToAir) mode += "  " + RadarText;
            Draw.TextLeft(new Rect(lx, by, S(220f), lh), mode, HudGreen, F(12));
            if (ts != null)
            {
                string weapon = ts.SelectedWeaponSystem != null ? $"{Short(ts.SelectedWeaponSystem.WeaponPartName)} {ts.SelectedWeaponSystem.Ammo}" : "";
                if (ts.GunsActive && ts.GunsWeaponSystem != null)
                    weapon += (weapon.Length > 0 ? "  " : "") + (ts.GunsWeaponSystem.Ammo >= 100000 ? "GUN" : $"GUN {ts.GunsWeaponSystem.Ammo}");
                Draw.TextLeft(new Rect(lx, by + lh, S(260f), lh), weapon, HudGreen, F(12));
                Draw.TextLeft(new Rect(lx, by + 2 * lh, S(220f), lh), $"CM {ts.CountermeasureAmmo}", HudDim, F(11));
            }

            // bottom right: target data, lock and shoot cues
            if (current != null)
            {
                float d = Vector3.Distance(t.Pos, current.Position);
                float vc = Vector3.Dot(current.Velocity - t.Vel, (t.Pos - current.Position).normalized);
                Draw.TextRight(new Rect(rx, by, S(220f), lh), $"TGT {RngU(d):0.0} {RngUnit}", HudGreen, F(12));
                Draw.TextRight(new Rect(rx, by + lh, S(220f), lh), $"Vc {Spd(vc):0}", HudGreen, F(12));
                TrackedTarget tt = ts?.CurrentTrackedTarget;
                bool locked = tt != null && tt.IsLocked;
                string cue = locked ? (!Dlz.Valid || Dlz.InRange ? "SHOOT" : "LOCK") : tt != null && tt.LockPercentage > 0f ? $"LOCKING {tt.LockPercentage * 100f:0}%" : "";
                if (cue == "SHOOT" && Mathf.Repeat(Time.time, Dlz.NoEscape ? 0.25f : 0.5f) > (Dlz.NoEscape ? 0.15f : 0.3f)) cue = "";
                if (cue.Length > 0) Draw.TextRight(new Rect(rx, by + 2 * lh, S(220f), lh), cue, HudGreen, F(13));
                if (locked)
                {
                    Vector2? tp = Project(cam, current.Position);
                    if (tp.HasValue && screen.Contains(tp.Value)) Draw.Circle(tp.Value, S(18f), HudGreen, 1.8f, 24);
                }
            }

            // bottom centre: throttle and fuel
            string thr = t.Throttle > 0.95f ? "AB" : $"{t.Throttle * 100f:0}%";
            Draw.Text(new Vector2(cx, by + lh * 2.5f), $"THR {thr}   FUEL {t.Fuel * 100f:0}%", t.Fuel < 0.15f ? Warn : HudDim, F(11));
            if (t.GearDown) Draw.Text(new Vector2(cx, by), "GEAR", HudGreen, F(12));
        }

        // ================================================================== drawing helpers
        /// <summary>Screen pixels per degree at the centre of the view, from the camera's real projection.</summary>
        private static float PixelsPerDegree(Camera cam)
        {
            float halfFov = Mathf.Clamp(cam.fieldOfView, 5f, 170f) * 0.5f * Mathf.Deg2Rad;
            float guiScale = cam.pixelHeight > 0 ? (float)Screen.height / cam.pixelHeight : 1f;
            return cam.pixelHeight * 0.5f / Mathf.Tan(halfFov) * Mathf.Deg2Rad * guiScale;
        }

        /// <summary>Screen rect covering a patch of sky fixed to the aircraft: +-halfW by +-halfH degrees, centred dropDeg below the nose.</summary>
        private static Rect? GlassRect(Camera cam, Telemetry t, float halfW, float halfH, float dropDeg)
        {
            Vector3 camPos = cam.transform.position;
            Quaternion drop = Quaternion.AngleAxis(dropDeg, t.Right);
            Vector3 centre = drop * t.Fwd;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                float yaw = (i & 1) == 0 ? -halfW : halfW;
                float pitch = (i & 2) == 0 ? -halfH : halfH;
                Vector3 dir = Quaternion.AngleAxis(yaw, t.Up) * (Quaternion.AngleAxis(-pitch, t.Right) * centre);
                Vector2? p = Project(cam, camPos + dir * 3000f);
                if (!p.HasValue) return null;
                minX = Mathf.Min(minX, p.Value.x); maxX = Mathf.Max(maxX, p.Value.x);
                minY = Mathf.Min(minY, p.Value.y); maxY = Mathf.Max(maxY, p.Value.y);
            }
            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }
        private static Vector2? Project(Camera cam, Vector3 world)
        {
            Vector3 p = cam.WorldToScreenPoint(world);
            if (p.z <= 0.1f) return null;
            // camera pixels -> IMGUI points (they differ if the camera renders to a scaled viewport)
            float sx = cam.pixelWidth > 0 ? (float)Screen.width / cam.pixelWidth : 1f;
            float sy = cam.pixelHeight > 0 ? (float)Screen.height / cam.pixelHeight : 1f;
            return new Vector2((p.x - cam.pixelRect.x) * sx, Screen.height - (p.y - cam.pixelRect.y) * sy);
        }

        private static Vector2 ClampToRect(Vector2 p, Rect r, float inset)
        {
            return new Vector2(Mathf.Clamp(p.x, r.x + inset, r.xMax - inset), Mathf.Clamp(p.y, r.y + inset, r.yMax - inset));
        }

        /// <summary>Inside the HUD glass (the physical glass outline when there is one).</summary>
        private static bool InGlass(Rect r, Vector2 p) => _clip != null ? HudGlass.Contains(_clip, p) : r.Contains(p);

        /// <summary>Largest centred rect (by shrinking the bounds) whose corners are all inside the glass.</summary>
        private AircraftScript _glassTooSmallFor;

        private static Rect InnerRect(List<Vector2> poly)
        {
            Rect b = HudGlass.Bounds(poly);
            Vector2 c = b.center;
            for (float k = 0.96f; k > 0.4f; k -= 0.03f)
            {
                Rect r = new Rect(c.x - b.width * k / 2f, c.y - b.height * k / 2f, b.width * k, b.height * k);
                if (HudGlass.Contains(poly, new Vector2(r.xMin, r.yMin)) && HudGlass.Contains(poly, new Vector2(r.xMax, r.yMin)) &&
                    HudGlass.Contains(poly, new Vector2(r.xMin, r.yMax)) && HudGlass.Contains(poly, new Vector2(r.xMax, r.yMax)))
                    return r;
            }
            return new Rect(c.x - b.width * 0.2f, c.y - b.height * 0.2f, b.width * 0.4f, b.height * 0.4f);
        }

        /// <summary>Clip to the glass (polygon if there is a physical glass, else the rect), then draw.</summary>
        private static void ClippedLine(Vector2 a, Vector2 b, Rect r, Color c, float w)
        {
            if (_clip != null)
            {
                if (HudGlass.Clip(_clip, ref a, ref b)) Draw.Line(a, b, c, w);
                return;
            }
            float t0 = 0f, t1 = 1f;
            Vector2 d = b - a;
            if (!ClipTest(-d.x, a.x - r.x, ref t0, ref t1)) return;
            if (!ClipTest(d.x, r.xMax - a.x, ref t0, ref t1)) return;
            if (!ClipTest(-d.y, a.y - r.y, ref t0, ref t1)) return;
            if (!ClipTest(d.y, r.yMax - a.y, ref t0, ref t1)) return;
            Draw.Line(a + d * t0, a + d * t1, c, w);
        }

        private static bool ClipTest(float p, float q, ref float t0, ref float t1)
        {
            if (Mathf.Approximately(p, 0f)) return q >= 0f;
            float t = q / p;
            if (p < 0f) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
            return true;
        }

        private static void Dashed(Vector2 a, Vector2 b, Rect clip, Color c, int dashes)
        {
            for (int i = 0; i < dashes; i++)
            {
                float s = (float)i / dashes, e = s + 0.6f / dashes;
                ClippedLine(Vector2.Lerp(a, b, s), Vector2.Lerp(a, b, e), clip, c, 1.5f);
            }
        }

        private static void Arc(Vector2 c, float radius, float fromDeg, float toDeg, Color col, float width)
        {
            int seg = Mathf.Max(2, Mathf.CeilToInt(Mathf.Abs(toDeg - fromDeg) / 10f));
            Vector2 prev = c + new Vector2(Mathf.Cos(fromDeg * Mathf.Deg2Rad), Mathf.Sin(fromDeg * Mathf.Deg2Rad)) * radius;
            for (int i = 1; i <= seg; i++)
            {
                float a = Mathf.Lerp(fromDeg, toDeg, (float)i / seg) * Mathf.Deg2Rad;
                Vector2 p = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius;
                Draw.Line(prev, p, col, width);
                prev = p;
            }
        }

        private static void Brackets(Vector2 c, float s, Color col)
        {
            float l = s * 0.5f;
            Vector2[] corners = { new Vector2(-s, -s), new Vector2(s, -s), new Vector2(s, s), new Vector2(-s, s) };
            foreach (Vector2 k in corners)
            {
                Vector2 p = c + k;
                Draw.Line(p, p + new Vector2(-Mathf.Sign(k.x) * l, 0), col, 1.5f);
                Draw.Line(p, p + new Vector2(0, -Mathf.Sign(k.y) * l), col, 1.5f);
            }
        }

        private static void EdgeArrow(Camera cam, Vector3 world, Color col, string label)
        {
            Vector3 local = cam.transform.InverseTransformPoint(world);
            Vector2 dir = new Vector2(local.x, -local.y);
            if (dir.sqrMagnitude < 1e-6f) dir = new Vector2(0, 1);
            dir.Normalize();
            Vector2 center = new Vector2(Screen.width / 2f, Screen.height / 2f);
            float rx = Screen.width * 0.42f, ry = Screen.height * 0.40f;
            Vector2 p = center + new Vector2(dir.x * rx, dir.y * ry);
            float ang = Mathf.Atan2(dir.x, -dir.y);
            Draw.Triangle(p, ang, 12f, col, 2f);
            Draw.Text(p - dir * 22f, label, col, 11);
        }

        private void HeadingTape(Vector2 c, float hdg, float halfWidth)
        {
            const float span = 25f; // degrees each side
            float pxPerDeg = halfWidth / span;
            for (int d = Mathf.FloorToInt(hdg - span); d <= Mathf.CeilToInt(hdg + span); d++)
            {
                if (d % 5 != 0) continue;
                float x = c.x + (d - hdg) * pxPerDeg;
                bool major = d % 10 == 0;
                Draw.Line(new Vector2(x, c.y + S(12)), new Vector2(x, c.y + S(major ? 4 : 8)), HudGreen, 1.5f);
                if (major) Draw.Text(new Vector2(x, c.y - S(4)), ((int)Mathf.Repeat(d, 360f) / 10).ToString("00"), HudGreen, F(11));
            }
            Draw.Triangle(new Vector2(c.x, c.y + S(20)), 0f, S(6f), HudGreen, 1.5f);
        }

        private static void Tape(Vector2 c, float value, float minor, float major, float halfHeight, float pxPerUnit, bool leftSide)
        {
            float range = halfHeight / pxPerUnit;
            float start = Mathf.Floor((value - range) / minor) * minor;
            float side = leftSide ? -1f : 1f;
            for (float v = start; v <= value + range; v += minor)
            {
                if (v < 0f) continue;
                float y = c.y - (v - value) * pxPerUnit;
                bool isMajor = Mathf.Abs(Mathf.Repeat(v + major / 2f, major) - major / 2f) < minor * 0.5f;
                float x0 = c.x + side * S(34f);
                Draw.Line(new Vector2(x0, y), new Vector2(x0 + side * S(isMajor ? 10f : 5f), y), HudGreen, 1.5f);
                if (isMajor && Mathf.Abs(y - c.y) > S(14f))
                    Draw.Text(new Vector2(x0 + side * S(30f), y), v >= 1000f ? $"{v / 1000f:0.#}k" : $"{v:0}", HudGreen, F(10));
            }
        }

        private static void ValueBox(Vector2 c, string text, bool left)
        {
            Rect box = new Rect(c.x - S(32f), c.y - S(10f), S(64f), S(20f));
            Draw.Rect(box, new Color(0f, 0f, 0f, 0.35f));
            Draw.Line(new Vector2(box.x, box.y), new Vector2(box.xMax, box.y), HudGreen, 1.5f);
            Draw.Line(new Vector2(box.x, box.yMax), new Vector2(box.xMax, box.yMax), HudGreen, 1.5f);
            Draw.Line(new Vector2(box.x, box.y), new Vector2(box.x, box.yMax), HudGreen, 1.5f);
            Draw.Line(new Vector2(box.xMax, box.y), new Vector2(box.xMax, box.yMax), HudGreen, 1.5f);
            Draw.TextAligned(box, text, HudGreen, F(13), TextAnchor.MiddleCenter);
        }

        private static void BankScale(Vector2 c, float radius, float rollDeg)
        {
            int[] marks = { -60, -45, -30, -20, -10, 0, 10, 20, 30, 45, 60 };
            foreach (int m in marks)
            {
                float a = (90f + m) * Mathf.Deg2Rad; // 0 deg roll mark at the bottom of the arc
                Vector2 dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                float len = m % 30 == 0 ? 9f : 5f;
                Draw.Line(c + dir * radius, c + dir * (radius + len), HudDim, 1.5f);
            }
            float r = Mathf.Clamp(rollDeg, -70f, 70f);
            float pa = (90f - r) * Mathf.Deg2Rad;
            Vector2 pd = new Vector2(Mathf.Cos(pa), Mathf.Sin(pa));
            Draw.Triangle(c + pd * (radius - 6f), Mathf.Atan2(pd.x, -pd.y), 6f, HudGreen, 1.5f);
        }

        private static string ModeName(TargetingSystem.TargetingSystemMode m)
        {
            switch (m)
            {
                case TargetingSystem.TargetingSystemMode.AirToAir: return "A-A";
                case TargetingSystem.TargetingSystemMode.AirToGround: return "A-G";
                case TargetingSystem.TargetingSystemMode.Off: return "NAV";
                default: return m.ToString().ToUpperInvariant();
            }
        }

        private static string Short(string name)
        {
            if (string.IsNullOrEmpty(name)) return "WPN";
            name = name.Trim();
            return name.Length > 14 ? name.Substring(0, 14) : name.ToUpperInvariant();
        }
    }
}
