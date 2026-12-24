using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Mfd;
using HarmonyLib;
using Jundroo.Juicy.Widgets;
using UnityEngine;
using UnityEngine.UI;

namespace SP2Avionics
{
    internal enum MfdPage { Radar, Map, Rwr, Sms, Hsd, Extra, Game }

    /// <summary>
    /// Called from the MFD's Lua program (registered as the global "sp2av").
    /// Public so MoonSharp can see its methods.
    /// </summary>
    public sealed class MfdLuaBridge
    {
        private readonly Action<string> _show;
        private readonly Action<string, int> _range;
        private readonly Action<string> _radarCmd;
        private readonly Func<string, string> _radarLabel;

        internal MfdLuaBridge(Action<string> show, Action<string, int> range, Action<string> radarCmd, Func<string, string> radarLabel)
        {
            _show = show;
            _range = range;
            _radarCmd = radarCmd;
            _radarLabel = radarLabel;
        }

        /// <summary>Radar control: "mode" (RWS/TWS), "lock" (STT / unlock), "next" (next contact).</summary>
        public void RadarCmd(string cmd) => _radarCmd?.Invoke(cmd ?? "");

        /// <summary>Current label for a radar button ("mode" or "lock").</summary>
        public string RadarLabel(string what) => _radarLabel?.Invoke(what ?? "") ?? "";

        /// <summary>Generic command ("sms:3" selects weapon 3 on the stores page).</summary>
        public void Cmd(string cmd) => _radarCmd?.Invoke(cmd ?? "");

        /// <summary>Generic label ("sms:3" = label of weapon button 3, "" if none).</summary>
        public string Label(string what) => _radarLabel?.Invoke(what ?? "") ?? "";

        /// <summary>True if the button should be flagged (e.g. "sms:3" is the selected weapon).</summary>
        public bool Flag(string what) => (_radarLabel?.Invoke("flag:" + (what ?? "")) ?? "") == "1";

        /// <summary>Show a mod page ("RADAR", "MAP", "RWR"), or "" to hand the screen back to the game.</summary>
        public void Show(string page) => _show?.Invoke(page ?? "");

        /// <summary>Step the range of the given page up (+1) or down (-1).</summary>
        public void Range(string page, int dir) => _range?.Invoke(page ?? "", dir);
    }

    /// <summary>
    /// Puts the mod's radar / map / RWR pages on the aircraft's own cockpit MFD screens.
    ///
    /// Each MFD gets a RawImage fed by a RenderTexture that we paint with the same IMGUI code the
    /// floating panels use. The image sits just below the game's bezel-button labels, and a small
    /// Lua addition to the game's MFD program adds RDR / MAP / RWR to its MENU page (next to TGP,
    /// FLT, ACT, WPN), so the pages are picked with the MFD's own buttons.
    ///
    /// If the Lua hook can't be installed, it falls back to cycling pages on any bezel press.
    /// </summary>
    internal sealed class MfdDisplays
    {
        public const int TexSize = 512;
        /// <summary>Fallback logical page size when the canvas size is unknown.</summary>
        public const float DefaultLogical = 256f;
        /// <summary>Space kept clear at the top and bottom of a page for the bezel-button labels (canvas units).</summary>
        public const float ButtonRow = 26f;
        /// <summary>Space kept clear at the left and right for the side bezel-button labels (canvas units).</summary>
        public const float SideColumn = 40f;

