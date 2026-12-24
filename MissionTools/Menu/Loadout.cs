using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using HarmonyLib;
using UnityEngine;

namespace SP2Avionics.Menu
{
    /// <summary>
    /// Loadout manager: pick what hangs on each pylon / detacher, then the jet respawns in place with it
    /// (the game's own "change craft" path, sandbox only). Stores are copied from any craft in the Crafts folder,
    /// placed in the pylon's own frame so they fit any pylon of the same type. Craft files are never changed;
    /// presets are kept per craft in BepInEx/config/SP2Avionics/loadouts.
    /// </summary>
    internal sealed class Loadout
    {
        public bool Enabled = true;
        public bool MirrorPairs = true;
        /// <summary>The craft file was read and the stations found (Load).</summary>
        public bool IsOpen { get; private set; }
        /// <summary>Called just before APPLY respawns the jet (the mod menu closes itself).</summary>
        public Action BeforeRespawn;

        // ---------------------------------------------------------------- data
        private sealed class Store
        {
            public string Name, PylonType, Source, Key;
            public List<XElement> Parts = new List<XElement>();          // positions in the pylon's frame
            public List<XElement> Conns = new List<XElement>();          // between store parts (original ids)
            public List<(string storeId, string storeAp, string pylonAp, bool pylonIsA)> Mounts = new List<(string, string, string, bool)>();
            public List<List<string>> Bodies = new List<List<string>>();
        }

        private sealed class Station
        {
            public string PylonId, PylonType, Label, Pair;
            public Vector3 Pos;
            public string Current;     // store name now fitted ("Empty")
            public Store Choice;       // null = unchanged
            public bool ChoiceEmpty;
        }

        private List<Store> _catalog;
        private readonly List<Station> _stations = new List<Station>();
        private XElement _craft;
        private string _craftId, _craftName;
        private int _sel = -1;
        private Vector2 _scrollL, _scrollR;
        private string _msg;
        // ---------------------------------------------------------------- load
        /// <summary>Reads the jet's craft file and finds its stations (call when the Loadout page is shown).</summary>
        public void Load()
        {
            if (!Enabled) return;
            _msg = null;
            try
            {
                FlightSceneScript fs = FlightSceneScript.Instance;
                _craftId = fs?.LocalPlayer?.NetworkPlayer?.CraftId;
                if (string.IsNullOrEmpty(_craftId)) { ModLog.ShowToast("Loadout: no craft", 2f); return; }
                _craft = Assets.Scripts.Game.Instance.CraftDatabase.LoadCraftXml(_craftId, false);
                if (_craft == null) { ModLog.ShowToast("Loadout: could not read the craft file", 3f); return; }
                _craftName = (string)_craft.Attribute("name") ?? _craftId;
                if (_catalog == null) BuildCatalog();
                FindStations();
            }
            catch (Exception ex) { ModLog.LogOnce("loadout open", ex); ModLog.ShowToast("Loadout: " + ex.Message, 3f); return; }
            IsOpen = true;
            _sel = _stations.Count > 0 ? 0 : -1;
        }

        /// <summary>Forget the loaded craft (the jet changed): the page loads it again next time.</summary>
        public void Close() { IsOpen = false; _loadFailed = false; }
        private bool _loadFailed;

        // ---------------------------------------------------------------- craft graph helpers
        private static string Id(XElement p) => (string)p.Attribute("id");
        private static bool IsMount(string type) => type != null && (type.StartsWith("Pylon-", StringComparison.Ordinal) || type.StartsWith("Detacher-", StringComparison.Ordinal));

