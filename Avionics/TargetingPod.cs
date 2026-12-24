using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics
{
    /// <summary>
    /// Takes over the pointing of the game's targeting pod on the player's jet. The part, its laser spot, its camera view and the
    /// cockpit TGP page stay the game's; they just follow this. The game's own version can only stare at a spot on the ground.
    /// </summary>
    internal sealed class PodSystem : ICameraVideoStreamConsumer
    {
        public enum Mode { Free, Area, Track }

        public static PodSystem Self;
        public string Name => "SP2 Avionics pod panel";

        // settings, set by the plugin
        public bool Enabled = true, AutoTrack = true;
        public float LaserRange = 20000f, VideoHz = 30f, SlewSpeed = 1f;
        public int VideoSize = 1024;

        public TargetingPodScript Pod { get; private set; }
        public Mode State { get; private set; } = Mode.Free;
        public string TrackName { get; private set; } = "";
        public float Range { get; private set; }
        public bool Masked { get; private set; }
        public Vector3 AimWorld { get; private set; }
        public Flir.Picture View = Flir.Picture.WhiteHot;
        public bool Lasing => Pod != null && Pod.IsActive && Pod.Target != null && Pod.Target.IsActive;
        public RenderTexture Video => _stream?.RenderTexture;
        public Target Tracked => State == Mode.Track ? _target : null;

        private const float WideFov = 30f, NarrowFov = 0.5f;
        private const int Terrain = 1 << 20;
        private Vector3 _abs;                    // the aim point on the map: the world shifts around the player, this doesn't
        private Vector3 _dir = Vector3.forward;  // Free: a fixed direction in the world
        private Target _target;
        private Transform _object;               // tracking something the game doesn't list as a target
        private Vector3 _objectLocal;
        private float _blend = 1f, _slewHeld, _nextMask, _nextFrame;
        private bool _slewing;
        private float _gameMin, _gameMax;
        private AircraftScript _ac;
        private ICameraVideoStream _stream;
        private readonly Flir _flir = new Flir();
        private static readonly RaycastHit[] Hits = new RaycastHit[64];

        private static readonly AccessTools.FieldRef<TargetingPodScript, float> FovMin = AccessTools.FieldRefAccess<TargetingPodScript, float>("_fovMin");
        private static readonly AccessTools.FieldRef<TargetingPodScript, float> FovMax = AccessTools.FieldRefAccess<TargetingPodScript, float>("_fovMax");
        private static readonly AccessTools.FieldRef<TargetingPodScript, Vector2> SlewRequest = AccessTools.FieldRefAccess<TargetingPodScript, Vector2>("_slewFrameRequest");
        private static readonly AccessTools.FieldRef<TargetingPodScript, Transform> Swivel = AccessTools.FieldRefAccess<TargetingPodScript, Transform>("_podSwivelMesh");
        private static readonly AccessTools.FieldRef<TargetingPodScript, Transform> Lens = AccessTools.FieldRefAccess<TargetingPodScript, Transform>("_podCameraMesh");
        private static readonly AccessTools.FieldRef<TargetingPodScript, CameraVideoStream> Stream = AccessTools.FieldRefAccess<TargetingPodScript, CameraVideoStream>("_videoStream");

        // ------------------------------------------------------------------ every frame, in place of the game's UpdateCamera
        /// <summary>False = not ours (another aircraft, or switched off): let the game do it.</summary>
        public bool Drive(TargetingPodScript pod)
        {
            AircraftScript ac = pod.PartScript?.Aircraft;
            if (!Enabled || Shared.Multiplayer || ac == null || ac != Shared.Player || ac.TargetingPod != pod) return false;
            if (pod != Pod) Adopt(pod, ac);

            Vector3 eye = pod.transform.position;
            bool dragged = pod.Target.IsUserInteracting;             // the player drags the laser marker in the main view
            if (dragged) { SetArea(pod.Target.Position); _blend = 1f; }
            else Steer(pod, eye);

            // where to look
            Vector3 aim = Aim(eye);
            Vector3 dir = aim - eye;
            Range = State == Mode.Free ? 0f : dir.magnitude;
            dir = dir.sqrMagnitude > 0.01f ? dir.normalized : pod.transform.forward;
            Quaternion want = Quaternion.LookRotation(dir, UpFor(dir));
            _blend = Mathf.Clamp01(_blend + Time.unscaledDeltaTime * 2.5f);
            pod.transform.rotation = _blend >= 1f ? want : Quaternion.Slerp(pod.transform.rotation, want, _blend * _blend);
            AimWorld = aim;
            TurnMeshes(pod);

            // the laser
            if (!dragged)
            {
                pod.Target.IsActive = State != Mode.Free && Range <= LaserRange;
                pod.Target.SetPosition(aim);
            }
            if (Time.unscaledTime >= _nextMask)
            {
                _nextMask = Time.unscaledTime + 0.25f;
                Masked = State != Mode.Free && Range > 60f && Physics.Raycast(eye, dir, Range - 40f, Terrain, QueryTriggerInteraction.Ignore);
            }
            Camera(pod);
            return true;
        }

        private void Adopt(TargetingPodScript pod, AircraftScript ac)
        {
            Pod = pod;
            _ac = ac;
            _stream = null;
           
            _gameMin = FovMin(pod); _gameMax = FovMax(pod);
            FovMin(pod) = NarrowFov;
            FovMax(pod) = WideFov;
            pod.Zoom = pod.Zoom;                                     // works the field of view out again
            SlaveNose();
            _blend = 1f;
            AvionicsPlugin.Log?.LogInfo($"Targeting pod taken over (the game's range limit was {pod.Data.MaxDistance:0} m, laser now {LaserRange:0} m).");
        }

        /// <summary>Gives the pod back to the game as it was.</summary>
        public void Forget()
        {
            if (Pod != null)
            {
                WantVideo(false);
                FovMin(Pod) = _gameMin; FovMax(Pod) = _gameMax;
                Pod.Zoom = Pod.Zoom;
                Camera cam = Stream(Pod)?.RenderCamera;
                if (cam != null) cam.enabled = true;
            }
            Pod = null; _ac = null; _stream = null;
            Clear();
            State = Mode.Free;
        }

        private void Steer(TargetingPodScript pod, Vector3 eye)
        {
            AircraftControls c = _ac.Controls;
            Keyboard kb = Keyboard.current;
            bool fast = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            float x = c.TargetingPodSlewLeftRight, y = c.TargetingPodSlewUpDown;
            Vector2 move = SlewRequest(pod);                         // mouse drag in the pod's own camera view, degrees
            bool keys = x != 0f || y != 0f;
            _slewHeld = keys ? _slewHeld + dt : 0f;
            // always the same speed across the picture; a tap nudges, holding speeds up
            float rate = pod.Fov * SlewSpeed * Mathf.Lerp(0.18f, 0.9f, Mathf.Clamp01(_slewHeld / 0.8f)) * (fast ? 2f : 1f) * dt;
            move += new Vector2(x, -y) * rate;
            if (move.sqrMagnitude > 0f)
            {
                Quaternion look = pod.transform.rotation;
                Vector3 dir = look * (Quaternion.Euler(move.y, move.x, 0f) * Vector3.forward);
                PointAlong(eye, dir);
                _blend = 1f;
                _slewing = true;
            }
            else if (_slewing && !keys)
            {
                _slewing = false;
                if (AutoTrack) TrackNear(eye, pod.transform.forward, pod.Fov * 0.05f, true);
            }
            if (c.TargetingPodZoom != 0f) pod.Zoom += c.TargetingPodZoom * 0.4f * (fast ? 2f : 1f) * dt;
        }

        private Vector3 Aim(Vector3 eye)
        {
            if (State == Mode.Track)
            {
                bool there = false;
                Vector3 p = Vector3.zero;
                try
                {
                    if (_target != null) { there = !_target.IsDead; if (there) p = _target.Position; }
                    else if (_object != null) { there = _object.gameObject.activeInHierarchy; p = _object.TransformPoint(_objectLocal); }
                }
                catch { there = false; }                             // unloaded this very frame
                if (there) { _abs = ToAbs(p); return p; }
                Clear();
                State = Mode.Area;                                   // destroyed: keep looking at where it was
            }
            if (State == Mode.Area) return Utility.ConvertAbsoluteToFloatingOriginPosition(_abs);
            return eye + _dir * 20000f;
        }

        /// <summary>Level picture, without the view spinning round when it passes straight below the jet.</summary>
        private Vector3 UpFor(Vector3 dir)
        {
            float steep = Mathf.InverseLerp(0.94f, 0.995f, Mathf.Abs(dir.y));
            if (steep <= 0f) return Vector3.up;
            Vector3 ahead = _ac.MainCockpit != null ? _ac.MainCockpit.transform.forward : Vector3.forward;
            ahead.y = 0f;
            ahead = ahead.sqrMagnitude > 0.01f ? ahead.normalized : Vector3.forward;
            return Vector3.Slerp(Vector3.up, dir.y < 0f ? ahead : -ahead, steep);
        }

        private static void TurnMeshes(TargetingPodScript pod)
        {
            Transform swivel = Swivel(pod), lens = Lens(pod);
            if (swivel == null || lens == null) return;
            Vector3 v = swivel.parent.InverseTransformDirection(pod.transform.forward);
            swivel.localRotation = Quaternion.Euler(0f, 0f, 90f + Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg);
            v = swivel.InverseTransformDirection(pod.transform.forward);
            lens.localRotation = Quaternion.Euler(-Mathf.Atan2(v.y, v.z) * Mathf.Rad2Deg, 0f, 0f);
        }

        // ------------------------------------------------------------------ choosing what to look at
        private static Vector3 ToAbs(Vector3 world) => Utility.ConvertFloatingOriginToAbsolutePosition(world);

        private void Clear() { _target = null; _object = null; TrackName = ""; }

        private void SetArea(Vector3 world) { Clear(); _abs = ToAbs(world); State = Mode.Area; }

        private void PointAlong(Vector3 eye, Vector3 dir)
        {
            dir.Normalize();
            if (Look(eye, dir, out Vector3 at, out _)) SetArea(at);
            else { Clear(); _dir = dir; State = Mode.Free; }
        }

        /// <summary>First thing in that direction that isn't the player's own jet: ground, sea, building, vehicle.</summary>
        private bool Look(Vector3 eye, Vector3 dir, out Vector3 at, out Rigidbody body)
        {
            const float far = 60000f;
            at = default;
            body = null;
            float best = float.MaxValue;
            int n = Physics.RaycastNonAlloc(new Ray(eye, dir), Hits, far, ~(1 << 26), QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                RaycastHit h = Hits[i];
                if (h.distance >= best) continue;
                PartScript part = h.collider.GetComponentInParent<PartScript>();
                if (part != null && part.Aircraft == _ac) continue;
                best = h.distance; at = h.point; body = h.rigidbody;
            }
            Vector3? sea = Utility.GetTerrainOrSeaIntersection(new Ray(eye, dir), GameWorld.Instance.FloatingOriginSeaLevel.GetValueOrDefault(), far, 0);
            if (sea.HasValue && (sea.Value - eye).magnitude < best) { at = sea.Value; body = null; best = 0f; }
            return best < float.MaxValue;
        }

        /// <summary>Follows the target nearest to that direction, else whatever loose object is right there. False = nothing to follow.</summary>
        private bool TrackNear(Vector3 eye, Vector3 dir, float cone, bool listedOnly)
        {
            Target best = null;
            float off = Mathf.Max(0.15f, cone);
            IReadOnlyList<Target> all = FlightSceneScript.Instance?.TargetRegistry?.Targets;
            if (all != null)
                foreach (Target t in all)
                {
                    if (!Trackable(t)) continue;
                    Vector3 d = t.Position - eye;
                    float a = Vector3.Angle(dir, d), dist = d.magnitude;
                    if (a >= off || dist > 60000f) continue;
                    if (dist > 60f && Physics.Raycast(eye, d / dist, dist - 40f, Terrain, QueryTriggerInteraction.Ignore)) continue;   // behind a hill
                    off = a; best = t;
                }
            if (best != null) { Follow(best); return true; }
            if (listedOnly) return false;
            if (!Look(eye, dir, out Vector3 at, out Rigidbody body) || body == null) return false;
            Clear();
            _object = body.transform;
            _objectLocal = _object.InverseTransformPoint(at);
            TrackName = "OBJECT";
            State = Mode.Track;
            return true;
        }

        private bool Trackable(Target t)
        {
            if (t == null || t == _ac.Target || t is LaserTarget || (t.TargetType & TargetType.AirAndGround) == 0) return false;
            try { return !t.IsDead && t.Visible; } catch { return false; }
        }

        private void Follow(Target t)
        {
            Clear();
            _target = t;
            TrackName = (t.Name ?? "TARGET").ToUpperInvariant();
            State = Mode.Track;
        }

        // ------------------------------------------------------------------ commands
        /// <summary>Lock on to what is in the middle of the picture, or let go of it again.</summary>
        public string ToggleTrack()
        {
            if (Pod == null || !Pod.IsActive) return Why();
            if (State == Mode.Track) { SetArea(AimWorld); return "POD: TRACK OFF"; }
            if (!TrackNear(Pod.transform.position, Pod.transform.forward, Pod.Fov * 0.15f, false)) { SelectForWeapon(); return "POD: NOTHING TO TRACK, HOLDING THE GROUND"; }
            _blend = 0.4f;
            SelectForWeapon();
            return "POD: TRACKING " + TrackName;
        }

        /// <summary>A click in the picture; offsets -1..1 from its middle, right and up.</summary>
        public void ClickAt(Vector2 at)
        {
            if (Pod == null || !Pod.IsActive) return;
            float k = Mathf.Tan(Pod.Fov * 0.5f * Mathf.Deg2Rad);
            Vector3 eye = Pod.transform.position, dir = (Pod.transform.rotation * new Vector3(at.x * k, at.y * k, 1f)).normalized;
            if (!TrackNear(eye, dir, Pod.Fov * 0.05f, false)) PointAlong(eye, dir);
            _blend = 0.3f;
            SelectForWeapon();
        }

        public void ReleaseTrack() { if (State == Mode.Track) SetArea(AimWorld); }

        private int _slave;
        /// <summary>Points the pod at the active steerpoint, then the selected or nearest hostile target, then straight ahead.</summary>
        public string Slave(Steerpoint stpt)
        {
            if (Pod == null || !Pod.IsActive) return Why();
            for (int i = 0; i < 3; i++)
            {
                int what = _slave;
                _slave = (_slave + 1) % 3;
                _blend = 0.05f;
                if (what == 0 && stpt != null)
                {
                    Clear();
                    _abs = stpt.Abs;
                    State = Mode.Area;
                    // a steerpoint's height is only as good as the map's: use the ground there if it is loaded
                    Vector3 w = Utility.ConvertAbsoluteToFloatingOriginPosition(_abs);
                    if (Physics.Raycast(w + Vector3.up * 3000f, Vector3.down, out RaycastHit hit, 6000f, Terrain)) _abs = ToAbs(hit.point);
                    return "POD: STEERPOINT " + stpt.Name;
                }
                if (what == 1)
                {
                    Target t = BestTarget();
                    if (t == null) continue;
                    Follow(t);
                    SelectForWeapon();
                    return "POD: " + TrackName;
                }
                if (what == 2) { SlaveNose(); return "POD: AHEAD"; }
            }
            return null;
        }

        private void SlaveNose()
        {
            Transform ck = _ac?.MainCockpit != null ? _ac.MainCockpit.transform : Pod.transform;
            Vector3 f = ck.forward;
            PointAlong(Pod.transform.position, (f + Vector3.down * 0.1f).normalized);
        }

        private Target BestTarget()
        {
            Target cur = _ac.TargetingSystem?.CurrentTarget;
            if (Trackable(cur)) return cur;
            Transform ck = _ac.MainCockpit.transform;
            var agg = FlightSceneScript.Instance.TeamAggressionManager;
            Target best = null;
            float score = float.MaxValue;
            foreach (Target t in FlightSceneScript.Instance.TargetRegistry.Targets)
            {
                if (!Trackable(t) || (t.TargetType & TargetType.Ground) == 0) continue;
                if (agg != null && agg.GetAggressionLevel(_ac.TeamId, t.TeamId) == AggressionLevel.Friendly) continue;
                Vector3 d = t.Position - ck.position;
                float a = Vector3.Angle(ck.forward, d);
                if (a > 75f || d.magnitude > 30000f) continue;
                float s = d.magnitude * (1f + a / 45f);
                if (s < score) { score = s; best = t; }
            }
            return best;
        }

        /// <summary>Laser weapons need the laser spot selected; anything else gets the target itself, if the game lists it.</summary>
        private void SelectForWeapon()
        {
            TargetingSystem ts = _ac?.TargetingSystem;
            if (ts == null) return;
            Target pick = !LaserWeapon(ts.SelectedWeaponSystem) && State == Mode.Track && _target != null && (_target.TargetType & ts.TargetFilter) != 0 ? _target : Pod.Target;
            foreach (TrackedTarget t in ts.Targets) if (t.Target == pick) { ts.CurrentTarget = pick; return; }
        }

        private static bool LaserWeapon(WeaponSystem ws)
        {
            if (ws == null) return false;
            foreach (WeaponPart wp in ws.Weapons)
            {
                if (wp?.Part == null || !wp.IsActive) continue;
                MissileScript m = wp.Part.GetModifier<MissileScript>();
                if (m != null) return m.Modifier.Seeker == SeekerType.Laser;
                BombScript b = wp.Part.GetModifier<BombScript>();
                if (b != null) return b.Modifier.IsLaserGuided;
                RocketPodScript p = wp.Part.GetModifier<RocketPodScript>();
                if (p != null) return p.Modifier.IsLaserGuided;
                RocketWeaponScript r = wp.Part.GetModifier<RocketWeaponScript>();
                if (r != null) return r.Modifier.IsLaserGuided;
            }
            return false;
        }

        /// <summary>Why there is no picture, in words the player can act on.</summary>
        public string Why()
        {
            AircraftScript ac = Shared.Player;
            TargetingPodScript pod = ac?.TargetingPod;
            if (pod == null) return "NO TARGETING POD ON THIS JET";
            if (ac.TargetingSystem.Mode != TargetingSystem.TargetingSystemMode.AirToGround) return "POD NEEDS AIR-TO-GROUND MODE";
            if (!pod.IsActive) return pod.Data.ActivationGroup == "0" ? "POD NOT READY" : $"POD OFF: SWITCH ON ACTIVATION GROUP {pod.Data.ActivationGroup}";
            return "POD NOT READY";
        }

        // ------------------------------------------------------------------ picture
        /// <summary>Asks for the pod's video while the panel shows it.</summary>
        public void WantVideo(bool want)
        {
            if (Pod == null) { _stream = null; return; }
            if (want && _stream == null && Pod.IsActive)
            {
                _stream = Pod.RequestVideoStream(this);
                _stream.Released += OnReleased;
            }
            else if (!want && _stream != null)
            {
                _stream.Released -= OnReleased;
                _stream = null;
                Pod.ReleaseVideoStream(this);
            }
        }

        private void OnReleased(ICameraVideoStream s) { s.Released -= OnReleased; if (_stream == s) _stream = null; }

        private void Camera(TargetingPodScript pod)
        {
            Camera cam = Stream(pod)?.RenderCamera;
            if (cam == null) return;
            cam.fieldOfView = pod.Fov;
            // a second view of the world costs as much as the first: don't draw it more often than needed
            bool now = VideoHz <= 0f || Time.unscaledTime >= _nextFrame;
            if (now) _nextFrame = Mathf.Max(_nextFrame + 1f / Mathf.Max(1f, VideoHz), Time.unscaledTime);
            cam.enabled = now;
        }

        public string NextPicture()
        {
            View = (Flir.Picture)(((int)View + 1) % 3);
            return View == Flir.Picture.Color ? "POD: COLOR CAMERA" : View == Flir.Picture.WhiteHot ? "POD: FLIR WHITE HOT" : "POD: FLIR BLACK HOT";
        }

        /// <summary>Every frame, after the video was asked for or let go.</summary>
        public void UpdatePicture(bool podView)
        {
            bool on = Pod != null && Pod.IsActive;
            _flir.Tick(on ? _ac : null, View, on ? Stream(Pod)?.RenderCamera : null, on && podView);
            if (_flir.Broken) View = Flir.Picture.Color;                 // say what is really shown
        }

        public void Dispose() => _flir.Dispose();

        // ------------------------------------------------------------------ patches
        [HarmonyPatch(typeof(TargetingPodScript), "UpdateCamera")]
        internal static class PointPatch
        {
            private static bool _broken;
            private static bool Prefix(TargetingPodScript __instance)
            {
                if (Self == null || _broken) return true;
                try { return !Self.Drive(__instance); }
                catch (Exception ex)
                {
                    _broken = true;                                  // back to the game's own pod rather than a dead one
                    AvionicsPlugin.LogOnceStatic("targeting pod", ex);
                    return true;
                }
            }
        }

        /// <summary>The game films the pod's view at 512 x 512; make it sharper.</summary>
        [HarmonyPatch(typeof(TargetingPodScript), nameof(TargetingPodScript.RequestVideoStream))]
        internal static class VideoPatch
        {
            private static readonly MethodInfo SetTexture = AccessTools.PropertySetter(typeof(CameraVideoStream), nameof(CameraVideoStream.RenderTexture));
            private static void Postfix(TargetingPodScript __instance, ICameraVideoStream __result)
            {
                try
                {
                    if (Self == null || !Self.Enabled || SetTexture == null || !(__result is CameraVideoStream s) || __instance.PartScript?.Aircraft != Shared.Player) return;
                    int want = Mathf.Clamp(Self.VideoSize, 256, 2048);
                    RenderTexture old = s.RenderTexture;
                    if (s.RenderCamera == null || old == null || old.width >= want) return;
                    var rt = new RenderTexture(want, want, 24) { name = "SP2 pod video" };
                    rt.Create();
                    s.RenderCamera.targetTexture = rt;
                    SetTexture.Invoke(s, new object[] { rt });
                    old.Release();
                    UnityEngine.Object.Destroy(old);
                }
                catch (Exception ex) { AvionicsPlugin.LogOnceStatic("pod video", ex); }
            }
        }
    }
}