        // Added to the game's DefaultProgram (Craft/Mfd/DefaultProgram) after it loads.
        // Uses its own globals: buttons, setButton, clearButtons, updateButtons, pageId, onPageSelected, mfd.
        private const string LuaHook = @"
sp2av_pageButtons = { {2, 'RDR', 'RADAR'}, {3, 'MAP', 'MAP'}, {4, 'RWR', 'RWR'}, {5, 'SMS', 'SMS'}, {16, 'HSD', 'HSD'} }
if sp2av.Flag('ext') then table.insert(sp2av_pageButtons, {13, sp2av.Label('ext:short'), 'EXT'}) end
sp2av_smsButtons = { 16, 15, 14, 13, 6, 7, 8 }

local function sp2av_addPageButtons(current)
    for _, p in ipairs(sp2av_pageButtons) do
        local name = p[3]
        setButton(p[1], p[2], function() sp2av_open(name) end)
        if buttons[p[1]].buttonWidget then buttons[p[1]].buttonWidget.Flagged = (current == name) end
    end
end

function sp2av_open(name)
    clearButtons()
    pageId = 'sp2av'
    sp2av.Show(name)
    setButton(1, 'MENU', function() sp2av.Show(''); mfd.SelectPage('page-menu') end)
    sp2av_addPageButtons(name)
    if name == 'RADAR' or name == 'MAP' or name == 'HSD' then
        setButton(11, 'RNG-', function() sp2av.Range(name, -1) end)
        setButton(10, 'RNG+', function() sp2av.Range(name, 1) end)
    end
    if name == 'RADAR' then
        setButton(12, sp2av.RadarLabel('mode'), function() sp2av.RadarCmd('mode') end)
        setButton(9, sp2av.RadarLabel('lock'), function() sp2av.RadarCmd('lock') end)
        setButton(8, 'NEXT', function() sp2av.RadarCmd('next') end)
    end
    if name == 'HSD' then
        setButton(6, 'STP+', function() sp2av.Cmd('nav:next') end)
        setButton(7, 'STP-', function() sp2av.Cmd('nav:prev') end)
        setButton(8, 'MARK', function() sp2av.Cmd('nav:mark') end)
        setButton(9, 'DEL', function() sp2av.Cmd('nav:del') end)
        setButton(12, sp2av.Label('dl'), function() sp2av.Cmd('dl:toggle') end)
        if buttons[12].buttonWidget then buttons[12].buttonWidget.Flagged = sp2av.Flag('dl') end
    end
    if name == 'EXT' then
        setButton(12, sp2av.Label('ext:b1'), function() sp2av.Cmd('ext:b1') end)
        setButton(11, sp2av.Label('ext:b2'), function() sp2av.Cmd('ext:b2') end)
        setButton(10, sp2av.Label('ext:b3'), function() sp2av.Cmd('ext:b3') end)
    end
    if name == 'SMS' then
        setButton(12, 'ECM', function() sp2av.Cmd('ecm:toggle') end)
        if buttons[12].buttonWidget then buttons[12].buttonWidget.Flagged = sp2av.Flag('ecm') end
        for i, b in ipairs(sp2av_smsButtons) do
            local key = 'sms:' .. i
            local lbl = sp2av.Label(key)
            if lbl ~= '' then
                setButton(b, lbl, function() sp2av.Cmd(key) end)
                if buttons[b].buttonWidget then buttons[b].buttonWidget.Flagged = sp2av.Flag(key) end
            end
        end
    end
    updateButtons()
end

local sp2av_gameOnPageSelected = onPageSelected
function onPageSelected(id)
    sp2av.Show('')
    sp2av_gameOnPageSelected(id)
    if id == 'page-menu' then
        sp2av_addPageButtons('')
        updateButtons()
    end
end
";

        private sealed class MfdScreen
        {
            public MfdScript Mfd;
            public object Lua;          // Assets.Scripts.Lua.LuaScript of this MFD's program
            public bool LuaHooked;
            public RenderTexture Tex;
            public Vector2 Logical;     // drawing size in canvas units
            public RawImage Image;
            public MfdPage Page = MfdPage.Game;
            public float GamePressStart = -1f;
            public RectTransform Area;  // the rect our page fills (to follow its real size)
        }

        /// <summary>Lua programs that already have our page code, so re-attaching never installs it twice.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> HookedLua =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, object>();
        private AircraftScript _ac;

