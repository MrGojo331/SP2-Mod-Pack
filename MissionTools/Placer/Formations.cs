using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight.AI.ControlFunctions;
using Assets.Scripts.Flight.AI.ControlSystems;
using BepInEx;
using UnityEngine;
using Utility = Assets.Scripts.Utility;

namespace SP2Avionics.Placer
{
    /// <summary>One position in a formation. X = right, Z = forward, in spacing units; Y = height in metres.
    /// Slot 0 is always the leader at (0, 0, 0).</summary>
    [Serializable]
    public class Slot
    {
        public float X, Z, Y;
        public Slot() { }
        public Slot(float x, float z, float y = 0f) { X = x; Z = z; Y = y; }
        public Slot Clone() => new Slot(X, Z, Y);
    }

    [Serializable]
    public class Formation
    {
        public string Name = "Custom";
        public bool BuiltIn;
        public List<Slot> Slots = new List<Slot>();

        public Formation Clone(string name = null) =>
            new Formation { Name = name ?? Name, BuiltIn = false, Slots = Slots.Select(s => s.Clone()).ToList() };

        /// <summary>Offset of a slot in metres in the leader's level frame (x right, y up, z forward).</summary>
        public Vector3 Offset(int i, float spacing) => new Vector3(Slots[i].X * spacing, Slots[i].Y, Slots[i].Z * spacing);
    }

    internal static class Formations
    {
        [Serializable]
        private class FileData { public List<Formation> Custom = new List<Formation>(); }

        public static readonly List<Formation> All = new List<Formation>();
        private static string FilePath => Path.Combine(Paths.ConfigPath, "sp2.avionics.formations.json");

        private static Formation F(string name, params float[] xz)
        {
            var f = new Formation { Name = name, BuiltIn = true };
            for (int i = 0; i + 1 < xz.Length; i += 2) f.Slots.Add(new Slot(xz[i], xz[i + 1]));
            return f;
        }

        public static void Load()
        {
            if (All.Count > 0) return;
            All.Add(F("Single", 0, 0));
            All.Add(F("Pair", 0, 0, 1, -1));
            All.Add(F("Vic", 0, 0, -1, -1, 1, -1));
            All.Add(F("Finger four", 0, 0, -1, -1, 1.5f, -1, 2.5f, -2));
            All.Add(F("Echelon right", 0, 0, 1, -1, 2, -2, 3, -3));
            All.Add(F("Echelon left", 0, 0, -1, -1, -2, -2, -3, -3));
            All.Add(F("Line abreast", 0, 0, 1, 0, -1, 0, 2, 0));
            Formation trail = F("Trail", 0, 0, 0, -1.5f, 0, -3, 0, -4.5f);
            for (int i = 1; i < trail.Slots.Count; i++) trail.Slots[i].Y = -15f * i;
            All.Add(trail);
            Formation diamond = F("Diamond", 0, 0, -1, -1, 1, -1, 0, -2);
            diamond.Slots[3].Y = -10f;
            All.Add(diamond);
            All.Add(F("Box", 0, 0, 1.2f, 0, 0, -1.2f, 1.2f, -1.2f));
            All.Add(F("Wedge", 0, 0, -1, -1, 1, -1, -2, -2, 2, -2));
            All.Add(F("Column", 0, 0, 0, -1, 0, -2, 0, -3, 0, -4, 0, -5));
            var ring = new Formation { Name = "Ring", BuiltIn = true };
            ring.Slots.Add(new Slot(0, 0));
            for (int i = 1; i < 8; i++)
            {
                float a = i / 8f * Mathf.PI * 2f; // circle through the leader, centre 2 units behind
                ring.Slots.Add(new Slot(Mathf.Sin(a) * 2f, Mathf.Cos(a) * 2f - 2f));
            }
            All.Add(ring);

            try
            {
                if (File.Exists(FilePath))
                {
                    FileData d = JsonUtility.FromJson<FileData>(File.ReadAllText(FilePath));
                    if (d?.Custom != null)
                        foreach (Formation f in d.Custom.Where(f => f != null && f.Slots != null && f.Slots.Count > 0))
                        {
                            f.BuiltIn = false;
                            All.Add(f);
                        }
                }
            }
            catch (Exception ex) { ModLog.Log?.LogWarning("Placer: could not read formations: " + ex.Message); }
        }

