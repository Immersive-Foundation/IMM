using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ImmPlayerApp
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string initial = args.Length > 0 ? args[0] : null;
            Application.Run(new MainForm(initial));
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly string _root;
        private readonly string _engineDir;
        private readonly string _viewerExe;
        private readonly string _settingsTemplate;
        private readonly Label _fileLabel;
        private readonly Label _statusLabel;
        private Process _viewer;
        private string _currentImm;

        public MainForm(string initialImm)
        {
            _root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            ResolveEngine(_root, out _engineDir, out _viewerExe, out _settingsTemplate);

            Text = "IMM Player";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(520, 220);
            Size = new Size(640, 260);
            AllowDrop = true;
            Font = new Font("Segoe UI", 10f);

            var menu = new MenuStrip();
            var fileMenu = new ToolStripMenuItem("&File");
            fileMenu.DropDownItems.Add(new ToolStripMenuItem("&Open...", null, OnOpen, Keys.Control | Keys.O));
            fileMenu.DropDownItems.Add(new ToolStripMenuItem("&Close playback", null, OnClosePlayback));
            fileMenu.DropDownItems.Add(new ToolStripSeparator());
            fileMenu.DropDownItems.Add(new ToolStripMenuItem("E&xit", null, (s, e) => Close(), Keys.Alt | Keys.F4));
            var helpMenu = new ToolStripMenuItem("&Help");
            helpMenu.DropDownItems.Add(new ToolStripMenuItem("&Controls", null, OnHelp));
            menu.Items.Add(fileMenu);
            menu.Items.Add(helpMenu);
            MainMenuStrip = menu;
            Controls.Add(menu);

            var openButton = new Button
            {
                Text = "Open IMM...",
                Width = 140,
                Height = 32,
                Left = 16,
                Top = 48
            };
            openButton.Click += OnOpen;

            _fileLabel = new Label
            {
                AutoSize = false,
                Left = 168,
                Top = 52,
                Width = 440,
                Height = 24,
                Text = "No file open"
            };
            _statusLabel = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Bottom,
                Height = 72,
                Padding = new Padding(16, 8, 16, 16),
                Text = "File → Open…  or drop a .imm file onto this window."
            };
            Controls.Add(openButton);
            Controls.Add(_fileLabel);
            Controls.Add(_statusLabel);

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            FormClosing += OnFormClosing;

            Shown += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(initialImm))
                    OpenImm(initialImm);
            };
        }

        private static void ResolveEngine(string root, out string engineDir, out string viewerExe, out string settingsTemplate)
        {
            string[] candidates =
            {
                Path.Combine(root, "engine"),
                root,
                Path.GetFullPath(Path.Combine(root, "..", "appImmViewer", "exe")),
                Path.GetFullPath(Path.Combine(root, "..", "..", "appImmViewer", "exe"))
            };

            foreach (string dir in candidates)
            {
                string exe = Path.Combine(dir, "appImmViewer_Release.exe");
                if (!File.Exists(exe))
                    continue;

                engineDir = dir;
                viewerExe = exe;
                string localSettings = Path.Combine(root, "settings.json");
                string engineSettings = Path.Combine(dir, "settings.json");
                settingsTemplate = File.Exists(localSettings) ? localSettings : engineSettings;
                return;
            }

            engineDir = Path.Combine(root, "engine");
            viewerExe = Path.Combine(engineDir, "appImmViewer_Release.exe");
            settingsTemplate = Path.Combine(root, "settings.json");
        }

        private void OnOpen(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Open IMM file";
                dlg.Filter = "IMM files (*.imm)|*.imm|All files (*.*)|*.*";
                dlg.CheckFileExists = true;
                if (!string.IsNullOrEmpty(_currentImm))
                    dlg.InitialDirectory = Path.GetDirectoryName(_currentImm);
                else
                    dlg.InitialDirectory = _root;

                if (dlg.ShowDialog(this) == DialogResult.OK)
                    OpenImm(dlg.FileName);
            }
        }

        private void OnClosePlayback(object sender, EventArgs e)
        {
            StopViewer();
            _currentImm = null;
            _fileLabel.Text = "No file open";
            _statusLabel.Text = "Playback closed.";
        }

        private void OnHelp(object sender, EventArgs e)
        {
            MessageBox.Show(this,
                "WASD  move\nQ / E  down / up\nMouse  look\nP  pause\nZ / X  chapter\nC  restart",
                "Controls",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0)
                return;
            OpenImm(files[0]);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            StopViewer();
        }

        private void OpenImm(string path)
        {
            try
            {
                path = Path.GetFullPath(path.Trim().Trim('"'));
                if (!File.Exists(path))
                    throw new FileNotFoundException("File not found.", path);
                if (!string.Equals(Path.GetExtension(path), ".imm", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected file is not a .imm file.");
                if (!File.Exists(_viewerExe))
                    throw new FileNotFoundException("IMM viewer engine not found. Build appImmViewer or place appImmViewer_Release.exe in the engine folder.", _viewerExe);
                if (!File.Exists(_settingsTemplate))
                    throw new FileNotFoundException("settings.json template not found.", _settingsTemplate);

                StopViewer();

                string settingsPath = Path.Combine(_engineDir, "settings-play.json");
                WritePlaySettings(path, settingsPath);

                var start = new ProcessStartInfo
                {
                    FileName = _viewerExe,
                    Arguments = "\"" + settingsPath + "\"",
                    WorkingDirectory = _engineDir,
                    UseShellExecute = false
                };
                _viewer = Process.Start(start);
                if (_viewer == null)
                    throw new InvalidOperationException("Could not start the IMM viewer.");

                _viewer.EnableRaisingEvents = true;
                _viewer.Exited += (s, e) =>
                {
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (_viewer != null && _viewer.HasExited)
                                _statusLabel.Text = "Viewer closed.";
                        }));
                    }
                    catch
                    {
                    }
                };

                _currentImm = path;
                _fileLabel.Text = Path.GetFileName(path);
                _statusLabel.Text = path;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "IMM Player", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void WritePlaySettings(string immPath, string settingsPath)
        {
            string json = File.ReadAllText(_settingsTemplate, Encoding.UTF8);
            string loadPath = immPath.Replace('\\', '/');
            json = Regex.Replace(
                json,
                "(\"Load\"\\s*:\\s*\\[\\s*\")([^\"]*)(\")",
                m => m.Groups[1].Value + loadPath.Replace("\\", "\\\\").Replace("\"", "\\\"") + m.Groups[3].Value);
            json = Regex.Replace(json, "(\"EnableVR\"\\s*:\\s*)(true|false)", "${1}false");
            json = Regex.Replace(json, "(\"Width\"\\s*:\\s*)\\d+", "${1}1280");
            json = Regex.Replace(json, "(\"Height\"\\s*:\\s*)\\d+", "${1}720");
            File.WriteAllText(settingsPath, json, new UTF8Encoding(false));
        }

        private void StopViewer()
        {
            if (_viewer == null)
                return;
            try
            {
                if (!_viewer.HasExited)
                {
                    _viewer.CloseMainWindow();
                    if (!_viewer.WaitForExit(1500))
                        _viewer.Kill();
                }
            }
            catch
            {
            }
            finally
            {
                _viewer.Dispose();
                _viewer = null;
            }
        }
    }
}
