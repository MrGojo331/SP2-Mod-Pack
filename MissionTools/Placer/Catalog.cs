using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Assets.Scripts;
using Assets.Scripts.Craft.CraftFiles;
using Assets.Scripts.Multiplayer.FlightObjects;
using UnityEngine;

namespace SP2Avionics.Placer
{
    /// <summary>What can be spawned: craft files from the game's craft database, and the game's own world objects
    /// (SAM launchers, flak, AA tanks, cars, ships...) found in its resource table.</summary>
    internal static class Catalog
    {
        public sealed class CraftEntry
        {
            public string Id, Name, Folder;
            public bool Stock;
            public string[] Tags;
            public DateTime Modified;
        }

        public sealed class GroundEntry
        {
            public string Path, Label, Category;
            public bool Armed;
            public bool? Valid; // null = not checked yet
            public bool Networked; // the game spawns it (ships); everything else is placed by GroundUnits. Known once Valid is.
            public float SpawnRange; // 0 = not checked yet (VehiclePlacer.RangeOf)
        }

        public static readonly List<CraftEntry> Crafts = new List<CraftEntry>();
        public static readonly List<string> Folders = new List<string>();
        public static readonly List<string> Tags = new List<string>();
        public static readonly List<GroundEntry> Ground = new List<GroundEntry>();

        public static readonly string[] GroundCategories = { "All", "Combat", "Military", "Cars", "Land", "Trains", "Air", "Sea", "Structures", "Unique" };

        // ------------------------------------------------------------------ crafts
        public static void RefreshCrafts()
        {
            Crafts.Clear();
            Folders.Clear();
            Tags.Clear();
            try
            {
                CraftDatabase db = global::Assets.Scripts.Game.Instance?.CraftDatabase;
                if (db == null || !db.IsInitialized) return;
                foreach (CraftFileInfo c in db.GetCrafts())
                {
                    if (c == null || !c.IsValid || c.IsHidden || db.IsAutosaveOrQuicksave(c)) continue;
                    string folder = string.IsNullOrEmpty(c.SubdirectoryPath) ? "" : c.SubdirectoryPath.Replace('\\', '/').Trim('/');
                    if (folder.StartsWith(CraftDatabase.RequiredCraftSubdirectory, StringComparison.OrdinalIgnoreCase)) continue;
                    var e = new CraftEntry
                    {
                        Id = c.Id,
                        Name = string.IsNullOrEmpty(c.Name) ? c.FileNameWithoutExtension : c.Name,
                        Folder = folder,
                        Stock = folder.StartsWith(CraftDatabase.StockCraftSubdirectory, StringComparison.OrdinalIgnoreCase),
                        Tags = c.Tags?.ToArray() ?? new string[0],
                        Modified = c.LastModified,
                    };
                    Crafts.Add(e);
                    if (folder.Length > 0 && !Folders.Contains(folder)) Folders.Add(folder);
                    foreach (string t in e.Tags) if (!string.IsNullOrEmpty(t) && !Tags.Contains(t)) Tags.Add(t);
                }
                Crafts.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                Folders.Sort(StringComparer.OrdinalIgnoreCase);
                Tags.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) { ModLog.Log?.LogWarning("Placer: craft list failed: " + ex.Message); }
        }

        // ------------------------------------------------------------------ ground objects
        public static void LoadGround()
        {
            if (Ground.Count > 0) return;
            var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // The Resources table in globalgamemanagers lists every prefab path the game can load by name.
                string file = Path.Combine(Application.dataPath, "globalgamemanagers");
                byte[] bytes = File.ReadAllBytes(file);
                var chars = new char[bytes.Length];
                for (int i = 0; i < bytes.Length; i++) chars[i] = (char)bytes[i];
                string text = new string(chars);
                foreach (Match m in Regex.Matches(text, @"flight/worldobjects/[a-z0-9_/ .\-]+"))
                    paths.Add(m.Value.TrimEnd(' ', '.'));
            }
            catch (Exception ex) { ModLog.Log?.LogWarning("Placer: could not read the resource table: " + ex.Message); }

            foreach (string p in paths)
            {
                if (Skip(p)) continue;
                Ground.Add(new GroundEntry { Path = p, Label = Label(p), Category = CategoryOf(p), Armed = IsArmed(p) });
            }
            Ground.Add(new GroundEntry { Path = GroundUnits.Convoy, Label = "Convoy (2 APCs, 3 trucks)", Category = "Military", Armed = true });
            Ground.Sort((a, b) =>
            {
                int c = Array.IndexOf(GroundCategories, a.Category).CompareTo(Array.IndexOf(GroundCategories, b.Category));
                return c != 0 ? c : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            });
            ModLog.Log?.LogInfo($"Placer: {Ground.Count} ground objects: " + string.Join(", ", Ground.Select(g => g.Label)));
        }

