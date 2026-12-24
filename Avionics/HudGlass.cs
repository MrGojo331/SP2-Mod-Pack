using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Finds the aircraft's physical HUD combiner glass (a transparent part whose name contains "HUD")
    /// and gives its outline on screen, so the HUD symbology can be drawn on the actual glass.
    /// </summary>
    internal sealed class HudGlass
    {
        private AircraftScript _ac;
        private Transform _part;
        private readonly List<Vector3> _local = new List<Vector3>(); // outline points in the part's local space
        private readonly List<Vector2> _proj = new List<Vector2>();
        private Material _fill;

        public string NameFilter = "HUD";
        public bool Found => _part != null;

        public void Reset() { _ac = null; _part = null; _local.Clear(); }

        private void Find(AircraftScript ac)
        {
            _ac = ac;
            _part = null;
            _local.Clear();
            if (ac?.MainCockpit == null) return;
            Transform ck = CockpitRef.Pilot(ac);
            if (ck == null) return;
            float best = float.MaxValue;
            PartScript bestPart = null;
            foreach (PartScript ps in ac.GetComponentsInChildren<PartScript>(true))
            {
                PartData pd = ps.Part;
                if (pd == null || string.IsNullOrEmpty(pd.Name)) continue;
                if (pd.Name.IndexOf(NameFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                JFuselageData fd = pd.GetModifier<JFuselageData>();
                if (fd == null || !fd.IsTransparent) continue;
                // prefer the glass closest to the pilot that is in front of them
                Vector3 rel = ck.InverseTransformPoint(ps.transform.position);
                if (rel.z <= 0f) continue;
                float d = rel.sqrMagnitude;
                if (d < best) { best = d; bestPart = ps; }
            }
            string how = "named";
            if (bestPart == null)
            {
                // No glass named HUD: many crafts build the combiner from an unnamed small glass panel just in front
                // of the pilot's eyes. Take the small transparent part closest to the line of sight (not the canopy).
                float bestAngle = 40f;
                foreach (PartScript ps in ac.GetComponentsInChildren<PartScript>(true))
                {
                    JFuselageData fd = ps.Part?.GetModifier<JFuselageData>();
                    if (fd == null || !fd.IsTransparent) continue;
                    Vector3 rel = ck.InverseTransformPoint(ps.transform.position);
                    if (rel.z <= 0.15f || rel.magnitude > 2.5f) continue;
                    List<Vector3> pts = Outline(ps);
                    if (pts.Count < 3) continue;
                    Bounds b = new Bounds(pts[0], Vector3.zero);
                    foreach (Vector3 p in pts) b.Encapsulate(p);
                    float size = Mathf.Max(b.size.x, b.size.y, b.size.z);
                    if (size > 0.8f || size < 0.04f) continue; // the canopy and frames are bigger; specks are smaller
                    // from about where the pilot's eyes are (a little above the cockpit part)
                    Vector3 eye = new Vector3(0f, 0.6f, 0f);
                    float angle = Vector3.Angle(Vector3.forward, rel - eye);
                    if (angle < bestAngle) { bestAngle = angle; bestPart = ps; }
                }
                how = "unnamed glass in front of the pilot";
            }
            if (bestPart == null)
            {
                AvionicsPlugin.Log?.LogInfo("HUD glass: none found in front of the pilot; the HUD is drawn at a fixed place instead.");
                return;
            }

            _local.AddRange(Outline(bestPart));
            if (_local.Count < 3) { _local.Clear(); return; }
            _part = bestPart.transform;
            int pieces = 1;
            if (how != "named")
            {
                // Combiners are often built from several thin glass strips side by side (the F-15EX: six): take the
                // small glass parts touching the chosen one as one piece of glass.
                foreach (PartScript ps in ac.GetComponentsInChildren<PartScript>(true))
                {
                    if (ps == bestPart) continue;
                    JFuselageData fd = ps.Part?.GetModifier<JFuselageData>();
                    if (fd == null || !fd.IsTransparent) continue;
                    if (Vector3.Distance(ps.transform.position, _part.position) > 0.2f) continue;
                    List<Vector3> pts = Outline(ps);
                    if (pts.Count < 3) continue;
                    Bounds b = new Bounds(pts[0], Vector3.zero);
                    foreach (Vector3 p in pts) b.Encapsulate(p);
                    if (Mathf.Max(b.size.x, b.size.y, b.size.z) > 0.8f) continue;
                    foreach (Vector3 p in pts) _local.Add(_part.InverseTransformPoint(ps.transform.TransformPoint(p)));
                    pieces++;
                }
            }
            AvionicsPlugin.Log?.LogInfo($"HUD glass: using part '{bestPart.Part.Name}' (#{bestPart.Part.Id}, {how}{(pieces > 1 ? $", {pieces} pieces" : "")}), {_local.Count} outline points.");
        }

        /// <summary>The part's mesh vertices in its own local space (collider mesh, else render mesh, else the fuselage's
        /// slice rectangles: glass parts are merged into one shared glass mesh and thin ones have no collider).</summary>
        private static List<Vector3> Outline(PartScript part)
        {
            List<Vector3> pts = MeshOutline(part);
            if (pts.Count >= 3) return pts;
            try
            {
                JFuselageData fd = part.Part?.GetModifier<JFuselageData>();
                if (fd == null) return pts;
                for (int i = 0; i < fd.NumSlices; i++)
                {
                    Vector3 c = fd.GetLocalSlicePose(i).position;
                    object size = HarmonyLib.Traverse.Create(fd[i]).Field("Size").GetValue();
                    float hx = HarmonyLib.Traverse.Create(size).Field("x").GetValue<float>() * 0.5f;
                    float hy = HarmonyLib.Traverse.Create(size).Field("y").GetValue<float>() * 0.5f;
                    pts.Add(c + new Vector3(-hx, -hy, 0f)); pts.Add(c + new Vector3(hx, -hy, 0f));
                    pts.Add(c + new Vector3(hx, hy, 0f)); pts.Add(c + new Vector3(-hx, hy, 0f));
                }
            }
            catch { }
            return pts;
        }

        private static List<Vector3> MeshOutline(PartScript part)
        {
            var pts = new List<Vector3>();
            foreach (MeshCollider mc in part.GetComponentsInChildren<MeshCollider>(true))
            {
                Mesh m = mc.sharedMesh;
                if (m == null || !m.isReadable) continue;
                foreach (Vector3 v in m.vertices)
                    pts.Add(part.transform.InverseTransformPoint(mc.transform.TransformPoint(v)));
            }
            if (pts.Count < 3)
            {
                pts.Clear();
                foreach (MeshFilter mf in part.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh m = mf.sharedMesh;
                    if (m == null || !m.isReadable) continue;
                    foreach (Vector3 v in m.vertices)
                        pts.Add(part.transform.InverseTransformPoint(mf.transform.TransformPoint(v)));
                }
            }
            return pts;
        }

        /// <summary>The glass outline as a convex polygon in GUI coordinates, or null if there is no glass or it is off screen.</summary>
        public List<Vector2> ScreenPolygon(AircraftScript ac, Camera cam)
        {
            if (ac != _ac) Find(ac);
            if (_part == null || cam == null) return null;
            _proj.Clear();
            foreach (Vector3 lp in _local)
            {
                Vector3 sp = cam.WorldToScreenPoint(_part.TransformPoint(lp));
                if (sp.z <= 0.01f) return null; // part of the glass is behind the eye
                float sx = cam.pixelWidth > 0 ? (float)Screen.width / cam.pixelWidth : 1f;
                float sy = cam.pixelHeight > 0 ? (float)Screen.height / cam.pixelHeight : 1f;
                _proj.Add(new Vector2((sp.x - cam.pixelRect.x) * sx, Screen.height - (sp.y - cam.pixelRect.y) * sy));
            }
            List<Vector2> hull = ConvexHull(_proj);
            return hull.Count >= 3 ? hull : null;
        }

        /// <summary>Fill a convex polygon (GUI coordinates) with a colour. Call during OnGUI Repaint.</summary>
        public void Fill(List<Vector2> poly, Color c)
        {
            if (poly == null || poly.Count < 3 || c.a <= 0f) return;
            if (_fill == null)
            {
                Shader sh = Shader.Find("Hidden/Internal-Colored");
                if (sh == null) return;
                _fill = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
                _fill.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _fill.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _fill.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                _fill.SetInt("_ZWrite", 0);
                _fill.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            _fill.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, Screen.width, Screen.height, 0);
            GL.Begin(GL.TRIANGLES);
            GL.Color(c);
            for (int i = 1; i < poly.Count - 1; i++)
            {
                GL.Vertex3(poly[0].x, poly[0].y, 0f);
                GL.Vertex3(poly[i].x, poly[i].y, 0f);
                GL.Vertex3(poly[i + 1].x, poly[i + 1].y, 0f);
            }
            GL.End();
            GL.PopMatrix();
        }

        public static Rect Bounds(List<Vector2> poly)
        {
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (Vector2 p in poly)
            {
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
            }
            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }

        /// <summary>Is p inside the convex polygon (either winding)?</summary>
        public static bool Contains(List<Vector2> poly, Vector2 p)
        {
            int sign = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                Vector2 a = poly[i], b = poly[(i + 1) % poly.Count];
                float cross = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
                if (Mathf.Abs(cross) < 1e-4f) continue;
                int s = cross > 0 ? 1 : -1;
                if (sign == 0) sign = s; else if (s != sign) return false;
            }
            return true;
        }

        /// <summary>Clip segment a-b to a convex polygon (Cyrus-Beck). Returns false if nothing is left.</summary>
        public static bool Clip(List<Vector2> poly, ref Vector2 a, ref Vector2 b)
        {
            // orientation of the polygon
            float area = 0f;
            for (int i = 0; i < poly.Count; i++) { Vector2 p = poly[i], q = poly[(i + 1) % poly.Count]; area += p.x * q.y - q.x * p.y; }
            float orient = area >= 0f ? 1f : -1f;
            float t0 = 0f, t1 = 1f;
            Vector2 d = b - a;
            for (int i = 0; i < poly.Count; i++)
            {
                Vector2 e0 = poly[i], e1 = poly[(i + 1) % poly.Count];
                Vector2 edge = e1 - e0;
                Vector2 inward = orient * new Vector2(-edge.y, edge.x); // points into the polygon
                float num = Vector2.Dot(inward, a - e0);
                float den = Vector2.Dot(inward, d);
                if (Mathf.Abs(den) < 1e-6f) { if (num < 0f) return false; continue; }
                float t = -num / den;
                if (den > 0f) t0 = Mathf.Max(t0, t); else t1 = Mathf.Min(t1, t);
                if (t0 > t1) return false;
            }
            Vector2 na = a + d * t0, nb = a + d * t1;
            a = na; b = nb;
            return true;
        }

        private static List<Vector2> ConvexHull(List<Vector2> pts)
        {
            var p = new List<Vector2>(pts);
            p.Sort((u, v) => u.x != v.x ? u.x.CompareTo(v.x) : u.y.CompareTo(v.y));
            var hull = new List<Vector2>(p.Count + 1);
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int k = 0; k < p.Count; k++)
                {
                    Vector2 q = pass == 0 ? p[k] : p[p.Count - 1 - k];
                    while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], q) <= 0f) hull.RemoveAt(hull.Count - 1);
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }

        private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
    }
}
