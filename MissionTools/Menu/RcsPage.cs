using System;
using Assets.Scripts.Craft;
using UnityEngine;

namespace SP2Avionics.Menu
{
    /// <summary>
    /// Mod Menu page: the player's radar cross section as SP2 Avionics models it (needs that mod),
    /// as two polar plots (seen from above: all round the horizon; seen from the side: over the top and under)
    /// and a table of the main directions with how far away a radar would pick the jet up.
    /// </summary>
    internal static class RcsPage
    {
        private const float MinLog = -3f, MaxLog = 2f;   // plot radius: 0.001 m² at the centre .. 100 m² at the edge
        private const float FighterM2 = 5f;               // the radar's reference target
        private static Rect _plotsLocal;                  // reserved during layout, drawn after the menu (no clipping)

        private static readonly (string name, Vector3 dir)[] Rows =
        {
            ("Nose-on", new Vector3(0f, 0f, 1f)),
            ("Front quarter (45°)", new Vector3(0.7071f, 0f, 0.7071f)),
            ("Beam (side-on)", new Vector3(1f, 0f, 0f)),
            ("Rear quarter (135°)", new Vector3(0.7071f, 0f, -0.7071f)),
            ("Tail-on", new Vector3(0f, 0f, -1f)),
            ("From above", new Vector3(0f, 1f, 0f)),
            ("From below", new Vector3(0f, -1f, 0f)),
        };

        public static void Draw(AircraftScript ac, float width)
        {
            _plotsLocal = default;
            Shared.RcsProvider rcs = Shared.Rcs;
            GUILayout.Label("RADAR SIGNATURE", GameUi.Section);
            if (rcs == null) { GUILayout.Label("Needs the SP2 Avionics mod (it models the radar cross section).", GameUi.Small); return; }
            if (ac == null) { GUILayout.Label("Fly a jet to see its radar cross section.", GameUi.Small); return; }
            if (!rcs.Ready()) { GUILayout.Label("Switched off: set AspectDependent = true under [RCS] in the Avionics settings.", GameUi.Small); return; }

            string name = "";
            try { name = ac.Aircraft?.Name ?? ""; } catch { }
            GUILayout.Label(name, GameUi.Label);
            bool stealth = rcs.IsStealth(ac);
            bool want = GameUi.Switch("Stealth profile (shaping, RAM)", stealth);
            if (want != stealth) rcs.SetStealth(ac, want);
            GUILayout.Label(stealth
                ? "Uses the stealth profile: tiny from the front, spikes where the wing and tail edges line up."
                : "Conventional profile. Turn on if this jet is built stealthy (adds its name to [Stealth] Crafts).", GameUi.Small);

            float h = Mathf.Min(220f, (width - 12f) / 2f + 22f);
            Rect r = GUILayoutUtility.GetRect(width, h, GUILayout.Width(width), GUILayout.Height(h));
            if (Event.current.type == EventType.Repaint) _plotsLocal = r;

            float fighterKm = 80f;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Radar looking from", GameUi.Small, GUILayout.Width(150f));
            GUILayout.Label("RCS", GameUi.Small, GUILayout.Width(70f));
            GUILayout.Label($"Detected at (radar that sees a {FighterM2:0} m² fighter at {fighterKm:0} km)", GameUi.Small);
            GUILayout.EndHorizontal();
            foreach (var (label, dir) in Rows)
            {
                float m2 = rcs.M2(ac, dir);
                // radar equation: range goes with RCS^¼ (the mod caps it at the radar's own limit)
                float f = Mathf.Clamp(Mathf.Pow(Mathf.Max(m2 / FighterM2, 1e-6f), 0.25f), 0.15f, 1f);
                GUILayout.BeginHorizontal();
                GUILayout.Label(label, GameUi.Label, GUILayout.Width(150f));
                GUILayout.Label(Format(m2) + " m²", GameUi.Label, GUILayout.Width(70f));
                GUILayout.Label($"{fighterKm * f:0} km  ({f * 100f:0}%)", GameUi.Label);
                GUILayout.EndHorizontal();
            }
            GUILayout.Label($"The game's own AI radars use one all-round value: {Format(rcs.GameM2(ac))} m².", GameUi.Small);
            string notes = rcs.Notes(ac);
            if (!string.IsNullOrEmpty(notes)) GUILayout.Label("Raising it now: " + notes.Replace("\n", ", "), GameUi.Small);
        }

