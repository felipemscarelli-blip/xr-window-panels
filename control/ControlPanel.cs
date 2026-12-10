// XR Window Panels - control app.
// Edits %LOCALAPPDATA%\XRWindowPanels\config.ini and pokes the layer through shared memory
// so changes show up in VR immediately. Shows live status reported by the layer.
//
// Build (C# 5, .NET Framework 4.x - csc ships with Windows):
//   csc /target:winexe /out:XRWindowPanelsControl.exe /r:System.Windows.Forms.dll
//       /r:System.Drawing.dll ControlPanel.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace XRWindowPanels
{
    // ------------------------------------------------------------------ Localization
    // English UI, Portuguese when Windows is set to Portuguese. XRWP_LANG=en|pt overrides.
    static class L
    {
        public static readonly bool Pt = IsPortuguese();
        static bool IsPortuguese()
        {
            string lang = Environment.GetEnvironmentVariable("XRWP_LANG");
            if (string.IsNullOrEmpty(lang)) lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return lang.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        }
        public static string T(string en, string pt) { return Pt ? pt : en; }
    }

    // ------------------------------------------------------------------ Win32
    static class Native
    {
        public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern int GetPrivateProfileString(string sec, string key, string def, StringBuilder ret, int size, string file);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern int GetPrivateProfileSectionNames(char[] buf, int size, string file);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint evMin, uint evMax, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        public const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;
        public struct RECT { public int Left, Top, Right, Bottom; }

        // Same rule as the layer (src/capture.cpp): no title bar, or always on top.
        public static bool IsOverlay(IntPtr h)
        {
            int style = GetWindowLong(h, -16), ex = GetWindowLong(h, -20);
            return (style & 0x00C00000) != 0x00C00000 || (ex & 0x8) != 0;
        }
    }

    // ------------------------------------------------------------------ Model
    class PanelData
    {
        public string Section;
        public string Window = "";
        public string Process = "";
        public bool Enabled = true;
        public bool ShowCursor;
        public string WindowKind = "";  // "", "overlay" or "window"
        public string Monitor = "";     // monitor device name: mirrors the whole monitor
        public float X = 0f, Y = -0.15f, Z = -0.7f, Yaw = 0f, Pitch = 0f, Width = 0.35f;
        public float Opacity = 1f, KeyTolerance = 0.1f;
        public bool UseWindowAlpha, ChromaKey;
        public string KeyColor = "#000000";
        public int MaxFps = 30;
        public int RecenterSeq;

        public string DisplayName
        {
            get
            {
                if (Monitor.Length > 0) return Monitors.Label(Monitor);
                return Window.Length > 0 ? Window : (Process.Length > 0 ? Process : L.T("(pick a window)", "(escolha uma janela)"));
            }
        }

        public override string ToString()
        {
            return (Enabled ? "" : "[off] ") + DisplayName;
        }
    }

    class ConfigFile
    {
        public readonly string Path;
        public readonly List<PanelData> Panels = new List<PanelData>();
        public int RecenterAll, ToggleAll, SelectSeq;
        public bool SaveRecenter;  // remember recenter positions across game sessions
        public bool ReturnFocus;   // control app only: hand focus back to the game after the position buttons
        public string Selected;  // section highlighted in VR after SelectSeq changes

        public ConfigFile()
        {
            // XRWP_DATA_DIR: optional override (tests / portable setups), same as the layer.
            string dir = Environment.GetEnvironmentVariable("XRWP_DATA_DIR");
            if (string.IsNullOrEmpty(dir))
                dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XRWindowPanels");
            Directory.CreateDirectory(dir);
            Path = System.IO.Path.Combine(dir, "config.ini");
        }

        string Read(string sec, string key, string def)
        {
            var sb = new StringBuilder(1024);
            Native.GetPrivateProfileString(sec, key, def, sb, sb.Capacity, Path);
            return sb.ToString();
        }
        float ReadF(string sec, string key, float def)
        {
            string s = Read(sec, key, "").Replace(',', '.');
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }
        int ReadI(string sec, string key, int def)
        {
            int v;
            return int.TryParse(Read(sec, key, ""), out v) ? v : def;
        }
        bool ReadB(string sec, string key, bool def)
        {
            string s = Read(sec, key, "");
            if (s.Length == 0) return def;
            char c = char.ToLowerInvariant(s[0]);
            return c == '1' || c == 't' || c == 's';
        }

        public void Load()
        {
            Panels.Clear();
            if (!File.Exists(Path))
            {
                // First run: start with the control app itself as a panel, so it can be used from inside VR.
                Panels.Add(new PanelData
                {
                    Section = "Panel1", Window = "XR Window Panels", Process = "XRWindowPanelsControl.exe",
                    ShowCursor = true, X = 0.4f, Y = -0.1f, Z = -0.6f, Yaw = -30f, Width = 0.4f
                });
                Save();
                return;
            }
            RecenterAll = ReadI("Control", "RecenterAll", 0);
            ToggleAll = ReadI("Control", "ToggleAll", 0);
            SelectSeq = ReadI("Control", "SelectSeq", 0);
            SaveRecenter = ReadB("Control", "SaveRecenter", false);
            ReturnFocus = ReadB("Control", "ReturnFocus", false);
            var buf = new char[32768];
            int n = Native.GetPrivateProfileSectionNames(buf, buf.Length, Path);
            foreach (string sec in new string(buf, 0, n).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!sec.StartsWith("Panel", StringComparison.OrdinalIgnoreCase)) continue;
                var p = new PanelData();
                p.Section = sec;
                p.Window = Read(sec, "Window", "");
                p.Process = Read(sec, "Process", "");
                p.Enabled = ReadB(sec, "Enabled", true);
                p.ShowCursor = ReadB(sec, "ShowCursor", false);
                p.WindowKind = Read(sec, "WindowKind", "").ToLowerInvariant();
                p.Monitor = Read(sec, "Monitor", "");
                p.X = ReadF(sec, "X", p.X); p.Y = ReadF(sec, "Y", p.Y); p.Z = ReadF(sec, "Z", p.Z);
                p.Yaw = ReadF(sec, "Yaw", 0); p.Pitch = ReadF(sec, "Pitch", 0);
                p.Width = ReadF(sec, "Width", p.Width);
                p.Opacity = ReadF(sec, "Opacity", 1);
                p.UseWindowAlpha = ReadB(sec, "UseWindowAlpha", false);
                p.ChromaKey = ReadB(sec, "ChromaKey", false);
                p.KeyColor = Read(sec, "KeyColor", "#000000");
                p.KeyTolerance = ReadF(sec, "KeyTolerance", 0.1f);
                p.MaxFps = ReadI(sec, "MaxFps", 30);
                p.RecenterSeq = ReadI(sec, "RecenterSeq", 0);
                Panels.Add(p);
            }
        }

        static string F(float v) { return v.ToString("0.####", CultureInfo.InvariantCulture); }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("; XR Window Panels - written by XRWindowPanelsControl.exe");
            sb.AppendLine("; In-game shortcuts: Ctrl+F12 show/hide, Ctrl+F11 recenter all.");
            sb.AppendLine();
            sb.AppendLine("[Control]");
            sb.AppendLine("RecenterAll=" + RecenterAll);
            sb.AppendLine("ToggleAll=" + ToggleAll);
            sb.AppendLine("SelectSeq=" + SelectSeq);
            sb.AppendLine("Selected=" + (Selected ?? ""));
            sb.AppendLine("SaveRecenter=" + (SaveRecenter ? 1 : 0));
            sb.AppendLine("ReturnFocus=" + (ReturnFocus ? 1 : 0));
            foreach (var p in Panels)
            {
                sb.AppendLine();
                sb.AppendLine("[" + p.Section + "]");
                sb.AppendLine("Window=" + p.Window);
                sb.AppendLine("Process=" + p.Process);
                sb.AppendLine("Enabled=" + (p.Enabled ? 1 : 0));
                sb.AppendLine("ShowCursor=" + (p.ShowCursor ? 1 : 0));
                sb.AppendLine("WindowKind=" + p.WindowKind);
                sb.AppendLine("Monitor=" + p.Monitor);
                sb.AppendLine("X=" + F(p.X));
                sb.AppendLine("Y=" + F(p.Y));
                sb.AppendLine("Z=" + F(p.Z));
                sb.AppendLine("Yaw=" + F(p.Yaw));
                sb.AppendLine("Pitch=" + F(p.Pitch));
                sb.AppendLine("Width=" + F(p.Width));
                sb.AppendLine("Opacity=" + F(p.Opacity));
                sb.AppendLine("UseWindowAlpha=" + (p.UseWindowAlpha ? 1 : 0));
                sb.AppendLine("ChromaKey=" + (p.ChromaKey ? 1 : 0));
                sb.AppendLine("KeyColor=" + p.KeyColor);
                sb.AppendLine("KeyTolerance=" + F(p.KeyTolerance));
                sb.AppendLine("MaxFps=" + p.MaxFps);
                sb.AppendLine("RecenterSeq=" + p.RecenterSeq);
            }
            // Write a temp file and swap it in, so the layer never reads a half-written file.
            string tmp = Path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.Unicode);  // UTF-16 + BOM
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(Path)) File.Replace(tmp, Path, null);
                    else File.Move(tmp, Path);
                    break;
                }
                catch (IOException)
                {
                    if (attempt >= 10) throw;
                    Thread.Sleep(15);
                }
            }
        }

        public string NewSectionName()
        {
            int max = 0;
            foreach (var p in Panels)
            {
                int n;
                if (int.TryParse(p.Section.Substring(5), out n) && n > max) max = n;
            }
            return "Panel" + (max + 1);
        }
    }

    // ------------------------------------------------------------------ Shared memory (see src/shared.h)
    class LayerLink : IDisposable
    {
        const string Name = "Local\\XRWindowPanels_Shared_v1";
        const uint Magic = 0x50575258;
        MemoryMappedFile _mmf;
        MemoryMappedViewAccessor _view;

        bool Open()
        {
            if (_view != null) return true;
            try
            {
                _mmf = MemoryMappedFile.OpenExisting(Name, MemoryMappedFileRights.ReadWrite);
                _view = _mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
                return true;
            }
            catch (Exception) { Dispose(); return false; }
        }

        public void Poke()
        {
            if (!Open()) return;
            _view.Write(8, _view.ReadInt32(8) + 1);
        }

        public bool Connected(out string app)
        {
            app = "";
            if (!Open() || _view.ReadUInt32(0) != Magic) return false;
            long hb = _view.ReadInt64(16);
            if ((long)Native.GetTickCount64() - hb > 2500) return false;
            app = ReadString(24, 64);
            return true;
        }

        public bool PanelStatus(string section, out int state, out int w, out int h, out int fps)
        {
            state = w = h = fps = 0;
            if (_view == null) return false;
            int count = Math.Min(_view.ReadInt32(152), 16);
            for (int i = 0; i < count; i++)
            {
                long b = 156 + i * 80;
                if (ReadString(b, 32) != section) continue;
                state = _view.ReadInt32(b + 64);
                w = _view.ReadInt32(b + 68);
                h = _view.ReadInt32(b + 72);
                fps = _view.ReadInt32(b + 76);
                return true;
            }
            return false;
        }

        string ReadString(long offset, int maxChars)
        {
            var chars = new char[maxChars];
            _view.ReadArray(offset, chars, 0, maxChars);
            int len = Array.IndexOf(chars, '\0');
            return new string(chars, 0, len < 0 ? maxChars : len);
        }

        public void Dispose()
        {
            if (_view != null) _view.Dispose();
            if (_mmf != null) _mmf.Dispose();
            _view = null; _mmf = null;
        }
    }

    // ------------------------------------------------------------------ Window list
    class WinItem
    {
        public string Title, Process;
        public bool Overlay;
        public int Width, Height;
        public string Monitor;  // set for a whole-monitor entry
        public bool Primary;
        public override string ToString()
        {
            if (Monitor != null)
                return "🖥  " + Title + "   · " + Width + "x" + Height + (Primary ? L.T("   · primary", "   · principal") : "");
            return Title + "   [" + Process + "]   · " + (Overlay ? "overlay" : L.T("window", "janela")) + " " + Width + "x" + Height;
        }
    }

    static class Monitors
    {
        // "\\.\DISPLAY2" -> "Monitor 2"
        public static string Label(string device)
        {
            int i = device.Length;
            while (i > 0 && char.IsDigit(device[i - 1])) i--;
            return "Monitor " + (i < device.Length ? device.Substring(i) : device);
        }

        public static List<WinItem> List()
        {
            var list = new List<WinItem>();
            foreach (var sc in Screen.AllScreens)
                list.Add(new WinItem { Title = Label(sc.DeviceName), Monitor = sc.DeviceName, Primary = sc.Primary,
                                       Width = sc.Bounds.Width, Height = sc.Bounds.Height });
            list.Sort(delegate (WinItem a, WinItem b) { return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase); });
            return list;
        }
    }

    static class Windows
    {
        public static List<WinItem> List()
        {
            var list = new List<WinItem>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out cloaked, 4) == 0 && cloaked != 0) return true;
                int len = Native.GetWindowTextLength(h);
                if (len <= 0) return true;
                var sb = new StringBuilder(len + 1);
                Native.GetWindowText(h, sb, sb.Capacity);
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                string title = sb.ToString();
                if (title == "Program Manager") return true;
                Native.RECT r;
                Native.GetWindowRect(h, out r);
                list.Add(new WinItem { Title = title, Process = ProcessName(pid), Overlay = Native.IsOverlay(h),
                                       Width = r.Right - r.Left, Height = r.Bottom - r.Top });
                return true;
            }, IntPtr.Zero);
            list.Sort(delegate (WinItem a, WinItem b) { return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase); });
            return list;
        }

        static string ProcessName(uint pid)
        {
            IntPtr h = Native.OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
            if (h == IntPtr.Zero) return "?";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? System.IO.Path.GetFileName(sb.ToString()) : "?";
            }
            finally { Native.CloseHandle(h); }
        }
    }

    // ------------------------------------------------------------------ Main form
    class MainForm : Form
    {
        readonly ConfigFile _cfg = new ConfigFile();
        readonly LayerLink _link = new LayerLink();
        bool _loading;

        PanelList _list;
        ComboBox _windows;
        Segmented _step, _kind;
        TextBox _title, _process;
        Toggle _enabled, _cursor, _chroma, _alpha, _saveRecenter, _returnFocus;
        IntPtr _lastOtherWindow, _fgHook;           // last foreground window of another app (the game)
        Native.WinEventProc _fgProc;                // kept alive: the hook calls it
        Label _name, _pose, _opacityLabel, _game;
        Chip _chip;
        FlatSlider _opacity, _tolerance;
        NumericUpDown _fps;
        RoundButton _color;
        RoundField _titleField, _processField;
        bool _connected;
        string _lastStatus = "";
        readonly List<Control> _panelControls = new List<Control>();
        readonly Dictionary<string, Action<PanelData, float>> _moves = new Dictionary<string, Action<PanelData, float>>();
        BindingStore _bindings;
        InputPoller _poller;
        NotifyIcon _tray;
        bool _trayHintShown;
        bool _startHidden;  // started by Windows (--tray): stay in the tray until opened

        protected override void SetVisibleCore(bool value)
        {
            if (_startHidden)
            {
                _startHidden = false;
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        PanelData Current { get { return _list.SelectedItem as PanelData; } }

        // Icon embedded in the exe (assets/icon.ico via csc /win32icon).
        static Icon _appIcon;
        static Icon AppIcon
        {
            get
            {
                if (_appIcon == null)
                {
                    try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                    catch (Exception) { }
                    if (_appIcon == null) _appIcon = SystemIcons.Application;
                }
                return _appIcon;
            }
        }

        float StepScale
        {
            get { return _step.SelectedIndex == 0 ? 0.25f : (_step.SelectedIndex == 2 ? 4f : 1f); }
        }

        public MainForm() : this(false) { }

        public MainForm(bool startInTray)
        {
            _startHidden = startInTray;
            _trayHintShown = startInTray;  // no balloon when Windows starts us
            Text = "XR Window Panels";
            Icon = AppIcon;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(780, 608);
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            BuildUi();
            _cfg.Load();
            _loading = true;
            _saveRecenter.Checked = _cfg.SaveRecenter;
            _returnFocus.Checked = _cfg.ReturnFocus;
            _loading = false;
            WatchForeground();
            RefreshPanelList(null);
            RefreshWindows();
            Shown += delegate { RefreshWindows(); };  // our own window only exists in the list once shown
            // Monitors added, removed or switched between extend/duplicate: update the list on its own
            EventHandler displays = delegate { if (IsHandleCreated) BeginInvoke((MethodInvoker)RefreshWindows); };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += displays;
            FormClosed += delegate { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= displays; };

            // Keyboard / wheel shortcuts
            _bindings = new BindingStore(System.IO.Path.GetDirectoryName(_cfg.Path));
            _bindings.Load();
            _poller = new InputPoller(_bindings);
            _poller.Fired += RunAction;

            // Minimize to tray so shortcuts keep working while racing
            _tray = new NotifyIcon { Icon = AppIcon, Text = "XR Window Panels v" + AppVersion.Text, Visible = true };
            _tray.DoubleClick += delegate { RestoreFromTray(); };
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("Open", "Abrir"), null, delegate { RestoreFromTray(); });
            menu.Items.Add(L.T("Exit", "Sair"), null, delegate { Close(); });
            _tray.ContextMenuStrip = menu;
            Resize += delegate
            {
                if (WindowState != FormWindowState.Minimized) return;
                Hide();
                if (!_trayHintShown)
                {
                    _tray.ShowBalloonTip(3000, "XR Window Panels", L.T("Still running in the tray: shortcuts keep working.", "Continua rodando na bandeja: os atalhos seguem funcionando."), ToolTipIcon.Info);
                    _trayHintShown = true;
                }
            };

            var timer = new System.Windows.Forms.Timer { Interval = 500 };
            timer.Tick += delegate { UpdateStatus(); };
            timer.Start();
            UpdateStatus();
        }

        // ---------------- UI construction
        T Add<T>(Control parent, T c, int x, int y, int w, int h) where T : Control
        {
            c.SetBounds(x, y, w, h);
            parent.Controls.Add(c);
            return c;
        }
        Label AddLabel(Control parent, string text, int x, int y, int w)
        {
            return Add(parent, new Label { Text = text, AutoSize = false }, x, y, w, 18);
        }
        Label Muted(Control parent, string text, int x, int y, int w)
        {
            var l = AddLabel(parent, text, x, y, w);
            l.ForeColor = Theme.Muted;
            return l;
        }
        Label Centered(Control parent, string text, int x, int y, int w)
        {
            var l = Muted(parent, text, x, y, w);
            l.TextAlign = ContentAlignment.MiddleCenter;
            return l;
        }
        RepeatButton AddStep(Control parent, string id, string text, int x, int y, int w, int h, Action<PanelData, float> apply)
        {
            var b = Add(parent, new RepeatButton { Text = text }, x, y, w, h);
            if (text.Length == 1) b.Font = new Font("Segoe UI Symbol", 9f);  // arrow glyphs
            _moves[id] = apply;  // also reachable from shortcuts
            b.Step += delegate { RunAction(id); };
            _panelControls.Add(b);
            return b;
        }

        // Runs an action from a button or a keyboard/wheel shortcut.
        void RunAction(string id)
        {
            Action<PanelData, float> move;
            if (_moves.TryGetValue(id, out move))
            {
                var p = Current;
                if (p == null) return;
                move(p, StepScale);
                Commit(p);
                return;
            }
            switch (id)
            {
                case "recenter": Edit(delegate (PanelData p) { p.RecenterSeq++; }); break;
                case "recenterAll": _cfg.RecenterAll++; Save(); break;
                case "toggleAll": _cfg.ToggleAll++; Save(); break;
                case "togglePanel":
                    if (Current != null) { _enabled.Checked = !_enabled.Checked; }
                    break;
                case "nextPanel":
                case "prevPanel":
                    int n = _list.Items.Count;
                    if (n == 0) break;
                    int i = _list.SelectedIndex < 0 ? 0 : _list.SelectedIndex;
                    _list.SelectedIndex = (i + (id == "nextPanel" ? 1 : n - 1)) % n;  // highlights in VR
                    break;
            }
        }

        // Briefly outline the selected panel in VR so you know which one the controls move.
        void HighlightSelected()
        {
            var p = Current;
            if (p == null) return;
            _cfg.Selected = p.Section;
            _cfg.SelectSeq++;
            Save();
        }

        // Remember the last window of another app that had focus (normally the game).
        void WatchForeground()
        {
            uint self = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            _fgProc = delegate (IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
            {
                if (hwnd == IntPtr.Zero) return;
                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == self) return;
                var cls = new StringBuilder(64);
                Native.GetClassName(hwnd, cls, cls.Capacity);
                switch (cls.ToString())
                {
                    case "Progman": case "WorkerW": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd":
                    case "NotifyIconOverflowWindow": case "TopLevelWindowForOverflowXamlIsland":
                        return;  // desktop / taskbar / tray: not something to give focus back to
                }
                _lastOtherWindow = hwnd;
            };
            _fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                                             _fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        }

        // After a position button: hand focus back to the game, so overlays that hide while the
        // game is in the background (e.g. Track Titan) stay visible. Optional: in a fullscreen game
        // this sends the control app behind it.
        void ReturnFocusToGame()
        {
            if (!_cfg.ReturnFocus || Form.ActiveForm != this) return;
            if (_lastOtherWindow == IntPtr.Zero || !Native.IsWindow(_lastOtherWindow) || !Native.IsWindowVisible(_lastOtherWindow)) return;
            Native.SetForegroundWindow(_lastOtherWindow);
        }

        public void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        void OpenBindings()
        {
            _poller.Paused = true;
            try
            {
                using (var dlg = new BindingsForm(_bindings)) dlg.ShowDialog(this);
            }
            finally
            {
                _poller.Reset();
                _poller.Paused = false;
            }
        }

        void BuildUi()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            var tips = new ToolTip();
            const int mx = 210, mw = 556;  // main column

            // ---- Sidebar: panel list
            var side = Add(this, new Panel { BackColor = Theme.Side }, 0, 0, 196, 574);
            side.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, side.Width - 1, 0, side.Width - 1, side.Height);
            };
            var cap = AddLabel(side, L.T("PANELS", "PAINÉIS"), 12, 14, 170);
            cap.ForeColor = Theme.Muted;
            cap.Font = new Font(Font.FontFamily, 7.5f, FontStyle.Bold);
            _list = Add(side, new PanelList { BackColor = Theme.Side, Describe = DescribePanel }, 8, 34, 179, 388);
            _list.SelectedIndexChanged += delegate
            {
                if (_loading) return;
                ShowPanel();
                HighlightSelected();
            };
            var addBtn = Add(side, new RoundButton { Text = L.T("+ Add", "+ Adicionar"), Style = ButtonStyle.Accent }, 12, 430, 84, 30);
            addBtn.Click += delegate { AddPanel(); };
            var delBtn = Add(side, new RoundButton { Text = L.T("Remove", "Remover") }, 100, 430, 84, 30);
            delBtn.Click += delegate { RemovePanel(); };
            var keysBtn = Add(side, new RoundButton { Text = L.T("⌨  Shortcuts...", "⌨  Atalhos...") }, 12, 466, 172, 30);
            keysBtn.Click += delegate { OpenBindings(); };
            var coffee = Add(side, new RoundButton { Text = "☕  Buy me a coffee", Style = ButtonStyle.Coffee }, 12, 502, 172, 30);
            tips.SetToolTip(coffee, L.T("Support the project (opens buymeacoffee.com)", "Apoie o projeto (abre buymeacoffee.com)"));
            coffee.Click += delegate
            {
                try { System.Diagnostics.Process.Start("https://buymeacoffee.com/felipescarelli"); }
                catch (Exception) { }
            };

            // ---- Header: panel name, status chip, enabled
            _name = Add(this, new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 13f) }, mx - 2, 10, 10, 10);
            _chip = Add(this, new Chip(), mx + 120, 15, 100, 22);
            _enabled = Add(this, new Toggle { Text = L.T("Enabled", "Ativo") }, mx + mw - 112, 13, 112, 24);
            _enabled.CheckedChanged += delegate { Edit(delegate (PanelData p) { p.Enabled = _enabled.Checked; }); };

            // ---- Window
            var gWin = Add(this, new Card { Caption = L.T("Window", "Janela") }, mx, 46, mw, 150);
            _windows = Add(gWin, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 12, 36, 494, 24);
            _windows.DropDownWidth = 600;  // entries carry the window type and size
            _windows.SelectionChangeCommitted += delegate { PickWindow(); };
            var refresh = Add(gWin, new RoundButton { IconGlyph = "\uE72C" }, 514, 33, 30, 30);
            tips.SetToolTip(refresh, L.T("Refresh the window list", "Atualizar a lista de janelas"));
            refresh.Click += delegate { RefreshWindows(); };
            Muted(gWin, L.T("Title contains", "Título contém"), 12, 75, 92);
            _titleField = Add(gWin, new RoundField(), 104, 70, 230, 28);
            _title = _titleField.Box;
            Muted(gWin, L.T("Process", "Processo"), 344, 75, 58);
            _processField = Add(gWin, new RoundField(), 404, 70, 140, 28);
            _process = _processField.Box;
            foreach (var tb in new[] { _title, _process })
            {
                tb.Leave += delegate { TargetEdited(); };
                tb.KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { TargetEdited(); e.SuppressKeyPress = true; } };
            }
            Muted(gWin, L.T("Window type", "Tipo de janela"), 12, 113, 92);
            _kind = Add(gWin, new Segmented { Items = new[] { L.T("Any", "Qualquer"), "Overlay", L.T("Normal window", "Janela normal") } }, 104, 107, 250, 30);
            _kind.Width = _kind.PreferredWidth();
            _kind.SelectedIndexChanged += delegate { Edit(delegate (PanelData p) { p.WindowKind = KindValue(_kind.SelectedIndex); }); };
            tips.SetToolTip(_kind, L.T("For apps with several windows of the same name (e.g. a settings window and an overlay)",
                                       "Para apps com várias janelas de mesmo nome (ex.: janela de configuração e overlay)"));
            _cursor = Add(gWin, new Toggle { Text = L.T("Show mouse cursor", "Mostrar o cursor") }, 364, 110, 180, 24);
            _cursor.CheckedChanged += delegate { Edit(delegate (PanelData p) { p.ShowCursor = _cursor.Checked; }); };
            _panelControls.AddRange(new Control[] { _windows, _titleField, _processField, _enabled, _cursor, _kind });
            tips.SetToolTip(_windows, L.T("Pick a window, or a whole monitor (🖥)", "Escolha uma janela, ou um monitor inteiro (🖥)"));

            // ---- Position
            var gPos = Add(this, new Card { Caption = L.T("Position", "Posição") }, mx, 204, mw, 220);
            tips.SetToolTip(gPos, L.T("Hold a button to repeat", "Segure um botão para repetir"));
            _step = Add(gPos, new Segmented { Items = new[] { L.T("Fine", "Fino"), "Normal", L.T("Coarse", "Grosso") } }, 0, 7, 180, 28);
            _step.Width = _step.PreferredWidth();
            _step.Left = mw - 12 - _step.Width;
            _step.SelectedIndex = 1;
            var stepLabel = Muted(gPos, L.T("Step", "Passo"), _step.Left - 66, 12, 60);
            stepLabel.TextAlign = ContentAlignment.MiddleRight;

            const float move = 0.01f, size = 0.01f, dist = 0.02f, tilt = 2f;
            Centered(gPos, L.T("Move", "Mover"), 12, 40, 108);
            AddStep(gPos, "up", "▲", 49, 60, 34, 26, delegate (PanelData p, float k) { p.Y += move * k; });
            AddStep(gPos, "left", "◀", 12, 89, 34, 26, delegate (PanelData p, float k) { p.X -= move * k; });
            AddStep(gPos, "right", "▶", 86, 89, 34, 26, delegate (PanelData p, float k) { p.X += move * k; });
            AddStep(gPos, "down", "▼", 49, 118, 34, 26, delegate (PanelData p, float k) { p.Y -= move * k; });

            Centered(gPos, L.T("Size", "Tamanho"), 134, 40, 74);
            AddStep(gPos, "bigger", L.T("+ Bigger", "+ Maior"), 134, 64, 74, 34, delegate (PanelData p, float k) { p.Width += size * k; });
            AddStep(gPos, "smaller", L.T("− Smaller", "− Menor"), 134, 102, 74, 34, delegate (PanelData p, float k) { p.Width = Math.Max(0.05f, p.Width - size * k); });

            Centered(gPos, L.T("Distance", "Distância"), 218, 40, 74);
            AddStep(gPos, "nearer", L.T("Nearer", "Mais perto"), 218, 64, 74, 34, delegate (PanelData p, float k) { p.Z = Math.Min(-0.1f, p.Z + dist * k); });
            AddStep(gPos, "further", L.T("Further", "Mais longe"), 218, 102, 74, 34, delegate (PanelData p, float k) { p.Z -= dist * k; });

            Centered(gPos, L.T("Tilt / turn", "Inclinar / girar"), 300, 40, 120);
            AddStep(gPos, "tiltUp", "▲", 343, 60, 34, 26, delegate (PanelData p, float k) { p.Pitch -= tilt * k; });
            AddStep(gPos, "turnLeft", "↺", 306, 89, 34, 26, delegate (PanelData p, float k) { p.Yaw -= tilt * k; });
            AddStep(gPos, "turnRight", "↻", 380, 89, 34, 26, delegate (PanelData p, float k) { p.Yaw += tilt * k; });
            AddStep(gPos, "tiltDown", "▼", 343, 118, 34, 26, delegate (PanelData p, float k) { p.Pitch += tilt * k; });

            var recenter = Add(gPos, new RoundButton { Text = L.T("Recenter", "Recentralizar"), Style = ButtonStyle.Accent }, 426, 40, 118, 30);
            recenter.Click += delegate { RunAction("recenter"); };
            var recenterAll = Add(gPos, new RoundButton { Text = L.T("Recenter all", "Recentralizar todos") }, 426, 76, 118, 30);
            recenterAll.Click += delegate { RunAction("recenterAll"); };
            var reset = Add(gPos, new RoundButton { Text = L.T("Reset", "Posição padrão") }, 426, 112, 118, 30);
            tips.SetToolTip(reset, L.T("Back to the default position", "Volta para a posição padrão"));
            reset.Click += delegate { Edit(delegate (PanelData p) { p.X = 0; p.Y = -0.15f; p.Z = -0.7f; p.Yaw = 0; p.Pitch = 0; }); };
            _panelControls.AddRange(new Control[] { recenter, reset });

            _pose = Add(gPos, new Label { Font = new Font("Segoe UI", 8.25f), ForeColor = Theme.Muted }, 12, 159, 348, 18);
            _saveRecenter = Add(gPos, new Toggle { Text = L.T("Remember recenter", "Lembrar recentralização") }, 362, 155, 182, 24);
            tips.SetToolTip(_saveRecenter,
                L.T("On: recentering saves the position, and panels come back to the same spot next session.\nOff: recentering only lasts while the game is running.", "Ligado: ao recentralizar, a posição é salva e os painéis voltam ao mesmo lugar na próxima sessão.\nDesligado: a recentralização vale só enquanto o jogo estiver aberto."));
            _saveRecenter.CheckedChanged += delegate
            {
                if (_loading) return;
                _cfg.SaveRecenter = _saveRecenter.Checked;
                Save();
            };
            _returnFocus = Add(gPos, new Toggle { Text = L.T("Give focus back to the game", "Devolver o foco ao jogo") }, 362, 185, 182, 24);
            tips.SetToolTip(_returnFocus,
                L.T("On: after using these buttons, the game gets focus back. Overlays that hide while the game is in the background (e.g. Track Titan) stay visible.\nIn a fullscreen game the control app goes behind it.",
                    "Ligado: depois de usar estes botões, o foco volta para o jogo. Overlays que somem com o jogo em segundo plano (ex.: Track Titan) continuam visíveis.\nEm jogo de tela cheia, o app de controle vai para trás dele."));
            _returnFocus.CheckedChanged += delegate
            {
                if (_loading) return;
                _cfg.ReturnFocus = _returnFocus.Checked;
                Save();
            };
            // Hand focus back once the button is released (never mid-hold, which would stop the repeat).
            foreach (Control c in gPos.Controls)
            {
                if (c is RoundButton)
                    c.MouseUp += delegate (object s, MouseEventArgs e)
                    {
                        if (e.Button == MouseButtons.Left) BeginInvoke((MethodInvoker)ReturnFocusToGame);  // after Click runs
                    };
            }

            // ---- Appearance
            var gLook = Add(this, new Card { Caption = L.T("Appearance", "Aparência") }, mx, 432, mw, 128);
            Muted(gLook, L.T("Opacity", "Opacidade"), 12, 39, 72);
            _opacity = Add(gLook, new FlatSlider { Minimum = 10, Maximum = 100 }, 86, 35, 250, 24);
            _opacityLabel = Add(gLook, new Label { TextAlign = ContentAlignment.MiddleRight }, 338, 37, 44, 20);
            _opacity.ValueChanged += delegate
            {
                _opacityLabel.Text = _opacity.Value + "%";
                Edit(delegate (PanelData p) { p.Opacity = _opacity.Value / 100f; });
            };
            var fpsLabel = Muted(gLook, L.T("Updates/s", "Atualizações/s"), 386, 39, 92);
            fpsLabel.TextAlign = ContentAlignment.MiddleRight;
            _fps = Add(gLook, new NumericUpDown { Minimum = 5, Maximum = 90, Increment = 5, BorderStyle = BorderStyle.FixedSingle }, 484, 36, 60, 24);
            _fps.ValueChanged += delegate { Edit(delegate (PanelData p) { p.MaxFps = (int)_fps.Value; }); };
            tips.SetToolTip(_fps, L.T("How many times per second the panel image is refreshed. Lower = lighter on the game.", "Quantas vezes por segundo a imagem do painel é atualizada. Menos = mais leve para o jogo."));

            _chroma = Add(gLook, new Toggle { Text = L.T("Chroma key", "Remover fundo") }, 12, 66, 172, 24);
            _chroma.CheckedChanged += delegate { Edit(delegate (PanelData p) { p.ChromaKey = _chroma.Checked; }); };
            _color = Add(gLook, new RoundButton { Style = ButtonStyle.Swatch }, 188, 67, 30, 22);
            tips.SetToolTip(_color, L.T("Color to remove", "Cor a remover"));
            _color.Click += delegate { PickColor(); };
            Muted(gLook, L.T("Tolerance", "Tolerância"), 232, 69, 68);
            _tolerance = Add(gLook, new FlatSlider { Minimum = 1, Maximum = 60 }, 302, 66, 180, 24);
            _tolerance.ValueChanged += delegate { Edit(delegate (PanelData p) { p.KeyTolerance = _tolerance.Value / 100f; }); };
            _alpha = Add(gLook, new Toggle { Text = L.T("Use the window's own transparency", "Usar transparência da própria janela") }, 12, 96, 320, 24);
            _alpha.CheckedChanged += delegate { Edit(delegate (PanelData p) { p.UseWindowAlpha = _alpha.Checked; }); };
            _panelControls.AddRange(new Control[] { _opacity, _fps, _chroma, _color, _tolerance, _alpha });

            // ---- Footer
            var foot = Add(this, new Panel { BackColor = Theme.Side }, 0, 574, 780, 34);
            foot.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, 0, 0, foot.Width, 0);
            };
            _game = Add(foot, new Label { Font = new Font(Font, FontStyle.Bold) }, 14, 9, 480, 18);
            var version = Add(foot, new Label { Text = "v" + AppVersion.Text, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleRight }, 506, 8, 72, 18);
            var autostart = Add(foot, new Toggle { Text = L.T("Start with Windows", "Iniciar com o Windows"), Checked = AutoStart.Enabled }, 588, 5, 186, 24);
            tips.SetToolTip(autostart, L.T("Opens the app minimized to the tray when you sign in to Windows, so shortcuts work right away.", "Abre o app minimizado na bandeja ao entrar no Windows, para os atalhos já funcionarem."));
            autostart.CheckedChanged += delegate
            {
                try { AutoStart.Enabled = autostart.Checked; }
                catch (Exception ex) { _game.Text = L.T("Error: ", "Erro: ") + ex.Message; }
            };
            try { AutoStart.Refresh(); } catch (Exception) { }
        }

        // Sidebar row: name, status dot and a short detail line.
        PanelRow DescribePanel(object o)
        {
            var p = (PanelData)o;
            var row = new PanelRow { Name = p.DisplayName, Dot = DotKind.Idle };
            if (!p.Enabled) { row.Dot = DotKind.Off; row.Detail = L.T("disabled", "desativado"); return row; }
            int state, w, h, fps;
            if (_connected && _link.PanelStatus(p.Section, out state, out w, out h, out fps))
            {
                switch (state)
                {
                    case 3: row.Dot = DotKind.Ok; row.Detail = (p.WindowKind == "overlay" ? "overlay · " : "") + w + "×" + h; break;
                    case 1: row.Dot = DotKind.Wait; row.Detail = L.T("looking for the window…", "procurando a janela…"); break;
                    case 2: row.Dot = DotKind.Wait; row.Detail = L.T("starting capture…", "iniciando captura…"); break;
                    case 4: row.Detail = L.T("hidden (Ctrl+F12)", "escondido (Ctrl+F12)"); break;
                    default: row.Detail = ""; break;
                }
                return row;
            }
            row.Detail = p.Monitor.Length > 0 ? L.T("whole monitor", "monitor inteiro")
                       : (p.Process.Length > 0 ? p.Process : L.T("any process", "qualquer processo"));
            return row;
        }

        // Header: panel name + status chip.
        void UpdateHeader(PanelData p)
        {
            _name.Text = p != null ? p.DisplayName : L.T("No panel", "Nenhum painel");
            _chip.Left = _name.Right + 8;
            _chip.Visible = p != null;
            if (p == null) return;
            int state, w, h, fps;
            if (!p.Enabled) { _chip.Kind = ChipKind.Off; _chip.Text = L.T("Disabled", "Desativado"); }
            else if (!_connected) { _chip.Kind = ChipKind.Off; _chip.Text = L.T("Waiting for the game", "Aguardando o jogo"); }
            else if (!_link.PanelStatus(p.Section, out state, out w, out h, out fps)) { _chip.Kind = ChipKind.Wait; _chip.Text = L.T("Starting…", "Iniciando…"); }
            else if (state == 3) { _chip.Kind = ChipKind.Ok; _chip.Text = string.Format(L.T("● In VR · {0}×{1} · {2}/s", "● No VR · {0}×{1} · {2}/s"), w, h, fps); }
            else if (state == 4) { _chip.Kind = ChipKind.Off; _chip.Text = L.T("Hidden (Ctrl+F12)", "Escondido (Ctrl+F12)"); }
            else { _chip.Kind = ChipKind.Wait; _chip.Text = state == 2 ? L.T("Starting capture…", "Iniciando captura…") : L.T("Looking for the window…", "Procurando a janela…"); }
        }

        // ---------------- Data <-> UI
        void RefreshPanelList(PanelData select)
        {
            _loading = true;
            _list.Items.Clear();
            foreach (var p in _cfg.Panels) _list.Items.Add(p);
            if (select != null) _list.SelectedItem = select;
            else if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            _loading = false;
            ShowPanel();
        }

        void ShowPanel()
        {
            var p = Current;
            foreach (var c in _panelControls) c.Enabled = p != null;
            if (p == null) { _pose.Text = L.T("Add a panel to get started.", "Adicione um painel para começar."); UpdateHeader(null); return; }
            _loading = true;
            bool monitor = p.Monitor.Length > 0;
            _title.Text = monitor ? p.DisplayName : p.Window;
            _process.Text = monitor ? p.Monitor : p.Process;
            _titleField.Enabled = _processField.Enabled = _kind.Enabled = !monitor;
            _enabled.Checked = p.Enabled;
            _cursor.Checked = p.ShowCursor;
            _kind.SelectedIndex = KindIndex(p.WindowKind);
            _opacity.Value = Clamp((int)Math.Round(p.Opacity * 100), 10, 100);
            _opacityLabel.Text = _opacity.Value + "%";
            _fps.Value = Clamp(p.MaxFps, 5, 90);
            _chroma.Checked = p.ChromaKey;
            _alpha.Checked = p.UseWindowAlpha;
            _tolerance.Value = Clamp((int)Math.Round(p.KeyTolerance * 100), 1, 60);
            _color.SwatchColor = ParseColor(p.KeyColor);
            _windows.SelectedIndex = -1;
            _loading = false;
            ShowPose(p);
            UpdateStatus();
        }

        void ShowPose(PanelData p)
        {
            _pose.Text = string.Format(CultureInfo.InvariantCulture,
                L.T("X {0:0.00}  Y {1:0.00}  Dist {2:0.00} m  Width {3:0.00} m  Tilt {4:0}°  Turn {5:0}°", "X {0:0.00}  Y {1:0.00}  Dist {2:0.00} m  Larg {3:0.00} m  Incl {4:0}°  Giro {5:0}°"),
                p.X, p.Y, -p.Z, p.Width, -p.Pitch, p.Yaw);
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        // ---------------- Edits
        void Edit(Action<PanelData> change)
        {
            if (_loading) return;
            var p = Current;
            if (p == null) return;
            change(p);
            Commit(p);
        }

        void Commit(PanelData p)
        {
            ShowPose(p);
            UpdateHeader(p);
            Save();
            // Repaint the sidebar row: name and detail come from the panel itself (DescribePanel), so a
            // picked window shows up at once. (Items[i] is p, so comparing ToString() never saw a change.)
            int i = _list.Items.IndexOf(p);
            if (i >= 0) _list.Invalidate(_list.GetItemRectangle(i));
        }

        // Coalesced save: the first change is written at once, then at most one write every 50 ms
        // while changes keep coming (slider drags, held buttons); the last value is always written.
        readonly System.Windows.Forms.Timer _saveTimer = new System.Windows.Forms.Timer { Interval = 50 };
        bool _saveDirty, _saveTimerHooked;

        void Save()
        {
            if (!_saveTimerHooked)
            {
                _saveTimerHooked = true;
                _saveTimer.Tick += delegate
                {
                    if (_saveDirty) { _saveDirty = false; SaveNow(); }
                    else _saveTimer.Stop();
                };
            }
            if (_saveTimer.Enabled) { _saveDirty = true; return; }
            SaveNow();
            _saveTimer.Start();
        }

        void SaveNow()
        {
            try
            {
                _cfg.Save();
                _link.Poke();
            }
            catch (Exception ex)
            {
                _game.Text = L.T("Error saving: ", "Erro ao salvar: ") + ex.Message;
            }
        }

        void TargetEdited()
        {
            if (Current != null && Current.Monitor.Length > 0) return;
            Edit(delegate (PanelData p) { p.Window = _title.Text.Trim(); p.Process = _process.Text.Trim(); });
        }

        void PickWindow()
        {
            var w = _windows.SelectedItem as WinItem;
            if (w == null) return;
            if (w.Monitor != null)
            {
                Edit(delegate (PanelData p)
                {
                    p.Monitor = w.Monitor; p.Window = ""; p.Process = ""; p.WindowKind = "";
                    if (p.MaxFps == 30) p.MaxFps = 15;  // a whole monitor is a big copy: start lighter
                });
                ShowPanel();
                return;
            }
            // Only pin the window type when another window with the same name and process exists.
            string kind = "";
            foreach (object o in _windows.Items)
            {
                var x = o as WinItem;
                if (x != w && x.Title == w.Title && x.Process == w.Process && x.Overlay != w.Overlay)
                    kind = w.Overlay ? "overlay" : "window";
            }
            _title.Text = w.Title;
            _process.Text = w.Process == "?" ? "" : w.Process;
            _loading = true;
            _kind.SelectedIndex = KindIndex(kind);
            _loading = false;
            Edit(delegate (PanelData p) { p.Monitor = ""; p.Window = _title.Text.Trim(); p.Process = _process.Text.Trim(); p.WindowKind = kind; });
            ShowPanel();
        }

        static int KindIndex(string kind) { return kind == "overlay" ? 1 : (kind == "window" ? 2 : 0); }
        static string KindValue(int index) { return index == 1 ? "overlay" : (index == 2 ? "window" : ""); }

        void PickColor()
        {
            var p = Current;
            if (p == null) return;
            using (var dlg = new ColorDialog { Color = ParseColor(p.KeyColor), FullOpen = true })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _color.SwatchColor = dlg.Color;
                Edit(delegate (PanelData d) { d.KeyColor = string.Format("#{0:X2}{1:X2}{2:X2}", dlg.Color.R, dlg.Color.G, dlg.Color.B); });
            }
        }

        static Color ParseColor(string hex)
        {
            try
            {
                int v = Convert.ToInt32(hex.TrimStart('#'), 16);
                return Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
            }
            catch (Exception) { return Color.Black; }
        }

        void AddPanel()
        {
            var p = new PanelData { Section = _cfg.NewSectionName() };
            _cfg.Panels.Add(p);
            Save();
            RefreshPanelList(p);
            _windows.Focus();
            _windows.DroppedDown = true;
        }

        void RemovePanel()
        {
            var p = Current;
            if (p == null) return;
            if (MessageBox.Show(this, L.T("Remove panel \"", "Remover o painel \"") + p + "\"?", "XR Window Panels",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _cfg.Panels.Remove(p);
            Save();
            RefreshPanelList(null);
        }

        void RefreshWindows()
        {
            _windows.Items.Clear();
            foreach (var m in Monitors.List()) _windows.Items.Add(m);
            foreach (var w in Windows.List()) _windows.Items.Add(w);
        }

        // ---------------- Status from the layer
        void UpdateStatus()
        {
            string app;
            _connected = _link.Connected(out app);
            _game.Text = _connected
                ? L.T("● Connected · ", "● Conectado · ") + app
                : L.T("○ No VR game running the layer - changes are saved", "○ Nenhum jogo VR com a camada ativa - as alterações ficam salvas");
            _game.ForeColor = _connected ? Theme.Ok : Theme.Muted;
            UpdateHeader(Current);

            // Repaint the sidebar only when some panel's status changed (avoids flicker).
            var sb = new StringBuilder(_connected ? "1" : "0");
            foreach (var p in _cfg.Panels)
            {
                int state, w, h, fps;
                if (_connected && _link.PanelStatus(p.Section, out state, out w, out h, out fps))
                    sb.Append('|').Append(state).Append(',').Append(w).Append('x').Append(h);
                else sb.Append("|-");
            }
            string status = sb.ToString();
            if (status != _lastStatus) { _lastStatus = status; _list.Invalidate(); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_saveDirty) SaveNow();  // don't lose the last change
            if (_fgHook != IntPtr.Zero) Native.UnhookWinEvent(_fgHook);
            _saveTimer.Dispose();
            _link.Dispose();
            if (_poller != null) _poller.Dispose();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            base.OnFormClosed(e);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // One instance only (autostart + double-click would otherwise run two pollers).
            // Per data folder: a test copy with XRWP_DATA_DIR can run next to the installed app.
            string id = "Local\\XRWindowPanelsControl";
            string dataDir = Environment.GetEnvironmentVariable("XRWP_DATA_DIR");
            if (!string.IsNullOrEmpty(dataDir)) id += "_" + dataDir.ToLowerInvariant().GetHashCode().ToString("X8");
            bool created;
            using (var mutex = new Mutex(true, id, out created))
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_Show"))
            {
                if (!created)
                {
                    showEvent.Set();  // ask the running instance to come to the front
                    return;
                }
                try { Native.SetProcessDPIAware(); } catch (Exception) { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool tray = Array.IndexOf(args, AutoStart.TrayArg) >= 0;
                var form = new MainForm(tray);
                var listener = new Thread(delegate ()
                {
                    while (showEvent.WaitOne())
                    {
                        try { form.BeginInvoke((MethodInvoker)delegate { form.RestoreFromTray(); }); }
                        catch (Exception) { return; }  // form closed
                    }
                });
                listener.IsBackground = true;
                listener.Start();
                Application.Run(form);
            }
        }
    }

    // "Start with Windows": HKCU Run entry that starts the app minimized to the tray.
    static class AutoStart
    {
        public const string TrayArg = "--tray";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "XRWindowPanels";

        static string Command { get { return "\"" + Application.ExecutablePath + "\" " + TrayArg; } }

        public static bool Enabled
        {
            get
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(ValueName) != null;
            }
            set
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(ValueName, Command);
                    else k.DeleteValue(ValueName, false);
                }
            }
        }

        // Keep the entry pointing at this exe if the app was moved/reinstalled.
        public static void Refresh()
        {
            if (!Enabled) return;
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null && (k.GetValue(ValueName) as string) != Command) k.SetValue(ValueName, Command);
        }
    }
}
