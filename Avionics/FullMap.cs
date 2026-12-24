using System;
using System.Collections.Generic;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics
{
    /// <summary>
    /// Full-screen tactical map: real terrain from a top-down camera, pan (drag) and zoom (wheel),
    /// your track, contacts, threats and steerpoints. Right-click drops a markpoint; click a
    /// steerpoint to make it active. With the Mod Menu installed, ground units can be placed by clicking. Drawn in the game's own UI style (GameUi).
    /// </summary>
    public partial class AvionicsPlugin
    {
        private ConfigEntry<Key> _keyFullMap;
        private ConfigEntry<int> _fullMapRes;
        private ConfigEntry<bool> _fullMapLabels;

        private bool _fmOpen, _fmFollow = true, _fmDragging, _fmBlocked;
        private float _fmHalf = 20000f;                 // half-width of the view, metres
        private Vector2 _fmOffset;                      // view centre minus jet, metres (x = east, y = north)
        private Vector2 _fmDragStart, _fmOffsetStart;
        private MapTerrain _fmTerrain;
        private float _fmNextPan;
        private CursorLockMode _fmSavedLock;
        private bool _fmSavedVisible;
        private Rect _fmMapRect;
        private Vector2 _fmStpScroll;
        private bool _fmPlacing, _fmMoved;               // placing ground units; the mouse moved since the press

        private const float FmMinHalf = 1000f, FmMaxHalf = 100000f;

        private void BindFullMap(string sec, string note, string me)
        {
            _keyFullMap = Config.Bind(sec, "FullMap", Key.M, "Open / close the full-screen map" + note);
            _fullMapRes = Config.Bind("Map", "FullMapResolution", 1536, "Terrain image size (pixels) for the full-screen map");
            _fullMapLabels = Config.Bind("Map", "FullMapLabels", true, "Show names next to aircraft on the full-screen map");
            Shared.RegisterKey(me, "Full map", _keyFullMap);
        }

        private void ToggleFullMap()
        {
            if (_fmOpen) CloseFullMap();
            else if (_ac != null && !_multiplayerBlocked && !Shared.BlockCameraMouse)   // not over another mod's window
            {
                _fmOpen = true;
                _fmFollow = true;
                _fmOffset = Vector2.zero;
                _fmSavedLock = Cursor.lockState;
                _fmSavedVisible = Cursor.visible;
                Shared.BlockCameraMouse = true;
                _fmBlocked = true;
                GameUi.HideGameHud("fullmap", true);
            }
        }

        /// <summary>From the Mod Menu's "Place on the map" button.</summary>
        private void OpenMapPlacing()
        {
            if (!_fmOpen) ToggleFullMap();
            if (_fmOpen) SetPlacing(true);
        }

        private void SetPlacing(bool on)
        {
            if (on && Shared.MapPlacer == null) on = false;
            if (on) Shared.MapPlacer.Begin();
            _fmPlacing = on;
            GUIUtility.keyboardControl = 0;
            Shared.BlockGameKeyboard = false;
        }

        private void CloseFullMap()
        {
            if (!_fmOpen) return;
            _fmOpen = false;
            _fmDragging = false;
            SetPlacing(false);
            if (_fmBlocked) { Shared.BlockCameraMouse = false; _fmBlocked = false; }
            GameUi.HideGameHud("fullmap", false);
            Cursor.lockState = _fmSavedLock;
            Cursor.visible = _fmSavedVisible;
            if (_fmTerrain != null) { _fmTerrain.Destroy(); _fmTerrain = null; }
        }

        /// <summary>Call from Update.</summary>
        private void FullMapUpdate()
        {
            if (!_fmOpen) return;
            if (_ac == null || _ac.MainCockpit == null) { CloseFullMap(); return; }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (_fmPlacing) Shared.BlockGameKeyboard = GUIUtility.keyboardControl != 0;   // typing in the unit search box
            if (_fmFollow) _fmOffset = Vector2.zero;
            if (!_mapTerrain.Value) return;
            if (_fmTerrain == null) _fmTerrain = new MapTerrain();
            Vector3 off = new Vector3(_fmOffset.x, 0f, _fmOffset.y);
            float seaLevelWorldY = _ac.Position.y - _ac.Altitude;
            // dragged past the edge of the image: take a new one now, not only when the button is released
            if (_fmTerrain.HasImage && Time.unscaledTime > _fmNextPan)
            {
                Vector3 gap = _ac.GlobalPosition + off - _fmTerrain.CaptureCenterAbs;
                if (Mathf.Max(Mathf.Abs(gap.x), Mathf.Abs(gap.z)) + _fmHalf > _fmTerrain.CaptureHalfSize) { _fmTerrain.RefreshSoon(); _fmNextPan = Time.unscaledTime + 0.12f; }
            }
            // capture a little more than the view so panning between refreshes stays covered
            _fmTerrain.Update(_ac.Position + off, _ac.GlobalPosition + off, seaLevelWorldY, _fmHalf * 1.25f,
                Mathf.Max(0.25f, _mapTerrainRefresh.Value * 2f), _fullMapRes.Value);
        }

        // ------------------------------------------------------------------ GUI
        /// <summary>Call from OnGUI for every event type (input and drawing).</summary>
        private void FullMapGui()
        {
            if (!_fmOpen || _ac == null || _ac.MainCockpit == null) return;
            GameUi.Begin();
            try { FullMapWindow(Event.current); }
            catch (Exception ex) { LogOnce("full map", ex); }
            finally { GameUi.End(); }
        }

        private void FullMapWindow(Event e)
        {
            Rect panel = new Rect(30f, 30f, Screen.width - 60f, Screen.height - 60f);
            Rect content = GameUi.Panel(panel, "Tactical Map");
            if (GameUi.CloseButton(panel)) { CloseFullMap(); return; }

            const float side = 270f;
            float size = Mathf.Min(content.height, content.width - side - 12f);
            _fmMapRect = new Rect(content.x, content.y + (content.height - size) / 2f, size, size);
            Rect bar = new Rect(_fmMapRect.xMax + 12f, content.y, content.xMax - _fmMapRect.xMax - 12f, content.height);

            Vector3 meAbs = _ac.GlobalPosition;
            Vector3 viewAbs = meAbs + new Vector3(_fmOffset.x, 0f, _fmOffset.y);
            float scale = (size / 2f) / _fmHalf;              // px per metre
            Vector2 mid = _fmMapRect.center;

            // --- input on the map
            Vector2 m = e.mousePosition;
            bool over = _fmMapRect.Contains(m);
            if (over && e.type == EventType.ScrollWheel)
            {
                Vector3 before = ScreenToAbs(m, mid, viewAbs, scale);
                _fmHalf = Mathf.Clamp(_fmHalf * (e.delta.y > 0 ? 1.2f : 1f / 1.2f), FmMinHalf, FmMaxHalf);
                // zoom about the cursor
                float s2 = (size / 2f) / _fmHalf;
                Vector3 after = ScreenToAbs(m, mid, viewAbs, s2);
                _fmOffset += new Vector2(before.x - after.x, before.z - after.z);
                if (_fmOffset.sqrMagnitude > 1f) _fmFollow = false;
                e.Use();
            }
            else if (over && e.type == EventType.MouseDown && e.button == 0)
            {
                GUIUtility.keyboardControl = 0;
                _fmMoved = false;
                int hit = _fmPlacing ? -1 : SteerpointAt(m, mid, viewAbs, scale);
                if (hit >= 0) _nav.Select(hit);
                else { _fmDragging = true; _fmDragStart = m; _fmOffsetStart = _fmOffset; }
                e.Use();
            }
            else if (_fmDragging && e.type == EventType.MouseDrag)
            {
                if (!_fmMoved && (m - _fmDragStart).sqrMagnitude > 25f) { _fmMoved = true; _fmFollow = false; }
                Vector2 d = (m - _fmDragStart) / scale;
                if (_fmMoved) _fmOffset = _fmOffsetStart + new Vector2(-d.x, d.y);
                e.Use();
            }
            else if (e.type == EventType.MouseUp && e.button == 0)
            {
                // a click that didn't drag the map places a unit
                if (_fmDragging && !_fmMoved && _fmPlacing && over) Shared.MapPlacer?.Place(ScreenToAbs(m, mid, viewAbs, scale));
                else if (_fmDragging && _fmMoved) _fmTerrain?.RefreshSoon();
                _fmDragging = false;
                _fmMoved = false;
            }
            else if (over && e.type == EventType.MouseDown && e.button == 1)
            {
                Vector3 abs = ScreenToAbs(m, mid, viewAbs, scale);
                abs.y = GroundHeightAbs(abs);
                if (e.shift) TeleportTo(abs);
                else if (_fmPlacing) Shared.MapPlacer?.RemoveNear(abs, 14f / scale);
                else _nav.MarkAt(abs);
                e.Use();
            }

            if (e.type == EventType.Repaint) DrawFullMap(mid, viewAbs, scale, over ? m : (Vector2?)null);
            FullMapSidebar(bar, viewAbs, over ? ScreenToAbs(m, mid, viewAbs, scale) : (Vector3?)null);
        }

        private static Vector3 ScreenToAbs(Vector2 p, Vector2 mid, Vector3 viewAbs, float scale) =>
            viewAbs + new Vector3((p.x - mid.x) / scale, 0f, -(p.y - mid.y) / scale);

        private static Vector2 AbsToScreen(Vector3 abs, Vector2 mid, Vector3 viewAbs, float scale) =>
            mid + new Vector2(abs.x - viewAbs.x, -(abs.z - viewAbs.z)) * scale;

        private int SteerpointAt(Vector2 m, Vector2 mid, Vector3 viewAbs, float scale)
        {
            for (int i = 0; i < _nav.Points.Count; i++)
                if ((AbsToScreen(_nav.Points[i].Abs, mid, viewAbs, scale) - m).sqrMagnitude < 100f) return i;
            return -1;
        }

        private static readonly System.Reflection.MethodInfo TeleportMethod =
            HarmonyLib.AccessTools.Method(typeof(Assets.Scripts.Craft.AircraftScript), "Teleport", new[] { typeof(Vector3) });

        /// <summary>Shift + right-click: move the jet over the clicked point, same heading and speed, at least 500 m above the ground.</summary>
        private void TeleportTo(Vector3 groundAbs)
        {
            if (Shared.Multiplayer || TeleportMethod == null) { Shared.ShowToast("Teleport isn't available here", 2.5f); return; }
            Vector3 me = _ac.GlobalPosition;
            float y = Mathf.Max(me.y, groundAbs.y + 500f);
            Vector3 delta = new Vector3(groundAbs.x - me.x, y - me.y, groundAbs.z - me.z);
            TeleportMethod.Invoke(_ac, new object[] { delta });
            _fmFollow = true;
            _fmOffset = Vector2.zero;
            _trail.Clear();
            _fmTerrain?.RefreshSoon();
            Shared.ShowToast($"Teleported {delta.magnitude / 1000f:0.0} km", 2f);
        }

        /// <summary>Terrain height under an absolute position (sea level if nothing is hit).</summary>
        private float GroundHeightAbs(Vector3 abs)
        {
            Vector3 toWorld = _ac.Position - _ac.GlobalPosition;
            Vector3 w = abs + toWorld;
            float sea = _ac.Position.y - _ac.Altitude;
            if (Physics.Raycast(new Vector3(w.x, sea + 12000f, w.z), Vector3.down, out RaycastHit hit, 14000f, 1 << 20))
                return hit.point.y - toWorld.y;
            return sea - toWorld.y;
        }

        private void DrawFullMap(Vector2 mid, Vector3 viewAbs, float scale, Vector2? mouse)
        {
            Rect r = _fmMapRect;
            Draw.Rect(r, new Color(0.05f, 0.12f, 0.2f, 1f));

            // terrain image, shifted for how far the view moved since the capture
            if (_fmTerrain != null && _fmTerrain.HasImage && _fmTerrain.Texture != null && _fmTerrain.CaptureHalfSize > 0f)
            {
                float half = _fmTerrain.CaptureHalfSize;
                Vector3 moved = viewAbs - _fmTerrain.CaptureCenterAbs;
                float uvSize = _fmHalf / half;
                Vector2 uvC = new Vector2(0.5f + moved.x / (2f * half), 0.5f + moved.z / (2f * half));
                // only the part the image covers: past its edge the last pixels would smear into stripes
                float uMin = uvC.x - uvSize / 2f, vMax = uvC.y + uvSize / 2f;
                float u0 = Mathf.Max(0f, uMin), u1 = Mathf.Min(1f, uMin + uvSize), v0 = Mathf.Max(0f, vMax - uvSize), v1 = Mathf.Min(1f, vMax);
                if (u1 > u0 && v1 > v0)
                    GUI.DrawTextureWithTexCoords(new Rect(r.x + (u0 - uMin) / uvSize * r.width, r.y + (vMax - v1) / uvSize * r.height, (u1 - u0) / uvSize * r.width, (v1 - v0) / uvSize * r.height),
                        _fmTerrain.Texture, new Rect(u0, v0, u1 - u0, v1 - v0), false);
                Draw.Rect(r, new Color(0f, 0f, 0f, 0.12f));
            }

            // Everything is drawn in screen space and clipped by hand: GUI.BeginClip bends the rotated line quads.
            {
                Vector2 c = mid;
                Vector2 P(Vector3 abs) => AbsToScreen(abs, mid, viewAbs, scale);
                bool In(Vector2 s, float inset = 10f) => s.x > r.x + inset && s.y > r.y + inset && s.x < r.xMax - inset && s.y < r.yMax - inset;
                void L(Vector2 p0, Vector2 p1, Color col, float w) { if (ClipSegment(ref p0, ref p1, r)) Draw.Line(p0, p1, col, w); }

                // grid: 1/2/5 x 10^n metres, about 8 lines across
                float step = NiceStep(_fmHalf * 2f / 8f);
                Color grid = new Color(1f, 1f, 1f, 0.10f), gridText = new Color(1f, 1f, 1f, 0.6f);
                float x0 = Mathf.Ceil((viewAbs.x - _fmHalf) / step) * step, z0 = Mathf.Ceil((viewAbs.z - _fmHalf) / step) * step;
                for (float gx = x0; gx < viewAbs.x + _fmHalf; gx += step)
                {
                    float sx = c.x + (gx - viewAbs.x) * scale;
                    if (sx > r.x + 1f && sx < r.xMax - 1f) Draw.Line(new Vector2(sx, r.y), new Vector2(sx, r.yMax), grid, 1f);
                }
                for (float gz = z0; gz < viewAbs.z + _fmHalf; gz += step)
                {
                    float sy = c.y - (gz - viewAbs.z) * scale;
                    if (sy > r.y + 1f && sy < r.yMax - 1f) Draw.Line(new Vector2(r.x, sy), new Vector2(r.xMax, sy), grid, 1f);
                }

                // track
                Color trailCol = new Color(1f, 1f, 1f, 0.75f);
                Vector2? prev = null;
                for (int i = 0; i < _trail.Count; i++)
                {
                    Vector2 s = P(_trail[i]);
                    if (prev.HasValue)
                    {
                        if ((s - prev.Value).sqrMagnitude < 9f && i < _trail.Count - 1) continue;
                        L(prev.Value, s, trailCol, 2f);
                    }
                    prev = s;
                }

                // contacts
                FlightSceneScript fs = FlightSceneScript.Instance;
                Vector3 toAbs = _ac.GlobalPosition - _ac.Position;
                if (fs?.TargetRegistry != null)
                {
                    foreach (Target t in fs.TargetRegistry.Targets)
                    {
                        if (t == null || t == _ac.Target || t.IsDead || !t.Visible) continue;
                        Vector2 s = P(t.Position + toAbs);
                        if (!In(s)) continue;
                        Color col = ContactColor(t, fs);
                        if ((t.TargetType & TargetType.Air) != 0)
                        {
                            if (!_mapShowAll.Value && !SensorKnown(t)) continue;
                            Vector3 v = t.Velocity;
                            if (v.sqrMagnitude > 25f) L(s, s + new Vector2(v.x, -v.z) * scale * 30f, new Color(col.r, col.g, col.b, 0.55f), 1.5f);   // 30 s ahead
                            AircraftSymbol(s, Mathf.Atan2(v.x, v.z), 9f, col);
                            if (_fullMapLabels.Value)
                            {
                                float dAlt = (t.Position.y - _ac.Position.y) / 1000f;
                                Draw.TextLeft(new Rect(s.x + 13f, s.y - 9f, 200f, 18f), $"{t.Name}  {(dAlt >= 0 ? "+" : "")}{dAlt:0.0} km", col, 12);
                            }
                        }
                        else if ((t.TargetType & TargetType.Ground) != 0)
                            Draw.Square(s, 4f, col, 2f);
                    }
                }

                // ground units placed with the Mod Menu: solid once they exist, faint while they wait for you to get closer
                if (Shared.MapPlacer != null)
                {
                    foreach (Shared.PlacedUnit u in Shared.MapPlacer.Units())
                    {
                        Vector2 s = P(u.Abs);
                        if (!In(s)) continue;
                        Color col = u.Waiting ? new Color(1f, 0.75f, 0.35f, 0.75f) : new Color(1f, 0.45f, 0.3f, 1f);
                        Draw.Diamond(s, 7f, col, u.Waiting ? 1.2f : 2.2f);
                        if (_fullMapLabels.Value && scale > 0.02f) Draw.TextLeft(new Rect(s.x + 11f, s.y - 9f, 200f, 18f), u.Waiting ? u.Name + " (waiting)" : u.Name, col, 11);
                    }
                    if (_fmPlacing && mouse.HasValue && !_fmMoved)
                    {
                        Vector3 at = ScreenToAbs(mouse.Value, mid, viewAbs, scale);
                        foreach (Vector3 q in Shared.MapPlacer.Preview(at))
                        {
                            Vector2 s = P(q);
                            if (In(s, 4f)) Draw.Square(s, 4f, Color.white, 1.5f);
                        }
                        float range = Shared.MapPlacer.SpawnRange();
                        bool far = Navigation.HorizontalDistance(_ac.GlobalPosition, at) > range;
                        Draw.TextLeft(new Rect(mouse.Value.x + 16f, mouse.Value.y + 10f, 320f, 18f),
                            Shared.MapPlacer.Label() + (far ? $"  (appears within {range / 1000f:0.#} km of you)" : ""), Color.white, 12);
                    }
                }

                // how far each ground radar sees you right now
                RadarRings((at, reach, col) =>
                {
                    Vector2 s = P(at + toAbs);
                    ClippedCircle(s, reach * scale, r, col, 2f);
                    Vector2 top = s + new Vector2(0f, -reach * scale - 9f);
                    if (_fullMapLabels.Value && In(top, 20f) && reach * scale > 14f) Draw.Text(top, $"sees you at {reach / 1000f:0.0} km", col, 11);
                });

                // threats
                foreach (KeyValuePair<ITargetLockSource, Threat> kv in _threats)
                {
                    Vector3? pos = GetSourcePosition(kv.Key);
                    if (!pos.HasValue) continue;
                    Vector2 s = P(pos.Value + toAbs);
                    if (!In(s)) continue;
                    Color mark = kv.Value.Search ? Yellow : Red;
                    Draw.Line(s + new Vector2(-7, -7), s + new Vector2(7, 7), mark, 3f);
                    Draw.Line(s + new Vector2(-7, 7), s + new Vector2(7, -7), mark, 3f);
                }

                // steerpoints
                Vector2 me = P(_ac.GlobalPosition);
                for (int i = 0; i < _nav.Points.Count; i++)
                {
                    Steerpoint p = _nav.Points[i];
                    Vector2 s = P(p.Abs);
                    bool active = i == _nav.Active;
                    if (active) L(me, s, new Color(0.4f, 0.9f, 1f, 0.7f), 1.5f);
                    if (!In(s)) continue;
                    Color col = active ? Cyan : new Color(0.85f, 0.92f, 1f, 0.95f);
                    if (active) Draw.Diamond(s, 9f, col, 2.5f); else Draw.Circle(s, 6f, col, 2f, 16);
                    Draw.TextLeft(new Rect(s.x + 12f, s.y - 9f, 180f, 18f), $"{i + 1}  {p.Name}", col, 12);
                }

                // the jet: filled-looking arrow with a 1-minute velocity line
                Vector3 vel = _ac.Velocity;
                if (vel.sqrMagnitude > 25f) L(me, me + new Vector2(vel.x, -vel.z) * scale * 60f, new Color(0.3f, 0.85f, 1f, 0.7f), 2f);
                if (In(me, 0f)) AircraftSymbol(me, HeadingRad, 14f, Cyan, true);

                // north arrow and scale bar
                Rect nb = new Rect(r.xMax - 44f, r.y + 10f, 32f, 42f);
                Draw.Rect(nb, new Color(0f, 0f, 0f, 0.5f));
                Draw.TextAligned(new Rect(nb.x, nb.y + 18f, nb.width, 22f), "N", Color.white, 14, TextAnchor.MiddleCenter);
                Draw.Line(new Vector2(nb.center.x, nb.y + 18f), new Vector2(nb.center.x - 6f, nb.y + 24f), Color.white, 2f);
                Draw.Line(new Vector2(nb.center.x, nb.y + 18f), new Vector2(nb.center.x + 6f, nb.y + 24f), Color.white, 2f);
                Draw.Line(new Vector2(nb.center.x, nb.y + 18f), new Vector2(nb.center.x, nb.y + 5f), Color.white, 2f);
                float barM = NiceStep(_fmHalf * 0.5f), barPx = barM * scale;
                Vector2 b0 = new Vector2(r.x + 18f, r.yMax - 18f);
                Draw.Rect(new Rect(b0.x - 8f, b0.y - 26f, barPx + 80f, 36f), new Color(0f, 0f, 0f, 0.5f));
                Draw.Line(b0, b0 + new Vector2(barPx, 0f), Color.white, 2f);
                Draw.Line(b0 + new Vector2(0f, -5f), b0 + new Vector2(0f, 4f), Color.white, 2f);
                Draw.Line(b0 + new Vector2(barPx, -5f), b0 + new Vector2(barPx, 4f), Color.white, 2f);
                Draw.TextLeft(new Rect(b0.x + barPx + 8f, b0.y - 10f, 70f, 20f), RangeLabel(barM), Color.white, 13);
                Draw.TextLeft(new Rect(b0.x, b0.y - 24f, 160f, 16f), $"grid {RangeLabel(step)}", gridText, 11);

                // cursor cross
                if (mouse.HasValue)
                {
                    Vector2 mm = mouse.Value;
                    Color cc = new Color(1f, 1f, 1f, 0.6f);
                    Draw.Line(mm + new Vector2(-12, 0), mm + new Vector2(-4, 0), cc, 1f);
                    Draw.Line(mm + new Vector2(4, 0), mm + new Vector2(12, 0), cc, 1f);
                    Draw.Line(mm + new Vector2(0, -12), mm + new Vector2(0, -4), cc, 1f);
                    Draw.Line(mm + new Vector2(0, 4), mm + new Vector2(0, 12), cc, 1f);
                }
            }

            // frame
            Color edge = new Color(1f, 1f, 1f, 0.25f);
            Draw.Line(new Vector2(r.x, r.y), new Vector2(r.xMax, r.y), edge, 1f);
            Draw.Line(new Vector2(r.xMax, r.y), new Vector2(r.xMax, r.yMax), edge, 1f);
            Draw.Line(new Vector2(r.xMax, r.yMax), new Vector2(r.x, r.yMax), edge, 1f);
            Draw.Line(new Vector2(r.x, r.yMax), new Vector2(r.x, r.y), edge, 1f);
        }

        /// <summary>Arrow-shaped aircraft symbol pointing along bearingRad (0 = north, screen up).</summary>
        private static void AircraftSymbol(Vector2 c, float bearingRad, float size, Color col, bool bold = false)
        {
            Vector2 tip = Draw.Polar(c, bearingRad, size);
            Vector2 l = Draw.Polar(c, bearingRad + 2.45f, size * 0.85f);
            Vector2 rr = Draw.Polar(c, bearingRad - 2.45f, size * 0.85f);
            Vector2 tail = Draw.Polar(c, bearingRad + Mathf.PI, size * 0.35f);
            Color sh = new Color(0f, 0f, 0f, 0.6f);
            float w = bold ? 3f : 2.2f;
            // dark outline first so it reads on snow and sea alike
            Draw.Line(tip, l, sh, w + 2f); Draw.Line(l, tail, sh, w + 2f); Draw.Line(tail, rr, sh, w + 2f); Draw.Line(rr, tip, sh, w + 2f);
            Draw.Line(tip, l, col, w); Draw.Line(l, tail, col, w); Draw.Line(tail, rr, col, w); Draw.Line(rr, tip, col, w);
            if (bold) { Draw.Line(tip, tail, col, w); }
        }

        /// <summary>Liang-Barsky: clip segment a-b to rect r. False if nothing is left.</summary>
        private static bool ClipSegment(ref Vector2 a, ref Vector2 b, Rect r)
        {
            float t0 = 0f, t1 = 1f;
            Vector2 d = b - a;
            bool Edge(float p, float q)
            {
                if (Mathf.Abs(p) < 1e-6f) return q >= 0f;
                float t = q / p;
                if (p < 0f) { if (t > t1) return false; if (t > t0) t0 = t; }
                else { if (t < t0) return false; if (t < t1) t1 = t; }
                return true;
            }
            if (!Edge(-d.x, a.x - r.x) || !Edge(d.x, r.xMax - a.x) || !Edge(-d.y, a.y - r.y) || !Edge(d.y, r.yMax - a.y)) return false;
            Vector2 a0 = a;
            a = a0 + d * t0;
            b = a0 + d * t1;
            return true;
        }

        private static float NiceStep(float raw)
        {
            float p = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(Mathf.Max(raw, 1f))));
            float f = raw / p;
            return (f < 1.5f ? 1f : f < 3.5f ? 2f : f < 7.5f ? 5f : 10f) * p;
        }

        private void FullMapSidebar(Rect bar, Vector3 viewAbs, Vector3? cursorAbs)
        {
            GUILayout.BeginArea(bar);
            Vector3 meAbs = _ac.GlobalPosition;
            bool placing = _fmPlacing && Shared.MapPlacer != null;   // fixed for this event, so the layout doesn't change halfway

            if (Shared.MapPlacer != null)
            {
                bool want = GameUi.Switch("Place ground units", placing);
                if (want != placing) SetPlacing(want);
            }

            if (!placing)
            {
            GUILayout.Label("YOUR JET", GameUi.Section);
            float hdg = Mathf.Repeat(HeadingRad * Mathf.Rad2Deg, 360f);
            float gs = new Vector3(_ac.Velocity.x, 0f, _ac.Velocity.z).magnitude * 3.6f;
            GUILayout.Label($"HDG {hdg:000}\u00B0   ALT {_ac.Altitude:0} m", GameUi.Label);
            GUILayout.Label($"GS {gs:0} km/h", GameUi.Label);
            GUILayout.Label(Navigation.Coordinates(meAbs), GameUi.Small);
            }

            GUILayout.Label("CURSOR", GameUi.Section);
            if (cursorAbs.HasValue)
            {
                Vector3 ca = cursorAbs.Value;
                float brg = Navigation.Bearing(meAbs, ca), dist = Navigation.HorizontalDistance(meAbs, ca);
                GUILayout.Label($"BRG {brg:000}\u00B0   RNG {dist / 1000f:0.0} km", GameUi.Label);
                GUILayout.Label(Navigation.Coordinates(ca), GameUi.Small);
            }
            else GUILayout.Label("Move the mouse over the map", GameUi.Small);

            GUILayout.Label("VIEW", GameUi.Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("-", GUILayout.Width(40f))) _fmHalf = Mathf.Clamp(_fmHalf * 1.5f, FmMinHalf, FmMaxHalf);
            GUILayout.Label($"{RangeLabel(_fmHalf * 2f)} across", new GUIStyle(GameUi.Label) { alignment = TextAnchor.MiddleCenter });
            if (GUILayout.Button("+", GUILayout.Width(40f))) _fmHalf = Mathf.Clamp(_fmHalf / 1.5f, FmMinHalf, FmMaxHalf);
            GUILayout.EndHorizontal();
            bool follow = GameUi.Switch("Follow my jet", _fmFollow);
            if (follow != _fmFollow) { _fmFollow = follow; if (follow) { _fmOffset = Vector2.zero; _fmTerrain?.RefreshSoon(); } }
            bool all = GameUi.Switch("Show every aircraft", _mapShowAll.Value);
            if (all != _mapShowAll.Value) _mapShowAll.Value = all;
            bool names = GameUi.Switch("Aircraft names", _fullMapLabels.Value);
            if (names != _fullMapLabels.Value) _fullMapLabels.Value = names;

            if (placing)
            {
                GUILayout.Label("GROUND UNITS", GameUi.Section);
                Shared.MapPlacer.DrawPanel();
                GUILayout.Label($"Click: place   Right-click a unit: remove   Drag: move   Wheel: zoom   {Draw.KeyName(_keyFullMap.Value)}: close", GameUi.Small);
                GUILayout.EndArea();
                return;
            }

            GUILayout.Label("STEERPOINTS", GameUi.Section);
            _fmStpScroll = GUILayout.BeginScrollView(_fmStpScroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < _nav.Points.Count; i++)
            {
                Steerpoint p = _nav.Points[i];
                float d = Navigation.HorizontalDistance(meAbs, p.Abs) / 1000f;
                if (GUILayout.Button($"{i + 1}  {p.Name}   {d:0} km", i == _nav.Active ? GameUi.ListItemOn : GameUi.ListItem))
                {
                    _nav.Select(i);
                    _fmFollow = false;
                    _fmOffset = new Vector2(p.Abs.x - meAbs.x, p.Abs.z - meAbs.z);
                    _fmTerrain?.RefreshSoon();
                }
            }
            if (_nav.Points.Count == 0) GUILayout.Label("None yet. Right-click the map to add one.", GameUi.Small);
            GUILayout.EndScrollView();
            Steerpoint cur = _nav.Current;
            GUI.enabled = cur != null && (cur.Kind == SteerKind.Mark || cur.Kind == SteerKind.Target);
            if (GUILayout.Button("Delete selected mark")) _nav.DeleteActive();
            GUI.enabled = true;

            GUILayout.Space(6f);
            GUILayout.Label($"Drag: move   Wheel: zoom   Right-click: add markpoint   Shift + right-click: teleport there   Click a point: select   {Draw.KeyName(_keyFullMap.Value)}: close", GameUi.Small);
            GUILayout.EndArea();
        }
    }
}