        /// <summary>Draws the two polar plots; call at the top level (after the menu's GUILayout area), on Repaint.</summary>
        public static void DrawPlots(Rect content, AircraftScript ac)
        {
            Shared.RcsProvider rcs = Shared.Rcs;
            if (_plotsLocal.width < 20f || rcs == null || ac == null || !rcs.Ready()) return;
            Rect r = new Rect(content.x + _plotsLocal.x, content.y + _plotsLocal.y, _plotsLocal.width, _plotsLocal.height);
            float w = (r.width - 12f) / 2f;
            Polar(new Rect(r.x, r.y, w, r.height), ac, rcs, true);
            Polar(new Rect(r.x + w + 12f, r.y, w, r.height), ac, rcs, false);
        }

        private static void Polar(Rect r, AircraftScript ac, Shared.RcsProvider rcs, bool top)
        {
            SP2Avionics.Draw.Rect(r, GameUi.FieldColor);
            SP2Avionics.Draw.TextLeft(new Rect(r.x + 6f, r.y + 2f, r.width, 18f), top ? "Seen from above (nose up)" : "Seen from the side (nose right)", GameUi.TextDim, 11);
            float rad = Mathf.Min(r.width, r.height - 22f) / 2f - 6f;
            Vector2 c = new Vector2(r.center.x, r.y + 22f + (r.height - 22f) / 2f);

            Color ring = new Color(0.55f, 0.65f, 0.95f, 0.25f);
            for (int e = -2; e <= 1; e++)
            {
                float rr = rad * (e - MinLog) / (MaxLog - MinLog);
                SP2Avionics.Draw.Circle(c, rr, ring, 1f, 64);
                SP2Avionics.Draw.Text(c + new Vector2(rr * 0.71f + 2f, -rr * 0.71f - 2f), Format(Mathf.Pow(10f, e)), GameUi.TextDim, 9);
            }
            float fr = Radius(FighterM2, rad);
            SP2Avionics.Draw.Circle(c, fr, new Color(1f, 0.85f, 0.3f, 0.35f), 1f, 64);
            SP2Avionics.Draw.Line(c + new Vector2(-rad, 0f), c + new Vector2(rad, 0f), ring, 1f);
            SP2Avionics.Draw.Line(c + new Vector2(0f, -rad), c + new Vector2(0f, rad), ring, 1f);

            // the jet, pointing at its nose
            Vector2 nose = top ? Vector2.down : Vector2.right, wing = new Vector2(nose.y, -nose.x);
            Color jet = new Color(1f, 1f, 1f, 0.8f);
            SP2Avionics.Draw.Line(c - nose * 9f, c + nose * 11f, jet, 2f);
            SP2Avionics.Draw.Line(c + wing * 8f - nose * 3f, c - wing * 8f - nose * 3f, jet, 2f);

            const int N = 96;
            Vector2 prev = default;
            for (int i = 0; i <= N; i++)
            {
                float a = i * Mathf.PI * 2f / N;   // from the nose: clockwise from above / over the top from the side
                Vector3 dir = top ? new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) : new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a));
                float rr = Radius(rcs.M2(ac, dir), rad);
                Vector2 p = top ? c + new Vector2(Mathf.Sin(a), -Mathf.Cos(a)) * rr : c + new Vector2(Mathf.Cos(a), -Mathf.Sin(a)) * rr;
                if (i > 0) SP2Avionics.Draw.Line(prev, p, GameUi.Accent, 2f);
                prev = p;
            }
        }

        private static float Radius(float m2, float rad) =>
            rad * Mathf.Clamp01((Mathf.Log10(Mathf.Max(m2, 1e-6f)) - MinLog) / (MaxLog - MinLog));

        private static string Format(float m2) =>
            m2 >= 10f ? $"{m2:0}" : m2 >= 0.1f ? $"{m2:0.0}" : m2 >= 0.01f ? $"{m2:0.00}" : $"{m2:0.000}";
    }
}
