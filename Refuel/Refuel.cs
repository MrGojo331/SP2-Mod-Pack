using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Flight.AI;
using Assets.Scripts.Flight.AI.ControlSystems;
using Assets.Scripts.Flight.StartLocations;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Air-to-air refuelling with the game's tanker (hose and drogue baskets).
    ///  - Jets without a refuel probe get a virtual probe ahead of the nose; fuel is transferred by the mod while it
    ///    sits in the basket (the game's own transfer works only when the jet's body touches the basket).
    ///  - Assist: basket / probe markers, director cues, and a gentle "capture" pull within a few metres of the basket
    ///    that then holds the probe in it (like the game does for real probes).
    ///  - Autopilot: join-up, pre-contact, contact, refuel, disconnect, then hands control back. A collision guard
    ///    breaks away from the tanker if any part of the jet gets close to it.
    /// </summary>
    internal sealed class Refuel
    {
        public bool Enabled = true;
        public float Gain = 1f;
        public float AssistStrength = 1f;
        public Vector3 ProbeOffset = new Vector3(0.4f, 0.15f, 0.6f); // from the nose tip, for jets without a probe
        public string TankerMode = "Auto";    // Auto: by the jet (boom receptacle or probe); Boom; Drogue
        private AircraftScript _wantFor;
        private string _wantMode;
        private bool _wantBoom;
        private string _wantWhy = "";
        private bool _boomSpawnFailed;
        public float BoomTankerSpeed = 150f;  // its indicated airspeed, m/s
        public const string BoomCraftId = "__sp2avBoomTanker__.xml";
        private AiCsFuelTanker _boomCs;
        private AircraftScript _boomAc;
        private AiControlledAircraftScript _boomAi;
        private readonly List<Rigidbody> _boomBodies = new List<Rigidbody>();
        private bool _isBoom;                 // the tanker we are working with refuels by boom: use a receptacle on the spine
        public bool IsBoom => _isBoom;
        public string Status => _phase == Phase.Off ? null : _phase.ToString().ToUpperInvariant();
        public bool Engaged => _phase != Phase.Off;

        private enum Phase { Off, Calibrate, Join, Astern, PreContact, Contact, Refuelling, Disconnect, Breakaway, Observe }

        private Phase _phase = Phase.Off;
        private float _phaseT;
        private AircraftScript _ac;
        private RefuelDrogueScript _drogue;
        private AircraftScript _tanker;
        private float _scanAt;
        private readonly List<RefuelDrogueScript> _drogues = new List<RefuelDrogueScript>();
        private Collider _basketTrigger; private RefuelDrogueScript _basketFor;

        // virtual probe in the cockpit part's frame
        private AircraftScript _probeFor;
        private Vector3 _probeLocal;
        private bool _hasRealProbe;
        private readonly List<Vector3> _myPoints = new List<Vector3>();     // extremities of our jet, cockpit frame

        // tanker shape for the collision guard: part boxes in the tanker cockpit's frame (hoses and baskets left out)
        private AircraftScript _shapeFor;
        private readonly List<Bounds> _tankerBoxes = new List<Bounds>();
        public float Clearance = -1f;  // closest predicted distance from our jet to the tanker's structure [m]

        // fuel flow
        private float _lastFuel = -1f, _flow, _contactT;
        public float Flow => _flow;
        private bool _modTransfer;

        // control law state
        private Vector3 _prevFwd, _prevUp;
        private float _pitchRate, _rollRate;
        private float _iThr = 0.6f, _iPitch, _iLat;
        private float _uPitch, _uRoll, _uYaw, _uThr, _uBrake;
        private float _pitchSign = 1f, _rollSign = 1f;   // pitch +1: positive input = nose down; roll +1: positive input = roll right
        private readonly Dictionary<AircraftScript, Vector2> _signs = new Dictionary<AircraftScript, Vector2>();
        private float _calRate, _calPitch; private int _calStep;
        private Vector3 _desVel, _baseVel;
        private float _maxBank = 30f;
        private bool _fine;
        private bool _locked;           // probe captured in the basket: held there firmly, matching the basket
        public bool Locked => _locked;
        private float _noLockUntil;

        // last cue values for the display
        public Vector3 Error;       // along (+ = need to go forward), right, up  [m]
        public Vector3 Closure;     // relative velocity in the same axes [m/s]
        public float Distance = -1f;
        public Vector3 BasketPos, ProbePos, PreContactPos, BasketVel;
        public bool HasTanker => _drogue != null && _tanker != null;
        public float TankerSpeed => _tanker != null ? _tanker.AirSpeed : 0f;
        private Vector3 _fwdT, _rightT;

        /// <summary>The session went online: hand the stick back and take the mod's tanker away.</summary>
        public void LeaveSinglePlayer()
        {
            Disengage(null);
            try { if (_boomAi != null) AiManagerScript.Instance?.DespawnAircraft(_boomAi, 0f); }
            catch (Exception ex) { ModLog.LogOnce("boom tanker removal", ex); }
            _boomAi = null; _boomAc = null; _boomCs = null;
        }

        // ------------------------------------------------------------------ key
        public void KeyPressed(AircraftScript ac)
        {
            if (!Enabled || ac == null) return;
            if (_phase != Phase.Off) { Disengage("REFUEL AUTOPILOT OFF"); return; }
            FindTanker(ac, true);
            if (_drogue == null || Distance > 30000f || Distance < 0f)
            {
                try
                {
                    SpawnFor(ac, "");
                }
                catch (Exception ex) { ModLog.ShowToast("Could not spawn a tanker: " + ex.Message, 4f); }
                return;
            }
            // a tanker is near but it is the wrong kind for this jet: call the right one (once)
            if (WantsBoom(ac) != _isBoom && !(WantsBoom(ac) && _boomSpawnFailed) && !CompatibleNear())
            {
                try { SpawnFor(ac, $"The {(_isBoom ? "boom" : "hose")} tanker nearby does not fit this jet. "); }
                catch (Exception ex) { ModLog.ShowToast("Could not spawn a tanker: " + ex.Message, 4f); }
                return;
            }
            if (ac.AltitudeAgl < 150f || ac.AirSpeed < 60f)
            {
                ModLog.ShowToast("REFUEL AUTOPILOT: get airborne first (above 150 m and 60 m/s)", 3f);
                return;
            }
            _ac = ac;
            _iThr = Mathf.Clamp01(ac.Controls != null ? ac.Controls.Throttle : 0.6f);
            _iPitch = 0f; _iLat = 0f;
            if (_signs.TryGetValue(ac, out Vector2 s)) { _pitchSign = s.x; _rollSign = s.y; SetPhase(Phase.Join); }
            else { _calStep = 0; _calAmp = 0.3f; _calTries = 0; SetPhase(Phase.Calibrate); }
            ModLog.ShowToast("REFUEL AUTOPILOT ON - move the stick to take over", 3f);
        }

        private void SpawnFor(AircraftScript ac, string prefix)
        {
            bool boom = WantsBoom(ac);
            if (boom && SpawnBoomTanker(ac))
                ModLog.ShowToast($"{prefix}BOOM TANKER INBOUND ({_wantWhy}) - 1 km ahead at {BoomTankerSpeed:0} m/s IAS. Press again for the autopilot", 6f);
            else
            {
                if (boom) _boomSpawnFailed = true;
                AiSpawnHelper.SpawnRefuelingTankerAuto();
                ModLog.ShowToast($"{prefix}HOSE TANKER INBOUND ({(boom ? "boom tanker unavailable" : _wantWhy)}) - slow to 100-120 m/s, then press again for the autopilot", 6f);
            }
            _scanAt = 0f;
        }

        // Probe-and-drogue jets (navy, European, Russian, Harrier, F-35B/C). Checked before the boom list so F-35B/C win over F-35.
        private static readonly string[] DrogueNames = { "F-35B", "F-35C", "F35B", "F35C", "F-18", "F18", "F/A-18", "FA-18", "HORNET", "GROWLER",
            "WASP", "HARRIER", "AV-8", "F-14", "TOMCAT", "A-4", "SKYHAWK", "A-6", "INTRUDER", "A-7", "CORSAIR", "S-3", "E-2", "C-2", "V-22", "OSPREY",
            "RAFALE", "MIRAGE", "TYPHOON", "EUROFIGHTER", "GRIPEN", "TORNADO", "JAGUAR", "SU-", "SUKHOI", "FLANKER", "MIG-", "MIG ", "FULCRUM", "FOXHOUND",
            "TU-", "J-10", "J-15", "J-20", "J-31", "J-35", "JF-17", "TEJAS", "KFIR", "HELI", "CH-47", "MH-", "HH-60" };
        // Boom-receptacle jets (USAF).
        private static readonly string[] BoomNames = { "F-16", "F16", "FALCON", "VIPER", "ADDER", "F-15", "F15", "EAGLE", "F-22", "F22", "RAPTOR",
            "F-35", "F35", "LIGHTNING", "A-10", "WARTHOG", "THUNDERBOLT", "F-117", "NIGHTHAWK", "F-4", "PHANTOM", "F-111", "B-1", "LANCER", "B-2", "SPIRIT",
            "B-21", "RAIDER", "B-52", "STRATOFORTRESS", "C-17", "C-5", "E-3", "SENTRY", "E-4", "RC-135", "KC-", "SR-71", "U-2", "F-105", "THUD" };

        /// <summary>Which tanker fits this jet: a real refuelling probe means hose and basket; otherwise the
        /// craft's name decides (USAF types take the boom, navy/European/Russian types a hose); unknown jets get the
        /// boom, whose virtual receptacle fits anything.</summary>
        public bool WantsBoom(AircraftScript ac)
        {
            if (ac == null) return true;
            if (_wantFor == ac && _wantMode == TankerMode) return _wantBoom;
            _wantFor = ac; _wantMode = TankerMode;
            string mode = (TankerMode ?? "Auto").Trim().ToLowerInvariant();
            if (mode.StartsWith("boom")) { _wantBoom = true; _wantWhy = "set to boom"; }
            else if (mode.StartsWith("drogue") || mode.StartsWith("hose")) { _wantBoom = false; _wantWhy = "set to hose"; }
            else if (ac.RefuelProbes != null && ac.RefuelProbes.Count > 0) { _wantBoom = false; _wantWhy = "refuelling probe fitted"; }
            else
            {
                string names = (ac.name ?? "");
                try
                {
                    string id = Assets.Scripts.Flight.FlightSceneScript.Instance?.LocalPlayer?.NetworkPlayer?.CraftId;
                    if (Assets.Scripts.Flight.FlightSceneScript.Instance?.LocalPlayer?.Aircraft == ac && !string.IsNullOrEmpty(id))
                    {
                        names += " " + System.IO.Path.GetFileNameWithoutExtension(id);
                        var x = Assets.Scripts.Game.Instance.CraftDatabase.LoadCraftXml(id, false);
                        string n = (string)x?.Attribute("name");
                        if (n != null) names += " " + n;
                    }
                }
                catch { }
                string u = names.ToUpperInvariant().Replace('_', '-');
                string hit = null;
                foreach (string k in DrogueNames) if (u.Contains(k)) { hit = k; _wantBoom = false; break; }
                if (hit == null) foreach (string k in BoomNames) if (u.Contains(k)) { hit = k; _wantBoom = true; break; }
                if (hit == null) { _wantBoom = true; _wantWhy = "unknown type - virtual receptacle"; }
                else _wantWhy = (_wantBoom ? "boom receptacle: " : "probe and drogue: ") + hit.Trim().TrimEnd('-');
                ModLog.Log?.LogInfo($"Refuel: '{names.Trim()}' takes fuel by {(_wantBoom ? "boom" : "hose")} ({_wantWhy}).");
            }
            return _wantBoom;
        }

        private static bool IsBoomDrogue(RefuelDrogueScript dr)
        {
            try { return dr.PartScript.Part.Name == "Boom nozzle" || (dr.PartScript.Aircraft.name ?? "").Contains("Boom"); } catch { return false; }
        }

        private bool CompatibleNear()
        {
            bool want = _wantBoom;
            foreach (RefuelDrogueScript dr in _drogues) if (dr != null && dr.isActiveAndEnabled && IsBoomDrogue(dr) == want) return true;
            return false;
        }

        /// <summary>Spawns the mod's boom tanker 1 km ahead (like the game's tanker), flown by the game's tanker AI.</summary>
        private bool SpawnBoomTanker(AircraftScript ac)
        {
            var db = Assets.Scripts.Game.Instance?.CraftDatabase;
            if (db == null || db.LoadCraftXml(BoomCraftId, false) == null)
            {
                ModLog.Log?.LogWarning("Refuel: the boom tanker craft is not in the craft database yet; using the game's tanker.");
                return false;
            }
            // at least 1500 m above the ground under you, so the join-up (which goes below the tanker) has room
            float alt = Mathf.Clamp(ac.Altitude, 300f, 7500f);
            if (ac.AltitudeAgl < 1500f) alt = Mathf.Min(1500f - ac.AltitudeAgl + ac.Altitude, 9000f);
            float heading = ac.InstrumentData.Heading;
            Vector3 dir = new Vector3(Mathf.Sin(heading * Mathf.Deg2Rad), 0f, Mathf.Cos(heading * Mathf.Deg2Rad));
            Vector3 pos = ac.GlobalPosition + dir * 1000f;
            pos.y = alt + Assets.Scripts.GameWorld.Instance.SeaLevel.GetValueOrDefault();
            float ias = Mathf.Clamp(BoomTankerSpeed, 90f, 190f);
            var start = new StartLocation(pos, Vector3.up * heading, ias, false); // the game passes IAS here too
            AiManagerScript.Instance.SpawnSandboxAi(BoomCraftId, false, true, start, AiCsSandboxAirTraffic.AiMode.Default, false, 3, ai =>
            {
                try
                {
                    var cs = new AiCsFuelTanker();
                    cs.Initialize(ai);
                    cs.TargetRoll = 0f;
                    cs.TargetSpeed = BoomThrottleSpeed();
                    ai.SetAiControlSystem(cs);
                    _boomCs = cs;
                    _boomAi = ai;
                    if (Shared.Multiplayer) { LeaveSinglePlayer(); return; }
                    _boomAc = ai.AiAircraftScript; _boomBodies.Clear();
                    ModLog.Log?.LogInfo($"Refuel: boom tanker spawned ({ias:0} m/s IAS).");
                }
                catch (Exception ex) { ModLog.LogOnce("boom tanker ai", ex); }
            });
            return true;
        }

        /// <summary>The tanker AI's throttle is InverseLerp(55, 125, TargetSpeed); the boom tanker's engines hold
        /// IAS = lerp(55, 195, throttle). So TargetSpeed = (IAS + 55) / 2 gives the wanted IAS.</summary>
        private float BoomThrottleSpeed() => Mathf.Clamp((Mathf.Clamp(BoomTankerSpeed, 90f, 190f) + 55f) * 0.5f, 55f, 125f);

        private void Disengage(string msg)
        {
            if (_phase != Phase.Off)
                ModLog.Log?.LogInfo($"Refuel AP: off in {_phase} ({msg ?? "no message"}); IAS {(_ac != null ? _ac.AirSpeed : 0f):0} m/s, AGL {(_ac != null ? _ac.AltitudeAgl : 0f):0} m, basket {Distance:0.0} m.");
            _phase = Phase.Off;
            _modTransfer = false;
            if (_locked) { _locked = false; _noLockUntil = Time.time + 3f; }
            if (msg != null) ModLog.ShowToast(msg, 3f);
        }

        private void SetPhase(Phase p)
        {
            if (p != _phase)
                ModLog.Log?.LogInfo($"Refuel AP: {_phase} -> {p}  (basket {Distance:0.0} m, err fwd {Error.x:0.0} right {Error.y:0.0} up {Error.z:0.0}, closure {Closure.x:+0.0;-0.0} m/s, clearance {Clearance:0.0} m, IAS {(_ac != null ? _ac.AirSpeed : 0f):0} m/s, locked {_locked})");
            _phase = p; _phaseT = 0f;
        }

        // every physics body of the jet (multi-body craft: hinges, rotators, VTOL nozzles). Assist forces go to all of
        // them as the same acceleration, so the joints between them feel nothing.
        private readonly List<Rigidbody> _bodies = new List<Rigidbody>();
        private AircraftScript _bodiesFor; private float _bodiesAt;
        private void Push(Vector3 accel)
        {
            if (_bodiesFor != _ac || Time.time > _bodiesAt)
            {
                _bodiesFor = _ac; _bodiesAt = Time.time + 2f; _bodies.Clear();
                foreach (Rigidbody b in _ac.GetComponentsInChildren<Rigidbody>())
                    if (b != null && !b.isKinematic) _bodies.Add(b);
            }
            foreach (Rigidbody b in _bodies) if (b != null) b.AddForce(accel, ForceMode.Acceleration);
        }

        // ------------------------------------------------------------------ per frame
        public void Update(AircraftScript ac)
        {
            if (!Enabled || ac == null || ac.MainCockpit == null) { if (_phase != Phase.Off) Disengage(null); return; }
            if (_ac != null && ac != _ac && _phase != Phase.Off) Disengage(null);
            _ac = ac;
            FindTanker(ac, false);
            try { if (_boomCs != null) _boomCs.TargetSpeed = BoomThrottleSpeed(); } catch { _boomCs = null; }
            UpdateProbe(ac);

            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            // fuel flow (kg/s), smoothed
            float fuel = ac.Fuel;
            if (_lastFuel >= 0f) _flow = Mathf.Lerp(_flow, (fuel - _lastFuel) / dt, 0.1f);
            _lastFuel = fuel;

            if (!HasTanker)
            {
                Distance = -1f; Clearance = -1f;
                if (_phase != Phase.Off && _phase != Phase.Calibrate) Disengage("TANKER LOST - REFUEL AUTOPILOT OFF");
                return;
            }

            Transform ck = ac.MainCockpit.transform;
            BasketPos = Basket();
            BasketVel = BasketVelocity();
            ProbePos = _hasRealProbe && !_isBoom ? RealProbe(ac) : ck.TransformPoint(_probeLocal);
            Vector3 tv = _tanker.Velocity;
            Vector3 fwdT = new Vector3(tv.x, 0f, tv.z);
            fwdT = fwdT.sqrMagnitude > 1f ? fwdT.normalized : Vector3.ProjectOnPlane(_tanker.MainCockpit != null ? _tanker.MainCockpit.transform.forward : Vector3.forward, Vector3.up).normalized;
            Vector3 rightT = Vector3.Cross(Vector3.up, fwdT);
            _fwdT = fwdT; _rightT = rightT;
            PreContactPos = BasketPos - fwdT * 12f;

            Vector3 d = BasketPos - ProbePos;
            Distance = d.magnitude;
            Vector3 rel = BasketVel - ac.Velocity; // closing on the basket when positive along
            Error = new Vector3(Vector3.Dot(d, fwdT), Vector3.Dot(d, rightT), d.y);
            Closure = new Vector3(-Vector3.Dot(rel, fwdT), -Vector3.Dot(rel, rightT), -rel.y);

            UpdateClearance(ac);

            // the mod's own fuel transfer for virtual probes sitting in the basket
            bool inBasket = Distance < 0.8f || _locked && Distance < 1.6f;
            bool flowing = _flow > 0.5f && !_modTransfer;
            _modTransfer = false;
            if (inBasket && (!_hasRealProbe || _isBoom) && !flowing && TankerHasFuel())
            {
                float rate = 25f;
                try { rate = _drogue.Modifier.TransferRate; } catch { }
                float amount = Mathf.Min(rate * dt, _tanker.Fuel, ac.FuelCapacity - ac.Fuel);
                if (amount > 0f) { _tanker.UseFuel(amount); ac.GiveFuel(amount); _modTransfer = true; _flow = Mathf.Lerp(_flow, rate, 0.2f); }
            }

            if (_phase == Phase.Off) return;
            _phaseT += dt;
            if (_phase != Phase.Calibrate && Safety(ac, dt)) return;
            RunPhase(ac, fwdT, rightT, dt);
        }

        private float _stallT, _diveT, _pullT; private float _gamPrev;
        /// <summary>Hands control back before the autopilot can lose the jet: stalling (tanker too slow for it),
        /// diving or rolling away, too low, or pitch answering the wrong way.</summary>
        private bool Safety(AircraftScript ac, float dt)
        {
            Transform ck = ac.MainCockpit.transform;
            Vector3 air = ac.Velocity - ac.WindVelocity;
            Vector3 body = ck.InverseTransformDirection(air);
            float aoa = body.z > 1f ? -Mathf.Atan2(body.y, body.z) * Mathf.Rad2Deg : 90f;
            float spd = Mathf.Max(air.magnitude, 1f);
            float gam = Mathf.Asin(Mathf.Clamp(ac.Velocity.y / Mathf.Max(ac.Velocity.magnitude, 1f), -1f, 1f)) * Mathf.Rad2Deg;
            float bank = Mathf.Atan2(-ck.right.y, ck.up.y) * Mathf.Rad2Deg;
            _stallT = aoa > 15f ? _stallT + dt : 0f;
            bool worse = gam < _gamPrev - 0.01f || Mathf.Abs(bank) > 75f;
            _diveT = (gam < -25f || Mathf.Abs(bank) > 75f) && worse ? _diveT + dt : (gam < -25f || Mathf.Abs(bank) > 75f ? _diveT : 0f);
            // pitch check: pulling for 2 s while the flight path keeps dropping means the pitch sense is backwards
            float pullNow = -_uPitch * _pitchSign;
            _pullT = pullNow > 0.25f && gam < _gamPrev - 0.02f ? _pullT + dt : 0f;
            _gamPrev = gam;
            string why = null;
            if (_stallT > 1f) why = $"STALLING - the tanker is too slow for this jet ({TankerSpeed:0} m/s)";
            else if (_diveT > 0.6f) why = "UNUSUAL ATTITUDE";
            else if (ac.AltitudeAgl < 150f && gam < -3f) why = "TOO LOW";
            else if (_pullT > 2f) { why = "PITCH NOT ANSWERING"; _signs.Remove(ac); }
            if (why == null) return false;
            if (_diveT > 0.6f || _pullT > 2f) _signs.Remove(ac); // measure the controls again next time
            _stallT = _diveT = _pullT = 0f;
            ModLog.Log?.LogInfo($"Refuel AP safety: {why} (AoA {aoa:0}, flight path {gam:0}, bank {bank:0}, IAS {ac.AirSpeed:0} m/s).");
            Disengage("REFUEL AUTOPILOT OFF - " + why + " - YOU HAVE CONTROL");
            return true;
        }

        private bool TankerHasFuel()
        {
            try { return _tanker.Fuel > 1f && _tanker.Controls.GetActivationState(8); } catch { return _tanker != null && _tanker.Fuel > 1f; }
        }

        /// <summary>Braking curve: the speed you can still stop from in 'dist' with deceleration 'acc', capped.</summary>
        private static float Approach(float dist, float acc, float vmax, float k)
        {
            float v = Mathf.Min(Mathf.Sqrt(2f * acc * Mathf.Abs(dist)), Mathf.Abs(dist) * k, vmax);
            return Mathf.Sign(dist) * v;
        }

        private void RunPhase(AircraftScript ac, Vector3 fwdT, Vector3 rightT, float dt)
        {
            // collision guard: anything of ours predicted within 3 m of the tanker's structure, or the probe run past the basket
            // (not in the contact zone: once the probe is within a few metres of the basket, or locked in it,
            //  the hold keeps the jet in place and a breakaway would only throw it off the basket)
            bool contactZone = _locked || (Distance >= 0f && Distance < 6f && _phase >= Phase.PreContact && _phase <= Phase.Refuelling);
            bool overrun = Error.x < -2.5f && Mathf.Abs(Error.y) < 6f;
            if (!contactZone && _phase != Phase.Breakaway && _phase != Phase.Calibrate && _phase != Phase.Join && (Clearance >= 0f && Clearance < 3f || overrun))
            {
                SetPhase(Phase.Breakaway);
                ModLog.ShowToast(overrun ? "BREAKAWAY - OVERRAN THE BASKET" : "BREAKAWAY - TOO CLOSE TO THE TANKER", 3f);
            }

            Vector3 target; float maxClose, maxBack, maxLat, maxVert, accA;
            _fine = false;
            switch (_phase)
            {
                case Phase.Calibrate:
                    return; // handled in the control hook
                case Phase.Join:
                    target = BasketPos - fwdT * 300f - Vector3.up * 40f; maxClose = 35f; maxBack = 15f; maxLat = 30f; maxVert = 12f; accA = 0.9f; _maxBank = 30f;
                    if ((target - ProbePos).magnitude < 90f && Mathf.Abs(Closure.x) < 8f) SetPhase(Phase.Astern);
                    break;
                case Phase.Astern:
                    // line up behind the basket a little low first, then climb to it
                    target = PreContactPos - Vector3.up * (Mathf.Abs(Error.y) > 4f ? 6f : 1.5f);
                    maxClose = 7f; maxBack = 5f; maxLat = 4f; maxVert = 3f; accA = 0.3f; _maxBank = 15f;
                    if ((PreContactPos - ProbePos).magnitude < 3f && Closure.magnitude < 1.5f) SetPhase(Phase.PreContact);
                    break;
                case Phase.PreContact:
                    target = PreContactPos; maxClose = 1.5f; maxBack = 1.5f; maxLat = 1.2f; maxVert = 1.2f; accA = 0.5f; _maxBank = 8f; _fine = true;
                    if ((target - ProbePos).magnitude > 7f) SetPhase(Phase.Astern);
                    else if (_phaseT > 3f && new Vector2(Error.y, Error.z).magnitude < 0.6f && Closure.magnitude < 0.6f) SetPhase(Phase.Contact);
                    break;
                case Phase.Contact:
                    // stay on the basket's line; close slowly only while lined up
                    {
                        float off = new Vector2(Error.y, Error.z).magnitude;
                        float gate = Mathf.Clamp01(1.5f - off / 0.6f);                     // 1 when within 0.6 m of the line
                        target = BasketPos + fwdT * 0.3f - fwdT * Mathf.Lerp(Error.x, 0f, gate); // hold the range when off the line
                        maxClose = 1.0f; maxBack = 1.5f; maxLat = 0.8f; maxVert = 0.8f; accA = 0.35f; _maxBank = 6f; _fine = true;
                        if (Distance < 0.8f || _locked || _flow > 1f) { SetPhase(Phase.Refuelling); _contactT = 0f; }
                        else if (Error.x < 1.5f && off > 1.5f) { SetPhase(Phase.PreContact); ModLog.ShowToast("MISSED THE BASKET - BACKING OUT", 2f); }
                        else if (_phaseT > 45f) SetPhase(Phase.PreContact);
                    }
                    break;
                case Phase.Refuelling:
                    target = BasketPos + fwdT * 0.2f; maxClose = 0.6f; maxBack = 0.6f; maxLat = 0.6f; maxVert = 0.6f; accA = 0.3f; _maxBank = 5f; _fine = true;
                    _contactT += dt;
                    if (ac.Fuel >= ac.FuelCapacity * 0.995f) { SetPhase(Phase.Disconnect); ModLog.ShowToast("FUEL FULL - DISCONNECT", 3f); }
                    else if (!TankerHasFuel() && _contactT > 3f) { SetPhase(Phase.Disconnect); ModLog.ShowToast("TANKER DRY - DISCONNECT", 3f); }
                    else if (Distance > 3f && !_locked) SetPhase(Phase.PreContact);
                    break;
                case Phase.Disconnect:
                    target = BasketPos - fwdT * 30f - Vector3.up * 3f; maxClose = 2f; maxBack = 3f; maxLat = 1.2f; maxVert = 1.5f; accA = 0.6f; _maxBank = 8f;
                    if (Error.x > 25f) SetPhase(Phase.Observe);
                    break;
                case Phase.Breakaway:
                    // straight back and down, wings level
                    target = BasketPos - fwdT * 50f - Vector3.up * 15f; maxClose = 0f; maxBack = 8f; maxLat = 0.5f; maxVert = 5f; accA = 2f; _maxBank = 5f;
                    if (_phaseT > 4f && Error.x > 35f && (Clearance < 0f || Clearance > 15f)) SetPhase(Phase.Astern);
                    break;
                case Phase.Observe:
                    // clear of the tanker: out to the side, below and behind its wing
                    target = BasketPos + rightT * Mathf.Sign(Vector3.Dot(BasketPos - _tanker.transform.position, rightT) + 0.01f) * 30f - Vector3.up * 12f - fwdT * 40f;
                    maxClose = 4f; maxBack = 4f; maxLat = 4f; maxVert = 3f; accA = 0.8f; _maxBank = 15f;
                    if (_phaseT > 10f || (target - ProbePos).magnitude < 6f) { Disengage("REFUEL COMPLETE - YOU HAVE CONTROL"); }
                    break;
                default: return;
            }
            Vector3 e = target - ProbePos;
            float ea = Vector3.Dot(e, fwdT), el = Vector3.Dot(e, rightT), ev = e.y;
            float va = Mathf.Clamp(Approach(ea, accA, Mathf.Max(maxClose, maxBack), 0.25f), -maxBack, maxClose);
            float vl = Approach(el, accA * 0.8f, maxLat, 0.3f);
            float vv = Approach(ev, accA * 0.8f, maxVert, 0.3f);
            _baseVel = _phase >= Phase.PreContact && _phase <= Phase.Refuelling ? Vector3.Lerp(_tanker.Velocity, BasketVel, 0.5f) : _tanker.Velocity;
            _desVel = _baseVel + fwdT * va + rightT * vl + Vector3.up * vv;
        }

        // ------------------------------------------------------------------ capture assist (physics step)
        /// <summary>Near the basket, pulls the jet so the probe settles into it and then holds it there.</summary>
        /// <summary>The tanker airframe is a propliner's: four jets alone top out near 115 m/s. Hold the boom
        /// tanker at its set speed by pushing it along its flight path (gentle, at most about 0.25 g).</summary>
        private void BoomSpeedHold()
        {
            if (_boomAc == null || !_boomAc) { _boomAc = null; return; }
            if (_boomBodies.Count == 0 || _boomBodies[0] == null)
            {
                _boomBodies.Clear();
                foreach (Rigidbody b in _boomAc.GetComponentsInChildren<Rigidbody>()) if (b != null && !b.isKinematic) _boomBodies.Add(b);
                if (_boomBodies.Count == 0) return;
            }
            Vector3 v = _boomBodies[0].linearVelocity;
            if (v.sqrMagnitude < 100f) return;
            float err = Mathf.Clamp(BoomTankerSpeed, 90f, 190f) - _boomAc.AirSpeed;
            float a = Mathf.Clamp(err * 0.3f, -2.5f, 2.5f);
            if (Mathf.Abs(err) < 0.5f) a *= Mathf.Abs(err) * 2f;
            Vector3 push = v.normalized * a;
            foreach (Rigidbody b in _boomBodies) if (b != null) b.AddForce(push, ForceMode.Acceleration);
        }

        public void FixedStep()
        {
            try { BoomSpeedHold(); } catch { _boomAc = null; }
            if (!Enabled || AssistStrength <= 0f || !HasTanker || _ac == null || _ac.MainCockpit == null) return;
            Rigidbody rb = null;
            try { rb = _ac.MainCockpit.Body.RigidBody.PhysxRigidBody; } catch { }
            if (rb == null) return;
            // virtual speedbrake: jets glide a long way at idle, so while the autopilot closes on the tanker it may
            // add up to ~0.15 g of drag when it is closing faster than it can stop (only ever slows, never pushes)
            if (_phase >= Phase.Astern && _phase <= Phase.Refuelling || _phase == Phase.Breakaway)
            {
                Vector3 v = rb.velocity;
                float spd = v.magnitude;
                if (spd > 1f)
                {
                    float excess = -Vector3.Dot(_desVel - v, v / spd); // m/s too fast along the flight path
                    if (excess > 0.4f && _uThr < 0.12f)
                        Push(-v / spd * Mathf.Min(1.5f, (excess - 0.4f) * 0.8f) * Mathf.Min(AssistStrength, 1.5f));
                }
            }
            if (_hasRealProbe && !_isBoom) { _locked = false; return; }
            if (_phase == Phase.Breakaway || _phase == Phase.Disconnect || _phase == Phase.Observe) { _locked = false; return; }
            Transform ck = _ac.MainCockpit.transform;
            Vector3 probe = ck.TransformPoint(_probeLocal);
            Vector3 d = Basket() - probe;
            Vector3 dv = BasketVelocity() - rb.velocity;
            // lock on within ~1.5 m (5 ft); stays locked until the autopilot disconnects or you pull clear by 4 m
            // flying it yourself: throttle to idle backs you out of the basket
            if (_phase == Phase.Off && _ac.Controls != null && _ac.Controls.Throttle < 0.1f)
            {
                if (_locked) ModLog.ShowToast("DISCONNECTED", 2f);
                _locked = false; _noLockUntil = Time.time + 3f;
            }
            if (!_locked && d.magnitude < 1.5f && Time.time >= _noLockUntil) { _locked = true; ModLog.ShowToast("CONTACT - LOCKED ON THE BASKET", 2f); ModLog.Log?.LogInfo($"Refuel: locked on the basket ({_bodies.Count} body/bodies held)."); }
            if (_locked && d.magnitude > 4f) { _locked = false; ModLog.ShowToast("DISCONNECTED", 2f); }
            if (_locked)
            {
                // firm hold: spring onto the basket and match its velocity (about 1 g at most, so a hard pull still gets you out)
                Vector3 al = d * 6f + dv * 5f;
                float lmax = 10f * Mathf.Clamp(AssistStrength, 0.5f, 2f);
                if (al.sqrMagnitude > lmax * lmax) al = al.normalized * lmax;
                Push(al);
                return;
            }
            if (Distance < 0f || Distance > 4f) return;
            if (Vector3.Dot(d, _fwdT) < -1.5f) return; // past it: let go
            float near = 1f - Mathf.Clamp01((d.magnitude - 0.8f) / 3.2f); // 0 at 4 m, 1 inside 0.8 m
            float kp = Mathf.Lerp(0.4f, 2.5f, near), kd = Mathf.Lerp(0.8f, 2.5f, near);
            Vector3 a = (d * kp + dv * kd) * AssistStrength;
            float amax = Mathf.Lerp(0.8f, 4f, near) * AssistStrength;
            if (a.sqrMagnitude > amax * amax) a = a.normalized * amax;
            Push(a);
        }

        // ------------------------------------------------------------------ control hook (AircraftControls.Update postfix)
        /// <summary>Writes the stick and throttle while the autopilot flies. Returns false when not flying.</summary>
        public bool Fly(AircraftControls c)
        {
            if (_phase == Phase.Off || _ac == null || _ac.MainCockpit == null) return false;
            // the player moved the stick: hand over
            if (Mathf.Abs(c.Pitch - _uPitch) > 0.35f && Mathf.Abs(c.Pitch) > 0.3f || Mathf.Abs(c.Roll - _uRoll) > 0.35f && Mathf.Abs(c.Roll) > 0.3f)
            {
                Disengage("REFUEL AUTOPILOT OFF - YOU HAVE CONTROL");
                return false;
            }
            Transform ck = _ac.MainCockpit.transform;
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            Vector3 fwd = ck.forward, up = ck.up, right = ck.right;
            if (_prevFwd != Vector3.zero)
            {
                _pitchRate = Mathf.Lerp(_pitchRate, Vector3.Dot(fwd - _prevFwd, up) / dt * Mathf.Rad2Deg, 0.3f);   // + = nose up
                _rollRate = Mathf.Lerp(_rollRate, Vector3.Dot(up - _prevUp, right) / dt * Mathf.Rad2Deg, 0.3f);    // + = rolling right
            }
            _prevFwd = fwd; _prevUp = up;

            if (_phase == Phase.Calibrate) { Calibrate(c, dt); return true; }

            Vector3 v = _ac.Velocity;
            float spd = Mathf.Max(v.magnitude, 1f);
            float g = Gain;
            Vector3 dv = _desVel - v;

            // speed: throttle PI on the along-track speed error; airbrake when well too fast
            float along = Vector3.Dot(dv, v / spd);
            float ki = _fine ? 0.035f : 0.025f, kp = _fine ? 0.12f : 0.08f;
            _iThr = Mathf.Clamp01(_iThr + along * ki * dt * g);
            _uThr = Mathf.Clamp01(_iThr + along * kp * g);
            _uBrake = along < -2.5f ? Mathf.Clamp01((-along - 2.5f) * 0.25f) : 0f;
            if (_phase == Phase.Breakaway) { _uThr = Mathf.Min(_uThr, 0.2f); _uBrake = Mathf.Max(_uBrake, 0.5f); }

            // vertical: wanted climb rate -> flight-path angle -> pull
            float gam = Mathf.Asin(Mathf.Clamp(v.y / spd, -1f, 1f)) * Mathf.Rad2Deg;
            float gamD = Mathf.Asin(Mathf.Clamp(_desVel.y / Mathf.Max(_desVel.magnitude, 1f), -1f, 1f)) * Mathf.Rad2Deg;
            float bank = Mathf.Atan2(-right.y, up.y) * Mathf.Rad2Deg;
            float gErr = Mathf.Clamp(gamD - gam, -8f, 8f);
            _iPitch = Mathf.Clamp(_iPitch + gErr * (_fine ? 0.05f : 0.03f) * dt * g, -0.4f, 0.4f);
            float pull = gErr * (_fine ? 0.11f : 0.08f) * g + _iPitch - _pitchRate * 0.03f * g;
            pull += (1f / Mathf.Max(Mathf.Cos(bank * Mathf.Deg2Rad), 0.5f) - 1f) * 0.15f; // hold the nose up in a bank
            pull = Mathf.Clamp(pull, -0.5f, 0.6f);

            // lateral: wanted sideways velocity -> sideways acceleration -> bank angle -> roll
            Vector3 latAxis = Vector3.Cross(Vector3.up, new Vector3(v.x, 0f, v.z).normalized);
            float latErr = Vector3.Dot(dv, latAxis);                   // m/s, + = need to go right
            float bankD;
            if (_fine || Mathf.Abs(latErr) < 8f)
            {
                _iLat = Mathf.Clamp(_iLat + latErr * 0.15f * dt, -1.5f, 1.5f);
                float aLat = Mathf.Clamp(latErr * 0.9f * g + _iLat, -9f, 9f);
                bankD = Mathf.Atan2(aLat, 9.81f) * Mathf.Rad2Deg;
            }
            else
            {
                Vector3 vh = new Vector3(v.x, 0f, v.z), dh = new Vector3(_desVel.x, 0f, _desVel.z);
                float trackErr = vh.sqrMagnitude > 1f && dh.sqrMagnitude > 1f ? Vector3.SignedAngle(vh, dh, Vector3.up) : 0f;
                bankD = trackErr * 2.5f;
            }
            bankD = Mathf.Clamp(bankD, -_maxBank, _maxBank);
            float roll = Mathf.Clamp((bankD - bank) * 0.035f * g - _rollRate * 0.012f * g, -0.6f, 0.6f);

            // yaw: kill sideslip; near the basket also nudge sideways with the rudder
            Vector3 body = ck.InverseTransformDirection(v - _ac.WindVelocity);
            float beta = Mathf.Atan2(body.x, Mathf.Max(body.z, 1f)) * Mathf.Rad2Deg;
            float yaw = beta * 0.04f + (_fine ? Mathf.Clamp(latErr * 0.08f, -0.15f, 0.15f) : 0f);
            yaw = Mathf.Clamp(yaw, -0.3f, 0.3f);

            _uPitch = -pull * _pitchSign;   // game input: + = nose down when _pitchSign = +1
            _uRoll = roll * _rollSign;
            _uYaw = yaw * _rollSign;
            c.Pitch = _uPitch;
            c.Roll = _uRoll;
            c.Yaw = _uYaw;
            c.Throttle = _uThr;
            try { c.Brake = _uBrake; } catch { }
            return true;
        }

        /// <summary>Finds which way this jet answers the stick: a back-to-back test, so a turn or pitch already going on
        /// (or the craft's own trim logic) cancels out. Settle, + then - on pitch, settle, + then - on roll; the sign comes
        /// from the difference between the two halves. Too small a difference: repeat with a bigger input.</summary>
        private float _calSumA, _calSumB; private int _calNA, _calNB; private float _calAmp = 0.3f; private int _calTries;
        private void Calibrate(AircraftControls c, float dt)
        {
            const float settle = 0.35f, half = 0.45f, skip = 0.12f;
            float t = _phaseT;
            c.Yaw = 0f;
            switch (_calStep)
            {
                case 0: // settle with the stick neutral
                    c.Pitch = 0f; c.Roll = 0f;
                    if (t > settle) { _calStep = 1; _phaseT = 0f; _calSumA = _calSumB = 0f; _calNA = _calNB = 0; }
                    break;
                case 1: // pitch +
                    c.Pitch = _calAmp; c.Roll = 0f;
                    if (t > skip) { _calSumA += _pitchRate; _calNA++; }
                    if (t > half) { _calStep = 2; _phaseT = 0f; }
                    break;
                case 2: // pitch -
                    c.Pitch = -_calAmp; c.Roll = 0f;
                    if (t > skip) { _calSumB += _pitchRate; _calNB++; }
                    if (t > half)
                    {
                        float diff = _calSumA / Mathf.Max(1, _calNA) - _calSumB / Mathf.Max(1, _calNB); // deg/s: (+ input) - (- input), + = nose up
                        _calPitch = diff;
                        if (Mathf.Abs(diff) < 1.5f && _calTries < 2) { _calTries++; _calAmp = Mathf.Min(0.7f, _calAmp * 1.6f); _calStep = 0; _phaseT = 0f; break; }
                        _pitchSign = Mathf.Abs(diff) < 1.5f ? 1f : (diff < 0f ? 1f : -1f);
                        _calStep = 3; _phaseT = 0f;
                    }
                    break;
                case 3: // settle
                    c.Pitch = 0f; c.Roll = 0f;
                    if (t > settle) { _calStep = 4; _phaseT = 0f; _calSumA = _calSumB = 0f; _calNA = _calNB = 0; }
                    break;
                case 4: // roll +
                    c.Pitch = 0f; c.Roll = 0.3f;
                    if (t > skip) { _calSumA += _rollRate; _calNA++; }
                    if (t > half * 0.8f) { _calStep = 5; _phaseT = 0f; }
                    break;
                case 5: // roll -
                    c.Pitch = 0f; c.Roll = -0.3f;
                    if (t > skip) { _calSumB += _rollRate; _calNB++; }
                    if (t > half * 0.8f)
                    {
                        _calRate = _calSumA / Mathf.Max(1, _calNA) - _calSumB / Mathf.Max(1, _calNB); // + = rolls right
                        _rollSign = Mathf.Abs(_calRate) < 1f ? 1f : (_calRate > 0f ? 1f : -1f);
                        _signs[_ac] = new Vector2(_pitchSign, _rollSign);
                        ModLog.Log?.LogInfo($"Refuel autopilot: controls measured (pitch input + = {(_pitchSign > 0 ? "nose down" : "nose up")} [+/- difference {_calPitch:+0.0;-0.0} deg/s at {_calAmp:0.00} stick{(Mathf.Abs(_calPitch) < 1.5f ? ", too little to tell: assumed" : "")}], roll input + = {(_rollSign > 0 ? "right" : "left")} [{_calRate:+0.0;-0.0} deg/s]).");
                        _calAmp = 0.3f; _calTries = 0;
                        SetPhase(Phase.Join);
                    }
                    break;
            }
            _uPitch = c.Pitch; _uRoll = c.Roll;
        }

        // ------------------------------------------------------------------ tanker, basket and probe
        private void FindTanker(AircraftScript ac, bool force)
        {
            if (!force && Time.unscaledTime < _scanAt)
            {
                if (_drogue != null && !_drogue) { _drogue = null; _tanker = null; }
                return;
            }
            _scanAt = Time.unscaledTime + 2f;
            _drogues.Clear();
            _drogues.AddRange(UnityEngine.Object.FindObjectsByType<RefuelDrogueScript>(FindObjectsSortMode.None));
            RefuelDrogueScript best = null; float bd = float.MaxValue;
            RefuelDrogueScript bestX = null; float bdX = float.MaxValue;  // the wrong kind for this jet: only if nothing else
            bool want = WantsBoom(ac);
            Vector3 me = ac.MainCockpit != null ? ac.MainCockpit.transform.position : ac.transform.position;
            foreach (RefuelDrogueScript dr in _drogues)
            {
                if (dr == null || !dr.isActiveAndEnabled) continue;
                AircraftScript owner = dr.PartScript?.Aircraft;
                if (owner == null || owner == ac) continue;
                float dd = (dr.transform.position - me).sqrMagnitude;
                // keep the basket we are working on unless another is much closer
                if (dr == _drogue) dd *= 0.5f;
                if (IsBoomDrogue(dr) != want) { if (dd < bdX) { bdX = dd; bestX = dr; } continue; }
                if (dd < bd) { bd = dd; best = dr; }
            }
            if (best == null && bestX != null) { best = bestX; bd = bdX; }
            _drogue = best;
            _tanker = best?.PartScript?.Aircraft;
            bool boom = best != null && IsBoomDrogue(best);
            if (boom != _isBoom) { _isBoom = boom; _probeFor = null; }
            if (best != null) Distance = Mathf.Sqrt(bd);
        }

        /// <summary>The middle of the basket: the drogue's fuel trigger, else the part itself.</summary>
        private Vector3 Basket()
        {
            if (_drogue == null) return Vector3.zero;
            if (_basketFor != _drogue)
            {
                _basketFor = _drogue; _basketTrigger = null;
                foreach (Collider col in _drogue.GetComponentsInChildren<Collider>(true))
                    if (col != null && col.isTrigger) { _basketTrigger = col; break; }
            }
            if (_basketTrigger != null && _basketTrigger.enabled) return _basketTrigger.bounds.center;
            return _drogue.transform.position;
        }

        private Vector3 BasketVelocity()
        {
            try
            {
                Rigidbody rb = _drogue.PartScript.Body.RigidBody.PhysxRigidBody;
                if (rb != null) return rb.GetPointVelocity(Basket());
            }
            catch { }
            return _tanker != null ? _tanker.Velocity : Vector3.zero;
        }

        private void UpdateProbe(AircraftScript ac)
        {
            _hasRealProbe = ac.RefuelProbes != null && ac.RefuelProbes.Count > 0;
            if (_probeFor == ac) return;
            _probeFor = ac;
            _myPoints.Clear();
            Transform ck = ac.MainCockpit.transform;
            float maxZ = float.MinValue; float yAtNose = 0f;
            Vector3 amn = Vector3.one * 1e9f, amx = -Vector3.one * 1e9f;
            var boxes = new List<(Vector3 mn, Vector3 mx)>();
            foreach (Renderer r in ac.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || !r.enabled) continue;
                Bounds b = r.bounds; if (b.size.sqrMagnitude > 2500f) continue;
                Vector3 mn = Vector3.one * 1e9f, mx = -Vector3.one * 1e9f;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 p = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 l = ck.InverseTransformPoint(p); mn = Vector3.Min(mn, l); mx = Vector3.Max(mx, l);
                }
                amn = Vector3.Min(amn, mn); amx = Vector3.Max(amx, mx);
                if (Mathf.Min(Mathf.Abs(mn.x), Mathf.Abs(mx.x)) > 1.5f && mn.x * mx.x > 0f) continue; // off to the side (wing stores)
                boxes.Add((mn, mx));
                if (mx.z > maxZ) maxZ = mx.z;
            }
            // extremities for the collision guard: nose, tail, wingtips, fin top, belly
            if (amx.x > amn.x)
            {
                Vector3 c = (amn + amx) * 0.5f;
                _myPoints.Add(new Vector3(c.x, c.y, amx.z)); _myPoints.Add(new Vector3(c.x, c.y, amn.z));
                _myPoints.Add(new Vector3(amn.x, c.y, c.z)); _myPoints.Add(new Vector3(amx.x, c.y, c.z));
                _myPoints.Add(new Vector3(amn.x, c.y, amn.z)); _myPoints.Add(new Vector3(amx.x, c.y, amn.z));
                _myPoints.Add(new Vector3(c.x, amx.y, amn.z)); _myPoints.Add(new Vector3(c.x, amx.y, c.z)); _myPoints.Add(c);
            }
            if (_isBoom)
            {
                // boom receptacle: on top of the spine about 36% of the length back from the nose
                float len = amx.z - amn.z;
                float zr = amx.z - len * 0.36f;
                float top = float.MinValue;
                foreach (var bx in boxes)
                    if (bx.mn.x < 0.3f && bx.mx.x > -0.3f && bx.mn.z <= zr && bx.mx.z >= zr) top = Mathf.Max(top, bx.mx.y);
                if (top == float.MinValue) top = amx.y - (amx.y - amn.y) * 0.3f;
                _probeLocal = new Vector3(0f, top + 0.1f, zr);
                ModLog.Log?.LogInfo($"Refuel: boom receptacle at {_probeLocal} from the cockpit part.");
                return;
            }
            if (_hasRealProbe) return;
            int n = 0; float ysum = 0f;
            foreach (var bx in boxes) if (bx.mx.z > maxZ - 0.6f) { ysum += (bx.mn.y + bx.mx.y) * 0.5f; n++; }
            yAtNose = n > 0 ? ysum / n : 0f;
            _probeLocal = new Vector3(ProbeOffset.x, yAtNose + ProbeOffset.y, (maxZ > float.MinValue ? maxZ : 3f) + ProbeOffset.z);
            ModLog.Log?.LogInfo($"Refuel: virtual probe at {_probeLocal} from the cockpit part (no refuel probe on this jet).");
        }

        /// <summary>Closest predicted distance (now and 1.5 s ahead) from our jet's extremities to the tanker's own structure.</summary>
        private void UpdateClearance(AircraftScript ac)
        {
            Clearance = -1f;
            if (_tanker == null || _tanker.MainCockpit == null || _myPoints.Count == 0) return;
            Transform tk = _tanker.MainCockpit.transform;
            if (_shapeFor != _tanker)
            {
                _shapeFor = _tanker; _tankerBoxes.Clear();
                Rigidbody main = null;
                try { main = _tanker.MainCockpit.Body.RigidBody.PhysxRigidBody; } catch { }
                foreach (Renderer r in _tanker.GetComponentsInChildren<Renderer>())
                {
                    if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || !r.enabled) continue;
                    if (main != null && r.GetComponentInParent<Rigidbody>() != main) continue; // hoses, baskets, loose bits
                    if (r.GetComponentInParent<RefuelDrogueScript>() != null) continue;
                    string pn = null; try { pn = r.GetComponentInParent<Assets.Scripts.Craft.Parts.PartScript>()?.Part?.Name; } catch { }
                    if (pn != null && pn.StartsWith("Boom")) continue;  // the flying boom: the receiver flies right under it
                    Bounds b = r.bounds; if (b.size.sqrMagnitude > 40000f) continue;
                    Vector3 mn = Vector3.one * 1e9f, mx = -Vector3.one * 1e9f;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 p = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        Vector3 l = tk.InverseTransformPoint(p); mn = Vector3.Min(mn, l); mx = Vector3.Max(mx, l);
                    }
                    var lb = new Bounds(); lb.SetMinMax(mn, mx);
                    _tankerBoxes.Add(lb);
                }
                ModLog.Log?.LogInfo($"Refuel: collision guard has {_tankerBoxes.Count} tanker part boxes.");
            }
            if (_tankerBoxes.Count == 0) return;
            Transform ck = ac.MainCockpit.transform;
            Vector3 relV = ac.Velocity - _tanker.Velocity;
            float best = float.MaxValue;
            foreach (Vector3 lp in _myPoints)
            {
                Vector3 w = ck.TransformPoint(lp);
                for (int k = 0; k < 2; k++)
                {
                    Vector3 p = tk.InverseTransformPoint(w + relV * (k == 0 ? 0f : 1.5f));
                    foreach (Bounds b in _tankerBoxes)
                    {
                        float dsq = b.SqrDistance(p);
                        if (dsq < best) best = dsq;
                    }
                }
            }
            Clearance = Mathf.Sqrt(best);
        }

        private static Vector3 RealProbe(AircraftScript ac)
        {
            Vector3 best = ac.RefuelProbes[0].ProbePos;
            return best;
        }

        // ------------------------------------------------------------------ display
        public void Draw(Camera cam, Color green, Color amber)
        {
            if (!Enabled || !HasTanker || Distance < 0f || Distance > 3000f || cam == null) return;
            Vector2? b = Project(cam, BasketPos), p = Project(cam, ProbePos), pc = Project(cam, PreContactPos);
            float near = Mathf.Clamp01(1f - Distance / 400f);
            if (b.HasValue) { SP2Avionics.Draw.Circle(b.Value, Mathf.Lerp(10f, 22f, near), Distance < 0.8f ? green : amber, 2f, 24); SP2Avionics.Draw.Text(b.Value + new Vector2(0f, -26f), "BASKET", amber, 11); }
            if (p.HasValue && Distance < 200f) SP2Avionics.Draw.Diamond(p.Value, 6f, green, 2f);
            if (pc.HasValue && Distance > 6f && Distance < 600f) SP2Avionics.Draw.Square(pc.Value, 10f, new Color(green.r, green.g, green.b, 0.6f), 1.2f);

            // director panel
            float w = 240f, h = 150f;
            var r = new Rect(Screen.width * 0.5f - w * 0.5f, Screen.height * 0.70f, w, h);
            SP2Avionics.Draw.Rect(r, new Color(0f, 0f, 0f, 0.45f));
            SP2Avionics.Draw.TextAligned(new Rect(r.x, r.y + 2f, w, 18f), Engaged ? "REFUEL AP  " + Status : "TANKER " + (Distance >= 1000f ? $"{Distance / 1000f:0.0} km" : $"{Distance:0} m"), _phase == Phase.Breakaway ? Color.red : green, 13, TextAnchor.MiddleCenter);
            string ud = Error.z > 0.3f ? $"UP {Error.z:0.0}" : Error.z < -0.3f ? $"DOWN {-Error.z:0.0}" : "ON GLIDE";
            string lr = Error.y > 0.3f ? $"RIGHT {Error.y:0.0}" : Error.y < -0.3f ? $"LEFT {-Error.y:0.0}" : "ON LINE";
            string fa = Error.x > 0.3f ? $"FWD {Error.x:0.0} m" : Error.x < -0.3f ? $"AFT {-Error.x:0.0} m" : "IN";
            SP2Avionics.Draw.TextAligned(new Rect(r.x, r.y + 22f, w, 18f), $"{ud}   {lr}", Mathf.Abs(Error.z) < 0.5f && Mathf.Abs(Error.y) < 0.5f ? green : amber, 12, TextAnchor.MiddleCenter);
            SP2Avionics.Draw.TextAligned(new Rect(r.x, r.y + 40f, w, 18f), $"{fa}   CLOSURE {Closure.x:+0.0;-0.0} m/s", Closure.x > 2.5f && Error.x < 20f ? amber : green, 12, TextAnchor.MiddleCenter);
            float pct = _ac != null && _ac.FuelCapacity > 0f ? _ac.Fuel / _ac.FuelCapacity * 100f : 0f;
            SP2Avionics.Draw.TextAligned(new Rect(r.x, r.y + 58f, w, 18f), $"FUEL {pct:0}%   FLOW {Mathf.Max(0f, _flow):0} kg/s", _flow > 0.5f ? green : green * 0.8f, 12, TextAnchor.MiddleCenter);
            SP2Avionics.Draw.TextAligned(new Rect(r.x, r.y + 76f, w, 18f), _locked ? "LOCKED - MATCHING TANKER" : Distance < 0.8f ? "CONTACT" : $"TANKER {TankerSpeed:0} m/s   YOU {(_ac != null ? _ac.AirSpeed : 0f):0} m/s", Distance < 0.8f ? green : amber, 12, TextAnchor.MiddleCenter);
            if (Clearance >= 0f && Clearance < 40f)
                SP2Avionics.Draw.TextAligned(new Rect(r.x, r.y + 94f, w, 18f), $"CLEARANCE {Clearance:0} m", Clearance < 5f ? Color.red : Clearance < 12f ? amber : green, 12, TextAnchor.MiddleCenter);
            // arrows
            Vector2 c0 = new Vector2(r.center.x, r.y + 126f);
            if (Error.z > 0.3f) SP2Avionics.Draw.Triangle(c0 + new Vector2(0f, -6f), 0f, 8f, amber);
            if (Error.z < -0.3f) SP2Avionics.Draw.Triangle(c0 + new Vector2(0f, 6f), Mathf.PI, 8f, amber);
            if (Error.y > 0.3f) SP2Avionics.Draw.Triangle(c0 + new Vector2(18f, 0f), Mathf.PI * 0.5f, 8f, amber);
            if (Error.y < -0.3f) SP2Avionics.Draw.Triangle(c0 + new Vector2(-18f, 0f), -Mathf.PI * 0.5f, 8f, amber);
        }

        private static Vector2? Project(Camera cam, Vector3 w)
        {
            Vector3 s = cam.WorldToScreenPoint(w);
            if (s.z <= 0.1f) return null;
            float sx = cam.pixelWidth > 0 ? (float)Screen.width / cam.pixelWidth : 1f;
            float sy = cam.pixelHeight > 0 ? (float)Screen.height / cam.pixelHeight : 1f;
            return new Vector2((s.x - cam.pixelRect.x) * sx, Screen.height - (s.y - cam.pixelRect.y) * sy);
        }
    }
}
