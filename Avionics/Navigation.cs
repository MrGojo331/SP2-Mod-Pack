using System;
using System.Collections.Generic;
using System.IO;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.StartLocations;
using UnityEngine;

namespace SP2Avionics
{
    internal enum SteerKind { Airfield, Carrier, Mark, Target, Site }

    internal sealed class Steerpoint
    {
        public string Name;
        public SteerKind Kind;
        public Vector3 Abs;              // absolute (floating-origin corrected) position
        public string DynamicId;         // moving start locations (carriers): position is refreshed from the game
        public Shared.MapPoint Source;   // kind Site: the other mod's entry it came from
    }

    /// <summary>
    /// GPS navigation: a steerpoint list made of the level's airfields (the game's runway start locations),
    /// carriers, and markpoints you create in flight. One steerpoint is active; the HUD, helmet, map and
    /// HSD page show its bearing, range and time to go. Markpoints are saved per level.
    /// </summary>
    internal sealed class Navigation
    {
        public readonly List<Steerpoint> Points = new List<Steerpoint>();
        public int Active { get; private set; } = -1;
        public string Event { get; private set; }
        public float EventTime { get; private set; } = -99f;

        private string _level;
        private float _nextRefresh;
        private int _markNo;
        private static string SavePath => Path.Combine(BepInEx.Paths.ConfigPath, "sp2.avionics.steerpoints.json");

        public Steerpoint Current => Active >= 0 && Active < Points.Count ? Points[Active] : null;

        private void Say(string msg) { Event = msg; EventTime = Time.time; }

        // ------------------------------------------------------------------ update
        public void Update(AircraftScript ac)
        {
            string level = CurrentLevelId();
            if (level != _level)
            {
                _level = level;
                Points.Clear();
                Active = -1;
                _markNo = 0;
                _nextRefresh = 0f;
                LoadMarks();
            }
            if (Time.time < _nextRefresh) return;
            _nextRefresh = Time.time + 1f;
            try { RefreshAirfields(); } catch (Exception ex) { AvionicsPlugin.LogOnceStatic("nav airfields", ex); }

            RefreshSites();

            // nothing chosen yet: start with the nearest airfield
            if (Active < 0 && Points.Count > 0 && ac != null)
            {
                float best = float.MaxValue;
                for (int i = 0; i < Points.Count; i++)
                {
                    float d = HorizontalDistance(ac.GlobalPosition, Points[i].Abs);
                    if (d < best) { best = d; Active = i; }
                }
            }
        }

        private static string CurrentLevelId()
        {
            try { return global::Assets.Scripts.Game.Instance?.CurrentLevel?.Id ?? ""; }
            catch { return ""; }
        }

        /// <summary>Airfields and carriers from the game's start locations (runway take-offs, deduplicated by area).</summary>
        private void RefreshAirfields()
        {
            StartLocationManagerScript slm = FlightSceneScript.Instance?.StartLocationManager;
            if (slm?.Locations == null) return;

            // carriers move: refresh their positions
            foreach (Steerpoint sp in Points)
            {
                if (sp.DynamicId == null) continue;
                DynamicStartLocationScript dyn = slm.GetDynamicLocation(sp.DynamicId);
                if (dyn != null) sp.Abs = dyn.GlobalPosition;
            }

            // airfields can go away again (a seeded island was replaced or removed): drop theirs
            for (int i = Points.Count - 1; i >= 0; i--)
            {
                if (Points[i].Kind != SteerKind.Airfield) continue;
                bool there = false;
                foreach (StartLocationData loc in slm.Locations)
                    if (loc != null && !loc.IsDynamicLocation && HorizontalDistance(loc.Position, Points[i].Abs) < 4000f) { there = true; break; }
                if (there) continue;
                Points.RemoveAt(i);
                if (Active == i) Active = -1; else if (Active > i) Active--;
            }

            foreach (StartLocationData loc in slm.Locations)
            {
                if (loc == null || loc.LocationType == StartLocationType.Temp || loc.LocationType == StartLocationType.Custom) continue;
                bool runway = loc.IsRunwayTakeoff || (loc.StartOnGround == true && (loc.Id ?? "").IndexOf("runway", StringComparison.OrdinalIgnoreCase) >= 0);
                if (!runway && !loc.IsDynamicLocation) continue;
                if (loc.Id == "_SpawnTarget") continue;

                Vector3 pos = loc.Position;
                if (loc.IsDynamicLocation)
                {
                    DynamicStartLocationScript dyn = slm.GetDynamicLocation(loc.DynamicLocationId);
                    if (dyn == null) continue;
                    pos = dyn.GlobalPosition;
                    if (Points.Exists(p => p.DynamicId == loc.DynamicLocationId)) continue;
                }
                else if (Points.Exists(p => p.Kind == SteerKind.Airfield && HorizontalDistance(p.Abs, pos) < 4000f)) continue;

                string name = !string.IsNullOrEmpty(loc.AreaName) ? loc.AreaName : !string.IsNullOrEmpty(loc.DisplayName) ? loc.DisplayName : loc.Id;
                // keep the airfields first, markpoints after them
                int insertAt = Points.FindIndex(p => p.Kind == SteerKind.Mark || p.Kind == SteerKind.Target);
                var sp2 = new Steerpoint
                {
                    Name = Clean(name),
                    Kind = loc.IsDynamicLocation ? SteerKind.Carrier : SteerKind.Airfield,
                    Abs = pos,
                    DynamicId = loc.IsDynamicLocation ? loc.DynamicLocationId : null,
                };
                if (insertAt < 0) Points.Add(sp2);
                else
                {
                    Points.Insert(insertAt, sp2);
                    if (Active >= insertAt) Active++;
                }
            }
        }

