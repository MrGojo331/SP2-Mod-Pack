using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.AI.ControlFunctions;
using Assets.Scripts.Flight.AI.ControlSystems;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics.Placer
{
    /// <summary>What a wingman of the player's flight is doing.</summary>
    internal enum WingOrder { Formation, Attack, Engage, Cover, CoverAttack, Orbit, Rtb }

    /// <summary>
    /// Wingman radio commands. "My flight" is every jet spawned with "Form on my wing" in the vehicle placer.
    /// One key opens a radio menu: pick who (flight or one wingman), then the order, with the number keys 1-9.
    /// While the menu is open the number keys don't fire activation groups.
    /// </summary>
    internal sealed partial class VehiclePlacer
    {
        private static readonly string[] Numbers = { "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine" };
        private static readonly string[] OrderNames =
            { "Attack my target", "Engage bandits", "Cover me", "Rejoin", "Change formation", "Spread out", "Close up", "Orbit here", "RTB" };
        private const float CoverRadius = 15000f, CoverRelease = 25000f, OrbitRadius = 3000f, MenuSeconds = 8f;

        /// <summary>True while the radio menu is open (and for a couple of frames after a pick), so the
        /// number keys don't toggle activation groups.</summary>
        public static bool RadioBlocksNumberKeys => _radioLevelStatic > 0 || Time.frameCount <= _radioClosedFrame + 2;
        private static int _radioLevelStatic;
        private static int _radioClosedFrame = -10;

        private int _radioLevel;                    // 0 closed, 1 pick who, 2 pick order
        private List<Spawned> _radioTo = new List<Spawned>();
        private string _radioToName = "";
        private float _radioUntil;
        private float _nextOrderTick;

        public bool RadioOpen => _radioLevel > 0;

        // ---------------------------------------------------------------- flight
        private static bool Alive(Spawned s) => s != null && !s.Deleted && s.Ai != null && s.Ai.AiAircraftScript != null;

        /// <summary>Live wingmen on the player's wing, in slot order (callsigns Two, Three, ...).</summary>
        private List<Spawned> MyFlight()
        {
            var list = new List<Spawned>();
            foreach (Group g in _groups)
                if (g.OnPlayer)
                    foreach (Spawned s in g.Members.OrderBy(m => m.Slot))
                        if (Alive(s)) list.Add(s);
            return list;
        }

        private string Callsign(Spawned s, List<Spawned> flight = null)
        {
            int i = (flight ?? MyFlight()).IndexOf(s);
            return i >= 0 && i + 1 < Numbers.Length ? Numbers[i + 1] : "Wingman";
        }

        // ---------------------------------------------------------------- radio menu
        public void ToggleRadio()
        {
            if (_radioLevel > 0) { CloseRadio(); return; }
            if (_ac == null) return;
            List<Spawned> flight = MyFlight();
            if (flight.Count == 0)
            {
                ModLog.ShowToast("No wingmen: spawn friendly jets with \"Form on my wing\" in the vehicle placer", 3.5f);
                return;
            }
            if (flight.Count == 1)
            {
                _radioTo = new List<Spawned> { flight[0] };
                _radioToName = Callsign(flight[0], flight);
                SetRadioLevel(2);
            }
            else SetRadioLevel(1);
        }

        private void SetRadioLevel(int level)
        {
            _radioLevel = level;
            _radioLevelStatic = level;
            _radioUntil = Time.unscaledTime + MenuSeconds;
        }

        private void CloseRadio()
        {
            _radioLevel = 0;
            _radioLevelStatic = 0;
            _radioClosedFrame = Time.frameCount;
        }

        private static int PressedDigit(Keyboard kb)
        {
            if (kb.digit1Key.wasPressedThisFrame) return 1;
            if (kb.digit2Key.wasPressedThisFrame) return 2;
            if (kb.digit3Key.wasPressedThisFrame) return 3;
            if (kb.digit4Key.wasPressedThisFrame) return 4;
            if (kb.digit5Key.wasPressedThisFrame) return 5;
            if (kb.digit6Key.wasPressedThisFrame) return 6;
            if (kb.digit7Key.wasPressedThisFrame) return 7;
            if (kb.digit8Key.wasPressedThisFrame) return 8;
            if (kb.digit9Key.wasPressedThisFrame) return 9;
            return 0;
        }

        private void RadioUpdate()
        {
            if (_radioLevel == 0) return;
            if (_ac == null || Time.unscaledTime > _radioUntil) { CloseRadio(); return; }
            Keyboard kb = Keyboard.current;
            if (kb == null) return;
            List<Spawned> flight = MyFlight();
            if (flight.Count == 0) { CloseRadio(); return; }
            if (kb.escapeKey.wasPressedThisFrame) { CloseRadio(); return; }
            if (kb.backspaceKey.wasPressedThisFrame)
            {
                if (_radioLevel == 2 && flight.Count > 1) SetRadioLevel(1); else CloseRadio();
                return;
            }
            int n = PressedDigit(kb);
            if (n <= 0) return;
            if (_radioLevel == 1)
            {
                if (n == 1) { _radioTo = flight; _radioToName = "Flight"; }
                else if (n - 2 < flight.Count) { _radioTo = new List<Spawned> { flight[n - 2] }; _radioToName = Callsign(flight[n - 2], flight); }
                else return;
                SetRadioLevel(2);
                return;
            }
            if (n > OrderNames.Length) return;
            List<Spawned> to = _radioTo.Where(Alive).ToList();
            string who = _radioToName;
            CloseRadio();
            try { GiveOrder(n, to, who); }
            catch (Exception ex) { ModLog.LogOnce("wingman order", ex); }
        }

        /// <summary>Draw the radio menu (call from OnGUI, Repaint).</summary>
        public void RadioOnGUI()
        {
            if (_radioLevel == 0) return;
            List<Spawned> flight = MyFlight();
            var lines = new List<string>();
            string title;
            if (_radioLevel == 1)
            {
                title = "RADIO  -  WHO?";
                lines.Add("1. Flight");
                for (int i = 0; i < flight.Count && i + 2 <= 9; i++)
                    lines.Add($"{i + 2}. {Numbers[i + 1]}   ({OrderWord(flight[i].Order)})");
            }
            else
            {
                title = $"RADIO  -  {_radioToName.ToUpperInvariant()}";
                for (int i = 0; i < OrderNames.Length; i++) lines.Add($"{i + 1}. {OrderNames[i]}");
            }
            const float lh = 20f, w = 270f;
            float h = 28f + lines.Count * lh + 24f;
            Rect box = new Rect(20f, Mathf.Max(60f, Screen.height * 0.32f), w, h);
            Draw.Rect(box, new Color(0.02f, 0.05f, 0.03f, 0.88f));
            Draw.Rect(new Rect(box.x, box.y, box.width, 22f), new Color(0.05f, 0.18f, 0.08f, 0.95f));
            Color green = new Color(0.6f, 1f, 0.7f), text = new Color(0.85f, 0.95f, 0.88f);
            Draw.TextLeft(new Rect(box.x + 8f, box.y + 2f, w - 16f, 18f), title, green, 12);
            for (int i = 0; i < lines.Count; i++)
                Draw.TextLeft(new Rect(box.x + 10f, box.y + 28f + i * lh, w - 20f, lh), lines[i], text, 13);
            Draw.TextLeft(new Rect(box.x + 10f, box.yMax - 22f, w - 20f, 18f),
                _radioLevel == 2 && flight.Count > 1 ? "Backspace back   Esc close" : "Esc close", new Color(0.7f, 0.75f, 0.72f, 0.85f), 10);
        }

        private static string OrderWord(WingOrder o)
        {
            switch (o)
            {
                case WingOrder.Attack: return "attacking";
                case WingOrder.Engage: return "engaging";
                case WingOrder.Cover: return "covering";
                case WingOrder.CoverAttack: return "engaging bandit";
                case WingOrder.Orbit: return "orbiting";
                case WingOrder.Rtb: return "RTB";
                default: return "on your wing";
            }
        }

        // ---------------------------------------------------------------- orders
        private void GiveOrder(int n, List<Spawned> to, string who)
        {
            if (to.Count == 0) return;
            switch (n)
            {
                case 1:
                {
                    Target t = _ac.TargetingSystem?.CurrentTarget;
                    if (t == null || t.IsDead || IsFriendly(t)) { Radio(who, "Negative, no target. Select a target first."); return; }
                    foreach (Spawned s in to) Attack(s, t, WingOrder.Attack);
                    Radio(who, $"{who}, engaging your target");
                    break;
                }
                case 2:
                    foreach (Spawned s in to) Engage(s);
                    Radio(who, $"{who}, engaging bandits");
                    break;
                case 3:
                    foreach (Spawned s in to) { s.Order = WingOrder.Cover; s.OrderTarget = null; FormUp(s); }
                    Radio(who, $"{who}, covering you");
                    break;
                case 4:
                    foreach (Spawned s in to) { s.Order = WingOrder.Formation; s.OrderTarget = null; FormUp(s); }
                    Radio(who, $"{who}, rejoining");
                    break;
                case 5:
                {
                    string shape = "";
                    foreach (Group g in to.Select(s => s.Group).Where(g => g != null).Distinct())
                    {
                        NextShape(g);
                        shape = g.Shape.Name;
                        ReformGroup(g);
                    }
                    Radio(who, $"{who}, going {shape}");
                    break;
                }
                case 6:
                case 7:
                    foreach (Group g in to.Select(s => s.Group).Where(g => g != null).Distinct())
                    {
                        g.Spacing = Mathf.Clamp(n == 6 ? g.Spacing * 1.5f : g.Spacing / 1.5f, 15f, 1500f);
                        ReformGroup(g);
                    }
                    Radio(who, n == 6 ? $"{who}, spreading out" : $"{who}, closing up");
                    break;
                case 8:
                {
                    Vector3 at = _ac.Position;
                    at.y = Mathf.Max(at.y, Formations.ClearHeight(at, OrbitRadius, 200f));   // not into the hills, or the runway if you are on it
                    Vector3 centre = Utility.ConvertFloatingOriginToAbsolutePosition(at);
                    foreach (Spawned s in to) Orbit(s, centre);
                    Radio(who, $"{who}, orbiting your position");
                    break;
                }
                case 9:
                    foreach (Spawned s in to) Rtb(s);
                    Radio(who, $"{who}, RTB");
                    break;
            }
        }

        private bool IsFriendly(Target t)
        {
            try
            {
                TeamAggressionManager tam = FlightSceneScript.Instance?.TeamAggressionManager;
                return tam != null && tam.GetAggressionLevel(_ac.TeamId, t.TeamId) == AggressionLevel.Friendly;
            }
            catch { return false; }
        }

        private bool IsHostile(Target t)
        {
            try
            {
                TeamAggressionManager tam = FlightSceneScript.Instance?.TeamAggressionManager;
                return tam != null && tam.GetAggressionLevel(_ac.TeamId, t.TeamId) == AggressionLevel.Hostile;
            }
            catch { return false; }
        }

        /// <summary>A wingman's slot offset; slots beyond the shape go into extra echelon pairs behind.</summary>
        private static Vector3 SlotOffset(Group g, int slot)
        {
            if (g.Shape != null && slot < g.Shape.Slots.Count) return g.Shape.Offset(slot, g.Spacing);
            int row = slot / 2 + 1;
            return new Vector3((slot % 2 == 0 ? 1f : -1f) * g.Spacing * row, 0f, -g.Spacing * row);
        }

        /// <summary>Back into formation on the player (the player now commands the flight: no automatic breaks).</summary>
        private void FormUp(Spawned s)
        {
            Group g = s.Group;
            if (g == null || !Alive(s)) return;
            g.Combat = false;
            g.Broken = false;
            JoinFormation(s, g, SlotOffset(g, s.Slot));
        }

        /// <summary>Re-slot the members that are flying formation (after a shape or spacing change).</summary>
        private void ReformGroup(Group g)
        {
            foreach (Spawned s in g.Members)
                if (Alive(s) && (s.Order == WingOrder.Formation || s.Order == WingOrder.Cover)) FormUp(s);
        }

        private void NextShape(Group g)
        {
            int need = g.Members.Count == 0 ? 2 : g.Members.Max(m => m.Slot) + 1;
            List<Formation> all = Formations.All;
            if (all.Count == 0) return;
            int cur = all.FindIndex(f => ReferenceEquals(f, g.Shape) || (g.Shape != null && f.Name == g.Shape.Name));
            for (int k = 1; k <= all.Count; k++)
            {
                Formation f = all[(cur + k + all.Count) % all.Count];
                if (f.Slots.Count >= need) { g.Shape = f; return; }
            }
        }

        private void Attack(Spawned s, Target t, WingOrder order)
        {
            if (!Alive(s) || t == null) return;
            if (s.Group != null) s.Group.Combat = false;
            var engage = new AiCsFlyToLocationAndEngage();
            s.Ai.SetAiControlSystem(engage);
            s.Cs = null;
            TargetingSystem ts = s.Ai.AiAircraftScript.TargetingSystem;
            if (ts != null)
            {
                try { ts.AutoTargetEnemyPlayers = false; } catch { }
                try { ts.CurrentTarget = t; } catch (Exception ex) { ModLog.LogOnce("wingman target", ex); }
            }
            AircraftScript ta = Shared.AircraftOf(t);
            if (ta != null) s.Ai.SetTarget(ta, true);
            else s.Ai.SetTarget(() => t.Position, true);
            s.Order = order;
            s.OrderTarget = t;
        }

        private void Engage(Spawned s)
        {
            if (!Alive(s)) return;
            if (s.Group != null) s.Group.Combat = false;
            var engage = new AiCsFlyToLocationAndEngage();
            s.Ai.SetAiControlSystem(engage);
            engage.DestroyAllEnemies();
            s.Cs = null;
            s.Order = WingOrder.Engage;
            s.OrderTarget = null;
        }

        private void Orbit(Spawned s, Vector3 centreAbs)
        {
            if (!Alive(s)) return;
            var cs = new OrbitCs { CentreAbs = centreAbs, Radius = OrbitRadius };
            s.Ai.SetAiControlSystem(cs);
            s.Cs = null;
            s.Order = WingOrder.Orbit;
            s.OrderTarget = null;
        }

        private void Rtb(Spawned s)
        {
            if (!Alive(s)) return;
            var st = new AiCsSandboxAirTraffic();
            s.Ai.SetAiControlSystem(st);
            st.SetAiMode(AiCsSandboxAirTraffic.AiMode.Land, false, s.Ai.AiAircraftScript.Position, null);
            s.Cs = null;
            s.Order = WingOrder.Rtb;
            s.OrderTarget = null;
        }

        /// <summary>Follow up orders (target dead, cover breaks) and radio status calls; twice a second.</summary>
        private void UpdateOrders()
        {
            if (_ac == null || Time.time < _nextOrderTick) return;
            _nextOrderTick = Time.time + 0.5f;
            List<Spawned> flight = MyFlight();
            if (flight.Count == 0) return;
            IReadOnlyList<Target> targets = FlightSceneScript.Instance?.TargetRegistry?.Targets;
            foreach (Spawned s in flight)
            {
                string cs = Callsign(s, flight);
                // status calls
                bool damaged = false;
                try { damaged = s.Ai.AircraftHasBeenDamaged; } catch { }
                if (damaged && !s.HitCalled) { s.HitCalled = true; Radio(cs, $"{cs} is hit!"); }
                float ammo = MissileAmmo(s);
                if (ammo > 0f) s.HadMissiles = true;
                else if (s.HadMissiles && !s.WinchesterCalled) { s.WinchesterCalled = true; Radio(cs, $"{cs}, Winchester"); }

                switch (s.Order)
                {
                    case WingOrder.Attack:
                        if (s.OrderTarget == null || s.OrderTarget.IsDead)
                        {
                            Radio(cs, $"{cs}, target destroyed, rejoining");
                            s.Order = WingOrder.Formation;
                            s.OrderTarget = null;
                            FormUp(s);
                        }
                        break;
                    case WingOrder.Cover:
                        if (s.Cs == null) FormUp(s);
                        Target threat = CoverThreat(targets, flight);
                        if (threat != null)
                        {
                            Attack(s, threat, WingOrder.CoverAttack);
                            Radio(cs, $"{cs}, engaging bandit");
                        }
                        break;
                    case WingOrder.CoverAttack:
                        bool gone = s.OrderTarget == null || s.OrderTarget.IsDead;
                        bool far = !gone && (s.OrderTarget.Position - _ac.Position).sqrMagnitude > CoverRelease * CoverRelease;
                        if (gone || far)
                        {
                            Radio(cs, gone ? $"{cs}, bandit down, back on your wing" : $"{cs}, back on your wing");
                            s.Order = WingOrder.Cover;
                            s.OrderTarget = null;
                            FormUp(s);
                        }
                        break;
                }
            }
        }

        /// <summary>The hostile aircraft nearest the player inside the cover radius, preferring one nobody is on yet.</summary>
        private Target CoverThreat(IReadOnlyList<Target> targets, List<Spawned> flight)
        {
            if (targets == null) return null;
            Target best = null, bestFree = null;
            float bd = CoverRadius * CoverRadius, bfd = bd;
            foreach (Target t in targets)
            {
                if (t == null || t.IsDead || t == _ac.Target || (t.TargetType & TargetType.Air) == 0 || !IsHostile(t)) continue;
                float d = (t.Position - _ac.Position).sqrMagnitude;
                if (d < bd) { bd = d; best = t; }
                if (d < bfd && !flight.Any(f => f.OrderTarget == t)) { bfd = d; bestFree = t; }
            }
            return bestFree ?? best;
        }

        private static float MissileAmmo(Spawned s)
        {
            try
            {
                TargetingSystem ts = s.Ai.AiAircraftScript.TargetingSystem;
                if (ts == null) return 0f;
                float total = 0f;
                foreach (WeaponSystem ws in ts.WeaponSystemsReadOnly)
                    if (ws != null && ws != ts.GunsWeaponSystem) total += ws.Ammo;
                return total;
            }
            catch { return 0f; }
        }

        private static void Radio(string source, string message)
        {
            try
            {
                FlightSceneScript.Instance.FlightUI.RadioPanel.CreateMessage(message, source, RadioPortrait);
                return;
            }
            catch { }
            ModLog.ShowToast($"{source}: {message}", 3f);
        }

        private static string RadioPortrait => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "sp2.avionics.wingman.png");

        // ---------------------------------------------------------------- number keys
        /// <summary>While the radio menu is open, the number keys pick orders instead of toggling activation groups.</summary>
        [HarmonyPatch(typeof(AircraftControls), "UpdateActivationButtonState")]
        internal static class RadioActivationBlockPatch
        {
            private static void Prefix(ref bool isPrimaryLocalPlayer)
            {
                if (RadioBlocksNumberKeys) isPrimaryLocalPlayer = false;
            }
        }
    }

    /// <summary>Wingman AI: circles a point (absolute position) at a set radius, at the point's altitude.</summary>
    internal sealed class OrbitCs : AiCsFlyToLocation<AiCfFlyToLocation>
    {
        public Vector3 CentreAbs;
        public float Radius = 3000f;
        private Func<Vector3> _steer;

        private Vector3 SteerPoint()
        {
            Vector3 c = Utility.ConvertAbsoluteToFloatingOriginPosition(CentreAbs);
            AircraftScript me = AiControlledAircraft?.AiAircraftScript;
            if (me == null) return c;
            Vector3 rel = me.Position - c;
            rel.y = 0f;
            float ang = rel.sqrMagnitude < 1f ? 0f : Mathf.Atan2(rel.x, rel.z);
            ang += 0.5f; // a point ahead on the circle (clockwise seen from above)
            return c + new Vector3(Mathf.Sin(ang) * Radius, 0f, Mathf.Cos(ang) * Radius);
        }

        public override void OnUpdate()
        {
            base.OnUpdate();
            if (_steer == null) _steer = SteerPoint;
            AiControlledAircraft?.SetTarget(_steer, mainTarget: true);
        }
    }
}
