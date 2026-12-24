using UnityEngine;

namespace SP2Avionics
{
    /// <summary>Tiny immediate-mode drawing helpers on top of IMGUI.</summary>
    public static class Draw
    {
        private static Texture2D _white;
        private static GUIStyle _label;

        public static Texture2D White
        {
            get
            {
                if (_white == null)
                {
                    _white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    _white.SetPixel(0, 0, Color.white);
                    _white.Apply();
                    _white.hideFlags = HideFlags.HideAndDontSave;
                }
                return _white;
            }
        }

        public static GUIStyle LabelStyle
        {
            get
            {
                if (_label == null)
                {
                    _label = new GUIStyle(GUI.skin.label)
                    {
                        fontSize = 11,
                        fontStyle = FontStyle.Bold,
                        alignment = TextAnchor.MiddleCenter,
                        padding = new RectOffset(0, 0, 0, 0),
                        margin = new RectOffset(0, 0, 0, 0),
                        wordWrap = false,
                        clipping = TextClipping.Overflow,
                    };
                }
                return _label;
            }
        }

        public static void Rect(Rect r, Color c)
        {
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, White);
            GUI.color = old;
        }

        public static void Line(Vector2 a, Vector2 b, Color c, float width = 1.5f)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.01f) return;
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color;
            GUI.color = c;
            // Rotate about 'a' in the current (possibly scaled) GUI space. GUIUtility.RotateAroundPivot
            // picks its pivot in unscaled screen space, which bends lines when GUI.matrix scales
            // (as it does when drawing into the cockpit MFD textures).
            GUI.matrix = oldMatrix * Matrix4x4.TRS(a, Quaternion.Euler(0f, 0f, angle), Vector3.one) * Matrix4x4.Translate(-a);
            GUI.DrawTexture(new Rect(a.x, a.y - width / 2f, len, width), White);
            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
        }

        public static void Circle(Vector2 center, float radius, Color c, float width = 1f, int segments = 48)
        {
            // each segment is a draw call: about one per 6 px of circumference is smooth enough
            segments = Mathf.Clamp(Mathf.Min(segments, Mathf.CeilToInt(2f * Mathf.PI * radius / 6f)), 8, segments);
            Vector2 prev = center + new Vector2(0f, -radius);
            for (int i = 1; i <= segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                Vector2 p = center + new Vector2(Mathf.Sin(a) * radius, -Mathf.Cos(a) * radius);
                Line(prev, p, c, width);
                prev = p;
            }
        }

        /// <summary>Point on screen for a bearing (radians, 0 = up, clockwise) and pixel distance.</summary>
        public static Vector2 Polar(Vector2 center, float bearingRad, float dist)
        {
            return center + new Vector2(Mathf.Sin(bearingRad) * dist, -Mathf.Cos(bearingRad) * dist);
        }

        /// <summary>Small triangle pointing along a bearing (radians, 0 = up).</summary>
        public static void Triangle(Vector2 c, float bearingRad, float size, Color col, float width = 1.5f)
        {
            Vector2 tip = Polar(c, bearingRad, size);
            Vector2 l = Polar(c, bearingRad + 2.5f, size * 0.8f);
            Vector2 r = Polar(c, bearingRad - 2.5f, size * 0.8f);
            Line(tip, l, col, width);
            Line(l, r, col, width);
            Line(r, tip, col, width);
        }

        public static void Square(Vector2 c, float half, Color col, float width = 1.5f)
        {
            Vector2 a = c + new Vector2(-half, -half), b = c + new Vector2(half, -half);
            Vector2 d = c + new Vector2(-half, half), e = c + new Vector2(half, half);
            Line(a, b, col, width); Line(b, e, col, width); Line(e, d, col, width); Line(d, a, col, width);
        }

        public static void Diamond(Vector2 c, float half, Color col, float width = 1.5f)
        {
            Vector2 t = c + new Vector2(0, -half), r = c + new Vector2(half, 0);
            Vector2 b = c + new Vector2(0, half), l = c + new Vector2(-half, 0);
            Line(t, r, col, width); Line(r, b, col, width); Line(b, l, col, width); Line(l, t, col, width);
        }

        private static readonly Color Shadow = new Color(0f, 0f, 0f, 0.85f);

        private static void LabelWithOutline(Rect r, string text, GUIStyle s, Color col)
        {
            // When GUI.matrix scales (cockpit MFD textures are drawn ~2x), IMGUI rasterises the font at its small size
            // and stretches it, which blurs it. Draw at the real pixel size instead: same place, crisp glyphs.
            Matrix4x4 m = GUI.matrix;
            float sx = m.m00, sy = m.m11;
            bool rescale = Mathf.Abs(m.m01) < 1e-4f && Mathf.Abs(m.m10) < 1e-4f && sx > 0.01f && sy > 0.01f &&
                           (Mathf.Abs(sx - 1f) > 0.05f || Mathf.Abs(sy - 1f) > 0.05f);
            int oldSize = s.fontSize;
            float o = 1f;
            if (rescale)
            {
                Vector3 p = m.MultiplyPoint3x4(new Vector3(r.x, r.y, 0f));
                r = new Rect(p.x, p.y, r.width * sx, r.height * sy);
                s.fontSize = Mathf.Max(1, Mathf.RoundToInt(oldSize * sy));
                o = Mathf.Max(1f, Mathf.Round(sy * 0.75f));
                GUI.matrix = Matrix4x4.identity;
            }
            Color old = GUI.color;
            try
            {
                GUI.color = Shadow;
                GUI.Label(new Rect(r.x + o, r.y + o, r.width, r.height), text, s);
                GUI.Label(new Rect(r.x - o, r.y + o, r.width, r.height), text, s);
                GUI.Label(new Rect(r.x + o, r.y - o, r.width, r.height), text, s);
                GUI.Label(new Rect(r.x - o, r.y - o, r.width, r.height), text, s);
                GUI.color = col;
                GUI.Label(r, text, s);
            }
            finally
            {
                GUI.color = old;
                s.fontSize = oldSize;
                if (rescale) GUI.matrix = m;
            }
        }

        /// <summary>Centered text with a dark outline so it stays readable over terrain.</summary>
        public static void Text(Vector2 center, string text, Color col, int size = 11)
        {
            GUIStyle s = LabelStyle;
            s.alignment = TextAnchor.MiddleCenter;
            s.fontSize = size;
            LabelWithOutline(new Rect(center.x - 80, center.y - 10, 160, 20), text, s, col);
        }

        public static void TextLeft(Rect r, string text, Color col, int size = 11) => TextAligned(r, text, col, size, TextAnchor.MiddleLeft);

        public static void TextRight(Rect r, string text, Color col, int size = 11) => TextAligned(r, text, col, size, TextAnchor.MiddleRight);

        public static void TextAligned(Rect r, string text, Color col, int size, TextAnchor anchor)
        {
            GUIStyle s = LabelStyle;
            TextAnchor oldAnchor = s.alignment;
            s.alignment = anchor;
            s.fontSize = size;
            // shrink long text (key hints, status lines) so it stays inside its box
            int min = Mathf.Max(7, size - 4);
            while (s.fontSize > min && r.width > 1f && s.CalcSize(new GUIContent(text)).x > r.width)
                s.fontSize--;
            LabelWithOutline(r, text, s, col);
            s.alignment = oldAnchor;
        }

        /// <summary>Short, readable key names for on-screen hints.</summary>
        public static string KeyName(UnityEngine.InputSystem.Key k)
        {
            switch (k)
            {
                case UnityEngine.InputSystem.Key.Insert: return "Ins";
                case UnityEngine.InputSystem.Key.Delete: return "Del";
                case UnityEngine.InputSystem.Key.PageUp: return "PgUp";
                case UnityEngine.InputSystem.Key.PageDown: return "PgDn";
                case UnityEngine.InputSystem.Key.NumpadDivide: return "Num /";
                case UnityEngine.InputSystem.Key.NumpadMultiply: return "Num *";
                case UnityEngine.InputSystem.Key.NumpadPlus: return "Num +";
                case UnityEngine.InputSystem.Key.NumpadMinus: return "Num -";
                case UnityEngine.InputSystem.Key.NumpadPeriod: return "Num .";
                case UnityEngine.InputSystem.Key.NumpadEnter: return "Num Enter";
                default:
                    string n = k.ToString();
                    return n.StartsWith("Numpad") ? "Num" + n.Substring(6) : n;   // Numpad8 -> Num8
            }
        }

        public const float TitleHeight = 22f;
        public const float FooterHeight = 38f;
        public const float Margin = 8f;

        /// <summary>
        /// Panel around a square display area: title bar on top, two footer lines below.
        /// Returns the rects of the two footer lines.
        /// </summary>
        /// <summary>
        /// When true (drawing onto a cockpit MFD whose bezel labels already name the page), panels skip the
        /// title bar and show the right-hand title text inside the top-right corner of the display area.
        /// </summary>
        public static bool Compact;

        public static void Panel(Rect area, string title, string titleRight, out Rect footer1, out Rect footer2)
        {
            if (Compact)
            {
                if (!string.IsNullOrEmpty(titleRight))
                    TextRight(new Rect(area.x, area.y, area.width, 14), titleRight, new Color(0.6f, 1f, 0.7f), 10);
                footer1 = new Rect(area.x, area.yMax + 2, area.width, 17);
                footer2 = new Rect(area.x, area.yMax + 19, area.width, 16);
                return;
            }
            Rect box = new Rect(area.x - Margin, area.y - TitleHeight, area.width + 2 * Margin, area.height + TitleHeight + FooterHeight);
            Rect(box, new Color(0.02f, 0.05f, 0.03f, 0.82f));
            Rect(new Rect(box.x, box.y, box.width, TitleHeight - 3), new Color(0.05f, 0.18f, 0.08f, 0.9f));
            TextLeft(new Rect(box.x + 6, box.y + 1, box.width - 12, TitleHeight - 5), title, new Color(0.6f, 1f, 0.7f), 12);
            if (!string.IsNullOrEmpty(titleRight))
                TextRight(new Rect(box.x + 6, box.y + 1, box.width - 12, TitleHeight - 5), titleRight, new Color(0.6f, 1f, 0.7f), 11);
            footer1 = new Rect(area.x, area.yMax + 2, area.width, 17);
            footer2 = new Rect(area.x, area.yMax + 19, area.width, 16);
        }

        /// <summary>Round instrument: panel plus bezel circle. Returns the footer line rects.</summary>
        public static void Scope(Vector2 center, float radius, string title, string titleRight, out Rect footer1, out Rect footer2)
        {
            Panel(new Rect(center.x - radius, center.y - radius, radius * 2, radius * 2), title, titleRight, out footer1, out footer2);
            Circle(center, radius, new Color(0.3f, 0.9f, 0.4f, 0.9f), 1.5f, 64);
        }

        /// <summary>Total vertical space a panel of the given area height needs.</summary>
        public static float PanelHeight(float areaHeight) => areaHeight + TitleHeight + FooterHeight;
    }
}
