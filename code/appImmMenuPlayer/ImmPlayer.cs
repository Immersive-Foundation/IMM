using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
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
        private const int VkSpace = 0x20;
        private const int VkReturn = 0x0D;
        private const uint WmChar = 0x0102;
        private const int WhKeyboardLl = 13;
        private const int WmKeyDown = 0x0100;
        private const int WmSysKeyDown = 0x0104;
        private const int WmKeyUp = 0x0101;
        private const int WmSysKeyUp = 0x0105;

        private readonly string _root;
        private readonly string _engineDir;
        private readonly string _viewerExe;
        private readonly string _settingsTemplate;
        private readonly Label _fileLabel;
        private readonly Label _statusLabel;
        private readonly Button _continueButton;
        private readonly LowLevelKeyboardProc _keyboardProc;
        private Process _viewer;
        private string _currentImm;
        private IntPtr _keyboardHook;
        private bool _continueKeyDown;
        private DateTime _lastContinueUtc;

        public MainForm(string initialImm)
        {
            _root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            ResolveEngine(_root, out _engineDir, out _viewerExe, out _settingsTemplate);

            Text = "IMM Player";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(520, 260);
            Size = new Size(640, 300);
            AllowDrop = true;
            KeyPreview = true;
            Font = new Font("Segoe UI", 10f);

            var menu = new MenuStrip();
            var fileMenu = new ToolStripMenuItem("&File");
            fileMenu.DropDownItems.Add(new ToolStripMenuItem("&Open...", null, OnOpen, Keys.Control | Keys.O));
            fileMenu.DropDownItems.Add(new ToolStripMenuItem("&Close playback", null, OnClosePlayback));
            fileMenu.DropDownItems.Add(new ToolStripSeparator());
            fileMenu.DropDownItems.Add(new ToolStripMenuItem("E&xit", null, (s, e) => Close(), Keys.Alt | Keys.F4));
            var playbackMenu = new ToolStripMenuItem("&Playback");
            playbackMenu.DropDownItems.Add(new ToolStripMenuItem("&Continue", null, OnContinue));
            var helpMenu = new ToolStripMenuItem("&Help");
            helpMenu.DropDownItems.Add(new ToolStripMenuItem("&Controls", null, OnHelp));
            menu.Items.Add(fileMenu);
            menu.Items.Add(playbackMenu);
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

            _continueButton = new Button
            {
                Text = "Continue",
                Width = 140,
                Height = 32,
                Left = 16,
                Top = 88,
                Enabled = false
            };
            _continueButton.Click += OnContinue;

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
                Height = 80,
                Padding = new Padding(16, 8, 16, 16),
                Text = "File → Open…  or drop a .imm file onto this window.\nWhen a piece waits for input, press Space."
            };
            Controls.Add(openButton);
            Controls.Add(_continueButton);
            Controls.Add(_fileLabel);
            Controls.Add(_statusLabel);

            _keyboardProc = KeyboardHook;
            _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, GetModuleHandle(null), 0);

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

        private void OnContinue(object sender, EventArgs e)
        {
            SendContinue();
        }

        private void OnHelp(object sender, EventArgs e)
        {
            MessageBox.Show(this,
                "Space / Enter / V  continue when the piece is waiting\nWASD  move\nQ / E  down / up\nMouse  look\nP  pause\nZ / X  chapter\nC  restart",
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
            if (_keyboardHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (ViewerIsRunning() && (keyData == Keys.Space || keyData == Keys.Enter))
            {
                SendContinue();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && ViewerIsRunning())
            {
                int vk = Marshal.ReadInt32(lParam);
                int msg = wParam.ToInt32();
                bool isContinueKey = vk == VkSpace || vk == VkReturn;
                if (isContinueKey && (msg == WmKeyUp || msg == WmSysKeyUp))
                    _continueKeyDown = false;

                // The native viewer ignores Space, so catch it even when that window has focus.
                if (isContinueKey && (msg == WmKeyDown || msg == WmSysKeyDown) && !_continueKeyDown)
                {
                    if (IsViewerForeground() || GetForegroundWindow() == Handle)
                    {
                        _continueKeyDown = true;
                        SendContinue();
                    }
                }
            }
            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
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
                            {
                                _continueButton.Enabled = false;
                                _statusLabel.Text = "Viewer closed.";
                            }
                        }));
                    }
                    catch
                    {
                    }
                };

                _currentImm = path;
                _fileLabel.Text = Path.GetFileName(path);
                _continueButton.Enabled = true;
                _continueKeyDown = false;
                _statusLabel.Text = path + "\nIf the piece pauses for input, press Space or Continue.";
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
            json = Regex.Replace(json, "(\"RenderingAPI\"\\s*:\\s*\")([^\"]*)(\")", "${1}Vulkan${3}");
            json = Regex.Replace(json, "(\"Width\"\\s*:\\s*)\\d+", "${1}1280");
            json = Regex.Replace(json, "(\"Height\"\\s*:\\s*)\\d+", "${1}720");
            File.WriteAllText(settingsPath, json, new UTF8Encoding(false));
        }

        private void SendContinue()
        {
            if (!ViewerIsRunning())
                return;
            if ((DateTime.UtcNow - _lastContinueUtc).TotalMilliseconds < 250)
                return;

            IntPtr hwnd = FindViewerWindow();
            if (hwnd == IntPtr.Zero)
                return;

            _lastContinueUtc = DateTime.UtcNow;
            // The native viewer continues a stop marker when it receives the character 'v'.
            PostMessage(hwnd, WmChar, (IntPtr)'v', IntPtr.Zero);
            _statusLabel.Text = "Continue sent. If the piece was waiting, playback should resume.";
        }

        private bool ViewerIsRunning()
        {
            try
            {
                return _viewer != null && !_viewer.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private bool IsViewerForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !ViewerIsRunning())
                return false;

            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            try
            {
                if (pid != (uint)_viewer.Id)
                    return false;
            }
            catch
            {
                return false;
            }

            var cls = new StringBuilder(256);
            GetClassName(fg, cls, cls.Capacity);
            return cls.ToString() == "piWindow_class";
        }

        private IntPtr FindViewerWindow()
        {
            if (!ViewerIsRunning())
                return IntPtr.Zero;

            IntPtr found = IntPtr.Zero;
            uint targetPid = (uint)_viewer.Id;
            EnumWindows((h, l) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid != targetPid || !IsWindowVisible(h))
                    return true;

                var cls = new StringBuilder(256);
                GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() == "piWindow_class")
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero)
                return found;

            try
            {
                _viewer.Refresh();
                return _viewer.MainWindowHandle;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private void StopViewer()
        {
            _continueButton.Enabled = false;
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

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
    }
}