        private static MfdDisplays _instance;
        private readonly List<MfdScreen> _screens = new List<MfdScreen>();
        private readonly Action<MfdPage, int> _rangeStep;
        private readonly Action<string> _radarCmd;
        private readonly Func<string, string> _radarLabel;
        private float _nextPaint;
        private bool _shown;

        /// <param name="rangeStep">Called when an MFD's RNG+/RNG- button is pressed on the radar or map page.</param>
        public MfdDisplays(Action<MfdPage, int> rangeStep, Action<string> radarCmd, Func<string, string> radarLabel)
        {
            _instance = this;
            _rangeStep = rangeStep;
            _radarCmd = radarCmd;
            _radarLabel = radarLabel;
        }

        /// <summary>Rebuild the bezel labels of every screen showing this page (e.g. after the radar mode changed).</summary>
        public void Refresh(MfdPage page)
        {
            PruneDead();
            foreach (MfdScreen s in _screens)
                if (s.Page == page && s.LuaHooked) Open(s, page);
        }

        public int Count => _screens.Count(x => x.Mfd != null);

        /// <summary>Is this page on one of the live screens right now?</summary>
        public bool Showing(MfdPage page) => _screens.Any(x => x.Mfd != null && x.Image != null && x.Page == page);

        public void Attach(AircraftScript ac, MfdPage[] defaults)
        {
            Detach();
            _ac = ac;
            if (ac == null) return;
            MfdScript[] mfds = LiveMfds(ac);
            if (mfds.Length == 0) return;
            Transform root = ac.MainCockpit != null ? ac.MainCockpit.transform : ac.transform;
            // left to right as seen from the seat
            foreach (MfdScript m in mfds.OrderBy(m => root.InverseTransformPoint(m.transform.position).x))
            {
                Canvas canvas = m.GetComponentInChildren<Canvas>(true);
                if (canvas == null) continue;
                MfdScreen s = new MfdScreen { Mfd = m };

                // Put our image just below the game's bezel-button labels, so they stay visible on top of our pages.
                Transform parent = canvas.transform;
                int sibling = -1;
                Widget buttons = canvas.GetComponentsInChildren<Widget>(true).FirstOrDefault(w => w.Id == "buttons");
                if (buttons != null && buttons.transform.parent != null)
                {
                    parent = buttons.transform.parent;
                    sibling = buttons.transform.GetSiblingIndex();
                }

                s.Area = parent as RectTransform ?? (RectTransform)canvas.transform;
                Rect pr = s.Area.rect;
                s.Logical = pr.width > 1f && pr.height > 1f ? pr.size : new Vector2(DefaultLogical, DefaultLogical);
                MakeTexture(s);
                int tw = s.Tex.width, th = s.Tex.height;

                var go = new GameObject("SP2Avionics MFD page", typeof(RectTransform), typeof(RawImage));
                go.layer = canvas.gameObject.layer;
                var rt = (RectTransform)go.transform;
                rt.SetParent(s.Area, false);
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                if (sibling >= 0) rt.SetSiblingIndex(sibling); else rt.SetAsLastSibling();
                s.Image = go.GetComponent<RawImage>();
                s.Image.texture = s.Tex;
                s.Image.raycastTarget = false;
                go.SetActive(false);
                _screens.Add(s);

                s.LuaHooked = InstallLuaHook(s);
                AvionicsPlugin.Log?.LogInfo($"MFD {_screens.Count}: page area {s.Logical.x:0} x {s.Logical.y:0}, texture {tw} x {th}, " +
                                            (s.LuaHooked ? "added RDR/MAP/RWR/SMS/HSD to its MENU page" : "Lua hook failed, bezel buttons cycle pages") +
                                            (buttons == null ? " (button layer not found, page drawn on top)" : ""));

                int i = _screens.Count - 1;
                MfdPage start = i < defaults.Length ? defaults[i] : MfdPage.Game;
                if (start != MfdPage.Game) Open(s, start);
                else if (s.LuaHooked) RefreshGamePage(s);
            }
            _shown = false;
        }

