using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SP2ModPackSetup
{
    /// <summary>Finds the game, reads what is installed, and installs / removes components.</summary>
    internal static class Setup
    {
        public const string GameExe = "SimplePlanes 2.exe";
        public const string BoomTankerCraft = "__sp2avBoomTanker__.xml";

        // ------------------------------------------------------------------ finding the game
        /// <summary>Looks through every Steam library for the game folder.</summary>
        public static string FindGame()
        {
            var roots = new List<string>();
            foreach (string key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam" })
            {
                try
                {
                    string p = (Registry.GetValue(key, "SteamPath", null) ?? Registry.GetValue(key, "InstallPath", null)) as string;
                    if (!string.IsNullOrEmpty(p)) roots.Add(p.Replace('/', '\\'));
                }
                catch { }
            }
            roots.Add(@"C:\Program Files (x86)\Steam");
            var libraries = new List<string>();
            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                libraries.Add(root);
                try
                {
                    string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                    if (!File.Exists(vdf)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                catch { }
            }
            foreach (string lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string dir = Path.Combine(lib, "steamapps", "common", "SimplePlanes 2");
                if (IsGameFolder(dir)) return dir;
            }
            return null;
        }

        public static bool IsGameFolder(string dir) => !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, GameExe));

        public static bool GameRunning()
        {
            try { return Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameExe)).Length > 0; } catch { return false; }
        }

        // ------------------------------------------------------------------ what is installed
        public static string PluginsDir(string game) => Path.Combine(game, "BepInEx", "plugins");

        public static bool BepInExInstalled(string game) =>
            File.Exists(Path.Combine(game, "winhttp.dll")) && File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll"));

        public static string BepInExVersion(string game)
        {
            try { return FileVersionInfo.GetVersionInfo(Path.Combine(game, "BepInEx", "core", "BepInEx.dll")).FileVersion; } catch { return null; }
        }

        public static bool Installed(string game, Component c)
        {
            if (c.IsLoader) return BepInExInstalled(game);
            return File.Exists(Path.Combine(PluginsDir(game), c.Folder, c.Dll));
        }

        public static string InstalledVersion(string game, Component c)
        {
            try
            {
                string f = c.IsLoader ? Path.Combine(game, "BepInEx", "core", "BepInEx.dll") : Path.Combine(PluginsDir(game), c.Folder, c.Dll);
                if (!File.Exists(f)) return null;
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(f);
                return (v.ProductVersion ?? v.FileVersion)?.Split('+')[0]; // without the "+commit" part: it is too long for the window
            }
            catch { return null; }
        }

        /// <summary>The old single-DLL SP2 Avionics, which had every feature inside: replaced by the separate mods.</summary>
        public static bool OldAllInOne(string game)
        {
            try
            {
                string f = Path.Combine(PluginsDir(game), "SP2Avionics", "SP2Avionics.dll");
                if (!File.Exists(f)) return false;
                byte[] b = File.ReadAllBytes(f);
                return Contains(b, Encoding.ASCII.GetBytes("VehiclePlacer"));
            }
            catch { return false; }
        }

        private static bool Contains(byte[] hay, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= hay.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return true;
            }
            return false;
        }

        /// <summary>Other folders in BepInEx\plugins (mods that aren't part of this pack).</summary>
        public static List<string> OtherPlugins(string game)
        {
            var ours = new HashSet<string>(Component.All.Where(c => !c.IsLoader).SelectMany(c => new[] { c.Folder }.Concat(c.Replaces)), StringComparer.OrdinalIgnoreCase);
            try
            {
                string dir = PluginsDir(game);
                if (!Directory.Exists(dir)) return new List<string>();
                return Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).Where(n => !ours.Contains(n)).ToList();
            }
            catch { return new List<string>(); }
        }

        // ------------------------------------------------------------------ writing
        /// <summary>Throws UnauthorizedAccessException if the game folder can't be written without admin rights.</summary>
        public static void CheckWritable(string game)
        {
            string probe = Path.Combine(game, ".sp2modpack_write_test");
            File.WriteAllText(probe, "test");
            File.Delete(probe);
        }

        public static void Install(string game, Component c, Action<string> log)
        {
            using (Stream s = typeof(Setup).Assembly.GetManifestResourceStream("payload." + c.Id + ".zip"))
            {
                if (s == null) throw new InvalidOperationException($"{c.Name} is missing from this installer.");
                foreach (string old in c.Replaces)
                {
                    string od = Path.Combine(PluginsDir(game), old);
                    if (Directory.Exists(od)) { Directory.Delete(od, true); log($"Removed {old} (now part of {c.Name})."); }
                }
                using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
                {
                    string root = Path.GetFullPath(game).TrimEnd('\\') + "\\";
                    int n = 0;
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string target = Path.GetFullPath(Path.Combine(game, e.FullName.Replace('/', '\\')));
                        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // never outside the game folder
                        if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(target); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        // keep an existing doorstop_config.ini: it may hold the user's own BepInEx settings
                        if (c.IsLoader && File.Exists(target) && Path.GetFileName(target).Equals("doorstop_config.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        e.ExtractToFile(target, true);
                        n++;
                    }
                    if (c.IsLoader) Directory.CreateDirectory(PluginsDir(game));
                    log($"Installed {c.Name} ({n} file(s)).");
                }
            }
        }

        public static void Remove(string game, Component c, Action<string> log)
        {
            if (c.IsLoader) { RemoveBepInEx(game, log); return; }
            string dir = Path.Combine(PluginsDir(game), c.Folder);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            if (c.Id == "refuel")
            {
                try
                {
                    string craft = Path.Combine(CraftsFolder(), BoomTankerCraft);
                    if (File.Exists(craft)) File.Delete(craft);
                }
                catch { }
            }
            log($"Removed {c.Name}.");
        }

        /// <summary>Takes BepInEx out, but only if no other mods are left in its plugins folder. Configs are kept.</summary>
        private static void RemoveBepInEx(string game, Action<string> log)
        {
            List<string> others = OtherPlugins(game);
            if (others.Count > 0)
            {
                log($"Kept BepInEx: other mods still use it ({string.Join(", ", others)}).");
                return;
            }
            foreach (string f in new[] { "winhttp.dll", "doorstop_config.ini", ".doorstop_version" })
            {
                string p = Path.Combine(game, f);
                if (File.Exists(p)) File.Delete(p);
            }
            foreach (string sub in new[] { "core", "licenses" })
            {
                string d = Path.Combine(game, "BepInEx", sub);
                if (Directory.Exists(d)) Directory.Delete(d, true);
            }
            log("Removed BepInEx (BepInEx\\config and the log were kept).");
        }

        /// <summary>The game's own Crafts folder (%USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes 2\Crafts).</summary>
        public static string CraftsFolder()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, "AppData", "LocalLow", "Jundroo", "SimplePlanes 2", "Crafts");
        }
    }
}
