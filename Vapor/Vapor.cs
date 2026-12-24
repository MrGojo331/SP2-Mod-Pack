using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Condensation effects: transonic vapour cones, leading-edge / wing-root vortices, wingtip vapour and
    /// wing-surface "flash" vapour at high g. Built from soft, alpha-blended particles (no custom shaders can be
    /// compiled for the game), attached to each jet. Strength follows Mach, g, angle of attack and humidity
    /// (humid low down, dry above ~9 km).
    /// </summary>
    internal sealed class Vapor
    {
        public bool Enabled = true;
        public float Strength = 1f;
        public bool AiJets = true;
        public int MaxParticles = 6000;
        public float AiRange = 3000f;
        public bool GamePlumes = true;

        private static Material _mat;
        private static bool _matTried;
        private readonly Dictionary<AircraftScript, Rig> _rigs = new Dictionary<AircraftScript, Rig>();
        private readonly List<AircraftScript> _dead = new List<AircraftScript>();
        private readonly HashSet<AircraftScript> _want = new HashSet<AircraftScript>();

        public void Update(AircraftScript player, IEnumerable<Target> targets)
        {
            _want.Clear();
            if (Enabled && player != null && player.MainCockpit != null) _want.Add(player);
            Camera cam = Camera.main;
            if (Enabled && AiJets && targets != null && cam != null)
            {
                foreach (Target t in targets)
                {
                    if (t == null || t.IsDead) continue;
                    AircraftScript ac = Shared.AircraftOf(t);
                    if (ac == null || ac == player || ac.MainCockpit == null) continue;
                    if ((ac.MainCockpit.transform.position - cam.transform.position).sqrMagnitude > AiRange * AiRange) continue;
                    _want.Add(ac);
                    if (_want.Count > 8) break;
                }
            }
            _dead.Clear();
            foreach (KeyValuePair<AircraftScript, Rig> kv in _rigs)
                if (kv.Key == null || !_want.Contains(kv.Key) || kv.Value.Broken) _dead.Add(kv.Key);
            foreach (AircraftScript a in _dead) { _rigs[a].Destroy(); _rigs.Remove(a); }
            if (_want.Count == 0) return;
            if (Material == null) return;

            int perRig = Mathf.Max(200, MaxParticles / Mathf.Max(1, _want.Count));
            Color tint = LightTint();
            foreach (AircraftScript ac in _want)
            {
                if (!_rigs.TryGetValue(ac, out Rig rig))
                {
                    rig = Rig.Create(ac, Material, MaxParticles);
                    if (rig == null) continue;
                    _rigs[ac] = rig;
                }
                rig.Update(Strength, perRig, tint, GamePlumes, ac == player);
            }
        }

        public void Clear()
        {
            foreach (Rig r in _rigs.Values) r.Destroy();
            _rigs.Clear();
        }

        /// <summary>Vapour is lit by the sky: dim at night, white in the sun.</summary>
        private static Color LightTint()
        {
            float amb = RenderSettings.ambientLight.grayscale;
            float sun = RenderSettings.sun != null && RenderSettings.sun.isActiveAndEnabled ? RenderSettings.sun.intensity * Mathf.Clamp01(-RenderSettings.sun.transform.forward.y * 2f + 0.2f) : 0.6f;
            float k = Mathf.Clamp(amb * 1.2f + sun * 0.7f, 0.12f, 1f);
            return new Color(0.92f * k, 0.94f * k, 0.97f * k, 1f);
        }

        private static Material Material
        {
            get
            {
                if (_mat != null || _matTried) return _mat;
                _matTried = true;
                Texture2D tex = SoftTexture();
                Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
                if (sh != null)
                {
                    _mat = new Material(sh);
                    _mat.SetFloat("_Surface", 1f);
                    _mat.SetFloat("_Blend", 0f);
                    _mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    _mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    _mat.SetInt("_ZWrite", 0);
                    _mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    _mat.SetTexture("_BaseMap", tex);
                    _mat.SetColor("_BaseColor", Color.white);
                }
                else
                {
                    // borrow whatever particle shader the game has loaded
                    foreach (Material m in Resources.FindObjectsOfTypeAll<Material>())
                    {
                        if (m == null || m.shader == null) continue;
                        string n = m.shader.name;
                        if (n.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0 && n.IndexOf("Lit", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            _mat = new Material(m.shader);
                            break;
                        }
                    }
                    if (_mat == null)
                    {
                        Shader s2 = Shader.Find("Sprites/Default");
                        if (s2 != null) _mat = new Material(s2);
                    }
                    if (_mat != null)
                    {
                        _mat.mainTexture = tex;
                        if (_mat.HasProperty("_BaseMap")) _mat.SetTexture("_BaseMap", tex);
                    }
                }
                if (_mat != null)
                {
                    _mat.renderQueue = 3100;
                    ModLog.Log?.LogInfo($"Vapor: using shader '{_mat.shader.name}'.");
                }
                else ModLog.Log?.LogWarning("Vapor: no particle shader found; vapour effects are off.");
                return _mat;
            }
        }

        /// <summary>Smooth gaussian puff: many faint overlapping particles then read as one volume.</summary>
        private static Texture2D SoftTexture()
        {
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "SP2Av vapour" };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = (x + 0.5f) / n * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
                    float r = Mathf.Sqrt(u * u + v * v);
                    float a = Mathf.Exp(-r * r * 4.5f) * Mathf.Clamp01((1f - r) * 4f); // gaussian, zero at the edge
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        // ======================================================================== per-aircraft rig
        private sealed class Rig
        {
            private AircraftScript _ac;
            private Transform _ck;
            private GameObject _root;
            private ParticleSystem _cone, _coneTail;
            private readonly List<ParticleSystem> _lex = new List<ParticleSystem>();
            private readonly List<TrailRenderer> _tips = new List<TrailRenderer>();
            private readonly List<ParticleSystem> _surf = new List<ParticleSystem>();
            // the two cone-shaped clouds (cockpit frame), shaped from the airframe's outline at their front and rear
            // stations, and emit points on the upper surface of the main wings
            private Cone _main, _aft;
            private readonly float _seed = UnityEngine.Random.value * 100f;
            private readonly List<Vector3> _surfP = new List<Vector3>(), _surfN = new List<Vector3>();
            private float _coneCarry, _tailCarry, _surfCarry;
            private float _g = 1f;
            private float _span = 10f;
            private Plumes _plumes;
            private bool _ownVapor;
            private Vector3 _lastPos;
            public bool Broken => _ac == null || _ck == null || _root == null;

            public static Rig Create(AircraftScript ac, Material mat, int maxParticles)
            {
                Transform ck = ac.MainCockpit.transform;
                // the jet's size and wings, in the cockpit part's frame (+z forward, +y up)
                bool any = false;
                Vector3 mn = Vector3.one * 1e9f, mx = -Vector3.one * 1e9f;
                var wings = new List<(Vector3 mn, Vector3 mx, List<Vector3> pts)>();
                var cloud = new List<Vector3>();      // the model's surface, sampled from its meshes (cockpit frame)
                foreach (Renderer r in ac.GetComponentsInChildren<Renderer>())
                {
                    if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || !r.enabled) continue;
                    Bounds b = r.bounds;
                    if (b.size.sqrMagnitude > 2500f) continue; // skip huge effect meshes
                    Vector3 lmn, lmx; LocalBounds(ck, r, out lmn, out lmx);
                    mn = Vector3.Min(mn, lmn); mx = Vector3.Max(mx, lmx); any = true;
                    MeshPoints(r, ck, cloud);
                }
                if (!any) return null;
                if (mx.x - mn.x > 35f) return null; // airliners, tankers, bombers: no vapour show
                foreach (Assets.Scripts.Craft.Parts.Modifiers.JWingScript w in ac.GetComponentsInChildren<Assets.Scripts.Craft.Parts.Modifiers.JWingScript>())
                {
                    Renderer[] rs = w.GetComponentsInChildren<Renderer>();
                    // measured on the wing's own points: a box in world directions grows with the jet's heading
                    var pts = new List<Vector3>();
                    foreach (Renderer r in rs)
                        if (!(r is ParticleSystemRenderer || r is TrailRenderer)) MeshPoints(r, ck, pts);
                    if (pts.Count == 0) continue;
                    Vector3 a = pts[0], b2 = pts[0];
                    foreach (Vector3 q in pts) { a = Vector3.Min(a, q); b2 = Vector3.Max(b2, q); }
                    Vector3 size = b2 - a;
                    if (size.x < size.y * 1.5f || size.x < 0.6f) continue; // fins and small surfaces
                    wings.Add((a, b2, pts));
                }

                var rig = new Rig { _ac = ac, _ck = ck };
                rig._root = new GameObject("SP2Av vapour");
                rig._root.transform.SetParent(ck, false);
                float length = mx.z - mn.z;
                rig._span = Mathf.Max(mx.x - mn.x, 2f);
                float halfH = Mathf.Max((mx.y - mn.y) * 0.5f, 0.5f);
                float yMid = (mx.y + mn.y) * 0.5f;

                // vapour cone: a ring just aft of the wing's leading edge (or ~40% back), flaring aft
                float coneZ = mx.z - length * 0.42f;
                float wingLe = float.MinValue;
                foreach (var w in wings) wingLe = Mathf.Max(wingLe, w.mx.z);
                if (wingLe > mn.z && wingLe < mx.z) coneZ = Mathf.Lerp(coneZ, wingLe - length * 0.05f, 0.6f);
                // better: the game's own drag model. Each part's exposed forward-facing drag is where the airframe's
                // cross-section grows; the cone forms just aft of where that growth is nearly done (max cross-section)
                float dragZ = DragStation(ac, ck, mn.z, mx.z, rig._span);
                if (!float.IsNaN(dragZ)) coneZ = Mathf.Clamp(dragZ - length * 0.03f, mx.z - length * 0.55f, mx.z - length * 0.30f);
                float ringR = Mathf.Clamp(Mathf.Max(rig._span * 0.17f, halfH * 1.15f), 0.8f, 3.5f);
                // the cloud starts thin at that station, widens aft and ends in a flat face (the shock) about a fifth
                // of the jet further back; its cross-section follows the airframe's outline, from the model's meshes
                // (colliders, then a plain ellipse, as fallbacks)
                float reach = rig._span * 0.6f + 4f;
                float flare = Mathf.Clamp(rig._span * 0.22f, 1.5f, 4f);
                float zFront = coneZ + length * 0.04f;
                float zRear = coneZ - Mathf.Clamp(length * 0.2f, 2.5f, 6f);
                rig._main = BuildCone(cloud, ac, ck, zFront, zRear, yMid, reach, rig._span * 0.3f, ringR, flare);
                // a second, smaller cloud round the tail
                float zFront2 = Mathf.Lerp(mn.z, zRear, 0.6f), zRear2 = Mathf.Lerp(mn.z, zRear, 0.15f);
                if (zFront2 - zRear2 > 1f) rig._aft = BuildCone(cloud, ac, ck, zFront2, zRear2, yMid, reach, rig._span * 0.22f, ringR * 0.7f, flare * 0.55f);
                rig._cone = MakeShell(rig._root.transform, mat, "cone", 0.2f, 0.32f, true);
                rig._coneTail = MakeShell(rig._root.transform, mat, "cone tail", 0.15f, 0.25f, true);
                rig._surf.Add(MakeShell(rig._root.transform, mat, "surface", 0.08f, 0.16f, false));

                var mainWings = MainWings(wings);
                rig._plumes = new Plumes(rig._span, maxParticles);
                rig._ownVapor = Plumes.BuiltIn(ac);
                float wingTop = float.NaN, wingFront = float.NaN;
                int sides = 0; bool left = false, right = false;
                foreach (var w in mainWings)
                {
                    float cx = (w.mn.x + w.mx.x) * 0.5f;
                    bool isRight = cx > 0f;
                    if (isRight ? right : left) continue;
                    if (isRight) right = true; else left = true;
                    float s = isRight ? 1f : -1f;
                    float tipX = isRight ? w.mx.x : w.mn.x;
                    float rootX = isRight ? w.mn.x : w.mx.x;
                    float wy = (w.mn.y + w.mx.y) * 0.5f;
                    float chord = w.mx.z - w.mn.z;
                    // LEX / wing-root vortex starts on the upper surface at the root leading edge
                    Vector3 lexAt = new Vector3(rootX + s * 0.2f, wy + 0.12f, w.mx.z - chord * 0.08f);
                    // upper wing surface from the wing's own mesh: highest point in each 0.4 m cell
                    var top = new Dictionary<long, Vector3>();
                    foreach (Vector3 q in w.pts)
                    {
                        if (q.x < w.mn.x - 0.05f || q.x > w.mx.x + 0.05f || q.z < w.mn.z - 0.05f || q.z > w.mx.z + 0.05f) continue;
                        long key = ((long)Mathf.FloorToInt(q.x / 0.4f) << 32) ^ (uint)Mathf.FloorToInt(q.z / 0.4f);
                        if (!top.TryGetValue(key, out Vector3 old) || q.y > old.y) top[key] = q;
                    }
                    float lexBest = float.MinValue;
                    foreach (Vector3 q in top.Values)
                    {
                        float spanFrac = Mathf.InverseLerp(rootX, tipX, q.x);
                        // the front of each local chord: compare with the cell's leading edge
                        if (spanFrac < 0.04f || spanFrac > 0.94f) continue;
                        rig._surfP.Add(q); rig._surfN.Add(Vector3.up);
                        if (spanFrac < 0.2f && q.z > lexBest) { lexBest = q.z; lexAt = q + Vector3.up * 0.12f; }
                    }
                    if (top.Count == 0)
                        for (int ix = 0; ix < 9; ix++)
                            for (int iz = 0; iz < 4; iz++)
                            {
                                float x = Mathf.Lerp(rootX + s * 0.25f, tipX - s * 0.2f, (ix + 0.5f) / 9f);
                                float z = Mathf.Lerp(w.mx.z - chord * 0.12f, w.mx.z - chord * 0.65f, (iz + 0.5f) / 4f);
                                if (Down(ac, ck, x, z, mx.y + 2f, mx.y - mn.y + 4f, out Vector3 hp) && hp.y < w.mx.y + 0.5f)
                                { rig._surfP.Add(hp); rig._surfN.Add(Vector3.up); }
                            }
                    rig.AddWingPlumes(w, wings, top.Values, s, rootX, tipX, lexAt, cloud, mx.z, ref wingTop, ref wingFront);
                    rig._lex.Add(MakeVortex(rig._root.transform, mat, lexAt, s));
                    // tip trail: near the tip, toward the trailing edge
                    // at the back corner of the tip itself
                    Vector3 tipAt = new Vector3(tipX, wy, float.MaxValue);
                    float tipY = 0f; int tipN = 0;
                    foreach (Vector3 q in w.pts)
                        if (Mathf.Abs(q.x - tipX) < 0.2f) { tipAt.z = Mathf.Min(tipAt.z, q.z); tipY += q.y; tipN++; }
                    if (tipN > 0) tipAt.y = tipY / tipN; else tipAt.z = w.mn.z + chord * 0.15f;
                    rig._tips.Add(MakeTip(rig._root.transform, mat, tipAt));
                    ModLog.Log?.LogInfo($"Vapor: {(isRight ? "right" : "left")} wing from {rootX:0.0} to {tipX:0.0} m, front {mx.z - w.mx.z:0.0} m and tip trail {mx.z - tipAt.z:0.0} m aft of the nose.");
                    if (++sides == 2) break;
                }
                // last on purpose: the game takes the frame's position correction from the last emitter, and this one is central
                rig._plumes.Add(Plumes.Kind.Cone, new Vector3(0f, (float.IsNaN(wingTop) ? rig._main.CF.y : wingTop) + 0.28f,
                    float.IsNaN(wingFront) ? coneZ : wingFront - 0.04f * rig._span), Vector3.back);
                if (rig._ownVapor) ModLog.Log?.LogInfo("Vapor: this craft has its own vapour built in; only adding wingtip trails.");
                ModLog.Log?.LogInfo($"Vapor: rig on '{ac.name}' ({length:0.0} m long, span {rig._span:0.0} m, {sides} wing side(s); model {cloud.Count} points, cone {mx.z - zFront:0.0}-{mx.z - zRear:0.0} m aft of the nose, up to {rig._main.MaxRadius:0.0} m wide each side, wing surface {rig._surfP.Count}).");
                return rig;
            }

            /// <summary>
            /// The main wing, once for each side. A wing can be built from several pieces, not always split the same way left and
            /// right, so every piece that carries on from the biggest one is joined, and both sides get the same shape.
            /// </summary>
            private static List<(Vector3 mn, Vector3 mx, List<Vector3> pts)> MainWings(List<(Vector3 mn, Vector3 mx, List<Vector3> pts)> wings)
            {
                var result = new List<(Vector3 mn, Vector3 mx, List<Vector3> pts)>();
                if (wings.Count == 0) return result;
                var left = new List<(Vector3 mn, Vector3 mx, List<Vector3> pts)>();     // all on one side: x is the distance from the centreline
                foreach (var w in wings)
                {
                    var pts = new List<Vector3>(w.pts.Count);
                    Vector3 a = Vector3.one * 1e9f, b = -a;
                    foreach (Vector3 q in w.pts) { var f = new Vector3(Mathf.Abs(q.x), q.y, q.z); pts.Add(f); a = Vector3.Min(a, f); b = Vector3.Max(b, f); }
                    left.Add((a, b, pts));
                }
                left.Sort((p, q) => ((q.mx.x - q.mn.x) * (q.mx.z - q.mn.z)).CompareTo((p.mx.x - p.mn.x) * (p.mx.z - p.mn.z)));
                var all = left[0];
                left.RemoveAt(0);
                int pieces = 1;
                for (bool more = true; more;)
                {
                    more = false;
                    for (int i = 0; i < left.Count; i++)
                    {
                        var p = left[i];
                        float overlap = Mathf.Min(p.mx.z, all.mx.z) - Mathf.Max(p.mn.z, all.mn.z);
                        if (p.mn.x > all.mx.x + 0.6f || p.mx.x < all.mn.x - 0.6f || overlap < 0.4f * (p.mx.z - p.mn.z)) continue;     // a tail or a canard
                        if (p.mx.z > all.mx.z + 0.8f && p.mx.x < all.mx.x) continue;                                                    // a leading-edge extension
                        if (Mathf.Abs(p.mn.y + p.mx.y - all.mn.y - all.mx.y) > 2.4f) continue;                                          // another wing above or below
                        all.pts.AddRange(p.pts);
                        all.mn = Vector3.Min(all.mn, p.mn);
                        all.mx = Vector3.Max(all.mx, p.mx);
                        left.RemoveAt(i);
                        pieces++;
                        more = true;
                        break;
                    }
                }
                result.Add(all);
                var other = new List<Vector3>(all.pts.Count);
                foreach (Vector3 q in all.pts) other.Add(new Vector3(-q.x, q.y, q.z));
                result.Add((new Vector3(-all.mx.x, all.mn.y, all.mn.z), new Vector3(-all.mn.x, all.mx.y, all.mx.z), other));
                ModLog.Log?.LogInfo($"Vapor: main wing joined from {pieces} of {wings.Count} wing pieces (both sides counted).");
                return result;
            }

            /// <summary>Two plumes on the upper surface of one wing, a little behind its leading edge, and one where its
            /// leading-edge extension (or a canard) starts, or at the wing root when it has none.</summary>
            private void AddWingPlumes((Vector3 mn, Vector3 mx, List<Vector3> pts) w, List<(Vector3 mn, Vector3 mx, List<Vector3> pts)> wings, ICollection<Vector3> top, float s,
                float rootX, float tipX, Vector3 lexAt, List<Vector3> cloud, float nose, ref float wingTop, ref float wingFront)
            {
                float root = Mathf.Abs(rootX), tip = Mathf.Abs(tipX);
                if (rootX * s < 0f) root = 0f;               // the wing mesh reaches past the centreline
                float lead = w.mx.z;                          // leading edge where it was last looked up
                Vector3 On(float x)
                {
                    float front = float.MinValue, back = float.MaxValue, y = float.MinValue;
                    for (float win = 0.3f; win <= 1.2f && front <= back; win *= 2f)
                        foreach (Vector3 q in top)
                        {
                            if (Mathf.Abs(q.x * s - x) > win) continue;
                            front = Mathf.Max(front, q.z); back = Mathf.Min(back, q.z); y = Mathf.Max(y, q.y);
                        }
                    if (front <= back) { front = Mathf.Lerp(w.mx.z, w.mn.z, 0.4f * Mathf.InverseLerp(root, tip, x)); back = w.mn.z; y = (w.mn.y + w.mx.y) * 0.5f; }
                    lead = front;
                    return new Vector3(x * s, y, Mathf.Lerp(front, back, 0.19f));
                }
                Vector3 inner = On(Mathf.Max(tip * 0.095f, root + 0.15f));
                if (float.IsNaN(wingFront)) wingFront = lead;
                Vector3 outer = On(Mathf.Max(tip * 0.34f, root + (tip - root) * 0.25f));
                _plumes.Add(Plumes.Kind.Wing, inner, new Vector3(0.31f * s, 0.51f, -0.80f));
                _plumes.Add(Plumes.Kind.Wing, outer, new Vector3(0.32f * s, 0.47f, -0.82f));
                if (float.IsNaN(wingTop)) wingTop = inner.y;
                float best = w.mx.z + 0.3f; bool found = false;
                foreach (var e in wings)
                {
                    if ((e.mn.x + e.mx.x) * 0.5f * s <= 0f || e.mx.z <= best || e.mn.z < w.mn.z) continue;
                    float a = Mathf.Min(Mathf.Abs(e.mn.x), Mathf.Abs(e.mx.x)), b = Mathf.Max(Mathf.Abs(e.mn.x), Mathf.Abs(e.mx.x));
                    if (b > tip * 0.7f) continue;
                    best = e.mx.z; found = true;
                    lexAt = new Vector3(Mathf.Lerp(a, b, 0.35f) * s, (e.mn.y + e.mx.y) * 0.5f, e.mx.z - (e.mx.z - e.mn.z) * 0.08f);
                }
                if (!found)
                {
                    // blended strakes (F-16) are body, not wing: the edge of the body at wing height, a quarter of the way to the nose
                    float z = Mathf.Lerp(w.mx.z, nose, 0.25f), edge = 0f, y = inner.y;
                    foreach (Vector3 q in cloud)
                        if (Mathf.Abs(q.z - z) < 0.35f && Mathf.Abs(q.y - inner.y) < 0.35f && q.x * s > edge && q.x * s < tip * 0.4f) { edge = q.x * s; y = q.y; }
                    if (edge > 0.2f) lexAt = new Vector3(edge * 0.9f * s, y, z);
                }
                _plumes.Add(Plumes.Kind.Lex, lexAt, new Vector3(0.32f * s, 0.32f, -0.89f));
            }

            /// <summary>Station (cockpit-frame z) where the cumulative exposed forward drag of the parts, counted from the
            /// nose aft, reaches 85% of the total: roughly the jet's maximum cross-section by the game's drag model.</summary>
            private static float DragStation(AircraftScript ac, Transform ck, float zMin, float zMax, float span)
            {
                var items = new List<(float z, float f)>();
                float total = 0f;
                foreach (Assets.Scripts.Craft.Parts.PartScript ps in ac.GetComponentsInChildren<Assets.Scripts.Craft.Parts.PartScript>())
                {
                    float f = 0f;
                    try { f = ps.Part?.PartDrag?.GetDrag(Assets.Scripts.Craft.Parts.PartDrag.DragDirection.Forward) ?? 0f; } catch { }
                    if (f <= 0f || float.IsNaN(f)) continue;
                    // the fuselage only: no stores, pylons, gear, and nothing far out on the wings or tail
                    string id = "";
                    try { id = ps.Part?.PartType?.PartTypeId ?? ""; } catch { }
                    if (id.Contains("Missile") || id.Contains("Bomb") || id.Contains("Pylon") || id.Contains("Detacher") || id.Contains("FuelTank")
                        || id.Contains("Gun") || id.Contains("Rocket") || id.Contains("Wheel") || id.Contains("Gear") || id.Contains("Flare") || id.Contains("Chaff")) continue;
                    Vector3 lp = ck.InverseTransformPoint(ps.transform.position);
                    float z = lp.z;
                    if (z < zMin - 1f || z > zMax + 1f || Mathf.Abs(lp.x) > span * 0.2f) continue;
                    items.Add((z, f)); total += f;
                }
                if (items.Count < 3 || total <= 0f) return float.NaN;
                items.Sort((a, b) => b.z.CompareTo(a.z)); // nose first
                float acc = 0f;
                foreach (var it in items)
                {
                    acc += it.f;
                    if (acc >= total * 0.75f)
                    {
                        ModLog.Log?.LogInfo($"Vapor: drag model puts the max fuselage cross-section {zMax - it.z:0.0} m aft of the nose ({items.Count} fuselage parts with forward drag; cone kept 30-55% back).");
                        return it.z;
                    }
                }
                return float.NaN;
            }

            /// <summary>Surface points of one renderer's mesh in the cockpit frame: its vertices when the mesh can be read,
            /// else a 3x3x3 lattice over its box (still oriented with the part).</summary>
            private static void MeshPoints(Renderer r, Transform ck, List<Vector3> pts)
            {
                Mesh m = null;
                if (r is SkinnedMeshRenderer sk) m = sk.sharedMesh;
                else { MeshFilter mf = r.GetComponent<MeshFilter>(); if (mf != null) m = mf.sharedMesh; }
                if (m == null) return;
                Transform t = r.transform;
                if (m.isReadable)
                {
                    Vector3[] v = m.vertices;
                    int step = Mathf.Max(1, v.Length / 2500);
                    for (int i = 0; i < v.Length; i += step) pts.Add(ck.InverseTransformPoint(t.TransformPoint(v[i])));
                }
                else
                {
                    Bounds b = m.bounds;
                    for (int ix = -1; ix <= 1; ix++)
                        for (int iy = -1; iy <= 1; iy++)
                            for (int iz = -1; iz <= 1; iz++)
                                pts.Add(ck.InverseTransformPoint(t.TransformPoint(b.center + Vector3.Scale(b.extents, new Vector3(ix, iy, iz)))));
                }
            }

            /// <summary>The model's cross-section at station z: in each of 72 directions round the body's middle,
            /// the outermost model point within a thin slice.</summary>
            private static void SliceOutline(List<Vector3> cloud, float z, float maxR, List<Vector3> pts, List<Vector3> nrm)
            {
                var slice = new List<Vector3>();
                for (float half = 0.3f; half <= 1.2f && slice.Count < 40; half *= 2f)
                {
                    slice.Clear();
                    foreach (Vector3 q in cloud) if (Mathf.Abs(q.z - z) < half) slice.Add(q);
                }
                if (slice.Count < 12) return;
                // middle: between spine and belly near the centreline
                float ylo = float.MaxValue, yhi = float.MinValue;
                foreach (Vector3 q in slice) if (Mathf.Abs(q.x) < 0.7f) { ylo = Mathf.Min(ylo, q.y); yhi = Mathf.Max(yhi, q.y); }
                if (ylo > yhi) { foreach (Vector3 q in slice) { ylo = Mathf.Min(ylo, q.y); yhi = Mathf.Max(yhi, q.y); } }
                Vector2 c = new Vector2(0f, (ylo + yhi) * 0.5f);
                const int bins = 72;
                var best = new float[bins]; var at = new Vector3[bins];
                foreach (Vector3 q in slice)
                {
                    Vector2 d = new Vector2(q.x, q.y) - c;
                    float rr = d.magnitude;
                    if (rr > maxR || rr < 0.05f) continue;
                    int k = ((int)Mathf.Floor((Mathf.Atan2(d.y, d.x) + Mathf.PI) / (Mathf.PI * 2f) * bins)) % bins;
                    if (rr > best[k]) { best[k] = rr; at[k] = new Vector3(q.x, q.y, z); }
                }
                for (int k = 0; k < bins; k++)
                {
                    if (best[k] <= 0f) continue;
                    Vector2 d = new Vector2(at[k].x, at[k].y) - c;
                    pts.Add(at[k]); nrm.Add(new Vector3(d.x, d.y, 0f).normalized);
                }
            }

            /// <summary>Nearest hit on this aircraft's own colliders along a ray (world space).</summary>
            private static bool Hit(AircraftScript ac, Vector3 from, Vector3 dir, float len, out Vector3 point)
            {
                point = default; float best = float.MaxValue;
                foreach (RaycastHit h in Physics.RaycastAll(from, dir, len, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (h.collider == null || h.distance >= best) continue;
                    if (h.collider.GetComponentInParent<AircraftScript>() != ac) continue;
                    best = h.distance; point = h.point;
                }
                return best < float.MaxValue;
            }

            /// <summary>Straight down (cockpit frame) onto the airframe at x,z; the hit in the cockpit frame.</summary>
            private static bool Down(AircraftScript ac, Transform ck, float x, float z, float fromY, float len, out Vector3 local)
            {
                local = default;
                if (!Hit(ac, ck.TransformPoint(new Vector3(x, fromY, z)), -ck.up, len, out Vector3 w)) return false;
                local = ck.InverseTransformPoint(w);
                return true;
            }

            /// <summary>The airframe's cross-section outline at station z: rays from all round, aimed at the body's middle.</summary>
            private static void Outline(AircraftScript ac, Transform ck, float z, float yGuess, float reach, float maxR, List<Vector3> pts, List<Vector3> nrm)
            {
                // centre: halfway between the spine and the belly at x = 0
                float yc = yGuess;
                if (Hit(ac, ck.TransformPoint(new Vector3(0f, yGuess + reach, z)), -ck.up, reach * 2f, out Vector3 top)
                    && Hit(ac, ck.TransformPoint(new Vector3(0f, yGuess - reach, z)), ck.up, reach * 2f, out Vector3 bot))
                    yc = (ck.InverseTransformPoint(top).y + ck.InverseTransformPoint(bot).y) * 0.5f;
                Vector3 c = new Vector3(0f, yc, z);
                const int n = 72;
                for (int i = 0; i < n; i++)
                {
                    float a = i * Mathf.PI * 2f / n;
                    Vector3 dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                    if (!Hit(ac, ck.TransformPoint(c + dir * reach), ck.TransformDirection(-dir), reach, out Vector3 w)) continue;
                    Vector3 l = ck.InverseTransformPoint(w);
                    Vector2 r = new Vector2(l.x - c.x, l.y - c.y);
                    if (r.magnitude > maxR) continue;
                    pts.Add(l); nrm.Add(r.sqrMagnitude > 1e-4f ? new Vector3(r.x, r.y, 0f).normalized : dir);
                }
            }

            private static void Ellipse(Vector3 c, float rx, float ry, List<Vector3> pts, List<Vector3> nrm)
            {
                pts.Clear(); nrm.Clear();
                for (int i = 0; i < 48; i++)
                {
                    float a = i * Mathf.PI * 2f / 48f;
                    var d = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                    pts.Add(c + new Vector3(d.x * rx, d.y * ry, 0f)); nrm.Add(d);
                }
            }

            /// <summary>A particle system fed by hand (Emit) from traced points; local to the jet.</summary>
            /// <summary>One cone-shaped cloud: thin where it starts (ZFront), widest at its flat rear face (ZRear).
            /// RF / RR are the airframe's outline radii round the centre at each end, in Bins directions.</summary>
            private sealed class Cone
            {
                public const int Bins = 72;
                public float ZFront, ZRear, Flare, MaxRadius;
                public Vector3 CF, CR;
                public float[] RF, RR;
            }

            private static Cone BuildCone(List<Vector3> cloud, AircraftScript ac, Transform ck, float zFront, float zRear, float yMid,
                float reach, float maxR, float fallbackR, float flare)
            {
                var c = new Cone { ZFront = zFront, ZRear = zRear, Flare = flare };
                c.RF = Radii(cloud, ac, ck, zFront, yMid, reach, maxR, fallbackR * 0.7f, out c.CF);
                c.RR = Radii(cloud, ac, ck, zRear, yMid, reach, maxR, fallbackR, out c.CR);
                foreach (float r in c.RR) c.MaxRadius = Mathf.Max(c.MaxRadius, r + flare);
                return c;
            }

            /// <summary>The airframe's outline at station z as a smooth, left-right symmetric radius in each direction
            /// round the body's middle.</summary>
            private static float[] Radii(List<Vector3> cloud, AircraftScript ac, Transform ck, float z, float yMid, float reach,
                float maxR, float fallbackR, out Vector3 centre)
            {
                const int n = Cone.Bins;
                var pts = new List<Vector3>(); var nrm = new List<Vector3>();
                SliceOutline(cloud, z, maxR, pts, nrm);
                if (pts.Count < 10) { pts.Clear(); nrm.Clear(); Outline(ac, ck, z, yMid, reach, maxR, pts, nrm); }
                if (pts.Count < 10) Ellipse(new Vector3(0f, yMid, z), fallbackR, fallbackR * 0.7f, pts, nrm);
                float ylo = float.MaxValue, yhi = float.MinValue;
                foreach (Vector3 q in pts) if (Mathf.Abs(q.x) < 0.7f) { ylo = Mathf.Min(ylo, q.y); yhi = Mathf.Max(yhi, q.y); }
                if (ylo > yhi) foreach (Vector3 q in pts) { ylo = Mathf.Min(ylo, q.y); yhi = Mathf.Max(yhi, q.y); }
                centre = new Vector3(0f, (ylo + yhi) * 0.5f, z);
                var raw = new float[n];
                foreach (Vector3 q in pts)
                {
                    float dx = q.x, dy = q.y - centre.y, rr = Mathf.Sqrt(dx * dx + dy * dy);
                    if (rr < 0.05f) continue;
                    int k = ((int)Mathf.Floor((Mathf.Atan2(dy, dx) + Mathf.PI) / (Mathf.PI * 2f) * n) % n + n) % n;
                    if (rr > raw[k]) raw[k] = rr;
                }
                var r = new float[n];
                for (int k = 0; k < n; k++)
                {
                    if (raw[k] > 0f) { r[k] = raw[k]; continue; }
                    // empty direction: blend the nearest filled ones on each side
                    int a = 1, b = 1;
                    while (a < n && raw[((k - a) % n + n) % n] <= 0f) a++;
                    while (b < n && raw[(k + b) % n] <= 0f) b++;
                    r[k] = a >= n ? fallbackR : Mathf.Lerp(raw[((k - a) % n + n) % n], raw[(k + b) % n], a / (float)(a + b));
                }
                for (int k = 0; k < n / 2; k++)   // same on both sides
                {
                    int m = ((n / 2 - 1 - k) % n + n) % n;
                    float v = (r[k] + r[m]) * 0.5f; r[k] = v; r[m] = v;
                }
                for (int pass = 0; pass < 3; pass++)   // round off the corners
                {
                    var t = (float[])r.Clone();
                    for (int k = 0; k < n; k++) r[k] = (t[(k + n - 1) % n] + 2f * t[k] + t[(k + 1) % n]) * 0.25f;
                }
                for (int k = 0; k < n; k++) r[k] = Mathf.Max(r[k], 0.3f);
                return r;
            }

            /// <summary>Fills a cone-shaped cloud: each puff starts on the cone's forward surface and streams straight aft
            /// until it reaches the flat rear face, where it ends at full strength. So the cloud is thin at the front,
            /// solid and widest at the back, and cut off sharply there.</summary>
            private static void EmitCone(ParticleSystem ps, Cone c, float rate, ref float carry, int cap, float speed, Color col)
            {
                if (ps == null || c == null) return;
                var main = ps.main; main.maxParticles = cap;
                if (rate < 1f) { carry = 0f; return; }
                carry += rate * Time.deltaTime;
                int n = Mathf.Min((int)carry, 600); carry -= (int)carry;
                float len = c.ZFront - c.ZRear;
                var ep = new ParticleSystem.EmitParams();
                for (int i = 0; i < n; i++)
                {
                    float s = Mathf.Pow(UnityEngine.Random.value, 0.85f);   // 0 = at the skin where the cloud starts, 1 = rim of the rear face
                    float fb = UnityEngine.Random.value * Cone.Bins;
                    float ang = fb / Cone.Bins * Mathf.PI * 2f - Mathf.PI;
                    float g = fb - 0.5f; if (g < 0f) g += Cone.Bins;
                    int k0 = (int)g % Cone.Bins, k1 = (k0 + 1) % Cone.Bins; float f = g - Mathf.Floor(g);
                    float rf = Mathf.Lerp(c.RF[k0], c.RF[k1], f) * 0.85f;
                    float rr = Mathf.Lerp(c.RR[k0], c.RR[k1], f) + c.Flare;
                    var dir = new Vector3(Mathf.Cos(ang), Mathf.Sin(ang), 0f);
                    Vector3 at = Vector3.Lerp(c.CF, c.CR, s);
                    at.z = c.ZFront - len * s + UnityEngine.Random.Range(-0.15f, 0.15f);
                    ep.position = at + dir * (Mathf.Lerp(rf, rr, s) + UnityEngine.Random.Range(-0.12f, 0.12f));
                    float remain = Mathf.Max(0f, at.z - c.ZRear);
                    float v = speed * UnityEngine.Random.Range(0.85f, 1.15f);
                    float life = Mathf.Max(0.06f, remain / v);
                    ep.velocity = new Vector3(0f, 0f, -remain / life) + dir * UnityEngine.Random.Range(0f, 0.5f);
                    ep.startLifetime = life;
                    ep.startSize = c.Flare * UnityEngine.Random.Range(0.32f, 0.55f) * Mathf.Lerp(0.6f, 1.1f, s);
                    ep.rotation = UnityEngine.Random.Range(0f, 360f);
                    ep.startColor = col;
                    ps.Emit(ep, 1);
                }
            }

            private static ParticleSystem MakeShell(Transform parent, Material mat, string name, float lifeMin, float lifeMax, bool cone)
            {
                var ps = NewSystem(parent, mat, name, Vector3.zero, Quaternion.identity, false);
                var main = ps.main;
                main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
                var sh = ps.shape; sh.enabled = false;
                var sz = ps.sizeOverLifetime; sz.enabled = true;
                sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.5f));
                var col = ps.colorOverLifetime;
                var grad = new Gradient();
                if (cone)
                {
                    // a cone cloud's puffs build up as they stream aft and end at full strength: the flat rear face
                    sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.8f, 1f, 1.1f));
                    grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                                 new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.55f, 0.25f), new GradientAlphaKey(1f, 0.8f), new GradientAlphaKey(1f, 1f) });
                }
                else   // sharp, bright front edge, fading aft
                    grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                                 new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.06f), new GradientAlphaKey(0.35f, 0.5f), new GradientAlphaKey(0f, 1f) });
                col.color = grad;
                return ps;
            }

            /// <summary>Emits from random traced points, a little off the skin, flowing aft (and slightly outward).</summary>
            private static void EmitShell(ParticleSystem ps, List<Vector3> pts, List<Vector3> nrm, float rate, ref float carry, int cap,
                float offset, float sizeMin, float sizeMax, float aft, float outward, Color col)
            {
                if (ps == null || pts.Count == 0) return;
                var main = ps.main; main.maxParticles = cap;
                if (rate < 1f) { carry = 0f; return; }
                carry += rate * Time.deltaTime;
                int n = Mathf.Min((int)carry, 600); carry -= (int)carry;
                var ep = new ParticleSystem.EmitParams();
                for (int i = 0; i < n; i++)
                {
                    int k = UnityEngine.Random.Range(0, pts.Count);
                    Vector3 nn = nrm[k];
                    ep.position = pts[k] + nn * (offset * UnityEngine.Random.Range(0.4f, 1.6f)) + new Vector3(0f, 0f, UnityEngine.Random.Range(-0.2f, 0.2f));
                    ep.velocity = new Vector3(0f, 0f, -aft * UnityEngine.Random.Range(0.75f, 1.25f)) + nn * (outward * UnityEngine.Random.Range(0.2f, 1f));
                    ep.startSize = UnityEngine.Random.Range(sizeMin, sizeMax);
                    ep.rotation = UnityEngine.Random.Range(0f, 360f);
                    ep.startColor = col;
                    ps.Emit(ep, 1);
                }
            }

            /// <summary>A renderer's own box (not its world box, which grows as the jet turns) in the cockpit frame.</summary>
            private static void LocalBounds(Transform frame, Renderer r, out Vector3 mn, out Vector3 mx)
            {
                mn = Vector3.one * 1e9f; mx = -Vector3.one * 1e9f;
                Bounds b = r.localBounds;
                Matrix4x4 m = r.localToWorldMatrix;
                Vector3 c = b.center, e = b.extents;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 p = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                    Vector3 l = frame.InverseTransformPoint(m.MultiplyPoint3x4(p));
                    mn = Vector3.Min(mn, l); mx = Vector3.Max(mx, l);
                }
            }

            private static ParticleSystem NewSystem(Transform parent, Material mat, string name, Vector3 localPos, Quaternion localRot, bool world)
            {
                var go = new GameObject(name);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                go.transform.localRotation = localRot;
                var ps = go.AddComponent<ParticleSystem>();
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                var main = ps.main;
                main.simulationSpace = world ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
                main.playOnAwake = false;
                main.loop = true;
                main.startSpeed = 0f;
                main.gravityModifier = 0f;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                var em = ps.emission; em.rateOverTime = 0f;
                var r = go.GetComponent<ParticleSystemRenderer>();
                r.sharedMaterial = mat;
                r.renderMode = ParticleSystemRenderMode.Billboard;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.maxParticleSize = 2f;
                var col = ps.colorOverLifetime; col.enabled = true;
                var grad = new Gradient();
                grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                             new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.25f), new GradientAlphaKey(0.6f, 0.6f), new GradientAlphaKey(0f, 1f) });
                col.color = grad;
                var rot = ps.rotationOverLifetime; rot.enabled = true; rot.z = new ParticleSystem.MinMaxCurve(-0.8f, 0.8f);
                main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
                ps.Play();
                return ps;
            }

            private static ParticleSystem MakeVortex(Transform parent, Material mat, Vector3 pos, float side)
            {
                // a twisting tube streaming aft over the wing from the root leading edge
                var ps = NewSystem(parent, mat, "lex", pos, Quaternion.LookRotation(Vector3.back + Vector3.right * side * 0.12f, Vector3.up), false);
                var main = ps.main;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.12f, 0.22f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.24f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(16f, 24f);
                var rend = ps.GetComponent<ParticleSystemRenderer>();
                rend.renderMode = ParticleSystemRenderMode.Stretch; rend.velocityScale = 0.035f; rend.lengthScale = 1.5f;
                var rot0 = ps.rotationOverLifetime; rot0.enabled = false;
                var sh = ps.shape; sh.enabled = true; sh.shapeType = ParticleSystemShapeType.Cone; sh.angle = 4f; sh.radius = 0.08f; sh.radiusThickness = 0.5f;
                var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.Local;
                vel.orbitalZ = new ParticleSystem.MinMaxCurve(side * 6f); vel.radial = new ParticleSystem.MinMaxCurve(0.05f);
                vel.x = new ParticleSystem.MinMaxCurve(0f); vel.y = new ParticleSystem.MinMaxCurve(0f); vel.z = new ParticleSystem.MinMaxCurve(0f);
                var sz = ps.sizeOverLifetime; sz.enabled = true;
                sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.7f, 1f, 2.4f));
                return ps;
            }

            private static TrailRenderer MakeTip(Transform parent, Material mat, Vector3 pos)
            {
                // a smooth ribbon left hanging in the air behind the wingtip
                var go = new GameObject("tip");
                go.transform.SetParent(parent, false);
                go.transform.localPosition = pos;
                var tr = go.AddComponent<TrailRenderer>();
                tr.sharedMaterial = mat;
                tr.time = 0.7f;
                tr.minVertexDistance = 1.5f;
                tr.widthCurve = AnimationCurve.Linear(0f, 0.25f, 1f, 1.4f);
                tr.textureMode = LineTextureMode.Stretch;
                tr.alignment = LineAlignment.View;
                tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                tr.receiveShadows = false;
                tr.emitting = false;
                return tr;
            }


            public void Update(float strength, int maxParticles, Color tint, bool gamePlumes, bool player)
            {
                AircraftScript ac = _ac;
                Vector3 air = ac.Velocity - ac.WindVelocity;
                float tas = air.magnitude;
                float sos = 340f;
                try { sos = Mathf.Max(200f, ac.AtmosphereSample.SpeedOfSound); } catch { }
                float mach = tas / sos;
                Vector3 body = _ck.InverseTransformDirection(air);
                float aoa = body.z > 1f ? -Mathf.Atan2(body.y, body.z) * Mathf.Rad2Deg : 0f;
                float g = Vector3.Dot(ac.Acceleration - Physics.gravity, _ck.up) / 9.81f;
                if (float.IsNaN(g) || float.IsInfinity(g)) g = 1f;
                _g = Mathf.Lerp(_g, g, 0.15f);
                float alt = ac.Altitude;
                float hum = Mathf.Clamp01((9000f - alt) / 6000f) * strength;
                float spd = Mathf.Clamp01((tas - 40f) / 60f);

                // transonic cone: builds from M0.88, strongest M0.95-0.99, gone by M1.03
                float cone = Mathf.Clamp01((mach - 0.88f) / 0.07f) * Mathf.Clamp01((1.03f - mach) / 0.04f) * hum;
                float lex = Mathf.Max(Mathf.Clamp01((aoa - 11f) / 10f), Mathf.Clamp01((_g - 3.5f) / 3f)) * hum * spd;
                float tip = Mathf.Clamp01((_g - 3f) / 4f) * hum * spd;
                float surf = Mathf.Max(Mathf.Clamp01((_g - 5f) / 3f), cone * 0.6f) * hum * spd;

                int n = 2 + _lex.Count + _surf.Count;
                int cap = Mathf.Max(60, maxParticles / Mathf.Max(1, n));
                // the cloud flickers as the air's humidity varies
                float flick = 0.75f + 0.25f * Mathf.PerlinNoise(Time.time * 7f, _seed);
                if (gamePlumes)
                {
                    float damp = Mathf.Clamp01((9000f - alt) / 6000f);
                    float pull = Mathf.Clamp01((_g - 2f) / 1.5f) * damp * spd;
                    float overWing = pull * Mathf.Clamp01((18f - aoa) / 4f);       // the flow breaks away from the wing
                    float edge = Mathf.Max(pull, Mathf.Clamp01((aoa - 11f) / 10f) * damp * spd);
                    float boom = Mathf.Clamp01((mach - 0.88f) / 0.07f) * Mathf.Clamp01((1.03f - mach) / 0.04f) * damp * flick;
                    if (_ownVapor) { overWing = edge = boom = 0f; }
                    if (_ownVapor || _plumes.Ready())
                    {
                        if (!_ownVapor) _plumes.Emit(ac, _ck, overWing, edge, boom, strength, player ? 1f : 0.5f, tint, Time.deltaTime);
                        cone = lex = surf = 0f;                                    // the old style's clouds stay off
                    }
                }
                Color ct = tint; ct.a = 0.13f * Mathf.Clamp01(cone * 2f + 0.3f);
                EmitCone(_cone, _main, cone * flick * 6500f, ref _coneCarry, cap * 3, 14f, ct);
                ct.a = 0.10f * Mathf.Clamp01(cone * 2f + 0.3f);
                EmitCone(_coneTail, _aft, cone * flick * 2200f, ref _tailCarry, cap, 14f, ct);
                foreach (ParticleSystem p in _lex) Set(p, lex * 700f, cap, tint, 0.16f);
                Color st = tint; st.a = 0.12f * Mathf.Clamp01(surf * 2f + 0.3f);
                if (_surf.Count > 0) EmitShell(_surf[0], _surfP, _surfN, surf * 1500f, ref _surfCarry, cap * 2, 0.08f, 0.25f, 0.6f, 9f, 0.15f, st);
                // the game shifts the whole world now and then: a trail would draw a streak across the sky
                Vector3 here = _ck.position;
                bool jumped = (here - _lastPos).magnitude > tas * Time.deltaTime * 3f + 50f;
                _lastPos = here;
                foreach (TrailRenderer t in _tips)
                {
                    if (t == null) continue;
                    if (jumped) t.Clear();
                    t.emitting = tip > 0.02f;
                    Color c0 = tint; c0.a = 0.45f * tip; Color c1 = tint; c1.a = 0f;
                    t.startColor = c0; t.endColor = c1;
                }
            }

            private static void Set(ParticleSystem p, float rate, int cap, Color tint, float alpha)
            {
                if (p == null) return;
                var em = p.emission; em.rateOverTime = rate < 1f ? 0f : rate;
                var main = p.main; main.maxParticles = cap;
                var c = tint; c.a = alpha * Mathf.Clamp01(rate / 300f + 0.35f);
                main.startColor = c;
            }

            public void Destroy()
            {
                _plumes?.Release();
                if (_root != null) UnityEngine.Object.Destroy(_root);
                _root = null;
            }
        }
    }
}