        private static MfdScript[] LiveMfds(AircraftScript ac) =>
            ac == null ? new MfdScript[0] : ac.GetComponentsInChildren<MfdScript>(true).Where(m => m != null && m.GetComponentInChildren<Canvas>(true) != null).ToArray();

        private static object LuaOf(MfdScript m)
        {
            object program = Traverse.Create(m).Field("_program").GetValue();
            return program != null ? Traverse.Create(program).Field("_luaScript").GetValue() : null;
        }

        private static void MakeTexture(MfdScreen s)
        {
            if (s.Tex != null) { s.Tex.Release(); UnityEngine.Object.Destroy(s.Tex); }
            float scale = TexSize / Mathf.Max(s.Logical.x, s.Logical.y);
            int tw = Mathf.Max(64, Mathf.RoundToInt(s.Logical.x * scale));
            int th = Mathf.Max(64, Mathf.RoundToInt(s.Logical.y * scale));
            s.Tex = new RenderTexture(tw, th, 0, RenderTextureFormat.ARGB32) { name = "SP2Avionics MFD", hideFlags = HideFlags.HideAndDontSave };
            s.Tex.Create();
            if (s.Image != null) s.Image.texture = s.Tex;
        }

        /// <summary>True when the jet's MFDs no longer match what is attached: screens that loaded late, or programs
        /// that were not ready the first time (so the page buttons are missing).</summary>
        public bool NeedsReattach(AircraftScript ac)
        {
            if (ac == null || ac != _ac) return false;
            try
            {
                if (LiveMfds(ac).Length != _screens.Count(x => x.Mfd != null)) return true;
                return _screens.Any(x => x.Mfd != null && !x.LuaHooked && LuaOf(x.Mfd) != null);
            }
            catch { return false; }
        }

        private bool InstallLuaHook(MfdScreen s)
        {
            try
            {
                object lua = LuaOf(s.Mfd);
                if (lua == null) return false;
                var bridge = new MfdLuaBridge(page => OnLuaShow(s, page), (page, dir) => OnLuaRange(page, dir), _radarCmd, _radarLabel);
                Traverse lt = Traverse.Create(lua);
                // the page code calls the global 'sp2av' at run time, so re-registering points it at this screen
                lt.Method("RegisterObject", new[] { typeof(string), typeof(object) }).GetValue("sp2av", bridge);
                if (!HookedLua.TryGetValue(lua, out _))
                {
                    lt.Method("RunScript", new[] { typeof(string) }).GetValue(LuaHook);
                    HookedLua.Add(lua, bridge);
                }
                s.Lua = lua;
                return true;
            }
            catch (Exception ex)
            {
                AvionicsPlugin.Log?.LogWarning("MFD Lua hook: " + (ex.InnerException ?? ex).Message);
                return false;
            }
        }

        /// <summary>Switch a screen to a mod page, through the MFD's Lua program when hooked (so its button labels update).</summary>
        private void Open(MfdScreen s, MfdPage page)
        {
            if (s.LuaHooked && s.Lua != null)
            {
                try
                {
                    Traverse.Create(s.Lua).Method("Call", new[] { typeof(string), typeof(object[]) })
                        .GetValue("sp2av_open", new object[] { PageName(page) });
                    return;
                }
                catch (Exception ex) { AvionicsPlugin.Log?.LogWarning("MFD open: " + (ex.InnerException ?? ex).Message); }
            }
            SetPage(s, page);
        }