        /// <summary>Places offered by other mods (the seeded islands' target sites). They go when the other mod takes them back.</summary>
        private void RefreshSites()
        {
            for (int i = Points.Count - 1; i >= 0; i--)
            {
                if (Points[i].Source == null || Shared.MapPoints.Contains(Points[i].Source)) continue;
                Points.RemoveAt(i);
                if (Active == i) Active = -1; else if (Active > i) Active--;
            }
            foreach (Shared.MapPoint m in Shared.MapPoints)
                if (!Points.Exists(p => p.Source == m)) Points.Add(new Steerpoint { Name = Clean(m.Name), Kind = SteerKind.Site, Abs = m.Abs, Source = m });
            if (Shared.WantedMapPoint == null) return;
            int at = Points.FindIndex(p => p.Source == Shared.WantedMapPoint);
            Shared.WantedMapPoint = null;
            if (at >= 0) Select(at);
        }

        private static string Clean(string s)
        {
            s = (s ?? "").Trim().ToUpperInvariant();
            return s.Length > 14 ? s.Substring(0, 14) : s;
        }

        // ------------------------------------------------------------------ commands
        public void Next(int dir)
        {
            if (Points.Count == 0) { Say("NO STEERPOINTS"); return; }
            Active = Active < 0 ? 0 : (Active + dir + Points.Count) % Points.Count;
            Say($"STPT {Active + 1} {Current.Name}");
        }

        /// <summary>Markpoint: the target's position if one is given, else the ground under the jet.</summary>
        public void Mark(AircraftScript ac, Vector3? targetWorld)
        {
            if (ac == null) return;
            Vector3 toAbs = ac.GlobalPosition - ac.Position;
            Vector3 world;
            SteerKind kind;
            if (targetWorld.HasValue) { world = targetWorld.Value; kind = SteerKind.Target; }
            else
            {
                world = ac.Position;
                if (Physics.Raycast(ac.Position + Vector3.up * 5f, Vector3.down, out RaycastHit hit, 20000f, 1 << 20)) world = hit.point;
                kind = SteerKind.Mark;
            }
            _markNo++;
            Points.Add(new Steerpoint { Name = (kind == SteerKind.Target ? "TGT MK " : "MARK ") + _markNo, Kind = kind, Abs = world + toAbs });
            Active = Points.Count - 1;
            Say($"STPT {Active + 1} {Current.Name}");
            SaveMarks();
        }

        /// <summary>Markpoint at an absolute position picked on the full map.</summary>
        public void MarkAt(Vector3 abs)
        {
            _markNo++;
            Points.Add(new Steerpoint { Name = "MAP MK " + _markNo, Kind = SteerKind.Mark, Abs = abs });
            Active = Points.Count - 1;
            Say($"STPT {Active + 1} {Current.Name}");
            SaveMarks();
        }

        /// <summary>Makes steerpoint i the active one.</summary>
        public void Select(int i)
        {
            if (i < 0 || i >= Points.Count) return;
            Active = i;
            Say($"STPT {Active + 1} {Current.Name}");
        }

