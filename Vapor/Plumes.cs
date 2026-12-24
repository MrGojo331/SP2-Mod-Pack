using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Exhaust;
using Assets.Scripts.Rendering.ParticleSystems;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Vapour drawn with the game's own smoke plume (the one its exhaust pipes use): a few emitters throwing big, very
    /// faint puffs that swell to several times their size within a tenth of a second, so they melt into one cloud.
    /// Four sit on the wings, two at the wing-root extensions and one behind the canopy makes the transonic cone.
    /// </summary>
    internal sealed class Plumes
    {
        public enum Kind { Wing, Lex, Cone }

        private struct Port
        {
            public Kind Kind;
            public Vector3 At, Dir;                 // cockpit frame
            public ParticleTrailEmitter Trail;
        }

        private struct Recipe { public float Size, Speed, Spread, Life, Drag, Alpha, Back; }

        // sizes in metres and m/s per unit of the game's smoke effect, for a jet with a 12.9 m span
        private static readonly Recipe WingPuff = new Recipe { Size = 0.323f, Speed = 0.323f, Spread = 1.73f, Life = 0.80f, Drag = 0.22f, Alpha = 0.018f, Back = 0.26f };
        private static readonly Recipe LexPuff = new Recipe { Size = 0.123f, Speed = 0.517f, Spread = 1.73f, Life = 1.00f, Drag = 0.35f, Alpha = 0.108f, Back = 0.26f };
        private static readonly Recipe ConePuff = new Recipe { Size = 0.617f, Speed = 1.235f, Spread = 10f, Life = 0.60f, Drag = 0.25f, Alpha = 0.049f, Back = 0.49f };
        private const float RefSpan = 12.9f, Density = 5f, Growth = 5f;

        private static readonly bool[] Slots = new bool[16];
        private static bool _logged;

        private readonly List<Port> _ports = new List<Port>();
        private readonly float _scale;
        private readonly int _max;
        private int _slot = -1;
        private ParticleSystemManagerScript.Emitter _emitter;
        private bool _unlit;

        public Plumes(float span, int maxParticles)
        {
            _scale = Mathf.Clamp(span / RefSpan, 0.6f, 1.6f);
            _max = Mathf.Clamp(maxParticles, 200, 4000);
        }

        public int Count => _ports.Count;
        public void Add(Kind kind, Vector3 at, Vector3 dir) => _ports.Add(new Port { Kind = kind, At = at, Dir = dir.normalized });

        /// <summary>Does this craft already have vapour built from exhaust pipes? Then ours would only double it.</summary>
        public static bool BuiltIn(AircraftScript ac)
        {
            int n = 0;
            foreach (ExhaustPipeScript p in ac.GetComponentsInChildren<ExhaustPipeScript>())
            {
                ExhaustPipeData d = p.Data;
                if (d == null || !d.DrivenByInput || d.PlumeTuning.Lifetime > 3f || d.PlumePrimaryColor.grayscale < 0.8f) continue;
                if (d.PlumeTuning.Growth >= 2f) n++;
            }
            return n >= 3;
        }

        /// <summary>The game's effect; false when it isn't there (the caller then uses the old style).</summary>
        public bool Ready()
        {
            if (_emitter != null && _emitter.System != null) return true;
            ExhaustPrefabs.PlumePrefab smoke = Assets.Scripts.Game.Instance?.CraftResourceData?.ExhaustPrefabs?.GetPlume("PFX-Smoke");
            if (smoke == null || smoke.prefab == null || smoke.Id != "PFX-Smoke") return false;
            // one effect per jet: the game corrects the particles' position for one moving emitter at a time
            if (_slot < 0)
            {
                _slot = System.Array.IndexOf(Slots, false);
                if (_slot < 0) return false;
                Slots[_slot] = true;
            }
            _emitter = ParticleSystemManagerScript.Instance.GetEmitter("SP2Vapor" + _slot, _max, smoke.prefab);
            if (_emitter == null || _emitter.System == null) { _emitter = null; return false; }
            string shader = _emitter.System.GetComponent<ParticleSystemRenderer>()?.sharedMaterial?.shader?.name ?? "";
            _unlit = shader.IndexOf("Unlit", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (!_logged) { _logged = true; ModLog.Log?.LogInfo($"Vapor: using the game's smoke plume (shader '{shader}')."); }
            for (int i = 0; i < _ports.Count; i++) { Port p = _ports[i]; p.Trail = _emitter.CreateTrail(); _ports[i] = p; }
            return true;
        }

        /// <summary>wing, lex, cone: how strong each kind is, 0..1. Call every frame, also at 0.</summary>
        public void Emit(AircraftScript ac, Transform ck, float wing, float lex, float cone, float strength, float rateScale, Color tint, float dt)
        {
            ParticleSystemManagerScript.AuthoredValues a = _emitter.Authored;
            Vector3 velocity = ac.Velocity, wind = ac.WindVelocity;
            float throttle = _emitter.EmissionThrottle * rateScale;
            Color light = _unlit ? tint : Color.white;
            foreach (Port p in _ports)
            {
                Recipe r = p.Kind == Kind.Wing ? WingPuff : p.Kind == Kind.Lex ? LexPuff : ConePuff;
                float o = Mathf.Clamp01(p.Kind == Kind.Wing ? wing : p.Kind == Kind.Lex ? lex : cone);
                Color c = light;
                c.a = Mathf.Clamp01(Mathf.Lerp(0.2f, 1f, o) * r.Alpha * strength / Mathf.Max(0.3f, rateScale));
                float size = r.Size * _scale, speed = r.Speed * _scale * Mathf.Lerp(0.3f, 1f, o);
                float life = 0.5f * (a.StartLifetimeMin + a.StartLifetimeMax) * r.Life;
                Vector3 dir = ck.TransformDirection(p.Dir);
                var s = new ParticleTrailEmitter.TrailState
                {
                    Buoyancy = 0f,
                    ColorMin = c, ColorMax = c,
                    ConeAngle = Mathf.Clamp(a.ConeAngle * r.Spread, 0f, 90f),
                    Direction = dir, Up = ck.up,
                    DragRate = 3f * r.Drag,
                    EmitterVelocity = velocity, Velocity = velocity, Wind = wind,
                    GrowthRate = life > 0f ? Mathf.Log(1f + Growth) / life : 0f,
                    LifetimeMin = a.StartLifetimeMin * r.Life, LifetimeMax = a.StartLifetimeMax * r.Life,
                    Position = ck.TransformPoint(p.At) - dir * (r.Back * _scale),
                    Rate = o > 0.005f ? a.EmissionRate * Density * o * throttle : 0f,
                    SizeMin = a.StartSizeMin * size, SizeMax = a.StartSizeMax * size,
                    SpeedMin = a.StartSpeedMin * speed, SpeedMax = a.StartSpeedMax * speed,
                };
                p.Trail.Emit(in s, dt);
            }
        }

        public void Release() { if (_slot >= 0) Slots[_slot] = false; _slot = -1; _emitter = null; }
    }
}