        /// <summary>Re-select the MFD's current game page so its buttons are rebuilt with our hook (adds RDR/MAP/RWR to MENU).</summary>
        private static void RefreshGamePage(MfdScreen s)
        {
            try
            {
                object program = Traverse.Create(s.Mfd).Field("_program").GetValue();
                object page = program != null ? Traverse.Create(program).Property("SelectedPage").GetValue() : null;
                string id = page != null ? Traverse.Create(page).Property("Id").GetValue() as string : null;
                if (id != null) Traverse.Create(program).Method("SelectPage", new[] { typeof(string) }).GetValue(id);
            }
            catch (Exception ex) { AvionicsPlugin.Log?.LogWarning("MFD refresh: " + (ex.InnerException ?? ex).Message); }
        }

        private void OnLuaShow(MfdScreen s, string page)
        {
            switch (page.ToUpperInvariant())
            {
                case "RADAR": SetPage(s, MfdPage.Radar); break;
                case "MAP": SetPage(s, MfdPage.Map); break;
                case "RWR": SetPage(s, MfdPage.Rwr); break;
                case "SMS": SetPage(s, MfdPage.Sms); break;
                case "HSD": SetPage(s, MfdPage.Hsd); break;
                case "EXT": SetPage(s, MfdPage.Extra); break;
                default: SetPage(s, MfdPage.Game); break;
            }
        }

        private void OnLuaRange(string page, int dir)
        {
            string up = page.ToUpperInvariant();
            MfdPage p = up == "MAP" ? MfdPage.Map : up == "HSD" ? MfdPage.Hsd : MfdPage.Radar;
            _rangeStep?.Invoke(p, dir);
            _nextPaint = 0f;
        }

        private static string PageName(MfdPage p) => p == MfdPage.Radar ? "RADAR" : p == MfdPage.Map ? "MAP" : p == MfdPage.Rwr ? "RWR" : p == MfdPage.Sms ? "SMS" : p == MfdPage.Hsd ? "HSD" : p == MfdPage.Extra ? "EXT" : "";

        /// <summary>Forget screens whose MFD part was destroyed (combat damage, part broken off).</summary>
        private void PruneDead()
        {
            for (int i = _screens.Count - 1; i >= 0; i--)
            {
                MfdScreen s = _screens[i];
                if (s.Mfd != null && s.Image != null) continue;
                if (s.Image != null) UnityEngine.Object.Destroy(s.Image.gameObject);
                if (s.Tex != null) { s.Tex.Release(); UnityEngine.Object.Destroy(s.Tex); }
                _screens.RemoveAt(i);
            }
        }

        /// <summary>Follow the page area's real size (it can be unknown while the cockpit is still loading).</summary>
        private static void FollowSize(MfdScreen s)
        {
            if (s.Area == null) return;
            Rect r = s.Area.rect;
            if (r.width < 1f || r.height < 1f || (r.size - s.Logical).sqrMagnitude < 1f) return;
            float oldAspect = s.Logical.x / s.Logical.y;
            s.Logical = r.size;
            if (Mathf.Abs(r.width / r.height - oldAspect) > 0.05f) MakeTexture(s);
        }

        public void Detach()
        {
            foreach (MfdScreen s in _screens)
            {
                if (s.Image != null) UnityEngine.Object.Destroy(s.Image.gameObject);
                if (s.Tex != null) { s.Tex.Release(); UnityEngine.Object.Destroy(s.Tex); }
            }
            _screens.Clear();
        }

        /// <summary>Show the mod pages (cockpit view) or hide them so the game's own pages show (outside views).</summary>
        public void SetShown(bool shown)
        {
            if (_shown == shown) return;
            _shown = shown;
            foreach (MfdScreen s in _screens) UpdateImage(s);
        }

        private void UpdateImage(MfdScreen s)
        {
            if (s.Image == null) return;
            bool on = _shown && s.Page != MfdPage.Game;
            if (s.Image.gameObject.activeSelf != on) s.Image.gameObject.SetActive(on);
        }

