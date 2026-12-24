using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts;
using Assets.Scripts.Flight;
using Assets.Scripts.Multiplayer.FlightObjects;
using Assets.Scripts.Multiplayer.ObserverConditions;
using FishNet.Observing;
using UnityEngine;

namespace SP2Avionics.Placer
{
    /// <summary>
    /// Ground units placed from SP2 Avionics' full-screen map, and units placed out of range.
    ///
    /// The game removes a world object once the player is farther away than that object's own limit, and distant terrain
    /// may not be loaded, so its height is unknown. A unit placed beyond the limit therefore waits (a marker on the map)
    /// and is put on the ground when the player comes into range.
    /// </summary>
    internal sealed partial class VehiclePlacer
    {
        private const float MaxSpawnRange = 20000f;   // terrain is certain to be loaded well beyond this
        private const float KeepRange = 40000f;       // once out, a unit stays until the player is this far away
        private const int MaxGroundUnits = 300;

        private bool _openMap;
        private FlightSceneScript _scene;
        private float _nextWaitingCheck;
        private Vector2 _mapScroll;

        /// <summary>Offers ground placing to the full map (Core passes it on, so neither mod needs the other).</summary>
        public Shared.GroundPlacer MapHook() => new Shared.GroundPlacer
        {
            Begin = () => { Catalog.LoadGround(); Formations.Load(); if (_ground == null) _ground = Catalog.Ground.FirstOrDefault(g => g.Armed); },
            DrawPanel = MapPanel,
            Place = abs => { if (_ac != null) SpawnGround(ToWorld(abs)); },
            Preview = MapPreview,
            Label = () => _ground?.Label ?? "",
            SpawnRange = () => _ground != null ? RangeOf(_ground) : 0f,
            Units = MapUnits,
            RemoveNear = RemoveNear,
        };

        // ---------------------------------------------------------------- positions
        private Vector3 ToWorld(Vector3 mapAbs)
        {
            Vector3 w = mapAbs + (Vector3)(_ac.Position - _ac.GlobalPosition);
            w.y = SeaLevel();
            return w;
        }

        private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        // ---------------------------------------------------------------- spawning now or later
        /// <summary>How close the player must be for this kind of unit to exist.</summary>
        private static float RangeOf(Catalog.GroundEntry g)
        {
            if (g.SpawnRange > 0f) return g.SpawnRange;
            if (Catalog.Validate(g) && !g.Networked) return g.SpawnRange = MaxSpawnRange;   // the game doesn't take these away
            float range = 5000f; // if the object doesn't say
            try
            {
                GameObject go = Resources.Load<GameObject>(g.Path);
                NetworkObserver obs = go != null ? go.GetComponent<NetworkObserver>() : null;
                if (obs != null && obs.GetObserverCondition<DistanceFromPlayerObserverCondition>() is DistanceFromPlayerObserverCondition c)
                {
                    float limit = Mathf.Min(c.HideDistance, c.ObserveDistance);
                    ModLog.Log?.LogInfo($"Placer: {g.Label} appears within {c.ObserveDistance:0} m, removed beyond {c.HideDistance:0} m");
                    if (limit > 0f) range = limit * 0.9f;
                }
                else ModLog.Log?.LogInfo($"Placer: {g.Label} has no range of its own, using {range:0} m");
            }
            catch (Exception ex) { ModLog.Log?.LogWarning($"Placer: range of {g.Label} unknown: {ex.Message}"); }
            return g.SpawnRange = Mathf.Min(range, MaxSpawnRange);
        }

