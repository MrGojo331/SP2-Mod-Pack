using System;
using System.Collections.Generic;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.Combat;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics
{
    /// <summary>The targeting pod's floating window, its symbols over the game's pod camera view, and its keys.</summary>
    public partial class AvionicsPlugin
    {
        private readonly PodSystem _pod = new PodSystem();
        private ConfigEntry<bool> _podEnabled, _podAuto;
        private ConfigEntry<float> _podSize, _podLaserKm, _podHz, _podSlew;
        private ConfigEntry<int> _podVideo;
        private ConfigEntry<Key> _keyPod, _keyPodTrack, _keyPodSlave, _keyPodView;
        private ConfigEntry<Flir.Picture> _podPicture;
        private bool _showPod;
        private Rect _podArea;                                       // where the picture was drawn last; empty = not shown
        private readonly Rect[] _podButtons = new Rect[4];
        private static readonly string[] PodButtonNames = { "TRACK", "SLAVE", "FLIR", "CLOSE" };

        private void BindPod(string sec, string note, string me, Harmony harmony)
        {
            _podEnabled = Config.Bind("TargetingPod", "Improved", true, "Better targeting pod: tracks moving targets, points at steerpoints and targets, zooms further, slews at a sensible speed. false = the game's own");
            _podAuto = Config.Bind("TargetingPod", "AutoTrack", true, "When you stop slewing with a target close to the middle, the pod locks on to it by itself");
            _podSlew = Config.Bind("TargetingPod", "SlewSpeed", 1f, "How fast the pod turns with the keys");
            _podLaserKm = Config.Bind("TargetingPod", "LaserRangeKm", 20f, "How far the laser reaches");
            _podSize = Config.Bind("TargetingPod", "PanelRadius", 170f, "Half the width of the pod window in pixels");
            _podHz = Config.Bind("TargetingPod", "VideoRate", 30f, "Pictures per second in the pod window and on the cockpit TGP page (0 = every frame). Lower costs less FPS");
            _podVideo = Config.Bind("TargetingPod", "VideoSize", 1024, "Picture size in pixels (the game uses 512)");
            _keyPod = Config.Bind(sec, "TargetingPod", Key.UpArrow, "Show/hide the targeting pod window (also switches to air-to-ground)" + note);
            _keyPodTrack = Config.Bind(sec, "PodTrack", Key.RightArrow, "Targeting pod: lock on to what is in the middle / let go" + note);
            _keyPodSlave = Config.Bind(sec, "PodSlave", Key.DownArrow, "Targeting pod: point at the steerpoint, then the target, then straight ahead" + note);
            _keyPodView = Config.Bind(sec, "PodView", Key.LeftArrow, "Targeting pod: FLIR white hot, FLIR black hot, color" + note);
            _podPicture = Config.Bind("TargetingPod", "Picture", Flir.Picture.WhiteHot, "The pod's picture: Color, WhiteHot or BlackHot (infrared). The view key changes it too");
            _pod.View = _podPicture.Value;
            // the first defaults were the game's trim keys
            if (_keyPod.Value == Key.Numpad7) _keyPod.Value = Key.UpArrow;
            if (_keyPodTrack.Value == Key.Numpad4) _keyPodTrack.Value = Key.RightArrow;
            if (_keyPodSlave.Value == Key.Numpad1) _keyPodSlave.Value = Key.DownArrow;
            Shared.RegisterKey(me, "Targeting pod", _keyPod);
            Shared.RegisterKey(me, "Pod track", _keyPodTrack);
            Shared.RegisterKey(me, "Pod slave", _keyPodSlave);
            Shared.RegisterKey(me, "Pod view (FLIR)", _keyPodView);
            try
            {
                harmony.CreateClassProcessor(typeof(PodSystem.PointPatch)).Patch();
                harmony.CreateClassProcessor(typeof(PodSystem.VideoPatch)).Patch();
                PodSystem.Self = _pod;
            }
            catch (Exception ex) { Log.LogWarning("Targeting pod patches failed, the game's own pod stays: " + ex.Message); }
        }

        private void PodKeys(Keyboard kb)
        {
            if (_ac == null || PodSystem.Self == null) return;
            if (kb[_keyPod.Value].wasPressedThisFrame) TogglePod();
            if (kb[_keyPodTrack.Value].wasPressedThisFrame) PodPress(0);
            if (kb[_keyPodSlave.Value].wasPressedThisFrame) PodPress(1);
            if (kb[_keyPodView.Value].wasPressedThisFrame) PodPress(2);
        }

        private void TogglePod()
        {
            _showPod = !_showPod;
            if (!_showPod) return;
            if (_ac.TargetingPod == null) { _showPod = false; Shared.ShowToast("NO TARGETING POD ON THIS JET\nadd one in the designer", 3f); return; }
            TargetingSystem ts = _ac.TargetingSystem;                // the game's pod only works in air-to-ground
            if (ts != null && ts.Mode != TargetingSystem.TargetingSystemMode.AirToGround) ts.Mode = TargetingSystem.TargetingSystemMode.AirToGround;
        }

        private void PodPress(int button)
        {
            string say = null;
            switch (button)
            {
                case 0: say = _pod.ToggleTrack(); break;
                case 1: say = _pod.Slave(_nav.Current); break;
                case 2: say = _pod.NextPicture(); _podPicture.Value = _pod.View; break;
                case 3: _showPod = false; break;
            }
            if (say != null) Shared.ShowToast(say, 1.5f);
        }

        private static bool InPodView => CameraManagerScript.Instance?.Controller is TargetingPodCameraController;

        private void PodUpdate()
        {
            _pod.Enabled = _podEnabled.Value;
            _pod.AutoTrack = _podAuto.Value;
            _pod.SlewSpeed = Mathf.Clamp(_podSlew.Value, 0.1f, 5f);
            _pod.LaserRange = Mathf.Clamp(_podLaserKm.Value, 1f, 60f) * 1000f;
            _pod.VideoHz = _podHz.Value;
            _pod.VideoSize = _podVideo.Value;
            if (!_pod.Enabled || _pod.Pod == null || _ac == null || _ac.TargetingPod != _pod.Pod) _pod.Forget();
            _pod.WantVideo(_showPod && !_fmOpen && !InPodView);
            _pod.UpdatePicture(InPodView);
        }

        // ------------------------------------------------------------------ mouse
        private bool PodMouseOver(Vector2 p)
        {
            if (_podArea.width <= 0f) return false;
            if (_podArea.Contains(p)) return true;
            foreach (Rect r in _podButtons) if (r.Contains(p)) return true;
            return false;
        }

        /// <summary>Left click: look there, and lock on if there is something. Right click: let go. Wheel: zoom.</summary>
        private void HandlePodMouse(Event e)
        {
            if (_ac == null || _podArea.width <= 0f) return;
            if (e.type == EventType.MouseDown)
            {
                for (int i = 0; i < _podButtons.Length; i++)
                    if (_podButtons[i].Contains(e.mousePosition)) { if (e.button == 0) PodPress(i); e.Use(); return; }
                if (!_podArea.Contains(e.mousePosition)) return;
                Vector2 d = (e.mousePosition - _podArea.center) / (_podArea.width * 0.5f);
                if (e.button == 0) _pod.ClickAt(new Vector2(d.x, -d.y));
                else if (e.button == 1) _pod.ReleaseTrack();
                e.Use();
            }
            else if (e.type == EventType.ScrollWheel && _podArea.Contains(e.mousePosition))
            {
                if (_pod.Pod != null) _pod.Pod.Zoom += e.delta.y < 0f ? 0.06f : -0.06f;
                e.Use();
            }
        }

        // ------------------------------------------------------------------ drawing
        private void DrawPod()
        {
            _podArea = default;
            if (_fmOpen || _ac == null) return;
            if (InPodView)
            {
                if (_pod.Pod != null && _pod.Pod.IsActive)
                {
                    float h = Screen.height, w = Mathf.Min(h, Screen.width) * 0.8f;
                    PodSymbols(new Rect(0f, 0f, Screen.width, h), h * 0.5f, new Rect((Screen.width - w) / 2f, h * 0.1f, w, h * 0.8f));
                }
                return;
            }
            if (!_showPod) return;
            float r = Mathf.Clamp(_podSize.Value, 90f, Screen.height * 0.4f);
            Vector2 c = PanelAt("POD", new Vector2(Screen.width * 0.5f, Screen.height - r - Draw.FooterHeight - 190f), r);
            var area = new Rect(c.x - r, c.y - r, 2f * r, 2f * r);
            Draw.Panel(area, "TARGETING POD", _pod.Pod != null ? $"x{30f / _pod.Pod.Fov:0.0}" : "", out Rect f1, out Rect f2);
            _podArea = area;
            bool on = _pod.Pod != null && _pod.Pod.IsActive && _pod.Video != null;
            if (on)
            {
                GUI.DrawTexture(area, _pod.Video, ScaleMode.StretchToFill, false);
                PodSymbols(area, r, new Rect(area.x + 6f, area.y + 4f, area.width - 12f, area.height - 8f));
                Draw.TextAligned(f1, "Click: look / lock    Right-click: let go    Wheel: zoom", Hint, 10, TextAnchor.MiddleCenter);
            }
            else
            {
                Draw.Rect(area, new Color(0f, 0f, 0f, 0.8f));
                Draw.Text(c, _podEnabled.Value ? _pod.Why() : "IMPROVED POD IS OFF IN THE SETTINGS", Yellow, 12);
            }
            float bw = f2.width / _podButtons.Length;
            Vector2 mouse = Event.current.mousePosition;
            for (int i = 0; i < _podButtons.Length; i++)
            {
                Rect b = _podButtons[i] = new Rect(f2.x + i * bw + 2f, f2.y - 1f, bw - 4f, f2.height);
                bool lit = i == 0 && _pod.State == PodSystem.Mode.Track;
                Draw.Rect(b, b.Contains(mouse) ? new Color(0.2f, 0.6f, 0.3f, 0.8f) : lit ? new Color(0.15f, 0.45f, 0.2f, 0.9f) : new Color(0.08f, 0.22f, 0.1f, 0.9f));
                Draw.TextAligned(b, PodButtonNames[i], Green, 10, TextAnchor.MiddleCenter);
            }
        }

        /// <summary>Symbols over a pod picture. half = pixels from the middle to the top of the picture; text goes in the corners of frame.</summary>
        private void PodSymbols(Rect area, float half, Rect frame)
        {
            var pod = _pod.Pod;
            Vector2 c = area.center;
            Color ink = _pod.Masked ? Yellow : Green;
            Transform eye = pod.transform;
            float k = half / Mathf.Tan(pod.Fov * 0.5f * Mathf.Deg2Rad);

            // everything the game lists as a target
            IReadOnlyList<Target> all = FlightSceneScript.Instance?.TargetRegistry?.Targets;
            if (all != null)
                foreach (Target t in all)
                {
                    if (t == null || t == _ac.Target || t is LaserTarget || t == _pod.Tracked || t.IsDead || !t.Visible || (t.TargetType & TargetType.AirAndGround) == 0) continue;
                    if ((t.TargetType & TargetType.Air) != 0 && _radarRealism.Value && !SensorKnown(t)) continue;
                    Vector3 v = eye.InverseTransformDirection(t.Position - eye.position);
                    if (v.z < 10f || v.z > 40000f) continue;
                    Vector2 s = c + new Vector2(v.x, -v.y) / v.z * k;
                    if (s.x < area.x + 6f || s.x > area.xMax - 6f || s.y < area.y + 6f || s.y > area.yMax - 6f) continue;
                    Color col = ContactColor(t, FlightSceneScript.Instance);
                    col.a = 0.7f;
                    Draw.Square(s, 5f, col, 1.2f);
                }

            // crosshair with an open middle; a box while tracking
            float gap = half * 0.06f, arm = half * 0.28f;
            Draw.Line(c + new Vector2(-arm, 0f), c + new Vector2(-gap, 0f), ink, 1.5f);
            Draw.Line(c + new Vector2(gap, 0f), c + new Vector2(arm, 0f), ink, 1.5f);
            Draw.Line(c + new Vector2(0f, -arm), c + new Vector2(0f, -gap), ink, 1.5f);
            Draw.Line(c + new Vector2(0f, gap), c + new Vector2(0f, arm), ink, 1.5f);
            if (_pod.State == PodSystem.Mode.Track) Draw.Square(c, gap * 1.1f, ink, 2f);

            // where the pod looks compared with the nose: up = ahead, edge = 90 degrees off, outside = behind
            Transform ck = _ac.MainCockpit.transform;
            Vector3 look = ck.InverseTransformDirection(eye.forward);
            var g = new Vector2(frame.xMax - 22f, frame.y + 42f);
            Draw.Circle(g, 16f, new Color(ink.r, ink.g, ink.b, 0.5f), 1f, 20);
            var flat = new Vector2(look.x, -look.z);
            if (flat.sqrMagnitude > 0.0001f) Draw.Line(g, g + flat.normalized * 16f * Mathf.Clamp01(flat.magnitude), ink, 1.8f);

            string state = _pod.State == PodSystem.Mode.Track ? "TRACK " + _pod.TrackName : _pod.State == PodSystem.Mode.Area ? "GROUND" : "NO GROUND";
            const float lh = 16f;
            void L(float row, string s, Color col) => Draw.TextLeft(new Rect(frame.x, frame.y + row * lh, frame.width, lh), s, col, 12);
            L(0f, state, ink);
            if (_pod.State != PodSystem.Mode.Free)
            {
                bool metric = _hudMetric.Value;
                float up = _pod.AimWorld.y - (_ac.Position.y - _ac.Altitude);
                L(1f, metric ? $"{_pod.Range / 1000f:0.0} km" : $"{_pod.Range / 1852f:0.0} NM", ink);
                L(2f, metric ? $"ELEV {up:0} m" : $"ELEV {up * 3.28084f:0} ft", ink);
            }
            Draw.TextRight(new Rect(frame.x, frame.y, frame.width, lh), $"FOV {pod.Fov:0.0}°", ink, 12);
            if (_pod.View != Flir.Picture.Color) Draw.TextRight(new Rect(frame.x, frame.yMax - lh, frame.width, lh), _pod.View == Flir.Picture.WhiteHot ? "FLIR WHT" : "FLIR BLK", ink, 12);
            string laser = _pod.State == PodSystem.Mode.Free ? "" : _pod.Masked ? "BLOCKED BY TERRAIN" : _pod.Lasing ? "LASER" : "TOO FAR FOR LASER";
            Draw.TextLeft(new Rect(frame.x, frame.yMax - lh, frame.width, lh), laser, _pod.Lasing && !_pod.Masked ? Red : Yellow, 12);
        }
    }
}