        public static void Save()
        {
            try
            {
                var d = new FileData { Custom = All.Where(f => !f.BuiltIn).ToList() };
                File.WriteAllText(FilePath, JsonUtility.ToJson(d, true));
            }
            catch (Exception ex) { ModLog.Log?.LogWarning("Placer: could not save formations: " + ex.Message); }
        }

        /// <summary>Level heading frame of an aircraft (yaw only, from its velocity or nose).</summary>
        public static Quaternion LevelFrame(AircraftScript ac)
        {
            Vector3 f = ac.Velocity.sqrMagnitude > 100f ? ac.Velocity : (ac.MainCockpit != null ? ac.MainCockpit.transform.forward : Vector3.forward);
            f.y = 0f;
            if (f.sqrMagnitude < 0.001f) f = Vector3.forward;
            return Quaternion.LookRotation(f.normalized, Vector3.up);
        }

        // ---------------------------------------------------------------- keeping AI jets out of the ground
        private const int GroundMask = 9441296;   // sea, roads, land and carrier decks (never aircraft): what the game itself measures height above ground with
        public const float HoldRadius = 3000f, HoldSpeed = 160f, Clearance = 80f;

        /// <summary>Height of the land or sea under a point (floating-origin world).</summary>
        public static float? GroundBelow(Vector3 p) =>
            Physics.Raycast(new Vector3(p.x, p.y + 10000f, p.z), Vector3.down, out RaycastHit h, 40000f, GroundMask, QueryTriggerInteraction.Ignore) ? h.point.y : (float?)null;

        /// <summary>
        /// Is this leader on the ground, taking off or landing? Wingmen can't fly a slot there, so they circle overhead.
        /// Pass the previous answer: it takes a real climb-out to say no, and a real landing to say yes again.
        /// </summary>
        public static bool IsGrounded(AircraftScript ac, bool was)
        {
            float agl = ac.AltitudeAgl, v = ac.Velocity.magnitude;
            return was ? !(agl > 150f || (agl > 30f && v > 110f)) : agl < 60f && v < 90f;
        }

        /// <summary>A height (floating-origin world) that clears everything on and around a circle by the given margin.</summary>
        public static float ClearHeight(Vector3 centre, float radius, float margin)
        {
            float top = GroundBelow(centre) ?? centre.y;
            for (int ring = 1; ring <= 3; ring++)
                for (int i = 0; i < 16; i++)
                {
                    float a = i / 16f * Mathf.PI * 2f, r = radius * ring * 0.5f;    // half, on and one and a half times the circle
                    top = Mathf.Max(top, GroundBelow(centre + new Vector3(Mathf.Sin(a) * r, 0f, Mathf.Cos(a) * r)) ?? top);
                }
            return top + margin;
        }
    }

    /// <summary>
    /// Wingman AI: steers at a point ahead of its slot on the leader and works the throttle to sit in the slot.
    /// </summary>
    internal sealed class FormationCs : AiCsFlyToLocation<AiCfFlyToLocation>
    {
        public Func<AircraftScript> Leader;
        public Vector3 Offset;
        public int Slot;                       // spreads the wingmen in height while they circle
        private float _throttle = 0.7f;
        private bool? _holding;                // the leader is on the ground: circle overhead
        private float _holdAbsY, _floorAt, _floor = float.MinValue;

        /// <summary>Circling overhead until the leader is flying (and again once it has landed).</summary>
        private bool Holding(AircraftScript l)
        {
            bool now = Formations.IsGrounded(l, _holding ?? true);
            if (now && _holding != true)
                _holdAbsY = Utility.ConvertFloatingOriginToAbsolutePosition(new Vector3(0f, Formations.ClearHeight(l.Position, Formations.HoldRadius, 500f + 60f * Slot), 0f)).y;
            _holding = now;
            return now;
        }

        /// <summary>Raises a steering point so the way there stays clear of the ground.</summary>
        private Vector3 AboveGround(Vector3 to, AircraftScript me)
        {
            if (Time.time >= _floorAt)
            {
                _floorAt = Time.time + 0.2f;
                _floor = float.MinValue;
                foreach (float seconds in LookAhead)
                    _floor = Mathf.Max(_floor, Formations.GroundBelow(me.Position + me.Velocity * seconds) ?? _floor);
                _floor = Mathf.Max(_floor, Formations.GroundBelow(to) ?? _floor);
            }
            to.y = Mathf.Max(to.y, _floor + Formations.Clearance);
            return to;
        }