        /// <summary>Spawns the unit if the player is close enough, otherwise leaves it waiting. False = the spawn failed.</summary>
        private bool TrySpawnUnit(Spawned s)
        {
            Vector3 world = Utility.ConvertAbsoluteToFloatingOriginPosition(s.Abs);
            s.Waiting = FlatDistance(world, _ac.Position) > RangeOf(s.Entry);
            if (s.Waiting) return true;
            if (!s.Entry.Networked) return PlaceUnit(s, world);
            var net = FlightSceneScript.Instance?.FlightSceneNetwork;
            if (net == null) { s.Waiting = true; return true; }
            // stand it on whatever is there; ships (and anything placed at sea) float at sea level, not on the seabed
            float sea = SeaLevel(), ground = GroundY(new Vector3(world.x, sea, world.z));
            world.y = float.IsNaN(ground) ? sea : Mathf.Max(ground, sea);
            s.UniqueId = UnityEngine.Random.Range(1_000_000, int.MaxValue);
            s.SpawnTime = Time.time;
            s.Found = false;
            s.Obj = null;
            try
            {
                net.SpawnFlightObject(s.Entry.Path, Utility.ConvertFloatingOriginToAbsolutePosition(world), new Vector3(0f, s.Heading, 0f), ArraySegment<byte>.Empty, s.UniqueId);
                return true;
            }
            catch (Exception ex)
            {
                Status("Spawn failed: " + ex.Message);
                ModLog.Log?.LogError("Placer: ground spawn failed: " + ex);
                return false;
            }
        }

        /// <summary>Everything but ships: put straight into the world.</summary>
        private bool PlaceUnit(Spawned s, Vector3 world)
        {
            world.y = SeaLevel();
            if (!GroundUnits.FindGround(world, out _, out _) && FlatDistance(world, _ac.Position) > 5000f) { s.Waiting = true; return true; }   // the land there isn't loaded yet
            s.SpawnTime = Time.time;
            s.Local = GroundUnits.Spawn(s.Entry.Path, s.Name, world, s.Heading, out string why);
            s.Found = s.Local != null;
            if (s.Found) return true;
            Problem($"{s.Name} can't be placed there: {why}");
            return false;
        }

        /// <summary>Keeps a unit in the world until the player is far away (the game does this for its own events too).</summary>
        private static void WidenRange(Spawned s)
        {
            try
            {
                if (s.Obj.NetworkObserver?.GetObserverCondition<DistanceFromPlayerObserverCondition>() is DistanceFromPlayerObserverCondition c)
                {
                    c.HideDistance = Mathf.Max(c.HideDistance, KeepRange);
                    c.ObserveDistance = Mathf.Max(c.ObserveDistance, KeepRange * 0.9f);
                }
            }
            catch (Exception ex) { ModLog.LogOnce("placer range", ex); }
        }

        /// <summary>True if the unit went because the player flew off, not because it was destroyed: it waits again.</summary>
        private bool LeftBehind(Spawned s) =>
            _ac != null && s.Entry != null && FlatDistance(Utility.ConvertAbsoluteToFloatingOriginPosition(s.Abs), _ac.Position) > KeepRange * 0.9f;

        private void UpdateWaiting()
        {
            // a new flight has none of the old one's objects
            FlightSceneScript scene = FlightSceneScript.Instance;
            if (!ReferenceEquals(scene, _scene))
            {
                _scene = scene;
                _spawned.RemoveAll(s => !s.Air);
                _pendingDelete.Clear();
            }
            if (_ac == null || Shared.Multiplayer || Time.time < _nextWaitingCheck) return;
            _nextWaitingCheck = Time.time + 0.5f;
            int budget = 6; // spread a big group over a few checks
            for (int i = _spawned.Count - 1; i >= 0 && budget > 0; i--)
            {
                Spawned s = _spawned[i];
                if (!s.Waiting) continue;
                if (!TrySpawnUnit(s)) { _spawned.RemoveAt(i); continue; }
                if (!s.Waiting) budget--;
            }
        }

