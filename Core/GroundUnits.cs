using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Damage;
using Assets.Scripts.Flight.Explosions;
using Assets.Scripts.Flight.WorldObjects.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Flight.WorldObjects.Vehicles.Land;
using HarmonyLib;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Puts the game's own ground units into the world.
    ///
    /// The game's spawner (FlightSceneNetworkScript.SpawnFlightObject) only takes objects made for it, which are the ships and
    /// the locomotives. Everything else (SAM launchers, AA tanks, trucks, cars, buildings) is a plain prefab that the game places
    /// as part of a scene, so it is copied here instead, as a child of the scene root, which the game shifts with the world.
    /// Units stand still (no physics) until they are destroyed: they can't slide down a hill or fall through land that isn't loaded.
    /// </summary>
    public static class GroundUnits
    {
        public const string Combat = "flight/worldobjects/combat/", Land = "flight/worldobjects/vehicles/land/";
        public const string AaTank = Land + "antiaircrafttank", Launcher = Combat + "missilelauncher", Laser = Combat + "laserturret", SamSite = Combat + "missiledefensebase";
        public const string Apc = Land + "convoy/vehicles/apcconvoy", Truck = Land + "convoy/vehicles/convoytruck";
        /// <summary>Not a prefab of the game: APCs and trucks in a column.</summary>
        public const string Convoy = "sp2/convoy";

        private static GameObject _shelf;      // switched off: what is put together here doesn't start running yet
        private static readonly AccessTools.FieldRef<GroundTarget, Transform> TargetTransform = AccessTools.FieldRefAccess<GroundTarget, Transform>("_transform");

        public static bool IsWeapon(string path) => path == Launcher || path == Laser || path == SamSite;
        public static bool IsStructure(string path) => path.Contains("/structures/") || path.Contains("/unique/");
        private static bool IsSea(string path) => path.Contains("/vehicles/sea/") || path.EndsWith("/brownpearl") || path.EndsWith("/cthulhu");
        private static bool HasScripts(string path) => IsWeapon(path) || path == AaTank || path == Apc || path == Truck;

        /// <summary>The prefabs a unit is made of: where they stand, in metres (x right, y forward).</summary>
        private static IEnumerable<(string Path, Vector2 At)> Parts(string path)
        {
            if (path == SamSite)
            {
                yield return (Launcher, new Vector2(0f, 45f));
                yield return (Launcher, new Vector2(40f, -25f));
                yield return (Launcher, new Vector2(-40f, -25f));
                yield return (Laser, Vector2.zero);
            }
            else if (path == Convoy)
                for (int i = 0; i < 5; i++) yield return (i == 0 || i == 4 ? Apc : Truck, new Vector2(0f, 40f - i * 20f));
            else yield return (path, Vector2.zero);
        }

        public static bool Exists(string path)
        {
            foreach (var p in Parts(path)) if (Resources.Load<GameObject>(p.Path) == null) return false;
            return true;
        }

        /// <summary>The highest solid ground at a spot. Aircraft and other placed units don't count, placed buildings do.</summary>
        public static bool FindGround(Vector3 at, out Vector3 point, out Vector3 normal)
        {
            point = at;
            normal = Vector3.up;
            float best = float.MaxValue;
            foreach (RaycastHit h in Physics.RaycastAll(new Vector3(at.x, at.y + 10000f, at.z), Vector3.down, 30000f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.collider == null || h.distance >= best || h.collider.GetComponentInParent<AircraftScript>() != null) continue;
                GroundUnit u = h.collider.GetComponentInParent<GroundUnit>();
                if (u != null && !IsStructure(u.Path)) continue;
                best = h.distance;
                point = h.point;
                normal = h.normal;
            }
            return best < float.MaxValue;
        }

        /// <summary>Places a unit at a spot in the world (its height is looked up). Null if that isn't possible; why says so.</summary>
        public static GroundUnit Spawn(string path, string name, Vector3 at, float heading, out string why)
        {
            why = null;
            FloatingOriginScript origin = FloatingOriginScript.Instance;
            if (origin == null || FlightSceneScript.Instance == null) { why = "not in a flight"; return null; }
            if (_shelf == null) { _shelf = new GameObject("SP2 ground unit parts"); _shelf.SetActive(false); }
            GameObject root = null;
            try
            {
                float sea = GameWorld.Instance.FloatingOriginSeaLevel ?? float.MinValue;
                bool land = FindGround(at, out Vector3 centre, out _) && centre.y > sea - 0.5f;
                if (!land)
                {
                    if (!IsSea(path) && !IsStructure(path)) { why = "it needs land to stand on"; return null; }
                    if (sea > float.MinValue) centre.y = sea;
                }

                // weapons stand under the game's own SAM site object, which handles their damage, smoke and target markers
                root = IsWeapon(path) ? UnityEngine.Object.Instantiate(Load(SamSite), _shelf.transform) : new GameObject();
                root.name = "SP2 " + name;
                root.transform.SetParent(_shelf.transform, false);
                root.transform.SetPositionAndRotation(centre, Quaternion.identity);
                var unit = root.AddComponent<GroundUnit>();
                unit.Path = path;

                Quaternion yaw = Quaternion.Euler(0f, heading, 0f);
                foreach (var part in Parts(path))
                {
                    Vector3 p = centre + yaw * new Vector3(part.At.x, 0f, part.At.y), up = Vector3.up;
                    if (land && FindGround(p, out Vector3 g, out Vector3 n) && g.y > sea - 0.5f)
                    {
                        p = g;
                        if (path.Contains("/vehicles/") && Vector3.Angle(Vector3.up, n) < 30f || path == Convoy) up = n;
                    }
                    else if (land && part.At != Vector2.zero) continue;      // this one would be in the water
                    AddPart(unit, part.Path, name, p, Quaternion.FromToRotation(Vector3.up, up) * yaw, !land);
                }

                root.transform.SetParent(origin.transform, true);           // direct child of the scene root: the game shifts it with the world
                root.SetActive(true);
                unit.Begin();
                return unit;
            }
            catch (Exception ex)
            {
                Shared.Log?.LogError($"Ground units: {name} ({path}): {ex}");
                why = ex.Message;
                if (root != null) UnityEngine.Object.Destroy(root);
                return null;
            }
        }

        private static GameObject Load(string path) => Resources.Load<GameObject>(path) ?? throw new InvalidOperationException("the game has no " + path);

        private static void AddPart(GroundUnit unit, string path, string name, Vector3 at, Quaternion turn, bool afloat)
        {
            GameObject prefab = Load(path), go = UnityEngine.Object.Instantiate(prefab, _shelf.transform);
            bool scripted = HasScripts(path);
            if (!scripted) Strip(go);

            // some prefabs kept the place and heading they had in the game's world
            Quaternion own = Vector3.Dot(prefab.transform.rotation * Vector3.up, Vector3.up) > 0.99f ? Quaternion.identity : prefab.transform.rotation;
            go.transform.SetPositionAndRotation(Vector3.zero, own);
            Vector3 shift = Vector3.zero;
            if (Measure(go.transform, out Bounds b))
            {
                bool pivotIsGround = IsSea(path) && afloat || IsStructure(path) && b.min.y <= 0.01f && b.min.y > -0.3f * b.size.y;
                if (!pivotIsGround) shift.y = -b.min.y;
                if (Mathf.Abs(b.center.x) > b.extents.x) shift.x = -b.center.x;
                if (Mathf.Abs(b.center.z) > b.extents.z) shift.z = -b.center.z;
            }
            if (path.EndsWith("/blimp")) shift.y += 120f;
            else if (path.EndsWith("/hot air balloon")) shift.y += 60f;

            go.transform.SetParent(unit.transform, true);
            go.transform.SetPositionAndRotation(at + turn * shift, turn * own);
            go.SetActive(true);                                             // the launcher and the laser are stored switched off

            if (scripted)
            {
                if (go.TryGetComponent(out Rigidbody rb)) rb.isKinematic = true;
                if (go.TryGetComponent(out AntiAircraftTankScript tank)) { tank.IsTrainingTarget = false; tank.IsHostile = true; }
            }
            else if (!IsStructure(path))
            {
                var body = go.AddComponent<Rigidbody>();                    // so a hit on any of its colliders finds the script below
                body.isKinematic = true;
                body.useGravity = false;
                var hit = go.AddComponent<PlainUnit>();
                hit.Name = name;
                hit.Middle = new Vector3(b.center.x, b.center.y, b.center.z);
                hit.Health = path.EndsWith("/truck-mine") || path.EndsWith("/hercules") ? 120f : path.Contains("/trains/") || IsSea(path) ? 200f : 35f;
            }
        }

        /// <summary>The size of everything visible, in world directions, with the object where it is now.</summary>
        private static bool Measure(Transform root, out Bounds box)
        {
            box = default;
            bool any = false;
            foreach (MeshFilter f in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (f.sharedMesh == null || !f.TryGetComponent(out MeshRenderer r) || !r.enabled || !Shown(f.transform, root)) continue;
                Bounds m = f.sharedMesh.bounds;
                Matrix4x4 to = f.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 p = to.MultiplyPoint3x4(m.center + Vector3.Scale(m.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
                    if (any) box.Encapsulate(p); else { box = new Bounds(p, Vector3.zero); any = true; }
                }
            }
            return any;
        }

        private static bool Shown(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent) if (!t.gameObject.activeSelf) return false;
            return true;
        }

        /// <summary>Leaves only the looks and the colliders: these scripts expect a road, a track, a carrier or the network.</summary>
        private static void Strip(GameObject go)
        {
            // some scripts need others, so the dependent ones have to go first: last to first, a few times over
            for (int pass = 0; pass < 5; pass++)
            {
                MonoBehaviour[] all = go.GetComponentsInChildren<MonoBehaviour>(true).Where(m => m != null && !(m.GetType().Namespace ?? "").StartsWith("TMPro")).ToArray();
                if (all.Length == 0) break;
                for (int i = all.Length - 1; i >= 0; i--) if (all[i] != null && !Needed(all[i])) UnityEngine.Object.DestroyImmediate(all[i]);
            }
            foreach (Joint j in go.GetComponentsInChildren<Joint>(true)) UnityEngine.Object.DestroyImmediate(j);
            foreach (Animator a in go.GetComponentsInChildren<Animator>(true)) UnityEngine.Object.DestroyImmediate(a);
            foreach (AudioSource a in go.GetComponentsInChildren<AudioSource>(true)) UnityEngine.Object.DestroyImmediate(a);
            foreach (Rigidbody r in go.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(r);
            foreach (Collider c in go.GetComponentsInChildren<Collider>(true)) if (c.isTrigger) UnityEngine.Object.DestroyImmediate(c);
        }

        private static bool Needed(MonoBehaviour m)
        {
            foreach (MonoBehaviour other in m.GetComponents<MonoBehaviour>())
            {
                if (other == null || other == m) continue;
                foreach (RequireComponent q in other.GetType().GetCustomAttributes<RequireComponent>(true))
                    if (Is(q.m_Type0, m) || Is(q.m_Type1, m) || Is(q.m_Type2, m)) return true;
            }
            return false;
        }

        private static bool Is(Type t, MonoBehaviour m) => t != null && t.IsInstanceOfType(m);

        /// <summary>Takes a unit away. Its target markers go first: the game's weapons read a target's position without checking it still exists.</summary>
        public static void Remove(GroundUnit unit)
        {
            if (unit == null) return;
            ForgetTargets(unit.transform);
            UnityEngine.Object.Destroy(unit.gameObject);
        }

        internal static void ForgetTargets(Transform of)
        {
            TargetRegistry reg = FlightSceneScript.Instance?.TargetRegistry;
            if (reg == null) return;
            foreach (GroundTarget t in reg.Targets.OfType<GroundTarget>().ToList())
            {
                Transform at = TargetTransform(t);
                if (at == null || !at.IsChildOf(of)) continue;
                t.MarkAsDead();
                reg.UnregisterTarget(t);
            }
        }
    }

    /// <summary>One placed unit. Runs what the game leaves to a ship or a scripted base: aiming, arming and dying.</summary>
    public sealed class GroundUnit : MonoBehaviour
    {
        public string Path { get; internal set; }

        private static readonly AccessTools.FieldRef<NpcTargetingSystem, List<TrackedTarget>> TargetsOf = AccessTools.FieldRefAccess<NpcTargetingSystem, List<TrackedTarget>>("_targets");
        private static readonly MethodInfo Light = AccessTools.Method(typeof(SimpleGroundVehicleScript), "OnLightDamageReceived"), Critical = AccessTools.Method(typeof(SimpleGroundVehicleScript), "OnCriticalDamageReceived");

        private MissileDefenseBaseScript _base;
        private RotatingMissileLauncherScript[] _launchers;
        private RotatingLaserDefenseScript[] _lasers;
        private AntiAircraftTankScript[] _tanks;
        private SimpleGroundVehicleScript[] _vehicles;
        private PlainUnit[] _plain;
        private readonly Dictionary<RotatingLaserDefenseScript, GroundTarget> _laserTargets = new Dictionary<RotatingLaserDefenseScript, GroundTarget>();
        private NpcTargetingSystem _aim;
        private bool _laserArmed;
        private int _frames;

        /// <summary>Everything in it is destroyed (wrecks may still be there).</summary>
        public bool Dead
        {
            get
            {
                if (_launchers == null) return false;
                int n = _launchers.Length + _lasers.Length + _tanks.Length + _vehicles.Length + _plain.Length;
                return n > 0 && _launchers.All(l => l == null || l.IsDisabled) && _lasers.All(l => l == null || l.IsDisabled) && _tanks.All(t => t == null || t.IsDead)
                    && _vehicles.All(v => v == null || v.IsDestroyed) && _plain.All(p => p == null || p.Dead);
            }
        }

        internal void Begin()
        {
            _base = GetComponent<MissileDefenseBaseScript>();
            _launchers = GetComponentsInChildren<RotatingMissileLauncherScript>();
            _lasers = GetComponentsInChildren<RotatingLaserDefenseScript>();
            _tanks = GetComponentsInChildren<AntiAircraftTankScript>();
            _vehicles = GetComponentsInChildren<SimpleGroundVehicleScript>();
            _plain = GetComponentsInChildren<PlainUnit>();

            if (_launchers.Length > 0)
            {
                _aim = new NpcTargetingSystem(1);       // the hostile team
                foreach (RotatingMissileLauncherScript l in _launchers) { l.InitializeTargetingSystem(_aim); l.Arm(); }
            }
            foreach (AntiAircraftTankScript t in _tanks)
            {
                // subscribed before the tank does it itself, so its body is loose by the time it blows apart
                var body = t.GetComponent<Rigidbody>();
                t.DamageableBody.DamageThresholdReached += (s, e) => { if (body != null) body.isKinematic = false; };
            }
            foreach (SimpleGroundVehicleScript v in _vehicles)
            {
                SimpleGroundVehicleScript vehicle = v;
                var body = v.GetComponent<Rigidbody>();
                v.Initialize(body, null, null);
                v.EnableWheelPhysics = false;           // parked
                if (!v.TryGetComponent(out DamageableBody damage)) continue;
                damage.DamageThresholdReached += (s, e) =>
                {
                    if (vehicle.IsDestroyed) return;
                    if (e.NewThresholdLevel == 1) Light.Invoke(vehicle, null);
                    else if (e.NewThresholdLevel >= 2) { body.isKinematic = false; Critical.Invoke(vehicle, null); }
                };
            }
        }

        private void Update()
        {
            if (_launchers == null || PauseManager.Paused || FlightSceneScript.Instance == null) return;
            // only once their own Start has run: before that the vehicles would register themselves as a target twice
            if (++_frames == 3) foreach (SimpleGroundVehicleScript v in _vehicles) if (v != null && !v.IsDestroyed) v.IsHostile = true;
            if (_plain.Length > 0 && _plain.All(p => p == null)) { Destroy(gameObject); return; }     // blown up: nothing left of it
            Vector3 eye = transform.position + Vector3.up * 8f;
            if (_aim != null && _launchers.Any(l => l != null && !l.IsDisabled)) _aim.Update(eye);     // its radar dies with the last launcher
            if (_lasers.Length > 0 && _base != null && _base.TargetingSystem != null) RunLasers(eye);
        }

        /// <summary>The site object lists the bombs, missiles and rockets you fire; the lasers shoot those down.</summary>
        private void RunLasers(Vector3 eye)
        {
            NpcTargetingSystem sys = _base.TargetingSystem;
            if (!_laserArmed)
            {
                _laserArmed = true;
                sys.TeamId = 3;                         // the game files your weapons under the hostile team: only its enemies would shoot at them
                foreach (RotatingLaserDefenseScript l in _lasers)
                {
                    l.InitializeTargetingSystem(sys);
                    l.Arm();
                    var t = new GroundTarget("Laser Turret", l.transform, 10000f, 1);
                    _laserTargets[l] = t;
                    FlightSceneScript.Instance.TargetRegistry.RegisterTarget(t);
                }
            }
            TargetsOf(sys).RemoveAll(t => !(t.Target is EnemyLaserWeaponTarget) || t.Target.IsDead);
            sys.Update(eye);
            foreach (var p in _laserTargets) if (p.Key == null || p.Key.IsDisabled) p.Value.MarkAsDead();
        }

        private void OnDestroy()
        {
            if (_base != null) _base.IsHostile = false;
            if (FlightSceneScript.Instance == null) return;     // the flight is over: the game has let go of everything already
            _aim?.OnDestroy();
            if (_base != null) _base.TargetingSystem?.OnDestroy();
        }
    }

    /// <summary>
    /// A car, parked plane, boat... that the game has no damage rules for. Its bombs, missiles, rockets and bullets look for
    /// IDamageableObject on what they hit, so this is all it takes to be destroyable.
    /// </summary>
    internal sealed class PlainUnit : MonoBehaviour, IDamageableObject
    {
        public string Name;
        public Vector3 Middle;
        public float Health = 35f;
        public bool Dead { get; private set; }

        private float _damage;
        private GroundTarget _target;

        public Rigidbody RigidBody => null;      // the game would push this

        private void Start()
        {
            _target = new GroundTarget(Name, transform, 5000f, 1);
            FlightSceneScript.Instance?.TargetRegistry.RegisterTarget(_target);
        }

        public void OnDamageReceived(DamageType type, float damage, int? playerId, Vector3? position = null, Vector3? normal = null) { if (type != DamageType.Collision) Hit(damage); }
        public void OnExplosiveForce(float force, int? playerId, Vector3 position, Vector3? normal) => Hit(force);
        public void OnStandardBulletHit(float damage, int? playerId, Vector3 hitLocation, Vector3 hitNormal) => Hit(damage * 0.4f);

        private void Hit(float damage)
        {
            if (Dead || !(damage > 0f)) return;
            _damage += damage;
            if (_damage < Health) return;
            Dead = true;
            _target?.MarkAsDead();
            Invoke(nameof(Explode), 0.05f);     // never from inside the blast that is being worked out now
        }

        private void Explode()
        {
            FlightSceneScript.Instance?.CreateExplosion("GeneralExplosion", transform.TransformPoint(Middle), 1f, null, null, null, ExplosiveWeaponImpactType.Structure);
            Destroy(gameObject);
        }
    }
}