        private static readonly float[] LookAhead = { 0f, 2f, 4f, 7f };

        /// <summary>A point ahead on the circle around the leader.</summary>
        private Vector3 HoldPoint(AircraftScript me, AircraftScript l)
        {
            Vector3 c = l.Position, rel = me.Position - c;
            rel.y = 0f;
            float a = (rel.sqrMagnitude < 1f ? 0f : Mathf.Atan2(rel.x, rel.z)) + 0.5f;
            float y = Utility.ConvertAbsoluteToFloatingOriginPosition(new Vector3(0f, _holdAbsY, 0f)).y;
            return new Vector3(c.x + Mathf.Sin(a) * Formations.HoldRadius, y, c.z + Mathf.Cos(a) * Formations.HoldRadius);
        }

        /// <summary>Where the wingman should be right now (floating-origin world), or null with no leader.</summary>
        public Vector3? SlotPosition()
        {
            AircraftScript l = Leader?.Invoke();
            if (l == null) return null;
            return l.Position + Formations.LevelFrame(l) * Offset;
        }

        /// <summary>The point the AI flies at: a little ahead of the slot, so it lines up with the leader's track.</summary>
        public Vector3 SteerPoint()
        {
            AircraftScript me = AiControlledAircraft?.AiAircraftScript;
            AircraftScript l = Leader?.Invoke();
            if (l == null || me == null)
                return me != null ? AboveGround(me.Position + Formations.LevelFrame(me) * Vector3.forward * 2000f, me) : Vector3.zero;
            if (Holding(l)) return AboveGround(HoldPoint(me, l), me);
            Quaternion frame = Formations.LevelFrame(l);
            Vector3 slot = l.Position + frame * Offset;
            float lead = Mathf.Clamp(l.Velocity.magnitude * 3f, 400f, 1500f);
            Vector3 vel = l.Velocity;
            return AboveGround(slot + frame * Vector3.forward * lead + new Vector3(0f, vel.y * 3f, 0f), me);
        }

        public override float GetThrottle()
        {
            AircraftScript me = AiControlledAircraft?.AiAircraftScript;
            AircraftScript l = Leader?.Invoke();
            if (me == null || l == null) return base.GetThrottle();
            if (_holding == true)
                return _throttle = Mathf.MoveTowards(_throttle, Mathf.Clamp01(0.6f + (Formations.HoldSpeed - me.Velocity.magnitude) * 0.02f), Time.deltaTime * 1.5f);
            Quaternion frame = Formations.LevelFrame(l);
            Vector3 fwd = frame * Vector3.forward;
            Vector3 slot = l.Position + frame * Offset;
            float behind = Vector3.Dot(slot - me.Position, fwd);          // + = wingman is behind its slot
            float closure = Vector3.Dot(l.Velocity - me.Velocity, fwd);   // + = leader pulling away
            float target = l.Controls.Throttle + behind * 0.004f + closure * 0.03f;
            if ((slot - me.Position).magnitude > 2500f) target = behind > 0f ? 1f : 0.3f; // far out: just rejoin
            _throttle = Mathf.MoveTowards(_throttle, Mathf.Clamp01(target), Time.deltaTime * 1.5f);
            return _throttle;
        }

        public override float GetBrake()
        {
            AircraftScript l = Leader?.Invoke();
            AircraftScript me = AiControlledAircraft?.AiAircraftScript;
            if (l == null || me == null) return base.GetBrake();
            if (_holding == true) return me.Velocity.magnitude > Formations.HoldSpeed + 60f ? 1f : 0f;
            Quaternion frame = Formations.LevelFrame(l);
            float behind = Vector3.Dot(l.Position + frame * Offset - me.Position, frame * Vector3.forward);
            return behind < -120f ? 1f : 0f;
        }

        private Func<Vector3> _steer;

        public override void OnUpdate()
        {
            base.OnUpdate();
            // the AI re-reads its target function every frame; keep it pointed at the slot
            if (_steer == null) _steer = SteerPoint;
            AiControlledAircraft?.SetTarget(_steer, mainTarget: true);
        }
    }
}