        // ---------------------------------------------------------------- the map's side
        private IEnumerable<Vector3> MapPreview(Vector3 mapAbs)
        {
            if (_ac == null) yield break;
            Vector3 toMap = (Vector3)(_ac.GlobalPosition - _ac.Position);
            Vector3 centre = ToWorld(mapAbs);
            // a random heading is only picked on the click, so show just the centre
            if (_heading == 2) { yield return centre + toMap; yield break; }
            foreach (Vector3 p in SlotPoints(centre, HeadingFor(centre), GroundSpacingFor(_ground), false)) yield return p + toMap;
        }

        private IEnumerable<Shared.PlacedUnit> MapUnits()
        {
            if (_ac == null) yield break;
            Vector3 toMap = (Vector3)(_ac.GlobalPosition - _ac.Position);
            foreach (Spawned s in _spawned)
            {
                if (s.Air) continue;
                Vector3 world = s.Where != null ? s.Where.position : Utility.ConvertAbsoluteToFloatingOriginPosition(s.Abs);
                yield return new Shared.PlacedUnit { Abs = world + toMap, Name = s.Dead ? s.Name + " (destroyed)" : s.Name, Waiting = s.Waiting };
            }
        }

        private bool RemoveNear(Vector3 mapAbs, float radius)
        {
            if (_ac == null) return false;
            Vector3 at = ToWorld(mapAbs);
            Spawned best = null;
            float bestD = radius;
            foreach (Spawned s in _spawned)
            {
                if (s.Air) continue;
                float d = FlatDistance(s.Where != null ? s.Where.position : Utility.ConvertAbsoluteToFloatingOriginPosition(s.Abs), at);
                if (d < bestD) { bestD = d; best = s; }
            }
            if (best == null) return false;
            Delete(best);
            Status($"Removed {best.Name}");
            return true;
        }

        /// <summary>The unit picker, sized for the map's side bar.</summary>
        private void MapPanel()
        {
            Styles();
            _searchGround = Search(_searchGround);
            GUILayout.BeginHorizontal();
            int n = Catalog.GroundCategories.Length;
            if (GUILayout.Button("<", GUILayout.Width(28f))) _groundCat = (_groundCat + n - 1) % n;
            GUILayout.Label(Catalog.GroundCategories[_groundCat], new GUIStyle(_label) { alignment = TextAnchor.MiddleCenter });
            if (GUILayout.Button(">", GUILayout.Width(28f))) _groundCat = (_groundCat + 1) % n;
            GUILayout.EndHorizontal();
            _armedOnly = GameUi.Switch("Armed only", _armedOnly);

            List<Catalog.GroundEntry> list = FilteredGround();
            _mapScroll = GUILayout.BeginScrollView(_mapScroll, GUILayout.ExpandHeight(true));
            foreach (Catalog.GroundEntry g in list)
                if (GUILayout.Button(g.Armed ? g.Label + "  [armed]" : g.Label, _ground == g ? _listBtnOn : _listBtn)) _ground = g;
            if (list.Count == 0) GUILayout.Label("Nothing matches the filters.", _small);
            GUILayout.EndScrollView();

            _heading = GUILayout.Toolbar(_heading, Headings);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", GUILayout.Width(28f))) _formIdx = (_formIdx - 1 + Formations.All.Count) % Formations.All.Count;
            GUILayout.Label($"{Shape.Name} ({Shape.Slots.Count})", new GUIStyle(_label) { alignment = TextAnchor.MiddleCenter });
            if (GUILayout.Button(">", GUILayout.Width(28f))) _formIdx = (_formIdx + 1) % Formations.All.Count;
            GUILayout.EndHorizontal();
            _groundSpacing = Slider("Spacing", _groundSpacing, 5f, 300f, "0 m");

            int placed = _spawned.Count(s => !s.Air), waiting = _spawned.Count(s => s.Waiting);
            GUILayout.Label(Time.unscaledTime < _statusUntil ? _status : $"{placed} placed, {waiting} waiting for you to get closer", _small);
            GUI.enabled = placed > 0;
            if (GUILayout.Button("Remove all ground units")) DeleteWhere(s => !s.Air);
            GUI.enabled = true;
        }
    }
}