        /// <summary>Loads the prefab once to make sure it is something that can be spawned.</summary>
        public static bool Validate(GroundEntry g)
        {
            if (g.Valid.HasValue) return g.Valid.Value;
            try
            {
                GameObject go = Resources.Load<GameObject>(g.Path);
                // locomotives are made for the game's spawner too, but only run on a track: placed as a parked one instead
                g.Networked = go != null && go.GetComponent<NetworkFlightObject>() != null && !g.Path.Contains("/trains/");
                g.Valid = g.Networked || GroundUnits.Exists(g.Path);
            }
            catch (Exception ex) { g.Valid = false; ModLog.Log?.LogWarning($"Placer: {g.Path}: {ex.Message}"); }
            return g.Valid.Value;
        }

        private static bool Skip(string p)
        {
            // the flak cannon is a leftover test cube; the game's convoys drive a route of their own, far from where you click
            string[] bad = { "/flakcannon", "/convoy/convoys/", "/effects/", "/mechs/", "/tracks/", "/providers/", "trainmanager", "_lod", "destroyed", "fractured", "papilight", "racebanner" };
            if (bad.Any(b => p.Contains(b))) return true;
            string last = p.Substring(p.LastIndexOf('/') + 1);
            return Regex.IsMatch(last, @"_(ao|nm|sg|l|r)$");
        }

        private static string CategoryOf(string p)
        {
            if (p.Contains("/combat/") || p.EndsWith("/antiaircrafttank")) return "Combat";
            if (p.Contains("/convoy/")) return "Military";
            if (p.Contains("/land/cars/") || p.Contains("/lowpoly/")) return "Cars";
            if (p.Contains("/trains/")) return "Trains";
            if (p.Contains("/vehicles/land/")) return "Land";
            if (p.Contains("/vehicles/air/")) return "Air";
            if (p.Contains("/vehicles/sea/")) return "Sea";
            if (p.Contains("/structures/")) return "Structures";
            return "Unique";
        }

        private static bool IsArmed(string p) =>
            p.Contains("/combat/") || p.EndsWith("/antiaircrafttank") || p.EndsWith("/apcconvoy");

        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "missilelauncher", "SAM Launcher" }, { "missiledefensebase", "SAM Site" }, { "flakcannon", "Flak Cannon" },
            { "laserturret", "Laser Turret" }, { "antiaircrafttank", "AA Tank" }, { "apcconvoy", "APC" },
            { "convoytruck", "Convoy Truck" }, { "carrierlarge", "Aircraft Carrier" }, { "carrierlarge 1", "Aircraft Carrier 2" },
            { "carrierlargelegacy", "Aircraft Carrier (Legacy)" }, { "destroyerww2", "Destroyer (WW2)" },
            { "destroyerzumwalt", "Destroyer (Zumwalt)" }, { "nuclearsub", "Nuclear Submarine" }, { "usstiny", "USS Tiny" },
            { "truck-mine", "Mining Truck" }, { "juanciervo", "Juan Ciervo" }, { "carrierjet", "Carrier Jet" },
            { "carrierjetparked", "Carrier Jet (Parked)" }, { "cropplane", "Crop Duster" }, { "vplane", "V-Plane" },
            { "heli", "Helicopter" }, { "golfcart_covered", "Golf Cart (Covered)" }, { "golfcart_open", "Golf Cart" },
            { "car-truck-cargo", "Cargo Truck" }, { "brownpearl", "Brown Pearl" }, { "pyramidhollow", "Hollow Pyramid" },
            { "pyramidmonument", "Pyramid" }, { "egyptiancity", "Egyptian City" }, { "runwaynorth", "Runway (North)" },
            { "runwaytarpley", "Runway (Tarpley)" }, { "bridgenew", "Bridge" }, { "bridgepylon", "Bridge Pylon" },
            { "bridgesection", "Bridge Section" }, { "bridgecitysection", "City Bridge Section" }, { "bridgesimplesection", "Simple Bridge Section" },
            { "freightcar1", "Freight Car 1" }, { "freightcar2", "Freight Car 2" }, { "locomotive1", "Locomotive 1" }, { "locomotive2", "Locomotive 2" },
        };

        private static string Label(string p)
        {
            string last = p.Substring(p.LastIndexOf('/') + 1);
            if (Names.TryGetValue(last, out string n)) return n;
            last = last.Replace("sm_veh_", "").Replace("_01", "").Replace("car_", "");
            return Title(last.Replace('_', ' ').Replace('-', ' '));
        }

        private static string Title(string s)
        {
            var parts = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++) parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i].Substring(1);
            return string.Join(" ", parts);
        }
    }
}