        /// <summary>Paint each visible mod page. Call from OnGUI during Repaint. drawPage(page, size, buttonLabelsShown).</summary>
        public void Paint(Action<MfdPage, Vector2, bool> drawPage, float hz)
        {
            if (!_shown || _screens.Count == 0 || Time.unscaledTime < _nextPaint) return;
            PruneDead();
            _nextPaint = Time.unscaledTime + 1f / Mathf.Max(1f, hz);
            RenderTexture prev = RenderTexture.active;
            Matrix4x4 oldMatrix = GUI.matrix;
            try
            {
                foreach (MfdScreen s in _screens)
                {
                    if (s.Page == MfdPage.Game) continue;
                    FollowSize(s);
                    if (s.Tex == null) continue;
                    RenderTexture.active = s.Tex;
                    GL.PushMatrix();
                    GL.LoadPixelMatrix(0, s.Tex.width, s.Tex.height, 0);
                    GL.Clear(true, true, new Color(0.01f, 0.03f, 0.02f, 1f));
                    GUI.matrix = Matrix4x4.Scale(new Vector3(s.Tex.width / s.Logical.x, s.Tex.height / s.Logical.y, 1f));
                    try { drawPage(s.Page, s.Logical, s.LuaHooked); }
                    finally { GUI.matrix = oldMatrix; GL.PopMatrix(); }
                }
            }
            finally
            {
                RenderTexture.active = prev;
                GUI.matrix = oldMatrix;
            }
        }

        // Fallback when the Lua hook isn't installed: any bezel press cycles RADAR -> MAP -> RWR -> GAME.
        private bool HandleButton(MfdScript mfd, bool pressed)
        {
            MfdScreen s = _screens.FirstOrDefault(x => x.Mfd == mfd);
            if (s == null || s.LuaHooked || !_shown) return true; // the game (and our Lua hook) handles it
            if (s.Page == MfdPage.Game)
            {
                if (pressed) s.GamePressStart = Time.unscaledTime;
                else if (s.GamePressStart >= 0f && Time.unscaledTime - s.GamePressStart > 0.8f)
                {
                    s.GamePressStart = -1f;
                    SetPage(s, MfdPage.Radar);
                }
                return true;
            }
            if (pressed) SetPage(s, s.Page == MfdPage.Radar ? MfdPage.Map : s.Page == MfdPage.Map ? MfdPage.Rwr : s.Page == MfdPage.Rwr ? MfdPage.Sms : s.Page == MfdPage.Sms ? MfdPage.Hsd : MfdPage.Game);
            return false;
        }

        private void SetPage(MfdScreen s, MfdPage page)
        {
            s.Page = page;
            UpdateImage(s);
            _nextPaint = 0f;
        }

        public static MfdPage[] ParsePages(string csv)
        {
            var list = new List<MfdPage>();
            foreach (string part in (csv ?? "").Split(','))
            {
                string p = part.Trim().ToUpperInvariant();
                if (p == "RADAR") list.Add(MfdPage.Radar);
                else if (p == "MAP") list.Add(MfdPage.Map);
                else if (p == "RWR") list.Add(MfdPage.Rwr);
                else if (p == "SMS") list.Add(MfdPage.Sms);
                else if (p == "HSD") list.Add(MfdPage.Hsd);
                else if (Shared.ExtraPage != null && (p == "EXT" || p == (Shared.ExtraPage.Id ?? "").ToUpperInvariant() || p == (Shared.ExtraPage.Short ?? "").ToUpperInvariant())) list.Add(MfdPage.Extra);
                else if (p == "GAME") list.Add(MfdPage.Game);
            }
            return list.ToArray();
        }

        [HarmonyPatch(typeof(MfdScript), nameof(MfdScript.OnButtonPressed))]
        internal static class ButtonPatch
        {
            private static bool Prefix(MfdScript __instance, bool pressed)
            {
                try { return _instance == null || _instance.HandleButton(__instance, pressed); }
                catch { return true; }
            }
        }
    }
}