        private static Vector3 V3(string s)
        {
            if (string.IsNullOrEmpty(s)) return Vector3.zero;
            string[] a = s.Split(',');
            float f(int i) => i < a.Length && float.TryParse(a[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
            return new Vector3(f(0), f(1), f(2));
        }
        private static string S3(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}", v.x, v.y, v.z);

        private static string RootPart(XElement craft, IEnumerable<XElement> parts)
        {
            foreach (XElement p in parts)
                foreach (XElement st in p.Elements())
                    if (string.Equals((string)st.Attribute("primaryCockpit"), "True", StringComparison.OrdinalIgnoreCase)) return Id(p);
            return parts.Select(Id).FirstOrDefault();
        }

        /// <summary>The parts hanging off a mount: on the far side of it from the cockpit.</summary>
        private static List<string> StoreOf(string mount, Dictionary<string, List<string>> adj, string root)
        {
            var reach = new HashSet<string> { root };
            var st = new Stack<string>(); st.Push(root);
            while (st.Count > 0)
            {
                string u = st.Pop();
                if (!adj.TryGetValue(u, out List<string> ns)) continue;
                foreach (string v in ns) if (v != mount && reach.Add(v)) st.Push(v);
            }
            var store = new List<string>();
            if (!adj.TryGetValue(mount, out List<string> first)) return store;
            var seen = new HashSet<string> { mount };
            foreach (string s0 in first)
            {
                if (reach.Contains(s0) || !seen.Add(s0)) continue;
                st.Push(s0); store.Add(s0);
                while (st.Count > 0)
                {
                    string u = st.Pop();
                    foreach (string v in adj[u]) if (v != mount && seen.Add(v)) { st.Push(v); store.Add(v); }
                }
            }
            return store;
        }

        private static Dictionary<string, List<string>> Adjacency(XElement craft)
        {
            var adj = new Dictionary<string, List<string>>();
            foreach (XElement c in craft.Element("Assembly")?.Element("Connections")?.Elements("Connection") ?? Enumerable.Empty<XElement>())
            {
                string a = (string)c.Attribute("partA"), b = (string)c.Attribute("partB");
                if (a == null || b == null) continue;
                if (!adj.TryGetValue(a, out var la)) adj[a] = la = new List<string>();
                if (!adj.TryGetValue(b, out var lb)) adj[b] = lb = new List<string>();
                la.Add(b); lb.Add(a);
            }
            return adj;
        }

        private static string StoreName(IEnumerable<XElement> parts)
        {
            var names = new List<string>();
            foreach (XElement p in parts)
            {
                string t = (string)p.Attribute("partType") ?? "";
                bool main = t == "Missile-Procedural" || t.StartsWith("Missile-", StringComparison.Ordinal) && !t.Contains("Greeble") && !t.Contains("Fins")
                            || t.StartsWith("Bomb", StringComparison.Ordinal) || t.StartsWith("Rocket", StringComparison.Ordinal) || t.StartsWith("FuelTank", StringComparison.Ordinal)
                            || t.StartsWith("Gun", StringComparison.Ordinal) || t.Contains("Pod");
                if (!main) continue;
                string n = (string)p.Attribute("name");
                if (string.IsNullOrWhiteSpace(n)) n = t.Replace("-1", "").Replace("-", " ");
                names.Add(n.Trim());
            }
            if (names.Count == 0) return null;
            return string.Join(" + ", names.GroupBy(n => n).Select(g => g.Count() > 1 ? $"{g.Count()}x {g.Key}" : g.Key));
        }

        // ---------------------------------------------------------------- catalogue
        private void BuildCatalog()
        {
            _catalog = new List<Store>();
            var keys = new HashSet<string>();
            string dir = Path.Combine(Application.persistentDataPath, "Crafts");
            var files = new List<string>();
            if (Directory.Exists(dir))
            {
                files.AddRange(Directory.GetFiles(dir, "*.xml", SearchOption.TopDirectoryOnly));
                string stock = Path.Combine(dir, "Stock Craft");
                if (Directory.Exists(stock)) files.AddRange(Directory.GetFiles(stock, "*.xml"));
            }
            int crafts = 0;
            foreach (string f in files)
            {
                string fn = Path.GetFileNameWithoutExtension(f);
                if (fn.StartsWith("__", StringComparison.Ordinal)) continue;
                try
                {
                    XElement craft = XElement.Load(f);
                    int before = _catalog.Count;
                    Harvest(craft, fn, keys);
                    if (_catalog.Count > before) crafts++;
                }
                catch (Exception ex) { ModLog.Log?.LogWarning($"Loadout: skipped '{fn}': {ex.Message}"); }
            }
            _catalog.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            ModLog.Log?.LogInfo($"Loadout: {_catalog.Count} different stores found in {crafts} craft(s).");
        }

        private void Harvest(XElement craft, string source, HashSet<string> keys)
        {
            XElement partsEl = craft.Element("Assembly")?.Element("Parts");
            if (partsEl == null) return;
            var parts = partsEl.Elements("Part").ToList();
            var byId = parts.ToDictionary(Id, p => p);
            var adj = Adjacency(craft);
            string root = RootPart(craft, parts);
            var conns = craft.Element("Assembly").Element("Connections")?.Elements("Connection").ToList() ?? new List<XElement>();
            var bodies = craft.Element("Assembly").Element("Bodies")?.Elements("Body").Select(b => ((string)b.Attribute("partIds") ?? "").Split(',').ToList()).ToList() ?? new List<List<string>>();
            foreach (XElement pylon in parts)
            {
                string type = (string)pylon.Attribute("partType");
                if (!IsMount(type)) continue;
                List<string> ids = StoreOf(Id(pylon), adj, root);
                if (ids.Count == 0 || ids.Count > 60) continue;
                if (ids.Any(i => byId.TryGetValue(i, out XElement p) && p.Elements().Any(e => (string)e.Attribute("primaryCockpit") != null))) continue;
                List<XElement> sp = ids.Where(byId.ContainsKey).Select(i => byId[i]).ToList();
                string name = StoreName(sp);
                if (name == null) continue;
                string key = $"{name}|{type}|{sp.Count}";
                if (!keys.Add(key)) continue;
                Store s = MakeStore(pylon, sp, conns, bodies, name, type, source);
                s.Key = $"{name}|{type}";
                _catalog.Add(s);
            }
        }

        private static Store MakeStore(XElement pylon, List<XElement> sp, List<XElement> conns, List<List<string>> bodies, string name, string type, string source)
        {
            var s = new Store { Name = name, PylonType = type, Source = source };
            Vector3 p0 = V3((string)pylon.Attribute("position"));
            Quaternion inv = Quaternion.Inverse(Quaternion.Euler(V3((string)pylon.Attribute("rotation"))));
            var set = new HashSet<string>(sp.Select(Id));
            foreach (XElement p in sp)
            {
                var c = new XElement(p);
                Vector3 lp = inv * (V3((string)p.Attribute("position")) - p0);
                Quaternion lq = inv * Quaternion.Euler(V3((string)p.Attribute("rotation")));
                c.SetAttributeValue("position", S3(lp));
                c.SetAttributeValue("rotation", S3(lq.eulerAngles));
                c.SetAttributeValue("symmetryId", null);
                s.Parts.Add(c);
            }
            string pid = Id(pylon);
            foreach (XElement c in conns)
            {
                string a = (string)c.Attribute("partA"), b = (string)c.Attribute("partB");
                bool ia = set.Contains(a), ib = set.Contains(b);
                if (ia && ib) s.Conns.Add(new XElement(c));
                else if (ia && b == pid) s.Mounts.Add((a, (string)c.Attribute("attachPointsA"), (string)c.Attribute("attachPointsB"), false));
                else if (ib && a == pid) s.Mounts.Add((b, (string)c.Attribute("attachPointsB"), (string)c.Attribute("attachPointsA"), true));
            }
            foreach (List<string> b in bodies)
            {
                var inStore = b.Where(set.Contains).ToList();
                if (inStore.Count > 0) s.Bodies.Add(inStore);
            }
            var bodied = new HashSet<string>(s.Bodies.SelectMany(x => x));
            foreach (string id in set) if (!bodied.Contains(id)) s.Bodies.Add(new List<string> { id });
            return s;
        }

        // ---------------------------------------------------------------- stations on this jet
        private void FindStations()
        {
            _stations.Clear();
            var parts = _craft.Element("Assembly").Element("Parts").Elements("Part").ToList();
            var byId = parts.ToDictionary(Id, p => p);
            var adj = Adjacency(_craft);
            string root = RootPart(_craft, parts);
            foreach (XElement p in parts)
            {
                string type = (string)p.Attribute("partType");
                if (!IsMount(type)) continue;
                List<string> ids = StoreOf(Id(p), adj, root);
                if (ids.Count > 60) continue; // not a hardpoint (something structural)
                string cur = ids.Count == 0 ? "Empty" : StoreName(ids.Where(byId.ContainsKey).Select(i => byId[i])) ?? $"{ids.Count} parts";
                _stations.Add(new Station { PylonId = Id(p), PylonType = type, Pos = V3((string)p.Attribute("position")), Current = cur });
            }
            // left/right pairs, numbered left to right like real stations
            _stations.Sort((a, b) => a.Pos.x.CompareTo(b.Pos.x));
            for (int i = 0; i < _stations.Count; i++)
            {
                Station s = _stations[i];
                s.Label = $"STA {i + 1}";
                if (s.Pair != null) continue;
                foreach (Station o in _stations)
                    if (o != s && o.Pair == null && o.PylonType == s.PylonType && Mathf.Abs(o.Pos.x + s.Pos.x) < 0.08f && Mathf.Abs(o.Pos.x) > 0.05f
                        && Mathf.Abs(o.Pos.y - s.Pos.y) < 0.08f && Mathf.Abs(o.Pos.z - s.Pos.z) < 0.08f)
                    { s.Pair = o.PylonId; o.Pair = s.PylonId; break; }
            }
        }

        // ---------------------------------------------------------------- apply
        private void Apply()
        {
            if (!Assets.Scripts.Game.Instance.CurrentLevel.IsSandbox) { _msg = "Loadout changes work in sandbox levels only."; return; }
            var changes = _stations.Where(s => s.Choice != null || s.ChoiceEmpty).ToList();
            if (changes.Count == 0) { _msg = "Nothing changed."; return; }
            XElement craft = new XElement(_craft);
            XElement asm = craft.Element("Assembly");
            XElement partsEl = asm.Element("Parts"), connsEl = asm.Element("Connections"), bodiesEl = asm.Element("Bodies");
            var adj = Adjacency(craft);
            var parts = partsEl.Elements("Part").ToList();
            string root = RootPart(craft, parts);
            var byId = parts.ToDictionary(Id, p => p);
            int nextId = parts.Select(p => int.TryParse(Id(p), out int v) ? v : 0).DefaultIfEmpty(0).Max() + 1;
            int added = 0, removed = 0;
            foreach (Station st in changes)
            {
                // take off what is there
                var old = new HashSet<string>(StoreOf(st.PylonId, adj, root));
                foreach (string id in old) if (byId.TryGetValue(id, out XElement p)) { p.Remove(); removed++; }
                foreach (XElement c in connsEl.Elements("Connection").ToList())
                    if (old.Contains((string)c.Attribute("partA")) || old.Contains((string)c.Attribute("partB"))) c.Remove();
                foreach (XElement b in bodiesEl.Elements("Body").ToList())
                {
                    var ids = ((string)b.Attribute("partIds") ?? "").Split(',').Where(x => x.Length > 0 && !old.Contains(x)).ToList();
                    if (ids.Count == 0) b.Remove(); else b.SetAttributeValue("partIds", string.Join(",", ids));
                }
                if (st.ChoiceEmpty || st.Choice == null) continue;
                // hang the new store
                XElement pylon = byId[st.PylonId];
                Vector3 p1 = V3((string)pylon.Attribute("position"));
                Quaternion q1 = Quaternion.Euler(V3((string)pylon.Attribute("rotation")));
                var map = new Dictionary<string, string>();
                foreach (XElement tp in st.Choice.Parts) map[Id(tp)] = (nextId++).ToString(CultureInfo.InvariantCulture);
                foreach (XElement tp in st.Choice.Parts)
                {
                    var np = new XElement(tp);
                    np.SetAttributeValue("id", map[Id(tp)]);
                    np.SetAttributeValue("position", S3(p1 + q1 * V3((string)tp.Attribute("position"))));
                    np.SetAttributeValue("rotation", S3((q1 * Quaternion.Euler(V3((string)tp.Attribute("rotation")))).eulerAngles));
                    // modifiers that point at other parts of the same store (e.g. targeting) follow the new ids
                    foreach (XElement d in np.Descendants())
                        foreach (string an in new[] { "partIds", "partId" })
                        {
                            XAttribute a = d.Attribute(an);
                            if (a == null || a.Value.Length == 0) continue;
                            string[] ids = a.Value.Split(',');
                            if (ids.All(map.ContainsKey)) a.Value = string.Join(",", ids.Select(x => map[x]));
                        }
                    partsEl.Add(np); added++;
                }
                foreach (XElement tc in st.Choice.Conns)
                {
                    var nc = new XElement(tc);
                    nc.SetAttributeValue("partA", map[(string)tc.Attribute("partA")]);
                    nc.SetAttributeValue("partB", map[(string)tc.Attribute("partB")]);
                    connsEl.Add(nc);
                }
                foreach (var m in st.Choice.Mounts)
                {
                    connsEl.Add(m.pylonIsA
                        ? new XElement("Connection", new XAttribute("partA", st.PylonId), new XAttribute("partB", map[m.storeId]), new XAttribute("attachPointsA", m.pylonAp), new XAttribute("attachPointsB", m.storeAp))
                        : new XElement("Connection", new XAttribute("partA", map[m.storeId]), new XAttribute("partB", st.PylonId), new XAttribute("attachPointsA", m.storeAp), new XAttribute("attachPointsB", m.pylonAp)));
                }
                foreach (List<string> b in st.Choice.Bodies)
                    bodiesEl.Add(new XElement("Body", new XAttribute("partIds", string.Join(",", b.Select(x => map[x]))),
                        new XAttribute("position", "0,0,0"), new XAttribute("rotation", "0,0,0"), new XAttribute("velocity", "0,0,0"), new XAttribute("angularVelocity", "0,0,0")));
            }
            ModLog.Log?.LogInfo($"Loadout: {changes.Count} station(s) changed, {removed} part(s) off, {added} on; respawning in place.");
            try
            {
                string dir = Path.Combine(Application.persistentDataPath, "Crafts");
                string ed = Path.Combine(dir, "__editor__.xml");
                if (File.Exists(ed)) File.Copy(ed, Path.Combine(dir, "__editor__.loadout-backup.xml"), true);
            }
            catch (Exception ex) { ModLog.Log?.LogWarning("Loadout: could not back up __editor__.xml: " + ex.Message); }
            var restart = AccessTools.Method(typeof(Assets.Scripts.Flight.UI.Panels.ChangeCraftScript), "RestartHereWithCraft");
            if (restart == null) { _msg = "The game's respawn function was not found."; return; }
            BeforeRespawn?.Invoke();
            Close();
            restart.Invoke(null, new object[] { craft });
        }

        // ---------------------------------------------------------------- presets
        private string PresetPath => Path.Combine(BepInEx.Paths.ConfigPath, "SP2Avionics", "loadouts", string.Concat((_craftName ?? "craft").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".txt");

        private void SavePreset()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PresetPath));
            var lines = _stations.Select(s => $"{s.PylonId}={(s.ChoiceEmpty ? "Empty" : s.Choice != null ? s.Choice.Key : "-")}");
            File.WriteAllLines(PresetPath, lines);
            _msg = "Preset saved.";
        }

