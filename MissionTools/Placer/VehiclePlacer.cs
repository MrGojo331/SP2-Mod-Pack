using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.AI;
using Assets.Scripts.Flight.AI.ControlSystems;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.StartLocations;
using Assets.Scripts.Multiplayer.FlightObjects;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics.Placer
{
    /// <summary>
    /// Vehicle placer: a panel (game keeps running) with filterable lists of craft and world objects. Spawn them ahead of
    /// your jet or click a spot in the world; everything you spawn is listed so it can be deleted again.
    /// </summary>
    internal sealed partial class VehiclePlacer
    {
        public bool IsOpen { get; private set; }
        /// <summary>Most AI aircraft the placer keeps alive at once ([Placer] MaxAircraft): each is a full physics craft.</summary>
        public static int MaxAircraft = 24;

        private sealed class Spawned
        {
            public string Name;
            public bool Air;
            public bool Friendly;
            public AiControlledAircraftScript Ai;
            public int UniqueId;
            public NetworkFlightObject Obj;   // ships: spawned by the game
            public GroundUnit Local;          // every other ground unit: placed by us
            public Transform Where => Obj != null ? Obj.transform : Local != null ? Local.transform : null;
            public bool Dead => Local != null && Local.Dead;
            public float SpawnTime;
            public bool Found;
            public Group Group;
            public int Slot;
            // ground units
            public Catalog.GroundEntry Entry;
            public Vector3 Abs;      // where it was placed (absolute; the height is looked up when it spawns)
            public float Heading;
            public bool Waiting;     // too far away to exist yet: spawns when the player gets closer (MapPlacing.cs)
            public FormationCs Cs;   // set while flying as a wingman
            public bool Deleted;     // removed before it finished spawning: despawn it when it arrives
            // wingman radio orders (Wingmen.cs)
            public WingOrder Order;
            public Assets.Scripts.Flight.Combat.Target OrderTarget;
            public bool HitCalled, HadMissiles, WinchesterCalled;
        }

        /// <summary>Aircraft spawned together in one formation.</summary>
        private sealed class Group
        {
            public string Name;
            public Spawned Leader;      // null when the formation is on the player
            public bool OnPlayer, Combat, Friendly, Broken;
            public readonly List<Spawned> Members = new List<Spawned>();
            public Formation Shape;
            public float Spacing;
        }

        private readonly List<Group> _groups = new List<Group>();

        private readonly List<Spawned> _spawned = new List<Spawned>();
        private readonly List<Spawned> _pendingDelete = new List<Spawned>(); // ground units deleted before they appeared
        private AircraftScript _ac;
        private CursorLockMode _savedLock;
        private bool _savedVisible;
        private string _status = "";
        private float _statusUntil;

        // list + filter state
        public enum Tab { Aircraft, Ground, Formation, Spawned, Loadout, Player, Rcs, World, Combat, Islands }

        /// <summary>The mod menu's other pages.</summary>
        public readonly Menu.Loadout Loadout = new Menu.Loadout();
        public readonly Menu.Sandbox Sandbox = new Menu.Sandbox();
        private Vector2 _pageScroll;
        private Tab _tab = Tab.Aircraft;
        private string _searchAir = "", _searchGround = "";
        private int _source;            // 0 all, 1 mine, 2 stock
        private int _folder = -1;       // -1 any
        private int _tag = -1;          // -1 any
        private int _sort;              // 0 name, 1 newest
        private int _groundCat;         // index into Catalog.GroundCategories
        private bool _armedOnly;
        private Catalog.CraftEntry _craft;
        private Catalog.GroundEntry _ground;
        private Vector2 _scroll, _spawnScroll;

        // spawn settings
        private bool _enemy = true;
        private int _behaviour;         // index into Behaviours
        private static readonly string[] Behaviours = { "Combat", "Cruise", "Buzz", "Kamikaze", "Wander", "Land" };
        private int _heading;           // 0 toward me, 1 my heading, 2 random
        private static readonly string[] Headings = { "Face me", "My heading", "Random" };
        private float _altitude = 1500f, _speed = 200f, _distance = 3000f;
        // formations
        private int _formIdx;
        private float _airSpacing = 150f, _groundSpacing = 30f, _breakKm = 10f;
        private bool _hold = true, _formOnMe;
        private int _editSlot = -1;
        private bool _dragging;
        private string _formName = "";
        private Rect _canvasLocal, _canvasScreen;
        private Vector2 _formScroll;
        private const float UnitPx = 30f;
        private Formation Shape => Formations.All[Mathf.Clamp(_formIdx, 0, Formations.All.Count - 1)];
        private bool _clickMode;
        private bool _placeGround; // which list the last spawn controls belonged to

        private Rect _panel;
        private static readonly Color Enemy = new Color(1f, 0.3f, 0.25f, 1f);
        private static readonly Color Friendly = new Color(0.35f, 0.65f, 1f, 1f);
        private static readonly Color Accent = GameUi.Accent;

        // ================================================================ open / close
        public void Open(AircraftScript ac, Tab? page = null)
        {
            if (page.HasValue) { _tab = page.Value; if (_tab == Tab.Loadout) Loadout.Close(); }
            if (IsOpen || ac == null) return;
            _ac = ac;
            IsOpen = true;
            Shared.BlockCameraMouse = true; // the game camera ignores the mouse while the panel is open
            GameUi.HideGameHud("placer", true); // the game's own buttons draw over the panel
            _savedLock = Cursor.lockState;
            _savedVisible = Cursor.visible;
            Catalog.RefreshCrafts();
            Catalog.LoadGround();
            Formations.Load();
            if (_craft == null) _craft = Catalog.Crafts.FirstOrDefault(c => !c.Stock) ?? Catalog.Crafts.FirstOrDefault();
            if (_ground == null) _ground = Catalog.Ground.FirstOrDefault(g => g.Armed);
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            _clickMode = false;
            Shared.BlockGameKeyboard = false;
            Shared.BlockCameraMouse = false;
            GUIUtility.keyboardControl = 0;
            GameUi.HideGameHud("placer", false);
            Cursor.lockState = _savedLock;
            Cursor.visible = _savedVisible;
            // put the view back behind the jet, in case it was turned while the panel was up
            try { CameraManagerScript.Instance?.Controller?.RecenterView(); }
            catch (Exception ex) { ModLog.LogOnce("placer camera", ex); }
        }

        /// <summary>The session went online: close the menu, switch the cheats off and take away everything that was spawned.</summary>
        public void LeaveSinglePlayer()
        {
            Close();
            CloseRadio();
            Sandbox.AllOff();
            if (_spawned.Count > 0) ModLog.ShowToast("Multiplayer: removed the aircraft and units you spawned", 4f);
            DeleteWhere(s => true);
            _groups.Clear();
        }

        public void Update(AircraftScript ac)
        {
            _ac = ac;
            if (_openMap) { _openMap = false; Close(); Shared.OpenMapPlacing?.Invoke(); }
            Prune();
            try { UpdateWaiting(); } catch (Exception ex) { ModLog.LogOnce("waiting units", ex); }
            try { UpdateGroups(); } catch (Exception ex) { ModLog.LogOnce("formation", ex); }
            try { RadioUpdate(); UpdateOrders(); } catch (Exception ex) { ModLog.LogOnce("wingmen", ex); }
            if (!IsOpen) return;
            if (ac == null) { Close(); return; }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            Shared.BlockGameKeyboard = GUIUtility.keyboardControl != 0; // only while typing in a search box
            Mouse m = Mouse.current;
            if (_clickMode && m != null && m.rightButton.wasPressedThisFrame) _clickMode = false;
        }

        /// <summary>Drop entries whose object no longer exists (shot down, despawned, never appeared).</summary>
        private void Prune()
        {
            NetworkFlightObjectManager mgr = FlightSceneScript.Instance?.FlightSceneNetwork?.FlightObjectsManager;
            for (int i = _pendingDelete.Count - 1; i >= 0; i--)
            {
                Spawned s = _pendingDelete[i];
                NetworkFlightObject o = mgr?.GetFlightObjectByID(s.UniqueId);
                if (o != null) { try { o.DespawnObject(); } catch { } _pendingDelete.RemoveAt(i); }
                else if (Time.time - s.SpawnTime > 15f) _pendingDelete.RemoveAt(i);
            }
            for (int i = _spawned.Count - 1; i >= 0; i--)
            {
                Spawned s = _spawned[i];
                if (s.Air)
                {
                    if (s.Found && (s.Ai == null || s.Ai.AiAircraftScript == null)) { _spawned.RemoveAt(i); s.Group?.Members.Remove(s); }
                    else if (!s.Found && Time.time - s.SpawnTime > 30f) { _spawned.RemoveAt(i); s.Group?.Members.Remove(s); Status($"{s.Name} did not spawn (check the log)"); }
                    continue;
                }
                if (s.Waiting) continue;
                if (!s.Entry.Networked) { if (s.Local == null) _spawned.RemoveAt(i); continue; }
                if (s.Obj == null && mgr != null) s.Obj = mgr.GetFlightObjectByID(s.UniqueId);
                if (s.Obj != null && !s.Found) { s.Found = true; WidenRange(s); }
                if (s.Found && s.Obj == null) { if (LeftBehind(s)) s.Waiting = true; else _spawned.RemoveAt(i); }
                else if (!s.Found && Time.time - s.SpawnTime > 10f) { _spawned.RemoveAt(i); Problem($"{s.Name} did not spawn"); }
            }
        }

        // ================================================================ spawning
        private void SpawnAhead()
        {
            Vector3 fwd = FlatForward();
            Vector3 p = _ac.Position + fwd * _distance;
            float g = GroundY(p);
            p.y = float.IsNaN(g) ? SeaLevel() : g;
            SpawnAt(p);
        }

        private void SpawnAt(Vector3 groundPoint)
        {
            if (_placeGround) SpawnGround(groundPoint);
            else SpawnAir(groundPoint);
        }

        private float HeadingFor(Vector3 at)
        {
            switch (_heading)
            {
                case 0:
                    Vector3 d = _ac.Position - at; d.y = 0f;
                    return d.sqrMagnitude < 1f ? 0f : Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                case 1:
                    Vector3 f = FlatForward();
                    return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
                default:
                    return UnityEngine.Random.Range(0f, 360f);
            }
        }

        /// <summary>Ground points of each formation slot around a centre (y snapped to the ground below).</summary>
        private List<Vector3> SlotPoints(Vector3 centre, float heading, float spacing, bool snap)
        {
            var list = new List<Vector3>();
            Quaternion rot = Quaternion.Euler(0f, heading, 0f);
            Formation f = Shape;
            for (int i = 0; i < f.Slots.Count; i++)
            {
                Vector3 o = f.Offset(i, spacing);
                Vector3 p = centre + rot * new Vector3(o.x, 0f, o.z);
                if (snap) { float g = GroundY(p); if (!float.IsNaN(g)) p.y = g; }
                else p.y = centre.y;
                list.Add(p);
            }
            return list;
        }

        private void SpawnAir(Vector3 groundPoint)
        {
            if (_craft == null) { Status("Pick a craft first"); return; }
            AiManagerScript mgr = AiManagerScript.Instance;
            if (mgr == null) { Status("AI is not available on this map"); return; }
            Formation f = Shape;
            bool onMe = !_enemy && _formOnMe;
            string behaviour = Behaviours[_behaviour];
            bool friendly = !_enemy;
            ushort team = _enemy ? (_ac.TeamId == 1 ? (ushort)2 : (ushort)1) : _ac.TeamId;
            bool hold = (_hold || onMe) && f.Slots.Count > 1;
            if (onMe && f.Slots.Count < 2) { Status("Form on my wing needs a formation with 2 or more slots (slot 1 is you)"); return; }
            int alive = _spawned.Count(s => s.Air && !s.Deleted);
            int adding = f.Slots.Count - (onMe ? 1 : 0);
            if (MaxAircraft > 0 && alive + adding > MaxAircraft)
            {
                Status($"Limit reached: {alive} AI aircraft up, max {MaxAircraft} ([Placer] MaxAircraft). Delete some first; too many full-physics jets slow the game down or crash it.");
                return;
            }

            var grp = new Group { Name = $"{f.Name}: {_craft.Name}", OnPlayer = onMe, Combat = behaviour == "Combat", Friendly = friendly, Shape = f, Spacing = _airSpacing };
            Quaternion frame;
            Vector3 origin;
            float speed;
            bool waitAbove = onMe && Formations.IsGrounded(_ac, true);   // on the ground or just taking off: start overhead, join once airborne
            if (waitAbove)
            {
                frame = Formations.LevelFrame(_ac);
                origin = _ac.Position;
                origin.y = Formations.ClearHeight(origin, Formations.HoldRadius, 500f);
                speed = Formations.HoldSpeed;
            }
            else if (onMe)
            {
                frame = Formations.LevelFrame(_ac);
                origin = _ac.Position;
                speed = Mathf.Max(110f, _ac.Velocity.magnitude);     // enough to stay in the air
            }
            else
            {
                frame = Quaternion.Euler(0f, HeadingFor(groundPoint), 0f);
                origin = groundPoint + Vector3.up * _altitude;
                speed = _speed;
            }
            float heading = frame.eulerAngles.y;

            int spawnedCount = 0;
            for (int i = onMe ? 1 : 0; i < f.Slots.Count; i++)
            {
                Vector3 offset = f.Offset(i, _airSpacing);
                Vector3 world = origin + frame * offset;
                if (waitAbove) world.y = origin.y + 60f * i;
                float? ground = Formations.GroundBelow(world);
                if (ground.HasValue) world.y = Mathf.Max(world.y, ground.Value + Formations.Clearance);   // never inside a hill
                Vector3 abs = Utility.ConvertFloatingOriginToAbsolutePosition(world);
                bool wingman = hold && (onMe || i > 0);
                var rec = new Spawned { Name = _craft.Name, Air = true, Friendly = friendly, SpawnTime = Time.time, Group = grp, Slot = i };
                _spawned.Add(rec);
                grp.Members.Add(rec);
                if (i == 0 && !onMe) grp.Leader = rec;
                var start = new StartLocation(abs, new Vector3(0f, heading, 0f), speed, false);
                try
                {
                    mgr.SpawnSandboxAi(_craft.Id, false, true, start, null, !wingman && behaviour == "Combat", team, ai =>
                    {
                        rec.Ai = ai;
                        rec.Found = true;
                        if (rec.Deleted)
                        {
                            try { AiManagerScript.Instance?.DespawnAircraft(ai, 0f); } catch { }
                            return;
                        }
                        try
                        {
                            if (friendly) ai.RegisterAsPlayerTarget(true);
                            if (wingman && !grp.Broken) JoinFormation(rec, grp, offset);
                            else
                            {
                                AiCsSandboxAirTraffic.AiMode? mode = ModeFor(behaviour);
                                if (mode.HasValue && ai.CurrentControlSystem is AiCsSandboxAirTraffic st)
                                    st.SetAiMode(mode.Value, false, ai.AiAircraftScript.Position, null);
                            }
                        }
                        catch (Exception ex) { ModLog.Log?.LogWarning($"Placer: behaviour '{behaviour}' failed: {ex.Message}"); }
                    });
                    spawnedCount++;
                }
                catch (Exception ex)
                {
                    _spawned.Remove(rec);
                    grp.Members.Remove(rec);
                    Status("Spawn failed: " + ex.Message);
                    ModLog.Log?.LogError("Placer: aircraft spawn failed: " + ex);
                    break;
                }
            }
            if (grp.Members.Count > 1 || onMe) _groups.Add(grp);
            if (waitAbove && spawnedCount > 0)
            {
                Status($"{spawnedCount}x {_craft.Name} circling above you. They join up once you are airborne");
                ModLog.ShowToast("Wingmen are circling above you. They join up once you are airborne", 5f);
            }
            else Status($"Spawned {spawnedCount}x {_craft.Name} in {f.Name} ({(_enemy ? "enemy" : "friendly")}, {behaviour}{(onMe ? ", on your wing" : hold ? ", holding formation" : "")})");
        }

        // ---------------------------------------------------------------- formation flying
        private AircraftScript LeaderOf(Group g) =>
            g.OnPlayer ? _ac : (g.Leader?.Ai != null ? g.Leader.Ai.AiAircraftScript : null);

        private void JoinFormation(Spawned rec, Group grp, Vector3 offset)
        {
            if (rec.Ai == null) return;
            var cs = new FormationCs { Leader = () => grp.Broken ? null : LeaderOf(grp), Offset = offset, Slot = rec.Slot };
            rec.Ai.SetAiControlSystem(cs);
            rec.Cs = cs;
        }

        private void BreakGroup(Group g, string why)
        {
            if (g.Broken) return;
            g.Broken = true;
            foreach (Spawned s in g.Members)
            {
                if (s.Cs == null || s.Ai == null || s.Ai.AiAircraftScript == null) continue;
                s.Cs = null;
                try
                {
                    if (g.Combat)
                    {
                        var engage = new AiCsFlyToLocationAndEngage();
                        s.Ai.SetAiControlSystem(engage);
                        engage.DestroyAllEnemies();
                    }
                    // non-combat wingmen keep flying straight on (their leader function now returns null)
                }
                catch (Exception ex) { ModLog.Log?.LogWarning("Placer: break failed: " + ex.Message); }
            }
            if (why != null) Status($"{g.Name}: {why}");
        }

        private void Rejoin(Group g)
        {
            if (LeaderOf(g) == null) { Status("That formation has no leader left"); return; }
            g.Broken = false;
            foreach (Spawned s in g.Members)
            {
                if (s == g.Leader || s.Ai == null || s.Ai.AiAircraftScript == null) continue;
                try { JoinFormation(s, g, g.Shape.Slots.Count > s.Slot ? g.Shape.Offset(s.Slot, g.Spacing) : Vector3.zero); }
                catch (Exception ex) { ModLog.Log?.LogWarning("Placer: rejoin failed: " + ex.Message); }
            }
            Status($"{g.Name}: rejoining");
        }

        /// <summary>Combat formations hold until the fight is close, a jet is hit, or the leader is gone.</summary>
        private void UpdateGroups()
        {
            for (int i = _groups.Count - 1; i >= 0; i--)
            {
                Group g = _groups[i];
                if (g.Members.Count == 0) { _groups.RemoveAt(i); continue; }
                if (g.Broken) continue;
                AircraftScript lead = LeaderOf(g);
                if (lead == null)
                {
                    if (g.OnPlayer || (g.Leader != null && g.Leader.Found)) BreakGroup(g, "leader lost, breaking up");
                    continue;
                }
                if (!g.Combat) continue;
                float range = _breakKm * 1000f;
                if (g.Members.Any(s => s.Ai != null && s.Ai.AircraftHasBeenDamaged)) { BreakGroup(g, "under fire, breaking"); continue; }
                if (!g.Friendly)
                {
                    if (_ac != null && (_ac.Position - lead.Position).magnitude < range) BreakGroup(g, "merging, breaking to engage");
                }
                else if (_spawned.Any(s => s.Air && !s.Friendly && s.Ai != null && s.Ai.AiAircraftScript != null &&
                                           (s.Ai.AiAircraftScript.Position - lead.Position).magnitude < range))
                    BreakGroup(g, "bandits close, breaking to engage");
            }
        }

        private static AiCsSandboxAirTraffic.AiMode? ModeFor(string b)
        {
            switch (b)
            {
                case "Buzz": return AiCsSandboxAirTraffic.AiMode.Buzz;
                case "Kamikaze": return AiCsSandboxAirTraffic.AiMode.Kamakaze;
                case "Wander": return AiCsSandboxAirTraffic.AiMode.RandomLocations;
                case "Land": return AiCsSandboxAirTraffic.AiMode.Land;
                default: return null;
            }
        }

        private void SpawnGround(Vector3 groundPoint)
        {
            if (_ground == null) { Status("Pick a ground object first"); return; }
            if (!Catalog.Validate(_ground)) { Problem($"{_ground.Label} isn't available in this version of the game"); return; }
            if (!_ground.Networked && Shared.Multiplayer) { Problem($"{_ground.Label} only works in single player"); return; }
            var net = FlightSceneScript.Instance?.FlightSceneNetwork;
            if (net == null) { Status("Not in a flight"); return; }
            int have = _spawned.Count(s => !s.Air);
            if (have + Shape.Slots.Count > MaxGroundUnits) { Status($"Limit reached: {have} ground units placed, max {MaxGroundUnits}"); return; }
            float heading = HeadingFor(groundPoint);
            int n = 0, waiting = 0;
            foreach (Vector3 p in SlotPoints(groundPoint, heading, GroundSpacingFor(_ground), false))
            {
                var s = new Spawned { Name = _ground.Label, Air = false, Entry = _ground, Abs = Utility.ConvertFloatingOriginToAbsolutePosition(p), Heading = heading, SpawnTime = Time.time };
                if (!TrySpawnUnit(s)) continue;     // it said why
                _spawned.Add(s);
                n++;
                if (s.Waiting) waiting++;
            }
            if (n == 0) return;
            ModLog.Log?.LogInfo($"Placer: {n}x {_ground.Label} ({waiting} waiting)");
            Status(waiting == 0 ? $"Spawned {n}x {_ground.Label} in {Shape.Name}"
                : $"Placed {n}x {_ground.Label}: {(waiting == n ? "" : waiting + " of them ")}will appear when you are within {RangeOf(_ground) / 1000f:0.#} km");
        }

        private float GroundSpacingFor(Catalog.GroundEntry g) => g != null && g.Category == "Sea" ? Mathf.Max(_groundSpacing, 400f)
            : g != null && (g.Path == GroundUnits.SamSite || g.Path == GroundUnits.Convoy) ? Mathf.Max(_groundSpacing, 130f) : _groundSpacing;

        private void Delete(Spawned s)
        {
            s.Deleted = true;
            try
            {
                if (s.Air && s.Ai != null) AiManagerScript.Instance?.DespawnAircraft(s.Ai, 0f);
                else if (s.Local != null) GroundUnits.Remove(s.Local);
                else if (!s.Air && s.Obj != null) s.Obj.DespawnObject();
                else if (!s.Air && !s.Waiting) _pendingDelete.Add(s);
            }
            catch (Exception ex) { ModLog.Log?.LogWarning("Placer: delete failed: " + ex.Message); }
            _spawned.Remove(s);
            s.Group?.Members.Remove(s);
        }

        private void DeleteWhere(Func<Spawned, bool> pred)
        {
            foreach (Spawned s in _spawned.Where(pred).ToList()) Delete(s);
        }

        // ================================================================ world helpers
        private Vector3 FlatForward()
        {
            Vector3 f = _ac.MainCockpit != null ? _ac.MainCockpit.transform.forward : Vector3.forward;
            f.y = 0f;
            return f.sqrMagnitude < 0.001f ? Vector3.forward : f.normalized;
        }

        private float SeaLevel() => _ac.Position.y - _ac.Altitude;

        private static bool RaycastWorld(Ray ray, float max, out Vector3 hit)
        {
            hit = Vector3.zero;
            float best = float.MaxValue;
            foreach (RaycastHit h in Physics.RaycastAll(ray, max, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.collider == null || h.collider.GetComponentInParent<AircraftScript>() != null) continue;
                if (h.distance < best) { best = h.distance; hit = h.point; }
            }
            return best < float.MaxValue;
        }

        private static float GroundY(Vector3 p) =>
            RaycastWorld(new Ray(new Vector3(p.x, p.y + 10000f, p.z), Vector3.down), 30000f, out Vector3 h) ? h.y : float.NaN;

        private static Camera Cam => CameraManagerScript.Instance != null ? CameraManagerScript.Instance.MainCamera : Camera.main;

        /// <summary>Ground point under the mouse, through the game's current camera.</summary>
        private bool MouseGround(Vector2 gui, out Vector3 world)
        {
            world = Vector3.zero;
            Camera cam = Cam;
            if (cam == null) return false;
            float sx = cam.pixelWidth / (float)Screen.width, sy = cam.pixelHeight / (float)Screen.height;
            Ray ray = cam.ScreenPointToRay(new Vector3(gui.x * sx + cam.pixelRect.x, (Screen.height - gui.y) * sy + cam.pixelRect.y, 0f));
            if (RaycastWorld(ray, 60000f, out world)) return true;
            var sea = new Plane(Vector3.up, new Vector3(0f, SeaLevel(), 0f));
            if (sea.Raycast(ray, out float d) && d < 60000f) { world = ray.GetPoint(d); return true; }
            return false;
        }

        private static Vector2? Project(Vector3 world)
        {
            Camera cam = Cam;
            if (cam == null) return null;
            Vector3 p = cam.WorldToScreenPoint(world);
            if (p.z <= 0.5f) return null;
            float sx = Screen.width / (float)cam.pixelWidth, sy = Screen.height / (float)cam.pixelHeight;
            return new Vector2((p.x - cam.pixelRect.x) * sx, Screen.height - (p.y - cam.pixelRect.y) * sy);
        }

        private Vector3? WorldPos(Spawned s)
        {
            if (s.Air) return s.Ai != null && s.Ai.AiAircraftScript != null ? s.Ai.AiAircraftScript.Position : (Vector3?)null;
            return s.Where != null ? s.Where.position : (Vector3?)null;
        }

        private void Status(string s) { _status = s; _statusUntil = Time.unscaledTime + 4f; }

        /// <summary>Something didn't work: say so in the middle of the screen too, and in the log.</summary>
        private void Problem(string s)
        {
            _status = s;
            _statusUntil = Time.unscaledTime + 8f;
            Shared.ShowToast(s, 5f);
            ModLog.Log?.LogWarning("Placer: " + s);
        }

        // ================================================================ GUI
        private static GUIStyle _label, _small, _header, _listBtn, _listBtnOn;

        private static void Styles()
        {
            if (_label != null) return;
            // the game-style skin from SP2ModCore (navy panels, blue rounded buttons, the game's font)
            _label = GameUi.Label;
            _small = GameUi.Small;
            _header = GameUi.Section;
            _listBtn = GameUi.ListItem;
            _listBtnOn = GameUi.ListItemOn;
        }

        public void OnGUI()
        {
            if (!IsOpen || _ac == null) return;
            GameUi.Begin();
            try { PanelGui(); }
            finally { GameUi.End(); }
        }

        private void PanelGui()
        {
            Styles();
            Event e = Event.current;
            _panel = new Rect(12f, 40f, Mathf.Min(660f, Screen.width - 24f), Mathf.Min(Screen.height - 80f, 940f));

            if (e.type == EventType.Repaint) DrawMarkers();

            Rect content = GameUi.Panel(_panel, "Mod Menu");
            if (GameUi.CloseButton(_panel)) { Close(); return; }
            GUILayout.BeginArea(content);
            GUILayout.BeginHorizontal();

            // left: page list, grouped like the game's settings screen
            GUILayout.BeginVertical(GUILayout.Width(NavWidth));
            NavHeader("Spawn");
            NavItem(Tab.Aircraft, "Aircraft");
            NavItem(Tab.Ground, "Ground units");
            NavItem(Tab.Formation, "Formations");
            NavItem(Tab.Spawned, $"Spawned ({_spawned.Count})");
            NavHeader("My jet");
            NavItem(Tab.Loadout, "Loadout");
            NavItem(Tab.Player, "Player");
            NavItem(Tab.Rcs, "Radar signature");
            NavHeader("World");
            NavItem(Tab.World, "Time & weather");
            NavItem(Tab.Combat, "Combat");
            if (Shared.MapGenPage != null) NavItem(Tab.Islands, "Seeded islands");
            GUILayout.FlexibleSpace();
            GUILayout.Label(Sandbox.ActiveSummary(), GameUi.Small);
            GUILayout.EndVertical();
            GUILayout.Space(10f);

            // right: the page
            GUILayout.BeginVertical();
            if (_tab == Tab.Aircraft || _tab == Tab.Ground) _placeGround = _tab == Tab.Ground;
            switch (_tab)
            {
                case Tab.Aircraft: AircraftTab(); break;
                case Tab.Ground: GroundTab(); break;
                case Tab.Formation: FormationTab(); break;
                case Tab.Spawned: SpawnedTab(); break;
                case Tab.Loadout: Loadout.DrawPage(content.width - NavWidth - 10f, content.height); break;
                case Tab.Rcs: Menu.RcsPage.Draw(_ac ?? Shared.Player, content.width - NavWidth - 10f); break;
                default:
                    _pageScroll = GUILayout.BeginScrollView(_pageScroll);
                    if (_tab == Tab.Player) Sandbox.PlayerPage();
                    else if (_tab == Tab.World) Sandbox.WorldPage();
                    else if (_tab == Tab.Islands) Shared.MapGenPage?.Invoke(content.width - NavWidth - 10f);
                    else Sandbox.CombatPage(() => DeleteWhere(s => true));
                    GUILayout.EndScrollView();
                    break;
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            if (_tab == Tab.Formation) FormationCanvas(e);
            if (_tab == Tab.Rcs && e.type == EventType.Repaint) Menu.RcsPage.DrawPlots(GameUi.ContentRect(_panel), _ac ?? Shared.Player);

            // click-to-place in the world
            if (_clickMode && !_panel.Contains(e.mousePosition))
            {
                if (e.type == EventType.MouseDown && e.button == 0)
                {
                    GUIUtility.keyboardControl = 0;
                    if (MouseGround(e.mousePosition, out Vector3 at)) SpawnAt(at);
                    if (!e.shift) _clickMode = false;
                    e.Use();
                }
                else if (e.type == EventType.Repaint && MouseGround(e.mousePosition, out Vector3 at))
                {
                    Vector2? p = Project(at);
                    if (p.HasValue)
                    {
                        Color c = _placeGround || _enemy ? Enemy : Friendly;
                        Draw.Circle(p.Value, 10f, c, 2f, 20);
                        Draw.Line(p.Value - new Vector2(16, 0), p.Value + new Vector2(16, 0), c, 1f);
                        Draw.Line(p.Value - new Vector2(0, 16), p.Value + new Vector2(0, 16), c, 1f);
                        float km = (at - _ac.Position).magnitude / 1000f;
                        Draw.Text(p.Value + new Vector2(0, 26f), $"{SelectedName()}  {km:0.0} km  (click to place, Shift = more, right-click = stop)", c, 11);
                    }
                }
            }
            else if (e.type == EventType.MouseDown && !_panel.Contains(e.mousePosition))
                GUIUtility.keyboardControl = 0;

            if (e.type == EventType.Repaint && Time.unscaledTime < _statusUntil)
                Draw.Text(new Vector2(Screen.width / 2f, Screen.height - 90f), _status, Accent, 14);
        }

        private const float NavWidth = 150f;

        private static void NavHeader(string text)
        {
            GUILayout.Space(6f);
            GUILayout.Label(text.ToUpperInvariant(), GameUi.Section);
        }

        private void NavItem(Tab tab, string label)
        {
            if (GUILayout.Button(label, _tab == tab ? GameUi.ListItemOn : GameUi.ListItem, GUILayout.Height(30f)))
            {
                if (_tab != tab) { _pageScroll = Vector2.zero; _scroll = Vector2.zero; }
                _tab = tab;
                _editSlot = -1;
                GUIUtility.keyboardControl = 0;
            }
        }

        /// <summary>Section heading in the game's style.</summary>
        private static void Section(string text) => GUILayout.Label(text.ToUpperInvariant(), GameUi.Section);

        private string SelectedName() => _placeGround ? _ground?.Label ?? "" : _craft?.Name ?? "";

        // ---------------------------------------------------------------- tabs
        private void AircraftTab()
        {
            _searchAir = Search(_searchAir);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Source", _label, GUILayout.Width(55f));
            _source = GUILayout.Toolbar(_source, new[] { "All", "My crafts", "Stock" });
            GUILayout.EndHorizontal();
            _folder = Cycle("Folder", _folder, Catalog.Folders);
            _tag = Cycle("Tag", _tag, Catalog.Tags);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Sort", _label, GUILayout.Width(55f));
            _sort = GUILayout.Toolbar(_sort, new[] { "Name", "Newest" });
            GUILayout.EndHorizontal();

            IEnumerable<Catalog.CraftEntry> q = Catalog.Crafts;
            if (_source == 1) q = q.Where(c => !c.Stock);
            if (_source == 2) q = q.Where(c => c.Stock);
            if (_folder >= 0 && _folder < Catalog.Folders.Count) q = q.Where(c => c.Folder == Catalog.Folders[_folder]);
            if (_tag >= 0 && _tag < Catalog.Tags.Count) q = q.Where(c => c.Tags.Contains(Catalog.Tags[_tag]));
            if (_searchAir.Length > 0) q = q.Where(c => c.Name.IndexOf(_searchAir, StringComparison.OrdinalIgnoreCase) >= 0);
            if (_sort == 1) q = q.OrderByDescending(c => c.Modified);
            List<Catalog.CraftEntry> list = q.ToList();

            GUILayout.Label($"{list.Count} of {Catalog.Crafts.Count} crafts", _small);
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            foreach (Catalog.CraftEntry c in list)
            {
                bool on = _craft == c;
                string label = c.Stock ? c.Name + "  (stock)" : c.Name;
                if (GUILayout.Button(label, on ? _listBtnOn : _listBtn)) _craft = c;
            }
            if (list.Count == 0) GUILayout.Label("Nothing matches the filters.", _small);
            GUILayout.EndScrollView();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(_enemy, "Enemy", GUI.skin.button)) _enemy = true;
            if (GUILayout.Toggle(!_enemy, "Friendly", GUI.skin.button)) _enemy = false;
            GUILayout.EndHorizontal();
            _behaviour = GUILayout.SelectionGrid(_behaviour, Behaviours, 3);
            GUILayout.Label(BehaviourHelp(), _small);
            _altitude = Slider("Altitude AGL", _altitude, 100f, 12000f, "0 m");
            _speed = Slider("Speed", _speed, 60f, 500f, "0 m/s");
            GUILayout.BeginHorizontal();
            _hold = GUILayout.Toggle(_hold, "Hold formation");
            if (!_enemy) _formOnMe = GUILayout.Toggle(_formOnMe, "Form on my wing");
            GUILayout.EndHorizontal();
            SpawnControls(!_enemy && _formOnMe ? "Join on me" : "Spawn ahead");
        }

        private string BehaviourHelp()
        {
            switch (Behaviours[_behaviour])
            {
                case "Combat": return _enemy ? "Attacks you and friendly aircraft." : "Attacks enemy aircraft.";
                case "Cruise": return "Flies straight on, no fighting.";
                case "Buzz": return "Makes close passes at you.";
                case "Kamikaze": return "Tries to ram you.";
                case "Wander": return "Flies to random points near you.";
                default: return "Heads for the nearest runway and lands.";
            }
        }

        private void GroundTab()
        {
            _searchGround = Search(_searchGround);
            _groundCat = GUILayout.SelectionGrid(_groundCat, Catalog.GroundCategories, 4);
            _armedOnly = GUILayout.Toggle(_armedOnly, "Armed only (SAMs, flak, AA, APCs)");

            string cat = Catalog.GroundCategories[_groundCat];
            List<Catalog.GroundEntry> list = FilteredGround();

            GUILayout.Label($"{list.Count} of {Catalog.Ground.Count} objects", _small);
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            string lastCat = null;
            foreach (Catalog.GroundEntry g in list)
            {
                if (cat == "All" && g.Category != lastCat) { lastCat = g.Category; Section(g.Category); }
                bool on = _ground == g;
                string label = g.Armed ? g.Label + "  [armed]" : g.Label;
                if (GUILayout.Button(new GUIContent(label, g.Path), on ? _listBtnOn : _listBtn)) _ground = g;
            }
            if (list.Count == 0) GUILayout.Label("Nothing matches the filters.", _small);
            GUILayout.EndScrollView();
            GUILayout.Label("Ground units are hostile to every aircraft.", _small);
            SpawnControls("Spawn ahead");
            if (Shared.OpenMapPlacing != null && GUILayout.Button("Place on the map", GUILayout.Height(34f))) _openMap = true;
        }

        private List<Catalog.GroundEntry> FilteredGround()
        {
            string cat = Catalog.GroundCategories[_groundCat];
            IEnumerable<Catalog.GroundEntry> q = Catalog.Ground;
            if (cat != "All") q = q.Where(g => g.Category == cat);
            if (_armedOnly) q = q.Where(g => g.Armed);
            if (_searchGround.Length > 0) q = q.Where(g => g.Label.IndexOf(_searchGround, StringComparison.OrdinalIgnoreCase) >= 0 || g.Path.IndexOf(_searchGround, StringComparison.OrdinalIgnoreCase) >= 0);
            q = q.Where(g => g.Valid != false);
            return q.ToList();
        }

        private void SpawnControls(string aheadLabel)
        {
            _heading = GUILayout.Toolbar(_heading, Headings);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Formation", _label, GUILayout.Width(70f));
            if (GUILayout.Button("<", GUILayout.Width(24f))) _formIdx = (_formIdx - 1 + Formations.All.Count) % Formations.All.Count;
            if (GUILayout.Button($"{Shape.Name} ({Shape.Slots.Count})")) { _tab = Tab.Formation; _editSlot = -1; }
            if (GUILayout.Button(">", GUILayout.Width(24f))) _formIdx = (_formIdx + 1) % Formations.All.Count;
            GUILayout.EndHorizontal();
            _distance = Slider("Ahead dist.", _distance, 200f, 30000f, "0 m");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(aheadLabel, GUILayout.Height(34f)))
            {
                if (!_placeGround && !_enemy && _formOnMe) SpawnAir(_ac.Position); else SpawnAhead();
            }
            bool click = GUILayout.Toggle(_clickMode, "Click to place", GUI.skin.button, GUILayout.Height(34f));
            if (click != _clickMode) { _clickMode = click; if (click) Status("Click the ground or sea to place (Shift = keep placing, right-click = stop)"); }
            GUILayout.EndHorizontal();
        }

        private void SpawnedTab()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Delete all")) DeleteWhere(s => true);
            if (GUILayout.Button("Aircraft")) DeleteWhere(s => s.Air);
            if (GUILayout.Button("Ground")) DeleteWhere(s => !s.Air);
            GUILayout.EndHorizontal();
            GUILayout.Label("Delete buttons remove what this panel spawned.", _small);
            _spawnScroll = GUILayout.BeginScrollView(_spawnScroll, GUILayout.ExpandHeight(true));
            if (_groups.Count > 0)
            {
                Section("Formations");
                _breakKm = Slider("Break range", _breakKm, 2f, 40f, "0 km");
                foreach (Group g in _groups.ToList())
                {
                    GUILayout.BeginHorizontal();
                    Color old = GUI.contentColor;
                    GUI.contentColor = g.Friendly ? Friendly : Enemy;
                    string state = g.Broken ? "broken" : g.OnPlayer ? "on your wing" : "holding";
                    GUILayout.Label($"{g.Name} x{g.Members.Count}  ({state})", _label);
                    GUI.contentColor = old;
                    GUILayout.FlexibleSpace();
                    if (!g.Broken && GUILayout.Button(g.Combat ? "Engage" : "Break", GUILayout.Width(58f))) BreakGroup(g, g.Combat ? "engaging" : "breaking");
                    if (g.Broken && GUILayout.Button("Rejoin", GUILayout.Width(58f))) Rejoin(g);
                    if (GUILayout.Button("X", GameUi.Close, GUILayout.Width(24f), GUILayout.Height(24f))) foreach (Spawned m in g.Members.ToList()) Delete(m);
                    GUILayout.EndHorizontal();
                }
                GUILayout.Space(6f);
                Section("Units");
            }
            foreach (Spawned s in _spawned.ToList())
            {
                GUILayout.BeginHorizontal();
                Vector3? w = WorldPos(s);
                string dist = w.HasValue ? $"{(w.Value - _ac.Position).magnitude / 1000f:0.0} km" : s.Waiting ? "waiting" : "loading";
                if (s.Dead) dist = "destroyed";
                string side = s.Air ? (s.Friendly ? "FRD" : "ENY") : "GND";
                string slot = s.Group != null ? (s.Group.Leader == s ? " (lead)" : $" (#{s.Slot + 1})") : "";
                GUILayout.Label($"{side}  {s.Name}{slot}", _label);
                GUILayout.FlexibleSpace();
                GUILayout.Label(dist, _small, GUILayout.Width(58f));
                if (GUILayout.Button("X", GameUi.Close, GUILayout.Width(24f), GUILayout.Height(24f))) Delete(s);
                GUILayout.EndHorizontal();
            }
            if (_spawned.Count == 0) GUILayout.Label("Nothing spawned yet.", _small);
            GUILayout.EndScrollView();
        }

        // ---------------------------------------------------------------- formation editor
        private void FormationTab()
        {
            _formScroll = GUILayout.BeginScrollView(_formScroll, GUILayout.Height(120f));
            for (int i = 0; i < Formations.All.Count; i++)
            {
                Formation f = Formations.All[i];
                string label = $"{f.Name} ({f.Slots.Count}){(f.BuiltIn ? "" : "  *")}";
                if (GUILayout.Button(label, i == _formIdx ? _listBtnOn : _listBtn)) { _formIdx = i; _editSlot = -1; _formName = f.BuiltIn ? "" : f.Name; }
            }
            GUILayout.EndScrollView();

            // the canvas itself is drawn after the panel layout, in screen space (see FormationCanvas)
            Rect r = GUILayoutUtility.GetRect(300f, 230f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) _canvasLocal = r;
            GUILayout.Label("Click empty space to add a slot, drag to move, right-click to remove. Up = forward. Editing a built-in formation makes a copy.", _small);

            Formation sh = Shape;
            if (_editSlot > 0 && _editSlot < sh.Slots.Count)
            {
                Slot sl = sh.Slots[_editSlot];
                GUILayout.Label($"Slot {_editSlot + 1}", _label);
                float x = Slider("Right", sl.X, -6f, 6f, "0.00"), z = Slider("Forward", sl.Z, -8f, 4f, "0.00"), y = Slider("Height", sl.Y, -300f, 300f, "0 m");
                if (x != sl.X || z != sl.Z || y != sl.Y) { sl = EditableSlot(_editSlot); sl.X = x; sl.Z = z; sl.Y = y; }
            }
            _airSpacing = Slider("Air spacing", _airSpacing, 30f, 1000f, "0 m");
            _groundSpacing = Slider("Gnd spacing", _groundSpacing, 5f, 300f, "0 m");

            GUILayout.BeginHorizontal();
            GUILayout.Label("Name", _label, GUILayout.Width(55f));
            _formName = GUILayout.TextField(_formName ?? "", 30);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Save as new"))
            {
                Formation copy = sh.Clone(string.IsNullOrWhiteSpace(_formName) ? sh.Name + " copy" : _formName.Trim());
                Formations.All.Add(copy);
                _formIdx = Formations.All.Count - 1;
                Formations.Save();
                Status($"Saved formation '{copy.Name}'");
            }
            GUI.enabled = !sh.BuiltIn;
            if (GUILayout.Button("Save"))
            {
                if (!string.IsNullOrWhiteSpace(_formName)) sh.Name = _formName.Trim();
                Formations.Save();
                Status($"Saved formation '{sh.Name}'");
            }
            if (GUILayout.Button("Delete"))
            {
                Formations.All.Remove(sh);
                _formIdx = 0;
                _editSlot = -1;
                Formations.Save();
                Status("Formation deleted");
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Mirror")) { Formation f = EditableShape(); foreach (Slot s in f.Slots) s.X = -s.X; }
            if (GUILayout.Button("Clear")) { Formation f = EditableShape(); f.Slots.RemoveRange(1, f.Slots.Count - 1); _editSlot = -1; }
            if (GUILayout.Button("Use it")) { _tab = _placeGround ? Tab.Ground : Tab.Aircraft; }
            GUILayout.EndHorizontal();
        }

        /// <summary>The current formation, copied first if it is a built-in one.</summary>
        private Formation EditableShape()
        {
            Formation f = Shape;
            if (!f.BuiltIn) return f;
            Formation copy = f.Clone(f.Name + " (custom)");
            Formations.All.Add(copy);
            _formIdx = Formations.All.Count - 1;
            _formName = copy.Name;
            return copy;
        }

        private Slot EditableSlot(int i) => EditableShape().Slots[i];

        private Vector2 CanvasOrigin => new Vector2(_canvasScreen.center.x, _canvasScreen.y + _canvasScreen.height * 0.3f);
        private Vector2 SlotToCanvas(Slot s) => CanvasOrigin + new Vector2(s.X * UnitPx, -s.Z * UnitPx);

        private void FormationCanvas(Event e)
        {
            if (_canvasLocal.width < 10f) return;
            Rect content = GameUi.ContentRect(_panel);
            _canvasScreen = new Rect(content.x + _canvasLocal.x, content.y + _canvasLocal.y, _canvasLocal.width, _canvasLocal.height);
            Rect c = _canvasScreen;
            Formation f = Shape;
            Vector2 o = CanvasOrigin;

            if (e.type == EventType.Repaint)
            {
                Draw.Rect(c, GameUi.FieldColor);
                Color grid = new Color(0.45f, 0.55f, 0.85f, 0.14f);
                for (float x = o.x % UnitPx; x < c.xMax; x += UnitPx) if (x > c.x) Draw.Line(new Vector2(x, c.y), new Vector2(x, c.yMax), grid, 1f);
                for (float y = c.y + (o.y - c.y) % UnitPx; y < c.yMax; y += UnitPx) Draw.Line(new Vector2(c.x, y), new Vector2(c.xMax, y), grid, 1f);
                Draw.Line(new Vector2(o.x, c.y), new Vector2(o.x, c.yMax), new Color(0.45f, 0.6f, 1f, 0.35f), 1f);
                Draw.Text(new Vector2(c.x + 30f, c.y + 10f), "FWD \u2191", Accent, 10);
                float sp = _placeGround ? _groundSpacing : _airSpacing;
                Draw.Text(new Vector2(c.xMax - 60f, c.yMax - 10f), $"grid {sp:0} m", GameUi.TextDim, 10);
                for (int i = 0; i < f.Slots.Count; i++)
                {
                    Vector2 p = SlotToCanvas(f.Slots[i]);
                    if (!c.Contains(p)) continue;
                    Color col = i == 0 ? Accent : i == _editSlot ? new Color(1f, 0.95f, 0.3f) : Color.white;
                    Draw.Triangle(p, 0f, 9f, col, 2f);
                    Draw.Text(p + new Vector2(0f, 14f), i == 0 ? "LEAD" : (i + 1).ToString(), col, 10);
                    if (Mathf.Abs(f.Slots[i].Y) > 0.5f) Draw.Text(p + new Vector2(22f, 0f), $"{f.Slots[i].Y:+0;-0}m", new Color(0.7f, 0.85f, 1f), 9);
                }
                Draw.Text(new Vector2(c.center.x, c.yMax - 10f), $"{f.Name}  \u2022  {f.Slots.Count} slots", Accent, 11);
                return;
            }

            Vector2 m = e.mousePosition;
            if (e.type == EventType.MouseUp) _dragging = false;
            if (!c.Contains(m)) return;
            int hit = -1;
            for (int i = 0; i < f.Slots.Count; i++) if ((SlotToCanvas(f.Slots[i]) - m).magnitude < 12f) { hit = i; break; }
            float sx = Mathf.Round((m.x - o.x) / UnitPx * 4f) / 4f, sz = Mathf.Round(-(m.y - o.y) / UnitPx * 4f) / 4f;

            if (e.type == EventType.MouseDown && e.button == 0)
            {
                GUIUtility.keyboardControl = 0;
                if (hit > 0) { _editSlot = hit; _dragging = true; }
                else if (hit == 0) _editSlot = -1;
                else if (f.Slots.Count < 16)
                {
                    Formation ef = EditableShape();
                    ef.Slots.Add(new Slot(sx, sz));
                    _editSlot = ef.Slots.Count - 1;
                    _dragging = true;
                }
                else Status("16 slots at most");
                e.Use();
            }
            else if (e.type == EventType.MouseDown && e.button == 1 && hit > 0)
            {
                Formation ef = EditableShape();
                ef.Slots.RemoveAt(hit);
                _editSlot = -1;
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && _dragging && _editSlot > 0 && _editSlot < f.Slots.Count)
            {
                Slot sl = EditableSlot(_editSlot);
                sl.X = sx;
                sl.Z = sz;
                e.Use();
            }
        }

        // ---------------------------------------------------------------- widgets
        private string Search(string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search", _label, GUILayout.Width(55f));
            string v = GUILayout.TextField(value ?? "", 40);
            if (GUILayout.Button("X", GUILayout.Width(28f))) { v = ""; GUIUtility.keyboardControl = 0; }
            GUILayout.EndHorizontal();
            return v;
        }

        private int Cycle(string label, int index, List<string> items)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _label, GUILayout.Width(55f));
            if (GUILayout.Button("<", GUILayout.Width(24f))) index = index <= -1 ? items.Count - 1 : index - 1;
            string shown = index >= 0 && index < items.Count ? items[index] : "Any";
            if (GUILayout.Button(shown)) index = -1;
            if (GUILayout.Button(">", GUILayout.Width(24f))) index = index >= items.Count - 1 ? -1 : index + 1;
            GUILayout.EndHorizontal();
            return index;
        }

        private float Slider(string label, float v, float min, float max, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _label, GUILayout.Width(80f));
            v = GUILayout.HorizontalSlider(v, min, max);
            GUILayout.Label(v.ToString(fmt), _label, GUILayout.Width(62f));
            GUILayout.EndHorizontal();
            return v;
        }

        // ---------------------------------------------------------------- markers over spawned units
        private void DrawMarkers()
        {
            foreach (Spawned s in _spawned)
            {
                Vector3? w = WorldPos(s);
                if (!w.HasValue || s.Dead) continue;
                Vector2? p = Project(w.Value);
                if (!p.HasValue) continue;
                Color c = s.Air && s.Friendly ? Friendly : Enemy;
                if (s.Air && s.Friendly) Draw.Square(p.Value, 8f, c, 1.5f); else Draw.Diamond(p.Value, 9f, c, 1.5f);
                float km = (w.Value - _ac.Position).magnitude / 1000f;
                Draw.Text(p.Value + new Vector2(0, 18f), $"{s.Name}  {km:0.0} km", c, 10);
            }
        }
    }
}
