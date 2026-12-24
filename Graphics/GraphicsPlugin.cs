using System;
using Assets.Scripts.Flight;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SP2Avionics.Gfx
{
    internal static class ModLog { internal static ManualLogSource Log; }

    /// <summary>
    /// SP2 Graphics: a better picture from effects that already ship with the game but are unused or turned low, and
    /// FSR upscaling for more fps. Only looks change, so it also works in multiplayer. Off in VR.
    /// </summary>
    [BepInPlugin(Guid, PluginName, Version)]
    [BepInDependency(CorePlugin.Guid)]
    public class GraphicsPlugin : BaseUnityPlugin
    {
        public const string Guid = "sp2.graphics";
        public const string PluginName = "SP2 Graphics";
        public const string Version = "0.2.1";

        internal enum Tone { Game, AcesFitted, AgX }
        internal enum Fsr { Off, Quality, Balanced, Performance }

        /// <summary>One slider: the setting, its range and how to show it.</summary>
        private sealed class Slider
        {
            public string Label;
            public ConfigEntry<float> Entry;
            public float Min, Max;
            public string Hint;
        }

        private sealed class Preset
        {
            public string Name;
            public float[] V;      // in slider order
            public Tone Tone = Tone.Game;
        }

        // order: sharpness, contrast, color, warmth, glow, corner shadows, sun flare, light streaks, dark corners
        private static readonly Preset[] Presets =
        {
            new Preset { Name = "Natural",   V = new[] { 0.35f, 0.15f, 0.15f, 0f,    1f,   1.2f, 0.2f, 0f,   0f } },
            new Preset { Name = "Vivid",     V = new[] { 0.55f, 0.30f, 0.45f, 0.1f,  1.2f, 1.3f, 0.3f, 0f,   0f } },
            new Preset { Name = "Cinematic", V = new[] { 0.30f, 0.40f, 0.05f, 0.25f, 1.5f, 1.5f, 0.4f, 0.2f, 0.4f } },
        };

        private readonly Look _look = new Look();
        private readonly Performance _perf = new Performance();
        private FaultGuard _guard;
        private Slider[] _sliders;
        private ConfigEntry<bool> _on, _textures, _focus;
        private ConfigEntry<string> _preset;
        private ConfigEntry<Tone> _tone;
        private ConfigEntry<Fsr> _fsr;
        private ConfigEntry<float> _detail, _focusBlur;
        private float _peekUntil, _saveAt, _fps;

        // the window
        private ConfigEntry<Key> _key;
        private ConfigEntry<float> _winX, _winY;
        private bool _open, _dragging;
        private Rect _panel;
        private Vector2 _grab, _scroll;
        private CursorLockMode _savedLock;
        private bool _savedVisible;

        private void Awake()
        {
            ModLog.Log = Logger;
            _guard = new FaultGuard(Logger);
            _on = Config.Bind("Look", "Enabled", true, "The improved picture. Off = exactly the game's own look");
            _preset = Config.Bind("Look", "Preset", "Natural", "Last preset picked in the Graphics window (Natural, Vivid, Cinematic, or Custom once a slider was moved)");
            _key = Config.Bind("Window", "OpenKey", Key.Backspace, "Opens / closes the Graphics window"); // was ToggleKey in 0.2.0, whose default (=) is the next-steerpoint key
            _winX = Config.Bind("Window", "X", -1f, "Window position (drag its title bar). -1 = right side of the screen");
            _winY = Config.Bind("Window", "Y", 60f, "Window position (drag its title bar)");
            float[] d = Presets[0].V;
            _sliders = new[]
            {
                Bind("Sharpness", "Sharpness", d[0], 0f, 1f, "Brings out fine detail on the jet and the ground"),
                Bind("Contrast", "Contrast", d[1], -1f, 1f, "Added to the game's own contrast setting"),
                Bind("Color", "Color", d[2], -1f, 1f, "Richer or more muted colors"),
                Bind("Warmth", "Warmth", d[3], -1f, 1f, "Below 0 = cooler and bluer, above 0 = warmer"),
                Bind("Glow", "Glow", d[4], 0f, 3f, "Glow around bright things. 1 = the game's amount"),
                Bind("CornerShadows", "Corner shadows", d[5], 0f, 2f, "Soft shadows in gaps and joints. 1 = the game's amount. Needs Ambient Occlusion on in the game's settings"),
                Bind("SunFlare", "Sun flare", d[6], 0f, 1f, "Lens flare when you look toward the sun; hidden by clouds and at night"),
                Bind("LightStreaks", "Light streaks", d[7], 0f, 1f, "Wide film-style streaks from very bright lights"),
                Bind("DarkCorners", "Dark corners", d[8], 0f, 1f, "Darkens the corners of the picture"),
            };
            _tone = Config.Bind("Look", "Tone", Tone.Game, "How bright light is squeezed onto the screen: Game (the game's own), AcesFitted (stronger, film-like), AgX (soft highlights)");
            _focus = Config.Bind("Photo", "FocusOnJet", false, "Outside cameras only: keep your jet sharp and blur the background");
            _focusBlur = Config.Bind("Photo", "BackgroundBlur", 0.4f, "How strong the background blur is (0-1)");
            _fsr = Config.Bind("Performance", "FSR", Fsr.Off, "Draws the world smaller and sharpens it back up for more fps: Quality (77%), Balanced (67%), Performance (59%). Overrides the game's Resolution Scale while it is on");
            _textures = Config.Bind("Performance", "SharperGround", true, "Keeps runways and ground textures sharp at shallow angles (anisotropic filtering)");
            _detail = Config.Bind("Performance", "DetailDistance", 1f, "How far away objects keep their detailed models. 1 = the game's distance, 2 = twice as far (costs fps)");
            Config.SaveOnConfigSet = false;           // sliders change every frame while dragged
            Config.SettingChanged += (s, e) => _saveAt = Time.unscaledTime + 1f;
            Shared.RegisterKey("Graphics", "Graphics window", _key);
            Logger.LogInfo($"{PluginName} {Version} loaded. Key: {_key.Value}");
        }

        private Slider Bind(string key, string label, float def, float min, float max, string hint) => new Slider
        {
            Label = label, Min = min, Max = max, Hint = hint,
            Entry = Config.Bind("Look", key, def, new ConfigDescription(hint, new AcceptableValueRange<float>(min, max))),
        };

        private void LateUpdate()
        {
            _fps = Mathf.Lerp(_fps <= 0f ? 60f : _fps, 1f / Mathf.Max(Time.unscaledDeltaTime, 0.0001f), 0.03f);
            if (_saveAt > 0f && Time.unscaledTime > _saveAt) { _saveAt = 0f; Config.Save(); }

            bool flying = false;
            try { flying = FlightSceneScript.Instance != null && !Assets.Scripts.Game.Instance.XRDeviceManager.HmdActive; } catch { }

            if (!_guard.Tripped("look"))
                try
                {
                    _look.Apply(flying && _on.Value && Time.unscaledTime > _peekUntil, new Look.Values
                    {
                        Sharpness = _sliders[0].Entry.Value, Contrast = _sliders[1].Entry.Value, Color = _sliders[2].Entry.Value,
                        Warmth = _sliders[3].Entry.Value, Glow = _sliders[4].Entry.Value, Corners = _sliders[5].Entry.Value,
                        Flare = _sliders[6].Entry.Value, Streaks = _sliders[7].Entry.Value, Vignette = _sliders[8].Entry.Value,
                        Tone = _tone.Value, Focus = _focus.Value, FocusBlur = Mathf.Clamp01(_focusBlur.Value),
                    });
                }
                catch (Exception ex) { _guard.Fault("look", ex); _look.Hide(); }

            if (!_guard.Tripped("performance"))
                try { _perf.Apply(flying, _fsr.Value, _textures.Value, Mathf.Clamp(_detail.Value, 0.5f, 3f)); }
                catch (Exception ex) { _guard.Fault("performance", ex); }
        }

        /// <summary>The cursor is in one of the game's own text boxes (chat, search...).</summary>
        private static bool TypingInGame()
        {
            GameObject sel = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
            if (sel == null) return false;
            foreach (Component c in sel.GetComponents<Component>())
                if (c != null && c.GetType().Name.Contains("InputField")) return true;
            return false;
        }

        // ------------------------------------------------------------------ the window
        private void Update()
        {
            bool flying = FlightSceneScript.Instance != null;
            if (_open && !flying) { Close(); return; }
            Keyboard kb = Keyboard.current;
            if (kb != null && flying && GUIUtility.keyboardControl == 0 && kb[_key.Value].wasPressedThisFrame && !TypingInGame())
            {
                if (_open) Close();
                else if (!Shared.BlockCameraMouse) Open();     // not over another mod's window
            }
            if (!_open) return;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void Open()
        {
            _open = true;
            Shared.BlockCameraMouse = true;                    // the camera and the plane ignore the mouse meanwhile
            GameUi.HideGameHud("graphics", true);              // the game's own buttons draw over the window
            _savedLock = Cursor.lockState;
            _savedVisible = Cursor.visible;
        }

        private void Close()
        {
            if (!_open) return;
            _open = _dragging = false;
            Shared.BlockCameraMouse = false;
            GUIUtility.keyboardControl = 0;
            GameUi.HideGameHud("graphics", false);
            Cursor.lockState = _savedLock;
            Cursor.visible = _savedVisible;
        }

        private void OnGUI()
        {
            if (!_open || _guard.Tripped("window")) return;
            GameUi.Begin();
            try { Window(); }
            catch (ExitGUIException) { throw; }
            catch (Exception ex) { _guard.Fault("window", ex); }
            finally { GameUi.End(); }
        }

        private void Window()
        {
            float w = Mathf.Min(440f, Screen.width - 24f), h = Mathf.Min(770f, Screen.height - 24f);
            if (!_dragging)
                _panel = new Rect(_winX.Value < 0f ? Screen.width - w - 24f : _winX.Value, _winY.Value, w, h);
            Event e = Event.current;
            Rect bar = new Rect(_panel.x, _panel.y, _panel.width - 44f, GameUi.HeaderHeight);
            if (e.type == EventType.MouseDown && e.button == 0 && bar.Contains(e.mousePosition))
            {
                _dragging = true;
                _grab = e.mousePosition - _panel.position;
                e.Use();
            }
            else if (_dragging && e.type == EventType.MouseDrag) { _panel.position = e.mousePosition - _grab; e.Use(); }
            else if (_dragging && e.rawType == EventType.MouseUp)
            {
                _dragging = false;
                _winX.Value = Mathf.Clamp(_panel.x, 0f, Screen.width - w);
                _winY.Value = Mathf.Clamp(_panel.y, 0f, Screen.height - h);
            }
            _panel.x = Mathf.Clamp(_panel.x, 0f, Screen.width - w);
            _panel.y = Mathf.Clamp(_panel.y, 0f, Screen.height - h);

            Rect content = GameUi.Panel(_panel, "Graphics");
            if (GameUi.CloseButton(_panel)) { Close(); return; }
            GUILayout.BeginArea(content);
            _scroll = GUILayout.BeginScrollView(_scroll);
            Controls();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void Controls()
        {
            GUILayout.Label("PICTURE", GameUi.Section);
            _on.Value = GameUi.Switch("Improved picture", _on.Value);
            GUILayout.BeginHorizontal();
            foreach (Preset p in Presets)
                if (GUILayout.Toggle(_preset.Value == p.Name, p.Name, GUI.skin.button) && _preset.Value != p.Name) Pick(p);
            GUILayout.EndHorizontal();
            if (GUILayout.RepeatButton("Hold to see the game's own look")) _peekUntil = Time.unscaledTime + 0.15f;

            foreach (Slider s in _sliders)
                if (Row(s.Label, s.Entry, s.Min, s.Max, s.Min < 0f ? "+0%;-0%;0%" : "0%")) _preset.Value = "Custom";

            GUILayout.BeginHorizontal();
            GUILayout.Label("Film tone", GameUi.Label, GUILayout.Width(LabelWidth));
            ToneButton(Tone.Game, "Game");
            ToneButton(Tone.AcesFitted, "Film");
            ToneButton(Tone.AgX, "Soft");
            GUILayout.EndHorizontal();
            if (_look.CornersOff) GUILayout.Label("Corner shadows need Ambient Occlusion on in the game's graphics settings.", GameUi.Small);

            GUILayout.Label("PHOTO", GameUi.Section);
            _focus.Value = GameUi.Switch("Blur the background (outside cameras)", _focus.Value);
            if (_focus.Value) Row("Blur", _focusBlur, 0f, 1f, "0%");

            GUILayout.Label("PERFORMANCE", GameUi.Section);
            GUILayout.Label($"Now: {_fps:0} fps, world drawn at {_perf.ScaleNow * 100f:0}% resolution", GameUi.Label);
            GUILayout.BeginHorizontal();
            GUILayout.Label("FSR upscaling", GameUi.Label, GUILayout.Width(LabelWidth));
            FsrButton(Fsr.Off, "Off");
            FsrButton(Fsr.Quality, "Quality");
            FsrButton(Fsr.Balanced, "Balanced");
            FsrButton(Fsr.Performance, "Fast");
            GUILayout.EndHorizontal();
            GUILayout.Label("Draws the world smaller and sharpens it back up, for more fps when the graphics card is the limit. " +
                            "While it is on, it replaces the game's Resolution Scale.", GameUi.Small);
            _textures.Value = GameUi.Switch("Sharper ground at shallow angles", _textures.Value);
            Row("Detail distance", _detail, 1f, 3f, "0%");
        }

        private const float LabelWidth = 130f;

        private static bool Row(string label, ConfigEntry<float> e, float min, float max, string format)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GameUi.Label, GUILayout.Width(LabelWidth));
            float v = GUILayout.HorizontalSlider(e.Value, min, max);
            GUILayout.Label(v.ToString(format), GameUi.Label, GUILayout.Width(56f));
            GUILayout.EndHorizontal();
            v = Mathf.Round(v * 100f) / 100f;
            if (Mathf.Abs(v - e.Value) < 0.005f) return false;
            e.Value = v;
            return true;
        }

        private void Pick(Preset p)
        {
            for (int i = 0; i < _sliders.Length; i++) _sliders[i].Entry.Value = p.V[i];
            _tone.Value = p.Tone;
            _preset.Value = p.Name;
            _on.Value = true;
        }

        private void ToneButton(Tone t, string label)
        {
            if (!GUILayout.Toggle(_tone.Value == t, label, GUI.skin.button) || _tone.Value == t) return;
            _tone.Value = t;
            _preset.Value = "Custom";
        }

        private void FsrButton(Fsr f, string label)
        {
            if (GUILayout.Toggle(_fsr.Value == f, label, GUI.skin.button) && _fsr.Value != f) _fsr.Value = f;
        }

        private void OnDestroy()
        {
            Close();
            Config.Save();
            _look.Destroy();
            _perf.Restore();
        }
    }
}
