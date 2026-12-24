using System.Linq;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// IMGUI skin that matches SimplePlanes 2's own menus: dark navy rounded panels, blue rounded
    /// buttons, white bold text (the game's Viga font when it can be found), red close button.
    /// Use: <c>GameUi.Begin(); ... GameUi.End();</c> around the window's GUI code.
    /// </summary>
    public static class GameUi
    {
        // palette (sampled from the game's Load Craft / Craft Instructions panels)
        public static readonly Color PanelColor = new Color(0.106f, 0.118f, 0.184f, 1f);
        public static readonly Color HeaderColor = new Color(0.075f, 0.082f, 0.133f, 1f);
        public static readonly Color RowColor = new Color(0.150f, 0.165f, 0.250f, 1f);
        public static readonly Color FieldColor = new Color(0.055f, 0.063f, 0.102f, 1f);
        public static readonly Color Blue = new Color(0.169f, 0.380f, 0.776f, 1f);
        public static readonly Color BlueHover = new Color(0.239f, 0.471f, 0.890f, 1f);
        public static readonly Color BlueDown = new Color(0.122f, 0.290f, 0.620f, 1f);
        public static readonly Color BlueOn = new Color(0.298f, 0.580f, 1.000f, 1f);
        public static readonly Color Red = new Color(0.902f, 0.180f, 0.200f, 1f);
        public static readonly Color Text = new Color(0.96f, 0.97f, 1f, 1f);
        public static readonly Color TextDim = new Color(0.66f, 0.70f, 0.80f, 1f);
        public static readonly Color Accent = new Color(0.30f, 0.85f, 1f, 1f);   // the game's cyan highlight

        public const float HeaderHeight = 40f;

        private static GUISkin _skin, _saved;
        private static Texture2D _panel, _header, _row, _rowHover, _field, _btn, _btnHover, _btnDown, _btnOn, _red, _redHover, _thumb, _track;
        private static Font _font;

        public static GUIStyle Label, Small, Title, ListItem, ListItemOn, Close, Section, SwitchOn, SwitchOff;

        /// <summary>A settings row: label on the left, an ON / OFF pill on the right. Returns the new value.</summary>
        public static bool Switch(string label, bool value)
        {
            Build();
            GUILayout.BeginHorizontal();
            bool click = GUILayout.Button(label, Label);
            GUILayout.FlexibleSpace();
            click |= GUILayout.Button(value ? "ON" : "OFF", value ? SwitchOn : SwitchOff, GUILayout.Width(56f), GUILayout.Height(24f));
            GUILayout.EndHorizontal();
            return click ? !value : value;
        }

        // ------------------------------------------------------------------ the game's own flight UI
        private static readonly System.Collections.Generic.HashSet<string> _hudHiders = new System.Collections.Generic.HashSet<string>();
        private static bool _hudWasVisible;

        /// <summary>
        /// Hide the game's flight UI (buttons, speed bar, trim slider) while a full-screen mod window is up, since it
        /// draws over IMGUI. Each window passes its own id; the UI comes back when the last one releases it.
        /// </summary>
        public static void HideGameHud(string owner, bool hide)
        {
            try
            {
                var ui = Assets.Scripts.Flight.FlightSceneScript.Instance?.FlightUI;
                if (hide)
                {
                    if (_hudHiders.Count == 0 && ui != null) { _hudWasVisible = ui.Visible; ui.Visible = false; }
                    _hudHiders.Add(owner);
                }
                else if (_hudHiders.Remove(owner) && _hudHiders.Count == 0 && ui != null && _hudWasVisible)
                    ui.Visible = true;
            }
            catch (System.Exception ex) { Shared.Log?.LogWarning("GameUi: could not change the flight UI: " + ex.Message); }
        }

        public static GUISkin Skin { get { Build(); return _skin; } }

        /// <summary>Switch IMGUI to the game-style skin (call at the start of OnGUI).</summary>
        public static void Begin() { Build(); _saved = GUI.skin; GUI.skin = _skin; }

        /// <summary>Restore the previous skin.</summary>
        public static void End() { if (_saved != null) GUI.skin = _saved; _saved = null; }

        /// <summary>Rounded navy panel with a darker title band; returns the content rect below the band.</summary>
        public static Rect Panel(Rect r, string title)
        {
            Build();
            if (Event.current.type == EventType.Repaint)
            {
                Graphics(r, _panel);
                Graphics(new Rect(r.x, r.y, r.width, HeaderHeight), _header);
            }
            if (!string.IsNullOrEmpty(title))
                GUI.Label(new Rect(r.x + 14f, r.y, r.width - 60f, HeaderHeight), title.ToUpperInvariant(), Title);
            return ContentRect(r);
        }

        /// <summary>The content area of a panel drawn with <see cref="Panel"/>.</summary>
        public static Rect ContentRect(Rect r) => new Rect(r.x + 10f, r.y + HeaderHeight + 6f, r.width - 20f, r.height - HeaderHeight - 12f);

        /// <summary>The game's red square close button, in the top-right of a panel drawn with <see cref="Panel"/>.</summary>
        public static bool CloseButton(Rect panel)
        {
            Build();
            return GUI.Button(new Rect(panel.xMax - 38f, panel.y + 6f, 28f, 28f), "X", Close);
        }

        private static void Graphics(Rect r, Texture2D tex)
        {
            // 9-slice draw of a rounded texture
            GUIStyle s = _drawStyle ?? (_drawStyle = new GUIStyle { border = new RectOffset(R, R, R, R) });
            s.normal.background = tex;
            s.Draw(r, false, false, false, false);
        }
        private static GUIStyle _drawStyle;

        private const int R = 8;   // corner radius (px)

        private static void Build()
        {
            if (_skin != null) return;
            _panel = Rounded(PanelColor, R);
            _header = RoundedTop(HeaderColor, R);
            _row = Rounded(RowColor, 5);
            _rowHover = Rounded(Color.Lerp(RowColor, Color.white, 0.08f), 5);
            _field = Rounded(FieldColor, 5);
            _btn = Rounded(Blue, 6);
            _btnHover = Rounded(BlueHover, 6);
            _btnDown = Rounded(BlueDown, 6);
            _btnOn = Rounded(BlueOn, 6);
            _red = Rounded(Red, 5);
            _redHover = Rounded(Color.Lerp(Red, Color.white, 0.15f), 5);
            _thumb = Rounded(Text, 7);
            _track = Rounded(new Color(0.22f, 0.25f, 0.36f, 1f), 3);
            Font[] fonts = Resources.FindObjectsOfTypeAll<Font>();
            Shared.Log?.LogInfo("GameUi: fonts loaded: " + string.Join(", ", fonts.Where(f => f != null).Select(f => f.name).Distinct()));
            _font = fonts.FirstOrDefault(f => f != null && f.name.StartsWith("Viga"));
            // No OS fallback font: Font.CreateDynamicFontFromOSFont broke IMGUI text caching in SP2 (every label drew
            // the last HUD string). With no Viga font the skin keeps Unity's built-in font.

            GUISkin d = GUI.skin;
            _skin = Object.Instantiate(d);
            _skin.name = "SP2 game style";
            if (_font != null) _skin.font = _font;

            _skin.label = new GUIStyle(d.label) { fontSize = 13, wordWrap = false, normal = { textColor = Text } };
            _skin.label.font = _font;
            _skin.button = Btn(d.button, _btn, _btnHover, _btnDown, _btnOn);
            _skin.toggle = new GUIStyle(_skin.button) { name = "toggle" };   // toggles look like toggle buttons
            _skin.textField = new GUIStyle(d.textField)
            {
                font = _font, fontSize = 13, padding = new RectOffset(8, 8, 5, 5), border = new RectOffset(5, 5, 5, 5),
                normal = { background = _field, textColor = Text }, hover = { background = _field, textColor = Text },
                focused = { background = _field, textColor = Accent }, active = { background = _field, textColor = Text },
                onNormal = { background = _field, textColor = Text }, onFocused = { background = _field, textColor = Accent },
            };
            _skin.box = new GUIStyle(d.box) { border = new RectOffset(R, R, R, R), normal = { background = _panel, textColor = Text } };
            _skin.window = new GUIStyle(d.window) { border = new RectOffset(R, R, R, R), normal = { background = _panel, textColor = Text }, onNormal = { background = _panel, textColor = Text } };

            _skin.horizontalSlider = new GUIStyle(d.horizontalSlider) { fixedHeight = 6f, border = new RectOffset(3, 3, 3, 3), margin = new RectOffset(4, 4, 11, 4), normal = { background = _track } };
            _skin.horizontalSliderThumb = new GUIStyle(d.horizontalSliderThumb)
            {
                fixedHeight = 16f, fixedWidth = 16f, border = new RectOffset(7, 7, 7, 7), margin = new RectOffset(0, 0, -5, 0),
                normal = { background = _thumb }, hover = { background = _thumb }, active = { background = _btnOn },
            };
            _skin.verticalScrollbar = new GUIStyle(d.verticalScrollbar) { fixedWidth = 8f, border = new RectOffset(3, 3, 3, 3), normal = { background = _track } };
            _skin.verticalScrollbarThumb = new GUIStyle(d.verticalScrollbarThumb) { fixedWidth = 8f, border = new RectOffset(3, 3, 3, 3), normal = { background = Rounded(TextDim, 3) } };
            _skin.scrollView = new GUIStyle(d.scrollView) { normal = { background = null } };

            // Toolbar / SelectionGrid look for "<style>left|mid|right"; give them the same rounded button
            GUIStyle left = new GUIStyle(_skin.button) { name = "buttonleft", margin = new RectOffset(2, 1, 2, 2) };
            GUIStyle mid = new GUIStyle(_skin.button) { name = "buttonmid", margin = new RectOffset(1, 1, 2, 2) };
            GUIStyle right = new GUIStyle(_skin.button) { name = "buttonright", margin = new RectOffset(1, 2, 2, 2) };
            _skin.customStyles = (d.customStyles ?? new GUIStyle[0])
                .Where(s => s != null && s.name != "buttonleft" && s.name != "buttonmid" && s.name != "buttonright")
                .Concat(new[] { left, mid, right }).ToArray();

            Label = _skin.label;
            Small = new GUIStyle(Label) { fontSize = 11, wordWrap = true, normal = { textColor = TextDim } };
            Section = new GUIStyle(Label) { fontSize = 11, fontStyle = FontStyle.Bold, normal = { textColor = Accent }, margin = new RectOffset(4, 4, 6, 2) };
            Title = new GUIStyle(Label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, normal = { textColor = Text } };
            ListItem = new GUIStyle(_skin.button)
            {
                alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 6, 6, 6), margin = new RectOffset(0, 0, 1, 1),
                normal = { background = _row, textColor = Text }, hover = { background = _rowHover, textColor = Text },
                active = { background = _btnDown, textColor = Text },
            };
            ListItemOn = new GUIStyle(ListItem) { normal = { background = _btn, textColor = Text }, hover = { background = _btnHover, textColor = Text } };
            SwitchOn = new GUIStyle(_skin.button) { fontSize = 12, padding = new RectOffset(4, 4, 2, 2), normal = { background = _btn, textColor = Color.white }, hover = { background = _btnHover, textColor = Color.white } };
            SwitchOff = new GUIStyle(SwitchOn) { normal = { background = _row, textColor = TextDim }, hover = { background = _rowHover, textColor = Text } };
            Close = new GUIStyle(_skin.button)
            {
                alignment = TextAnchor.MiddleCenter, fontSize = 16, padding = new RectOffset(0, 0, 0, 2), border = new RectOffset(5, 5, 5, 5),
                normal = { background = _red, textColor = Color.white }, hover = { background = _redHover, textColor = Color.white }, active = { background = _red, textColor = Color.white },
            };
        }

        private static GUIStyle Btn(GUIStyle from, Texture2D n, Texture2D h, Texture2D a, Texture2D on)
        {
            return new GUIStyle(from)
            {
                name = "button", font = _font, fontSize = 13, alignment = TextAnchor.MiddleCenter,
                border = new RectOffset(6, 6, 6, 6), padding = new RectOffset(8, 8, 5, 5), margin = new RectOffset(2, 2, 2, 2),
                normal = { background = n, textColor = Text }, hover = { background = h, textColor = Color.white },
                active = { background = a, textColor = Color.white }, focused = { background = n, textColor = Text },
                onNormal = { background = on, textColor = Color.white }, onHover = { background = on, textColor = Color.white },
                onActive = { background = a, textColor = Color.white }, onFocused = { background = on, textColor = Color.white },
            };
        }

        // ------------------------------------------------------------------ textures
        private static Texture2D Rounded(Color c, int radius) => Make(c, radius, true);
        private static Texture2D RoundedTop(Color c, int radius) => Make(c, radius, false);

        /// <summary>Anti-aliased rounded rectangle, (2r+2) px square, for 9-slice drawing with border r.</summary>
        private static Texture2D Make(Color c, int radius, bool bottomRounded)
        {
            int size = radius * 2 + 2;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // texture y = 0 is the bottom row
                    bool top = y >= size / 2;
                    float cx = x < radius ? radius : x >= size - radius ? size - radius : x + 0.5f;
                    float cy = y < radius ? radius : y >= size - radius ? size - radius : y + 0.5f;
                    float a = 1f;
                    if ((top || bottomRounded) && (cx != x + 0.5f) && (cy != y + 0.5f))
                    {
                        float dist = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                        a = Mathf.Clamp01(radius - dist + 0.5f);
                    }
                    px[y * size + x] = new Color(c.r, c.g, c.b, c.a * a);
                }
            t.SetPixels(px);
            t.Apply();
            return t;
        }
    }
}