        private void LoadPreset()
        {
            if (!File.Exists(PresetPath)) { _msg = "No preset saved for this jet yet."; return; }
            foreach (string line in File.ReadAllLines(PresetPath))
            {
                int eq = line.IndexOf('='); if (eq < 0) continue;
                Station s = _stations.FirstOrDefault(x => x.PylonId == line.Substring(0, eq));
                if (s == null) continue;
                string v = line.Substring(eq + 1);
                if (v == "Empty") { s.ChoiceEmpty = true; s.Choice = null; }
                else if (v != "-") { Store st = _catalog.FirstOrDefault(c => c.Key == v && c.PylonType == s.PylonType); if (st != null) { s.Choice = st; s.ChoiceEmpty = false; } }
            }
            _msg = "Preset loaded: press APPLY.";
        }

        // ---------------------------------------------------------------- GUI (a page of the mod menu)
        public void DrawPage(float width, float height)
        {
            if (!Enabled) { GUILayout.Label("The loadout page is turned off ([Loadout] Enabled).", GameUi.Small); return; }
            if (!IsOpen && !_loadFailed) { Load(); _loadFailed = !IsOpen; }
            if (!IsOpen) { GUILayout.Label(_msg ?? "Could not read your jet's craft file.", GameUi.Small); return; }
            GUILayout.Label("LOADOUT  \u2022  " + _craftName, GameUi.Section);
            if (_stations.Count == 0)
            {
                GUILayout.Label("This jet has no pylons or detachers to load.", GameUi.Label);
                return;
            }
            float listH = Mathf.Max(120f, (height - 170f) / 2f);
            GUILayout.Label("STATIONS  (changed ones are marked *)", GameUi.Small);
            _scrollL = GUILayout.BeginScrollView(_scrollL, GUILayout.Height(listH));
            for (int i = 0; i < _stations.Count; i++)
            {
                Station s = _stations[i];
                string now = s.ChoiceEmpty ? "Empty" : s.Choice != null ? s.Choice.Name : s.Current;
                string mark = s.ChoiceEmpty || s.Choice != null ? " *" : "";
                string side = s.Pos.x < -0.05f ? "L" : s.Pos.x > 0.05f ? "R" : "C";
                if (GUILayout.Button($"{s.Label} ({side})   {now}{mark}", i == _sel ? GameUi.ListItemOn : GameUi.ListItem)) _sel = i;
            }
            GUILayout.EndScrollView();

            Station cur = _sel >= 0 && _sel < _stations.Count ? _stations[_sel] : null;
            GUILayout.Label(cur != null ? $"STORES FOR {cur.Label}" + (cur.Pair != null && MirrorPairs ? "  (and its pair)" : "") : "", GameUi.Small);
            _scrollR = GUILayout.BeginScrollView(_scrollR, GUILayout.Height(listH));
            if (cur != null)
            {
                if (GUILayout.Button("Empty", cur.ChoiceEmpty ? GameUi.ListItemOn : GameUi.ListItem)) Choose(cur, null);
                foreach (Store st in _catalog)
                {
                    if (st.PylonType != cur.PylonType) continue;
                    if (GUILayout.Button($"{st.Name}   ({st.Source})", cur.Choice == st ? GameUi.ListItemOn : GameUi.ListItem)) Choose(cur, st);
                }
                if (!_catalog.Any(st => st.PylonType == cur.PylonType))
                    GUILayout.Label("No craft in your Crafts folder carries stores on this pylon type.", GameUi.Small);
            }
            GUILayout.EndScrollView();

            if (GUILayout.Button("APPLY  (respawn here)", GUILayout.Height(34f))) { try { Apply(); } catch (Exception ex) { _msg = "Failed: " + ex.Message; ModLog.LogOnce("loadout apply", ex); } }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset")) foreach (Station s in _stations) { s.Choice = null; s.ChoiceEmpty = false; }
            if (GUILayout.Button("Save preset")) { try { SavePreset(); } catch (Exception ex) { _msg = ex.Message; } }
            if (GUILayout.Button("Load preset")) { try { LoadPreset(); } catch (Exception ex) { _msg = ex.Message; } }
            if (GUILayout.Button("Rescan")) { _catalog = null; BuildCatalog(); }
            GUILayout.EndHorizontal();
            GUILayout.Label(_msg ?? "Pick a station, then a store. APPLY respawns your jet here at the same speed. Your craft files are never changed.", GameUi.Small);
        }

        private void Choose(Station s, Store st)
        {
            void set(Station x) { x.Choice = st; x.ChoiceEmpty = st == null; }
            set(s);
            if (MirrorPairs && s.Pair != null)
            {
                Station o = _stations.FirstOrDefault(x => x.PylonId == s.Pair);
                if (o != null) set(o);
            }
        }
    }
}
