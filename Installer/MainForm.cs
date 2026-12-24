using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace SP2ModPackSetup
{
    internal sealed class MainForm : Form
    {
        private readonly TextBox _dir = new TextBox();
        private readonly Label _status = new Label();
        private readonly TextBox _details = new TextBox();
        private readonly TextBox _log = new TextBox();
        private readonly Button _apply = new Button();
        private readonly Button _uninstall = new Button();
        private readonly Dictionary<Component, CheckBox> _boxes = new Dictionary<Component, CheckBox>();
        private readonly Dictionary<Component, Label> _state = new Dictionary<Component, Label>();
        private bool _loading;

        private static readonly Color Accent = Color.FromArgb(40, 120, 60);
        private static readonly Color ExperimentalColor = Color.FromArgb(180, 100, 0);

        public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        public MainForm(string startDir)
        {
            Text = $"SP2 Mod Pack Setup {Version}";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(760, 640);
            Size = new Size(820, 720);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); // wide text never pushes the buttons out of the window
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // header
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // folder
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // status
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // components
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); // details
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); // log
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // buttons
            Controls.Add(root);

            // header
            var header = new Label
            {
                Text = "SP2 Mod Pack for SimplePlanes 2\r\nTick what you want installed. Untick an installed mod to remove it. Experimental mods start unticked.",
                AutoSize = true, Margin = new Padding(0, 0, 0, 8),
            };
            header.Font = new Font(Font.FontFamily, 9.5f);
            root.Controls.Add(header);

            // game folder
            var folder = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, AutoSize = true, Margin = new Padding(0) };
            folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            folder.Controls.Add(new Label { Text = "Game folder:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 0) }, 0, 0);
            _dir.Dock = DockStyle.Fill;
            _dir.TextChanged += (s, e) => Reload();
            folder.Controls.Add(_dir, 1, 0);
            var browse = new Button { Text = "Browse...", AutoSize = true };
            browse.Click += (s, e) => Browse();
            folder.Controls.Add(browse, 2, 0);
            root.Controls.Add(folder);

            _status.AutoSize = true;
            _status.Margin = new Padding(0, 6, 0, 6);
            root.Controls.Add(_status);

            // components
            var list = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
            list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            list.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            int row = 0;
            bool experimentalHeader = false;
            foreach (Component c in Component.All)
            {
                if (c.Experimental && !experimentalHeader)
                {
                    experimentalHeader = true;
                    list.Controls.Add(new Label { Text = "Experimental (unfinished - off unless you tick it)", AutoSize = true, ForeColor = ExperimentalColor, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 10, 0, 2) }, 0, row++);
                }
                var box = new CheckBox
                {
                    Text = c.Name + "  -  " + c.Summary,
                    AutoSize = true,
                    Margin = new Padding(0, 2, 0, 2),
                    ForeColor = c.Experimental ? ExperimentalColor : SystemColors.ControlText,
                    Tag = c,
                };
                if (c.IsCore || c.IsLoader) box.Font = new Font(Font, FontStyle.Italic);
                box.CheckedChanged += (s, e) => Changed(c);
                box.Enter += (s, e) => ShowDetails(c);
                box.MouseEnter += (s, e) => ShowDetails(c);
                _boxes[c] = box;
                list.Controls.Add(box, 0, row);
                var st = new Label { AutoSize = true, Anchor = AnchorStyles.Right, ForeColor = Color.DimGray, Margin = new Padding(8, 4, 0, 0) };
                _state[c] = st;
                list.Controls.Add(st, 1, row);
                row++;
            }
            root.Controls.Add(list);

            _details.Multiline = true;
            _details.ReadOnly = true;
            _details.ScrollBars = ScrollBars.Vertical;
            _details.Dock = DockStyle.Fill;
            _details.BackColor = SystemColors.Info;
            _details.Text = "Point at a mod to read what it does.";
            root.Controls.Add(_details);

            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Dock = DockStyle.Fill;
            _log.Font = new Font("Consolas", 8.5f);
            _log.Margin = new Padding(0, 6, 0, 6);
            root.Controls.Add(_log);

            // buttons
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0) };
            var close = new Button { Text = "Close", AutoSize = true, MinimumSize = new Size(90, 30) };
            close.Click += (s, e) => Close();
            _apply.Text = "Install";
            _apply.AutoSize = true;
            _apply.MinimumSize = new Size(140, 30);
            _apply.BackColor = Accent;
            _apply.ForeColor = Color.White;
            _apply.FlatStyle = FlatStyle.Flat;
            _apply.Click += (s, e) => Apply();
            _uninstall.Text = "Uninstall everything";
            _uninstall.AutoSize = true;
            _uninstall.MinimumSize = new Size(140, 30);
            _uninstall.Click += (s, e) => UninstallAll();
            var readme = new LinkLabel { Text = "Open the mods' read-me files", AutoSize = true, Margin = new Padding(0, 9, 12, 0) };
            readme.LinkClicked += (s, e) => OpenReadmes();
            buttons.Controls.Add(close);
            buttons.Controls.Add(_apply);
            buttons.Controls.Add(_uninstall);
            buttons.Controls.Add(readme);
            root.Controls.Add(buttons);
            AcceptButton = _apply;

            _dir.Text = Setup.IsGameFolder(startDir) ? startDir : (Setup.FindGame() ?? "");
            Log(Setup.IsGameFolder(_dir.Text) ? "Found SimplePlanes 2: " + _dir.Text : "Couldn't find SimplePlanes 2 in your Steam libraries: use Browse to pick its folder.");
        }

        private string Game => _dir.Text.Trim().Trim('"');

        private void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick the SimplePlanes 2 folder (the one with SimplePlanes 2.exe in it)", ShowNewFolderButton = false })
            {
                if (Directory.Exists(Game)) d.SelectedPath = Game;
                if (d.ShowDialog(this) == DialogResult.OK) _dir.Text = d.SelectedPath;
            }
        }

        private void Log(string line)
        {
            _log.AppendText(line + Environment.NewLine);
        }

        private void ShowDetails(Component c)
        {
            _details.Text = c.Name + (c.Experimental ? "  (experimental)" : "") + Environment.NewLine + Environment.NewLine + c.Details;
        }

        // ------------------------------------------------------------------ state
        /// <summary>Reads the game folder: ticks what is installed, plus the defaults for what isn't.</summary>
        private void Reload()
        {
            _loading = true;
            try
            {
                string game = Game;
                bool ok = Setup.IsGameFolder(game);
                foreach (CheckBox b in _boxes.Values) b.Enabled = ok;
                _apply.Enabled = _uninstall.Enabled = ok;
                if (!ok)
                {
                    _status.Text = "That folder doesn't contain SimplePlanes 2.exe.";
                    _status.ForeColor = Color.Firebrick;
                    foreach (Label l in _state.Values) l.Text = "";
                    return;
                }
                bool oldAllInOne = Setup.OldAllInOne(game);
                bool anyOurs = Component.All.Any(c => !c.IsLoader && Setup.Installed(game, c));
                foreach (Component c in Component.All)
                {
                    bool inst = Setup.Installed(game, c);
                    string ver = Setup.InstalledVersion(game, c);
                    bool allInOneHere = oldAllInOne && c.Id == "avionics";
                    _state[c].Text = allInOneHere ? "old all-in-one version installed" : inst ? "installed" + (ver != null ? " " + ver : "") : "not installed";
                    if (c.IsLoader) _boxes[c].Checked = !inst;
                    else if (oldAllInOne) _boxes[c].Checked = !c.Experimental || inst;          // upgrade: the old DLL had everything in it
                    else if (anyOurs) _boxes[c].Checked = inst;                                 // modify: show what's there now
                    else _boxes[c].Checked = !c.Experimental;                                   // first install: defaults
                }
                Component loader = Component.All.First(c => c.IsLoader);
                if (!Setup.BepInExInstalled(game)) { _boxes[loader].Checked = true; _boxes[loader].Enabled = false; }
                string bep = Setup.BepInExVersion(game);
                _status.ForeColor = SystemColors.ControlText;
                _status.Text = (Setup.BepInExInstalled(game) ? $"BepInEx {bep} is installed." : "BepInEx is not installed yet: it will be installed with the mods.")
                               + (oldAllInOne ? "  The old all-in-one SP2 Avionics will be replaced by the separate mods." : "");
            }
            finally { _loading = false; }
            Changed(null);
        }

        /// <summary>Keeps the core library ticked whenever any mod is ticked, and labels the button.</summary>
        private void Changed(Component changed)
        {
            if (_loading) return;
            Component core = Component.All.First(c => c.IsCore);
            bool anyMod = Component.All.Any(c => !c.IsCore && !c.IsLoader && _boxes[c].Checked);
            _loading = true;
            if (anyMod) _boxes[core].Checked = true;
            _boxes[core].Enabled = !anyMod && Setup.IsGameFolder(Game);
            _loading = false;
            if (changed != null) ShowDetails(changed);
            bool anyInstalled = Setup.IsGameFolder(Game) && Component.All.Any(c => !c.IsLoader && Setup.Installed(Game, c));
            _apply.Text = anyInstalled ? "Apply changes" : "Install";
        }

        // ------------------------------------------------------------------ actions
        private bool ReadyToWrite()
        {
            string game = Game;
            if (!Setup.IsGameFolder(game)) return false;
            while (Setup.GameRunning())
            {
                if (MessageBox.Show(this, "SimplePlanes 2 is running. Close the game first, then press Retry.", Text,
                        MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) != DialogResult.Retry) return false;
            }
            try { Setup.CheckWritable(game); return true; }
            catch (UnauthorizedAccessException)
            {
                if (MessageBox.Show(this, "Windows won't let this installer write to the game folder.\r\n\r\nRestart the installer as administrator?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--dir \"" + game + "\"") { Verb = "runas", UseShellExecute = true });
                        Close();
                    }
                    catch { }
                }
                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Can't write to the game folder: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private void Apply()
        {
            if (!ReadyToWrite()) return;
            string game = Game;
            int done = 0, failed = 0;
            UseWaitCursor = true;
            try
            {
                // BepInEx first, then the core library, then the mods; removals after, core last
                foreach (Component c in Component.All)
                {
                    if (!_boxes[c].Checked) continue;
                    try { Setup.Install(game, c, Log); done++; }
                    catch (Exception ex) { failed++; Log($"FAILED to install {c.Name}: {ex.Message}"); }
                }
                foreach (Component c in Component.All.AsEnumerable().Reverse())
                {
                    if (_boxes[c].Checked || c.IsLoader || !Setup.Installed(game, c)) continue;
                    try { Setup.Remove(game, c, Log); done++; }
                    catch (Exception ex) { failed++; Log($"FAILED to remove {c.Name}: {ex.Message}"); }
                }
            }
            finally { UseWaitCursor = false; }
            Log(failed == 0 ? $"Done. Start SimplePlanes 2 to use the mods. Settings are in {Path.Combine(game, "BepInEx", "config")}." : $"Finished with {failed} problem(s): see above.");
            Reload();
            if (failed == 0 && done > 0)
                MessageBox.Show(this, "All done. Start SimplePlanes 2 to use the mods.\r\n\r\nKeys and settings for each mod are in BepInEx\\config (sp2.*.cfg).", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void UninstallAll()
        {
            if (!Setup.IsGameFolder(Game)) return;
            DialogResult r = MessageBox.Show(this,
                "Remove every SP2 mod from the game?\r\n\r\nYes = remove the mods and BepInEx too (BepInEx is kept if other mods still use it)\r\nNo = remove the mods, keep BepInEx\r\n\r\nYour settings in BepInEx\\config are kept.",
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel || !ReadyToWrite()) return;
            string game = Game;
            foreach (Component c in Component.All.AsEnumerable().Reverse())
            {
                if (c.IsLoader && r != DialogResult.Yes) continue;
                if (!Setup.Installed(game, c)) continue;
                try { Setup.Remove(game, c, Log); }
                catch (Exception ex) { Log($"FAILED to remove {c.Name}: {ex.Message}"); }
            }
            Log("Uninstall finished.");
            Reload();
        }

        private void OpenReadmes()
        {
            string dir = Setup.IsGameFolder(Game) ? Setup.PluginsDir(Game) : null;
            if (dir != null && Directory.Exists(dir)) { try { Process.Start("explorer.exe", "\"" + dir + "\""); } catch { } }
            else MessageBox.Show(this, "Install the mods first: each one has a README.md in its folder under BepInEx\\plugins.", Text);
        }
    }

    internal static class Program
    {
        /// <summary>No window: --dir "game folder" --install core,avionics --remove vapor [--log file]. Ids: bepinex, core,
        /// avionics, refuel, missiontools, vapor, graphics, or "all" (every non-experimental mod). Exit code 0 = success.</summary>
        private static int Silent(string game, string install, string remove, string logFile)
        {
            var lines = new List<string>();
            void Log(string s) { lines.Add(s); }
            int failed = 0;
            try
            {
                if (!Setup.IsGameFolder(game)) { Log("Not a SimplePlanes 2 folder: " + game); return 2; }
                if (Setup.GameRunning()) { Log("SimplePlanes 2 is running: close it first."); return 3; }
                List<Component> Pick(string ids)
                {
                    if (ids == null) return new List<Component>();
                    var set = new HashSet<string>(ids.Split(',').Select(s => s.Trim().ToLowerInvariant()));
                    return Component.All.Where(c => set.Contains(c.Id) || (set.Contains("all") && !c.Experimental && !c.IsLoader)).ToList();
                }
                List<Component> add = Pick(install), take = Pick(remove);
                if (add.Any(c => !c.IsLoader) && !add.Any(c => c.IsCore)) add.Insert(0, Component.All.First(c => c.IsCore));
                if (add.Count > 0 && !Setup.BepInExInstalled(game) && !add.Any(c => c.IsLoader)) add.Insert(0, Component.All.First(c => c.IsLoader));
                foreach (Component c in Component.All.Where(add.Contains))
                {
                    try { Setup.Install(game, c, Log); } catch (Exception ex) { failed++; Log($"FAILED {c.Name}: {ex.Message}"); }
                }
                foreach (Component c in Component.All.AsEnumerable().Reverse().Where(take.Contains))
                {
                    try { if (Setup.Installed(game, c)) Setup.Remove(game, c, Log); } catch (Exception ex) { failed++; Log($"FAILED to remove {c.Name}: {ex.Message}"); }
                }
                Log(failed == 0 ? "OK" : $"{failed} problem(s)");
                return failed == 0 ? 0 : 1;
            }
            finally
            {
                if (logFile != null) try { File.WriteAllLines(logFile, lines); } catch { }
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            string dir = null, install = null, remove = null, logFile = null;
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "--dir") dir = args[i + 1];
                else if (args[i] == "--install") install = args[i + 1];
                else if (args[i] == "--remove") remove = args[i + 1];
                else if (args[i] == "--log") logFile = args[i + 1];
            }
            if (install != null || remove != null) { Environment.Exit(Silent(dir ?? Setup.FindGame(), install, remove, logFile)); return; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            int snap = Array.IndexOf(args, "--snap"); // render the window to a PNG (layout checks)
            if (snap >= 0 && snap + 1 < args.Length)
            {
                using (var f = new MainForm(dir))
                {
                    f.Show();
                    Application.DoEvents();
                    using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(args[snap + 1]); }
                }
                return;
            }
            Application.Run(new MainForm(dir));
        }
    }
}