        /// <summary>Deletes the active steerpoint if it is a markpoint (airfields can't be deleted).</summary>
        public void DeleteActive()
        {
            Steerpoint sp = Current;
            if (sp == null) return;
            if (sp.Kind != SteerKind.Mark && sp.Kind != SteerKind.Target) { Say("CAN'T DELETE " + sp.Name); return; }
            Points.RemoveAt(Active);
            if (Active >= Points.Count) Active = Points.Count - 1;
            Say("DELETED " + sp.Name);
            SaveMarks();
        }

        // ------------------------------------------------------------------ geometry
        public static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>True bearing in degrees from a to b (0 = north = +Z).</summary>
        public static float Bearing(Vector3 a, Vector3 b) => Mathf.Repeat(Mathf.Atan2(b.x - a.x, b.z - a.z) * Mathf.Rad2Deg, 360f);

        /// <summary>Time to go in seconds at the current ground speed along the line to the steerpoint, or -1.</summary>
        public static float TimeToGo(AircraftScript ac, Vector3 abs)
        {
            Vector3 d = abs - ac.GlobalPosition; d.y = 0f;
            float dist = d.magnitude;
            if (dist < 1f) return 0f;
            float closing = Vector3.Dot(new Vector3(ac.Velocity.x, 0f, ac.Velocity.z), d / dist);
            return closing > 5f ? dist / closing : -1f;
        }

        public static string Clock(float s)
        {
            if (s < 0f) return "--:--";
            int t = Mathf.RoundToInt(s);
            return t >= 3600 ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : $"{t / 60:00}:{t % 60:00}";
        }

        /// <summary>
        /// GPS readout. SimplePlanes 2's world is flat, so its "latitude / longitude" are metres north / east of the
        /// map origin (that is what the game's own Latitude/Longitude Funky Trees inputs give). Shown here as degrees
        /// and minutes at 1852 m per minute of arc, like a real GPS page.
        /// </summary>
        public static string Coordinates(Vector3 abs)
        {
            return Dm(abs.z, 'N', 'S') + "  " + Dm(abs.x, 'E', 'W');
        }

        private static string Dm(float metres, char pos, char neg)
        {
            float minutes = Mathf.Abs(metres) / 1852f;
            int deg = Mathf.FloorToInt(minutes / 60f);
            float min = minutes - deg * 60f;
            return $"{(metres >= 0f ? pos : neg)}{deg:00}\u00B0{min:00.000}'";
        }

        // ------------------------------------------------------------------ persistence (markpoints, per level)
        [Serializable] private class SavedMark { public string level; public string name; public int kind; public float x, y, z; }
        [Serializable] private class SaveFile { public List<SavedMark> marks = new List<SavedMark>(); }

        private SaveFile ReadFile()
        {
            try
            {
                if (File.Exists(SavePath)) return JsonUtility.FromJson<SaveFile>(File.ReadAllText(SavePath)) ?? new SaveFile();
            }
            catch (Exception ex) { AvionicsPlugin.Log?.LogWarning("Steerpoints file unreadable: " + ex.Message); }
            return new SaveFile();
        }

        private void LoadMarks()
        {
            if (string.IsNullOrEmpty(_level)) return;
            foreach (SavedMark m in ReadFile().marks)
            {
                if (m.level != _level) continue;
                Points.Add(new Steerpoint { Name = m.name, Kind = (SteerKind)m.kind, Abs = new Vector3(m.x, m.y, m.z) });
                _markNo++;
            }
        }

        private void SaveMarks()
        {
            if (string.IsNullOrEmpty(_level)) return;
            try
            {
                SaveFile f = ReadFile();
                f.marks.RemoveAll(m => m.level == _level);
                foreach (Steerpoint sp in Points)
                {
                    if (sp.Kind != SteerKind.Mark && sp.Kind != SteerKind.Target) continue;
                    f.marks.Add(new SavedMark { level = _level, name = sp.Name, kind = (int)sp.Kind, x = sp.Abs.x, y = sp.Abs.y, z = sp.Abs.z });
                }
                File.WriteAllText(SavePath, JsonUtility.ToJson(f, true));
            }
            catch (Exception ex) { AvionicsPlugin.Log?.LogWarning("Could not save steerpoints: " + ex.Message); }
        }
    }
}
