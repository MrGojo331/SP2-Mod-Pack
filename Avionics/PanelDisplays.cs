using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Input.Events;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace SP2Avionics
{
    /// <summary>
    /// The mod's pages on cockpit screens that are built from parts instead of the game's MFD part: a flat panel of
    /// text labels framed by two columns of cockpit buttons (the F-15EX's large area display is one). The screen is
    /// found from the button columns, our page is drawn on a world-space canvas laid over it, the craft's own labels
    /// under it are hidden while a page shows, and clicks on the screen work the buttons and touch keys (the
    /// craft's own buttons there are often decorative or too small to click).
    ///
    /// A wide screen is split into two halves like the real F-15EX's portals; each half picks its page with the
    /// buttons on its outer edge, and has touch keys for that page along its bottom (and top) edge. OFF hands that
    /// half back to the craft's own display.
    /// </summary>
    internal sealed class PanelDisplays
    {
        private const float Side = MfdDisplays.SideColumn, Row = MfdDisplays.ButtonRow;
        private const float EdgeMargin = 0.012f; // the screen reaches this far past the button centres (m)

        private sealed class Btn
        {
            public Rect R;
            public string Label;
            public string Cmd;
            public bool Flag;
            public bool Touch; // drawn as a touch key (box) rather than a label beside a physical button
        }

        private sealed class Portal
        {
            public Panel Panel;
            public float U0, U1;      // horizontal extent (m from the panel centre, + = right)
            public int Column;        // page buttons: -1 left column, +1 right column
            public bool Single;       // one page across the whole screen: its actions go on the other column
            public MfdPage Page = MfdPage.Game;
            public Vector2 Logical;
            public float K;           // logical units per metre
            public RenderTexture Tex;
            public GameObject Go;
            public readonly List<Renderer> Hidden = new List<Renderer>();
            public readonly List<Btn> Buttons = new List<Btn>();
            public bool LabelsHidden;
        }

        private sealed class Panel
        {
            public Transform Anchor;
            public Vector3 Center, Right, Up, Normal;   // in the anchor's space
            public float Width, Height, Spacing;
            public readonly List<float> LeftV = new List<float>(), RightV = new List<float>(); // button heights (m from centre), top first
            public readonly List<Portal> Portals = new List<Portal>();

            public Vector3 W(Vector3 local) => Anchor.TransformPoint(local);
            public Vector3 Dir(Vector3 local) => Anchor.TransformDirection(local).normalized;
        }

        private static PanelDisplays _instance;
        private readonly List<Panel> _panels = new List<Panel>();
        private readonly Action<MfdPage, int> _rangeStep;
        private readonly Action<string> _cmd;
        private readonly Func<string, string> _label;
        private readonly HashSet<int> _captured = new HashSet<int>();
        private AircraftScript _ac;
        private bool _shown;
        private float _nextPaint;
        private string _pressedCmd;
        private Portal _pressedPortal;
        private float _pressedAt;
        private Camera _cam;

        private static readonly (string Label, MfdPage Page)[] BasePages =
        {
            ("RDR", MfdPage.Radar), ("MAP", MfdPage.Map), ("HSD", MfdPage.Hsd), ("RWR", MfdPage.Rwr), ("SMS", MfdPage.Sms),
        };
        private static (string Label, MfdPage Page)[] _pageList;
        private static Shared.ExtraMfdPage _pageListExt;

        /// <summary>The page buttons: the avionics pages, plus another mod's page if one is installed.</summary>
        private static (string Label, MfdPage Page)[] PageList
        {
            get
            {
                if (_pageList == null || _pageListExt != Shared.ExtraPage)
                {
                    _pageListExt = Shared.ExtraPage;
                    _pageList = _pageListExt == null ? BasePages : BasePages.Concat(new[] { (_pageListExt.Short ?? "EXT", MfdPage.Extra) }).ToArray();
                }
                return _pageList;
            }
        }

        public PanelDisplays(Action<MfdPage, int> rangeStep, Action<string> cmd, Func<string, string> label)
        {
            _instance = this;
            _rangeStep = rangeStep;
            _cmd = cmd;
            _label = label;
        }

        public int Count => _panels.Count(p => p.Anchor != null);

        public bool Showing(MfdPage page) => _shown && _panels.Any(p => p.Anchor != null && p.Portals.Any(x => x.Page == page && Near(x)));

        // ------------------------------------------------------------------ finding the screens
        public void Attach(AircraftScript ac, MfdPage[] defaults)
        {
            Detach();
            _ac = ac;
            if (ac?.MainCockpit == null) return;
            Transform frame = ac.MainCockpit.transform;

            // every cockpit button, in the jet's frame
            var buttons = new List<(Transform T, Vector3 P)>();
            foreach (CockpitButtonScript b in ac.GetComponentsInChildren<CockpitButtonScript>(true))
                if (b != null && b.PartScript != null) buttons.Add((b.PartScript.transform, frame.InverseTransformPoint(b.PartScript.transform.position)));
            if (buttons.Count < 8) return;

            // vertical runs of evenly spaced buttons at the same x
            var runs = new List<List<(Transform T, Vector3 P)>>();
            foreach (var group in GroupByX(buttons))
            {
                // chain top-down; two cockpits can have columns at the same x (front and rear seat), so each button
                // joins the run whose last button is a step below, not simply the next one by height
                var open = new List<(List<(Transform T, Vector3 P)> Run, float Step)>();
                foreach (var b in group.OrderByDescending(b => b.P.y))
                {
                    int best = -1;
                    float bestD = float.MaxValue;
                    for (int k = 0; k < open.Count; k++)
                    {
                        float d = Vector3.Distance(b.P, open[k].Run[open[k].Run.Count - 1].P);
                        float st = open[k].Step;
                        if (d > 0.02f && d < 0.06f && (st < 0f || (d < st * 1.6f && d > st / 1.6f)) && d < bestD) { best = k; bestD = d; }
                    }
                    if (best < 0) open.Add((new List<(Transform T, Vector3 P)> { b }, -1f));
                    else
                    {
                        open[best].Run.Add(b);
                        if (open[best].Step < 0f) open[best] = (open[best].Run, bestD);
                    }
                }
                foreach (var o in open) if (o.Run.Count >= 4) runs.Add(o.Run);
            }

            // pair a left column with the right column across the same screen
            var used = new HashSet<int>();
            var pairs = new List<(int L, int R, float Sep)>();
            for (int a = 0; a < runs.Count; a++)
                for (int b = 0; b < runs.Count; b++)
                {
                    if (a == b) continue;
                    var A = runs[a]; var B = runs[b];
                    float sep = B[0].P.x - A[0].P.x;
                    if (sep < 0.12f || sep > 0.9f || Mathf.Abs(A.Count - B.Count) > 1) continue;
                    if (Mathf.Abs(A[0].P.y - B[0].P.y) > 0.03f || Mathf.Abs(A[A.Count - 1].P.y - B[B.Count - 1].P.y) > 0.03f) continue;
                    if (Mathf.Abs(A.Average(p => p.P.z) - B.Average(p => p.P.z)) > 0.04f) continue;
                    pairs.Add((a, b, sep));
                }
            foreach (var pr in pairs.OrderBy(p => p.Sep))
            {
                if (used.Contains(pr.L) || used.Contains(pr.R)) continue;
                used.Add(pr.L); used.Add(pr.R);
                Panel p = MakePanel(runs[pr.L], runs[pr.R], CockpitRef.Pilot(ac) ?? frame);
                if (p != null) _panels.Add(p);
            }

            // front screen first
            _panels.Sort((x, y) => -frame.InverseTransformPoint(x.W(x.Center)).z.CompareTo(frame.InverseTransformPoint(y.W(y.Center)).z));
            LabelScript[] labels = ac.GetComponentsInChildren<LabelScript>(true);
            foreach (Panel p in _panels)
            {
                MakePortals(p, defaults);
                foreach (Portal x in p.Portals) CollectLabels(x, labels);
                AvionicsPlugin.Log?.LogInfo($"Panel display: {p.Width * 100f:0} x {p.Height * 100f:0} cm screen between two columns of {p.LeftV.Count} buttons, " +
                                            $"{p.Portals.Count} page{(p.Portals.Count > 1 ? "s" : "")} side by side, {p.Portals.Sum(x => x.Hidden.Count)} craft label renderer(s) under them.");
            }
            _shown = false;
        }

        private static IEnumerable<List<(Transform T, Vector3 P)>> GroupByX(List<(Transform T, Vector3 P)> buttons)
        {
            var sorted = buttons.OrderBy(b => b.P.x).ToList();
            var cur = new List<(Transform T, Vector3 P)>();
            foreach (var b in sorted)
            {
                if (cur.Count > 0 && Mathf.Abs(b.P.x - cur[0].P.x) > 0.006f) { yield return cur; cur = new List<(Transform T, Vector3 P)>(); }
                cur.Add(b);
            }
            if (cur.Count > 0) yield return cur;
        }

        private static Panel MakePanel(List<(Transform T, Vector3 P)> left, List<(Transform T, Vector3 P)> right, Transform ck)
        {
            // measure in world metres; hang the screen on the button's body (button parts themselves are scaled)
            Transform anchor = left[0].T != null ? (left[0].T.parent ?? left[0].T) : null;
            if (anchor == null) return null;
            Vector3 L(int i) => left[i].T.position;
            Vector3 R(int i) => right[i].T.position;
            Vector3 meanL = Vector3.zero, meanR = Vector3.zero;
            for (int i = 0; i < left.Count; i++) meanL += L(i);
            for (int i = 0; i < right.Count; i++) meanR += R(i);
            meanL /= left.Count; meanR /= right.Count;
            Vector3 rightDir = (meanR - meanL).normalized;
            Vector3 colDir = (L(0) - L(left.Count - 1)) + (R(0) - R(right.Count - 1));
            Vector3 up = (colDir - rightDir * Vector3.Dot(colDir, rightDir)).normalized;
            Vector3 normal = Vector3.Cross(up, rightDir).normalized; // towards the pilot (Unity is left-handed)
            var p = new Panel { Anchor = anchor, Right = rightDir, Up = up, Normal = normal };
            p.Center = (meanL + meanR) / 2f;
            p.Width = Vector3.Dot(meanR - meanL, rightDir) + 2f * EdgeMargin;
            float topV = Mathf.Max(Vector3.Dot(L(0) - p.Center, up), Vector3.Dot(R(0) - p.Center, up));
            float botV = Mathf.Min(Vector3.Dot(L(left.Count - 1) - p.Center, up), Vector3.Dot(R(right.Count - 1) - p.Center, up));
            p.Spacing = (topV - botV) / Mathf.Max(1, Mathf.Max(left.Count, right.Count) - 1);
            float mid = (topV + botV) / 2f;
            p.Center += up * mid;
            p.Height = topV - botV + p.Spacing;
            for (int i = 0; i < left.Count; i++) p.LeftV.Add(Vector3.Dot(L(i) - p.Center, up));
            for (int i = 0; i < right.Count; i++) p.RightV.Add(Vector3.Dot(R(i) - p.Center, up));
            // the normal must face the seat behind the screen
            if (ck != null && Vector3.Dot(p.Normal, ck.forward) > 0f) p.Normal = -p.Normal;
            // keep it in the body's space so it follows the jet
            p.Center = anchor.InverseTransformPoint(p.Center);
            p.Right = anchor.InverseTransformDirection(p.Right);
            p.Up = anchor.InverseTransformDirection(p.Up);
            p.Normal = anchor.InverseTransformDirection(p.Normal);
            return p;
        }

        private void MakePortals(Panel p, MfdPage[] defaults)
        {
            bool split = p.Width / p.Height > 1.5f;
            if (split)
            {
                p.Portals.Add(new Portal { Panel = p, U0 = -p.Width / 2f, U1 = 0f, Column = -1 });
                p.Portals.Add(new Portal { Panel = p, U0 = 0f, U1 = p.Width / 2f, Column = 1 });
            }
            else p.Portals.Add(new Portal { Panel = p, U0 = -p.Width / 2f, U1 = p.Width / 2f, Column = -1, Single = true });

            for (int i = 0; i < p.Portals.Count; i++)
            {
                Portal x = p.Portals[i];
                float wm = x.U1 - x.U0;
                x.K = 256f / wm;
                x.Logical = new Vector2(256f, p.Height * x.K);
                int th = Mathf.Clamp(Mathf.RoundToInt(MfdDisplays.TexSize * x.Logical.y / x.Logical.x), 64, 1024);
                x.Tex = new RenderTexture(MfdDisplays.TexSize, th, 0, RenderTextureFormat.ARGB32) { name = "SP2Avionics panel page", hideFlags = HideFlags.HideAndDontSave };
                x.Tex.Create();
                x.Go = MakeCanvas(x);
                x.Page = i < defaults.Length ? defaults[i] : MfdPage.Game;
                x.Go.SetActive(false);
            }
        }

        private static GameObject MakeCanvas(Portal x)
        {
            Panel p = x.Panel;
            var go = new GameObject("SP2Avionics panel page", typeof(RectTransform));
            go.layer = p.Anchor.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(p.Anchor, false);
            Canvas canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            rt.sizeDelta = x.Logical;
            Vector3 n = p.Dir(p.Normal), up = p.Dir(p.Up), right = p.Dir(p.Right);
            rt.position = p.W(p.Center) + right * ((x.U0 + x.U1) / 2f) + n * 0.004f;
            rt.rotation = Quaternion.LookRotation(-n, up);
            Vector3 ls = p.Anchor.lossyScale;
            float m = 1f / x.K;
            rt.localScale = new Vector3(m / Mathf.Max(1e-4f, Mathf.Abs(ls.x)), m / Mathf.Max(1e-4f, Mathf.Abs(ls.y)), m / Mathf.Max(1e-4f, Mathf.Abs(ls.z)));

            var img = new GameObject("image", typeof(RectTransform), typeof(RawImage));
            img.layer = go.layer;
            var irt = (RectTransform)img.transform;
            irt.SetParent(rt, false);
            irt.anchorMin = Vector2.zero; irt.anchorMax = Vector2.one;
            irt.offsetMin = Vector2.zero; irt.offsetMax = Vector2.zero;
            RawImage raw = img.GetComponent<RawImage>();
            raw.texture = x.Tex;
            raw.raycastTarget = false;
            return go;
        }

        /// <summary>The craft's own labels on this part of the screen (hidden while our page shows there).</summary>
        private static void CollectLabels(Portal x, LabelScript[] labels)
        {
            Panel p = x.Panel;
            foreach (LabelScript ls in labels)
            {
                if (ls == null || ls.GetComponentInParent<CockpitButtonScript>() != null) continue;
                Vector3 l = ls.transform.position - p.W(p.Center);
                float u = Vector3.Dot(l, p.Dir(p.Right)), v = Vector3.Dot(l, p.Dir(p.Up)), n = Vector3.Dot(l, p.Dir(p.Normal));
                if (u < x.U0 - 0.005f || u > x.U1 + 0.005f || Mathf.Abs(v) > p.Height / 2f + 0.005f || Mathf.Abs(n) > 0.05f) continue;
                foreach (Renderer r in ls.GetComponentsInChildren<Renderer>(true)) x.Hidden.Add(r);
            }
        }

        public void Detach()
        {
            foreach (Panel p in _panels)
                foreach (Portal x in p.Portals)
                {
                    ShowLabels(x, true);
                    if (x.Go != null) UnityEngine.Object.Destroy(x.Go);
                    if (x.Tex != null) { x.Tex.Release(); UnityEngine.Object.Destroy(x.Tex); }
                }
            _panels.Clear();
            _captured.Clear();
        }

        // ------------------------------------------------------------------ showing and painting
        public void SetShown(bool shown, Camera cam)
        {
            _cam = cam;
            _shown = shown;
            foreach (Panel p in _panels)
            {
                if (p.Anchor == null) continue;
                foreach (Portal x in p.Portals)
                {
                    bool on = shown && x.Page != MfdPage.Game;
                    if (x.Go != null && x.Go.activeSelf != on) x.Go.SetActive(on);
                    ShowLabels(x, !on);
                }
            }
        }

        private static void ShowLabels(Portal x, bool show)
        {
            if (x.LabelsHidden == !show) return;
            x.LabelsHidden = !show;
            foreach (Renderer r in x.Hidden) if (r != null) r.enabled = show;
        }

        private bool Near(Portal x)
        {
            if (_cam == null || x.Panel.Anchor == null) return true;
            // only the screen in front of this seat (a two-seater has one per cockpit)
            Vector3 c = x.Panel.W(x.Panel.Center), eye = _cam.transform.position;
            return Vector3.Distance(eye, c) < 1.5f && Vector3.Dot(x.Panel.Dir(x.Panel.Normal), eye - c) > 0f;
        }

        /// <summary>Paint the pages on screens near the camera. Call from OnGUI during Repaint.</summary>
        public void Paint(Action<MfdPage, Vector2, bool> drawPage, float hz)
        {
            if (!_shown || _panels.Count == 0 || Time.unscaledTime < _nextPaint) return;
            _nextPaint = Time.unscaledTime + 1f / Mathf.Max(1f, hz);
            RenderTexture prev = RenderTexture.active;
            Matrix4x4 oldMatrix = GUI.matrix;
            try
            {
                foreach (Panel p in _panels)
                {
                    if (p.Anchor == null) continue;
                    foreach (Portal x in p.Portals)
                    {
                        if (x.Tex == null || x.Page == MfdPage.Game || !Near(x)) continue;
                        Layout(x);
                        RenderTexture.active = x.Tex;
                        GL.PushMatrix();
                        GL.LoadPixelMatrix(0, x.Tex.width, x.Tex.height, 0);
                        GL.Clear(true, true, x.Page == MfdPage.Game ? Color.clear : new Color(0.01f, 0.03f, 0.02f, 1f));
                        GUI.matrix = Matrix4x4.Scale(new Vector3(x.Tex.width / x.Logical.x, x.Tex.height / x.Logical.y, 1f));
                        try
                        {
                            if (x.Page != MfdPage.Game)
                            {
                                drawPage(x.Page, x.Logical, true);
                                DrawButtons(x);
                            }
                        }
                        finally { GUI.matrix = oldMatrix; GL.PopMatrix(); }
                    }
                }
            }
            finally
            {
                RenderTexture.active = prev;
                GUI.matrix = oldMatrix;
            }
        }

        private void DrawButtons(Portal x)
        {
            Color green = new Color(0.3f, 1f, 0.4f, 1f), dim = new Color(0.3f, 1f, 0.4f, 0.35f), bg = new Color(0f, 0.08f, 0.03f, 0.85f);
            bool flash = _pressedPortal == x && Time.unscaledTime - _pressedAt < 0.25f;
            foreach (Btn b in x.Buttons)
            {
                bool pressed = flash && b.Cmd == _pressedCmd;
                if (b.Touch)
                {
                    Draw.Rect(b.R, pressed ? new Color(0.3f, 1f, 0.4f, 0.6f) : b.Flag ? new Color(0.3f, 1f, 0.4f, 0.25f) : bg);
                    Box(b.R, b.Flag ? green : dim);
                }
                else if (b.Flag || pressed)
                {
                    Draw.Rect(b.R, pressed ? new Color(0.3f, 1f, 0.4f, 0.6f) : new Color(0.3f, 1f, 0.4f, 0.22f));
                    Box(b.R, green);
                }
                Draw.TextAligned(b.R, b.Label, b.Flag ? Color.white : green, 9, TextAnchor.MiddleCenter);
            }
        }

        private static void Box(Rect r, Color c)
        {
            Draw.Line(new Vector2(r.xMin, r.yMin), new Vector2(r.xMax, r.yMin), c, 1f);
            Draw.Line(new Vector2(r.xMax, r.yMin), new Vector2(r.xMax, r.yMax), c, 1f);
            Draw.Line(new Vector2(r.xMax, r.yMax), new Vector2(r.xMin, r.yMax), c, 1f);
            Draw.Line(new Vector2(r.xMin, r.yMax), new Vector2(r.xMin, r.yMin), c, 1f);
        }

        // ------------------------------------------------------------------ buttons
        /// <summary>Lay out this portal's buttons: page buttons beside the physical column, page actions as touch keys.</summary>
        private void Layout(Portal x)
        {
            x.Buttons.Clear();
            Panel p = x.Panel;
            List<float> col = x.Column < 0 ? p.LeftV : p.RightV;
            float bh = Mathf.Min(p.Spacing * x.K * 0.9f, Row);
            float colX = x.Column < 0 ? 0f : x.Logical.x - Side;

            // page select on the physical buttons: pages from the top, OFF (the craft's own display) at the bottom
            int n = col.Count;
            for (int i = 0; i < n; i++)
            {
                float y = (p.Height / 2f - col[i]) * x.K;
                Rect r = new Rect(colX, y - bh / 2f, Side, bh);
                if (i == n - 1) x.Buttons.Add(new Btn { R = r, Label = "OFF", Cmd = "page:GAME" });
                else if (i < PageList.Length) x.Buttons.Add(new Btn { R = r, Label = PageList[i].Label, Cmd = "page:" + PageList[i].Page, Flag = x.Page == PageList[i].Page });
            }

            List<(string Label, string Cmd, bool Flag)> acts = Actions(x.Page);
            if (x.Single)
            {
                // the other column carries the actions
                List<float> other = p.RightV;
                for (int i = 0; i < acts.Count && i < other.Count; i++)
                {
                    float y = (p.Height / 2f - other[i]) * x.K;
                    x.Buttons.Add(new Btn { R = new Rect(x.Logical.x - Side, y - bh / 2f, Side, bh), Label = acts[i].Label, Cmd = acts[i].Cmd, Flag = acts[i].Flag });
                }
                return;
            }
            // touch keys: a row along the bottom, then along the top
            float x0 = x.Column < 0 ? Side + 2f : 2f;
            float x1 = x.Column < 0 ? x.Logical.x - 2f : x.Logical.x - Side - 2f;
            const int perRow = 5;
            float w = (x1 - x0) / perRow;
            for (int i = 0; i < acts.Count && i < perRow * 2; i++)
            {
                int slot = i % perRow;
                float y = i < perRow ? x.Logical.y - Row + 2f : 2f;
                x.Buttons.Add(new Btn { R = new Rect(x0 + slot * w + 1f, y, w - 2f, Row - 4f), Label = acts[i].Label, Cmd = acts[i].Cmd, Flag = acts[i].Flag, Touch = true });
            }
        }

        private List<(string, string, bool)> Actions(MfdPage page)
        {
            var a = new List<(string, string, bool)>();
            string L(string what) => _label?.Invoke(what) ?? "";
            bool F(string what) => L("flag:" + what) == "1";
            switch (page)
            {
                case MfdPage.Radar:
                    a.Add(("RNG-", "rng:-1", false)); a.Add(("RNG+", "rng:1", false));
                    a.Add((L("mode"), "mode", false)); a.Add((L("lock"), "lock", false)); a.Add(("NEXT", "next", false));
                    break;
                case MfdPage.Map:
                    a.Add(("RNG-", "rng:-1", false)); a.Add(("RNG+", "rng:1", false));
                    break;
                case MfdPage.Hsd:
                    a.Add(("RNG-", "rng:-1", false)); a.Add(("RNG+", "rng:1", false));
                    a.Add(("STP-", "nav:prev", false)); a.Add(("STP+", "nav:next", false)); a.Add((L("dl"), "dl:toggle", F("dl")));
                    a.Add(("MARK", "nav:mark", false)); a.Add(("DEL", "nav:del", false));
                    break;
                case MfdPage.Sms:
                    for (int i = 1; i <= 7; i++)
                    {
                        string lbl = L("sms:" + i);
                        if (lbl != "") a.Add((lbl, "sms:" + i, F("sms:" + i)));
                    }
                    a.Add(("ECM", "ecm:toggle", F("ecm")));
                    break;
                case MfdPage.Extra:
                    for (int i = 1; i <= 3; i++) a.Add((L("ext:b" + i), "ext:b" + i, false));
                    break;
            }
            return a;
        }

        private void Run(Portal x, string cmd)
        {
            _pressedCmd = cmd;
            _pressedPortal = x;
            _pressedAt = Time.unscaledTime;
            _nextPaint = 0f;
            if (cmd.StartsWith("page:"))
            {
                string name = cmd.Substring(5);
                x.Page = name == "GAME" ? MfdPage.Game : (MfdPage)Enum.Parse(typeof(MfdPage), name);
                SetShown(_shown, _cam);
                return;
            }
            if (cmd.StartsWith("rng:"))
            {
                _rangeStep?.Invoke(x.Page, cmd.EndsWith("-1") ? -1 : 1);
                return;
            }
            _cmd?.Invoke(cmd);
        }

        // ------------------------------------------------------------------ clicks
        /// <summary>True when the click landed on one of our buttons (the game then ignores it).</summary>
        private bool HandleClick(CameraManagerScript cms, InputEvent e)
        {
            if (e.InputButton != InputButton.Primary) return false;
            if (e.InputState != InputState.Begin)
            {
                if (!_captured.Contains(e.InputButtonIndex)) return false;
                if (e.InputState == InputState.End) _captured.Remove(e.InputButtonIndex);
                return true;
            }
            if (!_shown || _panels.Count == 0) return false;
            Camera cam = cms.MainCamera;
            if (cam == null) return false;
            Ray ray = cam.ScreenPointToRay(e.Position);
            foreach (Panel p in _panels)
            {
                if (p.Anchor == null) continue;
                Vector3 c = p.W(p.Center), n = p.Dir(p.Normal), right = p.Dir(p.Right), up = p.Dir(p.Up);
                float den = Vector3.Dot(ray.direction, n);
                if (Mathf.Abs(den) < 1e-4f) continue;
                float t = Vector3.Dot(c - ray.origin, n) / den;
                if (t <= 0f || t > 3f) continue;
                Vector3 hit = ray.origin + ray.direction * t - c;
                float u = Vector3.Dot(hit, right), v = Vector3.Dot(hit, up);
                if (Mathf.Abs(v) > p.Height / 2f + 0.01f || Mathf.Abs(u) > p.Width / 2f + 0.03f) continue;
                foreach (Portal x in p.Portals)
                {
                    if (u < x.U0 - 0.03f || u > x.U1 + 0.03f) continue;
                    // OFF halves still answer their page buttons (to bring a page back)
                    if (x.Buttons.Count == 0) Layout(x);
                    Vector2 lp = new Vector2(Mathf.Clamp((u - x.U0) * x.K, 0.5f, x.Logical.x - 0.5f), (p.Height / 2f - v) * x.K);
                    foreach (Btn b in x.Buttons)
                    {
                        if (x.Page == MfdPage.Game && !b.Cmd.StartsWith("page:")) continue;
                        Rect hitR = b.Touch ? b.R : new Rect(b.R.x - 4f, b.R.y - 2f, b.R.width + 8f, b.R.height + 4f);
                        if (!hitR.Contains(lp)) continue;
                        Run(x, b.Cmd);
                        _captured.Add(e.InputButtonIndex);
                        return true;
                    }
                }
            }
            return false;
        }

        [HarmonyPatch(typeof(CameraManagerScript), nameof(CameraManagerScript.HandleInput))]
        internal static class ClickPatch
        {
            private static bool Prefix(CameraManagerScript __instance, InputEvent e)
            {
                try { return _instance == null || e == null || !_instance.HandleClick(__instance, e); }
                catch { return true; }
            }
        }
    }
}
