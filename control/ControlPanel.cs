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
using System.Linq;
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
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool WritePrivateProfileString(string sec, string key, string value, string file);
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
        public string Name = "";                     // name chosen by the user ("" = from the window/page)
        public string Url = "";                      // web panel: page address
        public int WebWidth = 1280, WebHeight = 720;  // web panel: page size in pixels
        public int WebZoom = 100;                     // web panel: page zoom, %
        public string Camera = "";                    // camera panel: camera name
        public int CameraWidth = 1280, CameraHeight = 720, CameraFps = 60;
        public int CropLeft, CropTop, CropRight, CropBottom;  // % cut from each edge
        public bool Mirror, Flip;
        public string Mask = "";                      // camera panel: polygon crop "x,y;x,y;..." (0..1 of the camera image)
        public int MaskFeather;                       // soft edge of the polygon, camera pixels
        public bool WheelFollow;                      // the polygon turns with the steering wheel
        public float WheelPivotX = -1, WheelPivotY = -1;  // center it turns around (0..1 of the camera image, -1 = polygon center)
        public int WheelRange = 900;                  // wheel rotation lock to lock, degrees
        public bool WheelInvert;
        public int WheelDelay = 80;                   // camera delay, ms
        public int ShowWhen;                          // 0 always, 1 looking down, 2 hold shortcut, 3 either
        public int LookDownDeg = 25;
        public bool KeepPlace;                        // copied panel: shares the other panels' center instead of appearing in front of the head

        public bool IsCamera { get { return Camera.Length > 0 && !IsWeb; } }

        // A web panel captures the control app's own browser window for this panel.
        public bool IsWeb { get { return WebPage.IsHostTitle(Window); } }

        public string DisplayName
        {
            get
            {
                if (Name.Length > 0) return Name;
                if (IsWeb)
                {
                    string u = WebPage.Short(Url);
                    return u.Length > 0 ? u : L.T("(type the address)", "(digite o endereço)");
                }
                if (Monitor.Length > 0) return Monitors.Label(Monitor);
                if (IsCamera) return Camera;
                return Window.Length > 0 ? Window : (Process.Length > 0 ? Process : L.T("(pick a window)", "(escolha uma janela)"));
            }
        }

        public override string ToString()
        {
            return (Enabled ? "" : "[off] ") + DisplayName;
        }

        public PanelData Clone() { return (PanelData)MemberwiseClone(); }

        // Shows the same window, page, monitor or camera (with the same name in the list).
        public bool SameSource(PanelData o)
        {
            if (DisplayName != o.DisplayName || IsWeb != o.IsWeb) return false;
            if (IsWeb) return Url == o.Url;
            return Window == o.Window && Process == o.Process && WindowKind == o.WindowKind && Monitor == o.Monitor && Camera == o.Camera;
        }
    }

    // A named set of panels. The default profile lives in config.ini; the others in
    // profiles\<Name>.ini with a [Profile] Match= list of games that pick it automatically.
    class Profile
    {
        public string Name = "";   // "" = default profile (config.ini)
        public string Match = "";  // "game.exe;other.exe"
        public readonly List<PanelData> Panels = new List<PanelData>();
        public bool IsDefault { get { return Name.Length == 0; } }
        public string Label { get { return IsDefault ? L.T("Default", "Padrão") : Name; } }
        public override string ToString() { return Label; }

        public bool MatchesGame(string exe)
        {
            string e = StripExe(exe);
            foreach (string part in Match.Split(';', ','))
            {
                string m = StripExe(part.Trim().Trim('"'));
                if (m.Length > 0 && string.Equals(m, e, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        static string StripExe(string s)
        {
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 4) : s;
        }
    }

    class ConfigFile
    {
        public readonly string Path, Dir, ProfilesDir;
        public readonly Profile Default = new Profile();
        public readonly List<Profile> Profiles = new List<Profile>();  // the others, sorted by name
        public Profile Current;  // the profile being edited
        public List<PanelData> Panels { get { return Current.Panels; } }

        public int RecenterAll, ToggleAll, SelectSeq;
        public bool SaveRecenter;  // remember recenter positions across game sessions
        public bool ReturnFocus;   // control app only: hand focus back to the game after the position buttons
        public ushort WheelVid, WheelPid, WheelAxis;  // steering wheel for camera crops (0 = automatic)
        public string Selected;  // section highlighted in VR after SelectSeq changes
        public string Pinned = "";  // [Control] Profile=: "" = by game, "*" = default, else a profile name
        public readonly List<string> KnownGames = new List<string>();  // [Control] Games=: games seen with the layer

        public ConfigFile()
        {
            // XRWP_DATA_DIR: optional override (tests / portable setups), same as the layer.
            string dir = Environment.GetEnvironmentVariable("XRWP_DATA_DIR");
            if (string.IsNullOrEmpty(dir))
                dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XRWindowPanels");
            Directory.CreateDirectory(dir);
            Dir = dir;
            Path = System.IO.Path.Combine(dir, "config.ini");
            ProfilesDir = System.IO.Path.Combine(dir, "profiles");
            Current = Default;
        }

        public IEnumerable<Profile> All
        {
            get { yield return Default; foreach (var p in Profiles) yield return p; }
        }

        public Profile Find(string name)
        {
            if (string.IsNullOrEmpty(name) || name == "*") return Default;
            foreach (var p in Profiles) if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        public string ProfilePath(Profile p)
        {
            return p.IsDefault ? Path : System.IO.Path.Combine(ProfilesDir, p.Name + ".ini");
        }

        static string Read(string file, string sec, string key, string def)
        {
            var sb = new StringBuilder(1024);
            Native.GetPrivateProfileString(sec, key, def, sb, sb.Capacity, file);
            return sb.ToString();
        }
        static float ReadF(string file, string sec, string key, float def)
        {
            string s = Read(file, sec, key, "").Replace(',', '.');
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }
        static int ReadI(string file, string sec, string key, int def)
        {
            int v;
            return int.TryParse(Read(file, sec, key, ""), out v) ? v : def;
        }
        static bool ReadB(string file, string sec, string key, bool def)
        {
            string s = Read(file, sec, key, "");
            if (s.Length == 0) return def;
            char c = char.ToLowerInvariant(s[0]);
            return c == '1' || c == 't' || c == 's';
        }

        public void Load()
        {
            Default.Panels.Clear();
            Profiles.Clear();
            Current = Default;
            if (!File.Exists(Path))
            {
                // First run: start with the control app itself as a panel, so it can be used from inside VR.
                Default.Panels.Add(new PanelData
                {
                    Section = "Panel1", Window = "XR Window Panels", Process = "XRWindowPanelsControl.exe",
                    ShowCursor = true, X = 0.4f, Y = -0.1f, Z = -0.6f, Yaw = -30f, Width = 0.4f
                });
                Save();
                return;
            }
            RecenterAll = ReadI(Path, "Control", "RecenterAll", 0);
            ToggleAll = ReadI(Path, "Control", "ToggleAll", 0);
            SelectSeq = ReadI(Path, "Control", "SelectSeq", 0);
            SaveRecenter = ReadB(Path, "Control", "SaveRecenter", false);
            ReturnFocus = ReadB(Path, "Control", "ReturnFocus", false);
            WheelVid = WheelPid = WheelAxis = 0;
            var wd = Read(Path, "Control", "WheelDevice", "").Split(':');
            ushort wv, wp;
            if (wd.Length == 2 && ushort.TryParse(wd[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out wv) &&
                ushort.TryParse(wd[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out wp)) { WheelVid = wv; WheelPid = wp; }
            WheelAxis = (ushort)Math.Max(0, Math.Min(0x37, ReadI(Path, "Control", "WheelAxis", 0)));
            Wheel.Vid = WheelVid; Wheel.Pid = WheelPid; Wheel.Usage = WheelAxis;
            Pinned = Read(Path, "Control", "Profile", "");
            KnownGames.Clear();
            foreach (string g in Read(Path, "Control", "Games", "").Split(';'))
                if (g.Trim().Length > 0) KnownGames.Add(g.Trim());
            ReadPanels(Path, Default.Panels);

            if (Directory.Exists(ProfilesDir))
            {
                foreach (string f in Directory.GetFiles(ProfilesDir, "*.ini"))
                {
                    if (!f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) continue;  // "*.ini" also matches "*.inix"
                    var p = new Profile { Name = System.IO.Path.GetFileNameWithoutExtension(f) };
                    p.Match = Read(f, "Profile", "Match", "");
                    ReadPanels(f, p.Panels);
                    Profiles.Add(p);
                }
                SortProfiles();
            }
            if (Pinned.Length > 0 && Pinned != "*" && Find(Pinned) == null) Pinned = "";  // pinned profile is gone
        }

        void SortProfiles()
        {
            Profiles.Sort(delegate (Profile a, Profile b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
        }

        static void ReadPanels(string file, List<PanelData> list)
        {
            var buf = new char[32768];
            int n = Native.GetPrivateProfileSectionNames(buf, buf.Length, file);
            foreach (string sec in new string(buf, 0, n).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!sec.StartsWith("Panel", StringComparison.OrdinalIgnoreCase)) continue;
                var p = new PanelData();
                p.Section = sec;
                p.Name = Read(file, sec, "Name", "");
                p.Window = Read(file, sec, "Window", "");
                p.Process = Read(file, sec, "Process", "");
                p.Enabled = ReadB(file, sec, "Enabled", true);
                p.ShowCursor = ReadB(file, sec, "ShowCursor", false);
                p.WindowKind = Read(file, sec, "WindowKind", "").ToLowerInvariant();
                p.Monitor = Read(file, sec, "Monitor", "");
                p.X = ReadF(file, sec, "X", p.X); p.Y = ReadF(file, sec, "Y", p.Y); p.Z = ReadF(file, sec, "Z", p.Z);
                p.Yaw = ReadF(file, sec, "Yaw", 0); p.Pitch = ReadF(file, sec, "Pitch", 0);
                p.Width = ReadF(file, sec, "Width", p.Width);
                p.Opacity = ReadF(file, sec, "Opacity", 1);
                p.UseWindowAlpha = ReadB(file, sec, "UseWindowAlpha", false);
                p.ChromaKey = ReadB(file, sec, "ChromaKey", false);
                p.KeyColor = Read(file, sec, "KeyColor", "#000000");
                p.KeyTolerance = ReadF(file, sec, "KeyTolerance", 0.1f);
                p.MaxFps = ReadI(file, sec, "MaxFps", 30);
                p.RecenterSeq = ReadI(file, sec, "RecenterSeq", 0);
                p.Url = Read(file, sec, "Url", "");
                p.WebWidth = ReadI(file, sec, "WebWidth", 1280);
                p.WebHeight = ReadI(file, sec, "WebHeight", 720);
                p.WebZoom = ReadI(file, sec, "WebZoom", 100);
                p.Camera = Read(file, sec, "Camera", "");
                p.CameraWidth = ReadI(file, sec, "CameraWidth", 1280);
                p.CameraHeight = ReadI(file, sec, "CameraHeight", 720);
                p.CameraFps = ReadI(file, sec, "CameraFps", 60);
                p.CropLeft = ReadI(file, sec, "CropLeft", 0);
                p.CropTop = ReadI(file, sec, "CropTop", 0);
                p.CropRight = ReadI(file, sec, "CropRight", 0);
                p.CropBottom = ReadI(file, sec, "CropBottom", 0);
                p.Mirror = ReadB(file, sec, "Mirror", false);
                p.Flip = ReadB(file, sec, "Flip", false);
                p.Mask = Read(file, sec, "Mask", "");
                p.MaskFeather = ReadI(file, sec, "MaskFeather", 0);
                p.WheelFollow = ReadB(file, sec, "WheelFollow", false);
                var piv = Read(file, sec, "WheelPivot", "").Split(',');
                float px, py;
                if (piv.Length == 2 && float.TryParse(piv[0], NumberStyles.Float, CultureInfo.InvariantCulture, out px) &&
                    float.TryParse(piv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out py)) { p.WheelPivotX = px; p.WheelPivotY = py; }
                p.WheelRange = ReadI(file, sec, "WheelRange", 900);
                p.WheelInvert = ReadB(file, sec, "WheelInvert", false);
                p.WheelDelay = ReadI(file, sec, "WheelDelay", 80);
                p.ShowWhen = ReadI(file, sec, "ShowWhen", 0);
                p.LookDownDeg = ReadI(file, sec, "LookDownDeg", 25);
                p.KeepPlace = ReadB(file, sec, "KeepPlace", false);
                list.Add(p);
            }
        }

        static string F(float v) { return v.ToString("0.####", CultureInfo.InvariantCulture); }

        static void WritePanels(StringBuilder sb, List<PanelData> panels)
        {
            foreach (var p in panels)
            {
                sb.AppendLine();
                sb.AppendLine("[" + p.Section + "]");
                if (p.Name.Length > 0) sb.AppendLine("Name=" + p.Name);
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
                if (p.IsWeb)
                {
                    sb.AppendLine("Url=" + p.Url);
                    sb.AppendLine("WebWidth=" + p.WebWidth);
                    sb.AppendLine("WebHeight=" + p.WebHeight);
                    sb.AppendLine("WebZoom=" + p.WebZoom);
                }
                if (p.IsCamera)
                {
                    sb.AppendLine("Camera=" + p.Camera);
                    sb.AppendLine("CameraWidth=" + p.CameraWidth);
                    sb.AppendLine("CameraHeight=" + p.CameraHeight);
                    sb.AppendLine("CameraFps=" + p.CameraFps);
                }
                if (p.CropLeft != 0 || p.CropTop != 0 || p.CropRight != 0 || p.CropBottom != 0)
                {
                    sb.AppendLine("CropLeft=" + p.CropLeft);
                    sb.AppendLine("CropTop=" + p.CropTop);
                    sb.AppendLine("CropRight=" + p.CropRight);
                    sb.AppendLine("CropBottom=" + p.CropBottom);
                }
                if (p.Mirror) sb.AppendLine("Mirror=1");
                if (p.Flip) sb.AppendLine("Flip=1");
                if (p.IsCamera && p.Mask.Length > 0)
                {
                    sb.AppendLine("Mask=" + p.Mask);
                    if (p.MaskFeather > 0) sb.AppendLine("MaskFeather=" + p.MaskFeather);
                    if (p.WheelFollow)
                    {
                        sb.AppendLine("WheelFollow=1");
                        if (p.WheelPivotX >= 0 && p.WheelPivotY >= 0) sb.AppendLine("WheelPivot=" + F(p.WheelPivotX) + "," + F(p.WheelPivotY));
                        sb.AppendLine("WheelRange=" + p.WheelRange);
                        if (p.WheelInvert) sb.AppendLine("WheelInvert=1");
                        sb.AppendLine("WheelDelay=" + p.WheelDelay);
                    }
                }
                if (p.ShowWhen != 0)
                {
                    sb.AppendLine("ShowWhen=" + p.ShowWhen);
                    sb.AppendLine("LookDownDeg=" + p.LookDownDeg);
                }
                if (p.KeepPlace) sb.AppendLine("KeepPlace=1");
            }
        }

        // Writes config.ini ([Control] + the default profile) and, when another profile is being
        // edited, that profile's file too.
        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("; XR Window Panels - written by XRWindowPanelsControl.exe");
            sb.AppendLine("; In-game shortcuts: Ctrl+F12 show/hide, Ctrl+F11 recenter all.");
            sb.AppendLine("; Panels below are the default profile; other profiles are in the profiles folder.");
            sb.AppendLine();
            sb.AppendLine("[Control]");
            sb.AppendLine("RecenterAll=" + RecenterAll);
            sb.AppendLine("ToggleAll=" + ToggleAll);
            sb.AppendLine("SelectSeq=" + SelectSeq);
            sb.AppendLine("Selected=" + (Selected ?? ""));
            sb.AppendLine("SaveRecenter=" + (SaveRecenter ? 1 : 0));
            sb.AppendLine("ReturnFocus=" + (ReturnFocus ? 1 : 0));
            if (WheelVid != 0)
            {
                sb.AppendLine("WheelDevice=" + WheelVid.ToString("X4") + ":" + WheelPid.ToString("X4"));
                sb.AppendLine("WheelAxis=" + WheelAxis);
            }
            sb.AppendLine("Profile=" + Pinned);
            sb.AppendLine("Games=" + string.Join(";", KnownGames.ToArray()));
            WritePanels(sb, Default.Panels);
            if (!Current.IsDefault) SaveProfile(Current);  // before config.ini: the layer reloads on its change
            WriteAtomic(Path, sb.ToString());
        }

        public void SaveProfile(Profile p)
        {
            var sb = new StringBuilder();
            sb.AppendLine("; XR Window Panels profile - written by XRWindowPanelsControl.exe");
            sb.AppendLine("; Match: games (executable names, separated by ;) that use this profile automatically.");
            sb.AppendLine();
            sb.AppendLine("[Profile]");
            sb.AppendLine("Match=" + p.Match);
            WritePanels(sb, p.Panels);
            Directory.CreateDirectory(ProfilesDir);
            WriteAtomic(ProfilePath(p), sb.ToString());
        }

        // Write a temp file and swap it in, so the layer never reads a half-written file.
        static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, Encoding.Unicode);  // UTF-16 + BOM
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                    break;
                }
                catch (IOException)
                {
                    if (attempt >= 10) throw;
                    Thread.Sleep(15);
                }
            }
        }

        public string NewSectionName() { return NewSectionName(Current); }

        static string NewSectionName(Profile profile)
        {
            int max = 0;
            foreach (var p in profile.Panels)
            {
                int n;
                if (int.TryParse(p.Section.Substring(5), out n) && n > max) max = n;
            }
            return "Panel" + (max + 1);
        }

        // ---- Panels from one profile to another

        // The layer keeps recentered positions in anchors.ini, one section per profile and panel.
        string AnchorKey(Profile p, string section) { return (p.IsDefault ? "" : p.Name + "|") + section; }

        void CopyAnchor(string from, string to)
        {
            string file = System.IO.Path.Combine(Dir, "anchors.ini");
            if (from == to || !File.Exists(file)) return;
            Native.WritePrivateProfileString(to, null, null, file);  // left behind by a removed panel
            if (Read(file, from, "Space", "").Length == 0) return;
            foreach (string key in new[] { "Space", "X", "Y", "Z", "Yaw" })
                Native.WritePrivateProfileString(to, key, Read(file, from, key, ""), file);
        }

        // Copies a panel with everything it has, position included. replace: a panel of "to" that
        // gives its place to the copy (null = one more panel).
        public PanelData CopyPanel(PanelData panel, Profile from, Profile to, PanelData replace)
        {
            var p = panel.Clone();
            if (replace != null) { p.Section = replace.Section; p.RecenterSeq = replace.RecenterSeq; }
            else
            {
                if (to.Panels.Exists(delegate (PanelData x) { return string.Equals(x.Section, p.Section, StringComparison.OrdinalIgnoreCase); }))
                    p.Section = NewSectionName(to);
                p.RecenterSeq = 0;
            }
            p.KeepPlace = true;
            if (p.IsWeb) p.Window = WebPage.TitleFor(p.Section);  // its own browser window
            if (p.IsCamera)
            {
                // Panels with the same camera share its format.
                var same = to.Panels.Find(delegate (PanelData x) { return x != replace && x.IsCamera && string.Equals(x.Camera, p.Camera, StringComparison.OrdinalIgnoreCase); });
                if (same != null) { p.CameraWidth = same.CameraWidth; p.CameraHeight = same.CameraHeight; p.CameraFps = same.CameraFps; }
            }
            CopyAnchor(AnchorKey(from, panel.Section), AnchorKey(to, p.Section));
            if (replace != null) to.Panels[to.Panels.IndexOf(replace)] = p;
            else to.Panels.Add(p);
            if (!to.IsDefault) SaveProfile(to);  // the default profile is written by Save()
            return p;
        }

        // ---- Profile management

        // null when the name is fine, otherwise the reason it can't be used.
        public string CheckName(string name, Profile except)
        {
            if (name.Length == 0) return L.T("Type a name.", "Digite um nome.");
            if (name == "*" || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(".") || name.Contains("|"))
                return L.T("The name can't contain \\ / : * ? \" < > |", "O nome não pode ter \\ / : * ? \" < > |");
            foreach (var p in All)
                if (p != except && string.Equals(p.Label, name, StringComparison.OrdinalIgnoreCase))
                    return L.T("There is already a profile with this name.", "Já existe um perfil com esse nome.");
            return null;
        }

        public Profile CreateProfile(string name, string match, Profile copyFrom)
        {
            var p = new Profile { Name = name, Match = match };
            if (copyFrom != null)
                foreach (var panel in copyFrom.Panels)
                {
                    p.Panels.Add(panel.Clone());
                    CopyAnchor(AnchorKey(copyFrom, panel.Section), AnchorKey(p, panel.Section));
                }
            SaveProfile(p);
            Profiles.Add(p);
            SortProfiles();
            return p;
        }

        public void RenameProfile(Profile p, string name)
        {
            File.Move(ProfilePath(p), System.IO.Path.Combine(ProfilesDir, name + ".ini"));
            if (string.Equals(Pinned, p.Name, StringComparison.OrdinalIgnoreCase)) Pinned = name;
            var renamed = new Profile { Name = name };
            foreach (var panel in p.Panels) CopyAnchor(AnchorKey(p, panel.Section), AnchorKey(renamed, panel.Section));
            p.Name = name;
            SortProfiles();
        }

        public void DeleteProfile(Profile p)
        {
            File.Delete(ProfilePath(p));
            Profiles.Remove(p);
            if (string.Equals(Pinned, p.Name, StringComparison.OrdinalIgnoreCase)) Pinned = "";
            if (Current == p) Current = Default;
        }

        // The profile the layer would pick for this game (same rules as src/config.cpp).
        public Profile ProfileFor(string exe)
        {
            if (Pinned == "*") return Default;
            if (Pinned.Length > 0) { var pinned = Find(Pinned); if (pinned != null) return pinned; }
            if (!string.IsNullOrEmpty(exe))
                foreach (var p in Profiles) if (p.MatchesGame(exe)) return p;
            return Default;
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

        // Version 3 layers show "hold to show" panels while this is set.
        public void SetHoldShow(bool held)
        {
            if (!Open() || _view.ReadUInt32(0) != Magic || _view.ReadUInt32(4) < 3) return;
            _view.Write(1568, held ? 1 : 0);
        }

        // Version 4 layers save a picture of a camera panel in <data folder>\camera_snapshot.bmp.
        public bool RequestSnapshot(string section)
        {
            if (!Open() || _view.ReadUInt32(0) != Magic || _view.ReadUInt32(4) < 4 || _view.Capacity < 1576 + 64) return false;
            var chars = new char[32];
            for (int i = 0; i < 31 && i < section.Length; i++) chars[i] = section[i];
            _view.WriteArray(1576, chars, 0, 32);
            Thread.MemoryBarrier();
            _view.Write(1572, _view.ReadInt32(1572) + 1);
            return true;
        }

        // Version 5 layers turn camera crops with the steering wheel. time: Stopwatch timestamp (QPC).
        public void WriteWheel(float pos, long time)
        {
            if (_view == null || _view.Capacity < 1652 || _view.ReadUInt32(0) != Magic || _view.ReadUInt32(4) < 5) return;
            _view.Write(1648, pos);
            Thread.MemoryBarrier();
            _view.Write(1640, time);
        }

        // Version 2 layers report the profile they use. name "" = default profile.
        public bool ActiveProfile(out string name, out bool pinned)
        {
            name = ""; pinned = false;
            if (_view == null || _view.ReadUInt32(4) < 2 || _view.Capacity < 1568) return false;
            name = ReadString(1436, 64);
            pinned = _view.ReadInt32(1564) != 0;
            return true;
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
        public bool Overlay, Minimized;
        public int Width, Height;
        public string Monitor;  // set for a whole-monitor entry
        public bool Primary;
        public bool Web;        // the "web page" entry
        public bool Camera;     // the "camera" entry
        public override string ToString()
        {
            if (Web) return L.T("🌐  Web page (address)…", "🌐  Página web (endereço)…");
            if (Camera) return L.T("📷  Camera (webcam)…", "📷  Câmera (webcam)…");
            if (Monitor != null)
                return "🖥  " + Title + "   · " + Width + "x" + Height + (Primary ? L.T("   · primary", "   · principal") : "");
            return Title + "   [" + Process + "]   · " + (Overlay ? "overlay" : L.T("window", "janela")) + " " + Width + "x" + Height;
        }
    }

    // Cameras connected now (names as Windows shows them, which is what the layer matches).
    static class Cameras
    {
        public static List<string> List()
        {
            var list = new List<string>();
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher(
                    "SELECT Name, Status FROM Win32_PnPEntity WHERE PNPClass = 'Camera' OR PNPClass = 'Image'"))
                {
                    foreach (System.Management.ManagementObject o in q.Get())
                    {
                        string name = o["Name"] as string, status = o["Status"] as string;
                        if (!string.IsNullOrEmpty(name) && status == "OK" && !list.Contains(name)) list.Add(name);
                    }
                }
            }
            catch (Exception) { }
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }
    }

    class CamFormat
    {
        public int W, H, Fps;
        public override string ToString() { return W + "×" + H + " · " + Fps + " fps"; }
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
                if (title == "Program Manager" || WebPage.IsHostTitle(title)) return true;
                Native.RECT r;
                Native.GetWindowRect(h, out r);
                list.Add(new WinItem { Title = title, Process = ProcessName(pid), Overlay = Native.IsOverlay(h), Minimized = Native.IsIconic(h),
                                       Width = r.Right - r.Left, Height = r.Bottom - r.Top });
                return true;
            }, IntPtr.Zero);
            list.Sort(delegate (WinItem a, WinItem b) { return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase); });
            return list;
        }

        static string ProcessName(uint pid)
        {
            string path = ProcessPath(pid);
            return path != null ? System.IO.Path.GetFileName(path) : "?";
        }

        public static string ProcessPath(uint pid)
        {
            IntPtr h = Native.OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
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
        RoundField _titleField, _processField, _urlField;
        NumericUpDown _webW, _webH, _webZoom;
        readonly List<Control> _camMode = new List<Control>();
        ComboBox _camList, _camFormat, _showWhen;
        NumericUpDown _lookDeg;
        RoundButton _cropBtn;
        Label _cropInfo;
        CropEditor _cropEditor;
        bool _cropIsNew;  // the panel was made by AddCrop: Cancel removes it again
        PanelData _cropPanel;     // panel being cropped
        string _cropOldMask; int _cropOldFeather, _cropOldL, _cropOldT, _cropOldR, _cropOldB;
        bool _cropOldWheel, _cropOldInvert; float _cropOldPivX, _cropOldPivY; int _cropOldRange, _cropOldDelay;
        static string DetectFailed { get { return L.T("No axis moved: click Detect wheel and turn the wheel a quarter turn", "Nenhum eixo se mexeu: clique em Detectar volante e gire o volante um quarto de volta"); } }
        int _cropPictureSeq;      // ignores pictures from an earlier request
        Toggle _mirror, _flip;
        RoundButton _showPage, _rename;
        readonly List<Control> _windowMode = new List<Control>(), _webMode = new List<Control>();
        WebHosts _webHosts;
        string _previewSection;          // web panel shown on the monitor (to log in, check the page)
        bool _connected;
        ComboBox _profiles;
        Label _profileInfo;
        string _gameExe = "";            // connected game, "" when none
        string _gameProfile;             // profile the layer reports (null = unknown / not connected)
        bool _gamePinned;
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
            ClientSize = new Size(780, 638);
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
            _cfg.Current = _cfg.ProfileFor("");
            RefreshProfiles();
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

            // Steering wheel for camera crops that turn with it
            Wheel.Init();
            Wheel.Moved += delegate
            {
                if (_connected) _link.WriteWheel(Wheel.Pos, Wheel.Time);
                if (_cropEditor != null) _cropEditor.SetWheel(Wheel.Pos, true);
            };
            Wheel.Detected += delegate (string name)
            {
                if (name != null)
                {
                    _cfg.WheelVid = Wheel.Vid; _cfg.WheelPid = Wheel.Pid; _cfg.WheelAxis = Wheel.Usage;
                    _cfg.Save();
                }
                if (_cropEditor != null) _cropEditor.SetWheelDevice(Wheel.DeviceName(), name == null ? DetectFailed : null);
            };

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
            if (_cropEditor != null && (id == "nextPanel" || id == "prevPanel" || id == "nextProfile")) return;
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
                case "nextProfile": CycleProfile(); break;
                case "holdShow": _link.SetHoldShow(true); break;
                case "holdShow:up": _link.SetHoldShow(false); break;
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
            if (p == null || (_connected && !LiveEditing)) return;  // that section belongs to another profile in VR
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

        // ---------------- Profiles

        // True when the profile on screen is the one the game is using (or no game is connected).
        bool LiveEditing { get { return _connected && (_gameProfile == null || _gameProfile == _cfg.Current.Name); } }

        bool IsPinned(Profile p)
        {
            return p.IsDefault ? _cfg.Pinned == "*" : string.Equals(_cfg.Pinned, p.Name, StringComparison.OrdinalIgnoreCase);
        }

        void RefreshProfiles()
        {
            bool was = _loading;
            _loading = true;
            _profiles.Items.Clear();
            foreach (var p in _cfg.All) _profiles.Items.Add(p);
            _profiles.SelectedItem = _cfg.Current;
            _loading = was;
            UpdateProfileInfo();
        }

        void EditProfile(Profile p)
        {
            if (_saveDirty) { _saveDirty = false; SaveNow(); }  // the last change belongs to the previous profile
            _cfg.Current = p;
            RefreshProfiles();
            RefreshPanelList(null);
        }

        void ReloadFromDisk()
        {
            if (_saveDirty) { _saveDirty = false; SaveNow(); }
            string name = _cfg.Current.Name;
            _cfg.Load();
            _cfg.Current = _cfg.Find(name) ?? _cfg.Default;
            RefreshProfiles();
            RefreshPanelList(null);
        }

        void UpdateProfileInfo()
        {
            if (_profileInfo == null) return;
            var p = _cfg.Current;
            string rule = IsPinned(p) ? L.T("Pinned: used in every game", "Fixo: usado em todos os jogos")
                        : p.IsDefault ? L.T("For games without a profile", "Para jogos sem perfil")
                        : p.Match.Length > 0 ? L.T("Games: ", "Jogos: ") + p.Match.Replace(";", "; ")
                        : L.T("No game set (⋯ › Games)", "Nenhum jogo definido (⋯ › Jogos)");
            string status = "";
            bool live = false;
            if (_gameProfile != null)
            {
                live = _gameProfile == p.Name;
                if (live) status = L.T("● In use in the game", "● Em uso no jogo");
                else
                {
                    var g = _cfg.Find(_gameProfile);
                    status = L.T("○ The game uses: ", "○ O jogo usa: ") + (g != null ? g.Label : _gameProfile);
                }
            }
            string text = status.Length > 0 ? status + "\n" + rule : rule;
            if (_profileInfo.Text != text) _profileInfo.Text = text;
            _profileInfo.ForeColor = live ? Theme.Ok : Theme.Muted;
        }

        void ShowProfileMenu(Control anchor)
        {
            var p = _cfg.Current;
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("New profile...", "Novo perfil..."), null, delegate { NewProfile(); });
            var games = menu.Items.Add(L.T("Games for this profile...", "Jogos deste perfil..."), null, delegate { EditGames(); });
            var rename = menu.Items.Add(L.T("Rename...", "Renomear..."), null, delegate { RenameProfile(); });
            var delete = menu.Items.Add(L.T("Delete", "Excluir"), null, delegate { DeleteProfile(); });
            games.Enabled = rename.Enabled = delete.Enabled = !p.IsDefault;
            menu.Items.Add(new ToolStripSeparator());
            var auto = new ToolStripMenuItem(L.T("Choose by game (automatic)", "Escolher pelo jogo (automático)")) { Checked = _cfg.Pinned.Length == 0 };
            auto.Click += delegate { _cfg.Pinned = ""; Save(); UpdateProfileInfo(); };
            var pin = new ToolStripMenuItem(string.Format(L.T("Use \"{0}\" in every game", "Usar \"{0}\" em todos os jogos"), p.Label)) { Checked = IsPinned(p) };
            pin.Click += delegate { _cfg.Pinned = p.IsDefault ? "*" : p.Name; Save(); UpdateProfileInfo(); };
            menu.Items.Add(auto);
            menu.Items.Add(pin);
            menu.Closed += delegate { BeginInvoke((MethodInvoker)menu.Dispose); };
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        // A running game that no profile picks yet: offered when creating a profile.
        string UnmatchedGame()
        {
            if (_gameExe.Length == 0) return null;
            foreach (var p in _cfg.Profiles) if (p.MatchesGame(_gameExe)) return null;
            return _gameExe;
        }

        void NewProfile()
        {
            string game = UnmatchedGame();
            string suggestion = game != null ? System.IO.Path.GetFileNameWithoutExtension(game) : "";
            if (_cfg.CheckName(suggestion, null) != null) suggestion = "";
            using (var f = new PromptForm(L.T("New profile", "Novo perfil"), L.T("Profile name", "Nome do perfil"), suggestion))
            {
                CheckBox useGame = game != null ? f.AddCheck(string.Format(L.T("Use automatically with {0}", "Usar automaticamente com {0}"), game), true) : null;
                CheckBox copy = f.AddCheck(string.Format(L.T("Start with a copy of the panels of \"{0}\"", "Começar com uma cópia dos painéis de \"{0}\""), _cfg.Current.Label), true);
                f.Check = delegate (string n) { return _cfg.CheckName(n, null); };
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Profile p;
                try { p = _cfg.CreateProfile(f.Value, useGame != null && useGame.Checked ? game : "", copy.Checked ? _cfg.Current : null); }
                catch (Exception ex) { _game.Text = L.T("Error: ", "Erro: ") + ex.Message; return; }
                EditProfile(p);
                Save();  // the layer re-picks: the new profile may be for the game running now
            }
        }

        void EditGames()
        {
            var p = _cfg.Current;
            if (p.IsDefault) return;
            using (var f = new PromptForm(string.Format(L.T("Games for \"{0}\"", "Jogos de \"{0}\""), p.Label),
                                          L.T("Executable names, separated by ;  (e.g. iRacingSim64DX11.exe)", "Nomes dos executáveis, separados por ;  (ex.: iRacingSim64DX11.exe)"), p.Match))
            {
                if (_gameExe.Length > 0)
                {
                    string exe = _gameExe;
                    f.AddButton(string.Format(L.T("+ Add the connected game ({0})", "+ Adicionar o jogo conectado ({0})"), exe),
                                delegate (TextBox box) { AddGame(box, exe); });
                }
                else
                {
                    f.AddNote(L.T("No VR game is connected right now. Pick the game below, or type its executable name.",
                                  "Nenhum jogo VR conectado agora. Escolha o jogo abaixo, ou digite o nome do executável."));
                }
                RoundButton pick = null;
                pick = f.AddButton(L.T("+ Pick a game or open program  ▾", "+ Escolher um jogo ou programa aberto  ▾"),
                                   delegate (TextBox box) { ShowGamePicker(pick, box); });
                if (f.ShowDialog(this) != DialogResult.OK) return;
                var parts = new List<string>();
                foreach (string part in f.Value.Split(';', ','))
                    if (part.Trim().Length > 0) parts.Add(part.Trim().Trim('"'));
                p.Match = string.Join(";", parts.ToArray());
                Save();
                UpdateProfileInfo();
            }
        }

        static void AddGame(TextBox box, string exe)
        {
            if (new Profile { Match = box.Text }.MatchesGame(exe)) return;
            box.Text = box.Text.Trim().TrimEnd(';').Trim();
            box.Text += (box.Text.Length > 0 ? "; " : "") + exe;
        }

        // Games seen with the layer before, then the programs with a window open right now.
        void ShowGamePicker(Control anchor, TextBox box)
        {
            var menu = new ContextMenuStrip();
            if (_cfg.KnownGames.Count > 0)
            {
                menu.Items.Add(new ToolStripLabel(L.T("Games seen with the layer", "Jogos já vistos com a camada")) { ForeColor = Theme.Muted });
                foreach (string g in _cfg.KnownGames)
                {
                    string exe = g;
                    menu.Items.Add(exe, null, delegate { AddGame(box, exe); });
                }
                menu.Items.Add(new ToolStripSeparator());
            }
            menu.Items.Add(new ToolStripLabel(L.T("Programs open now", "Programas abertos agora")) { ForeColor = Theme.Muted });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "XRWindowPanelsControl.exe", "?" };
            foreach (string g in _cfg.KnownGames) seen.Add(g);
            var open = new List<string>();
            foreach (var w in Windows.List())
                if (seen.Add(w.Process)) open.Add(w.Process);
            open.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string g in open)
            {
                string exe = g;
                menu.Items.Add(exe, null, delegate { AddGame(box, exe); });
            }
            menu.Closed += delegate { anchor.BeginInvoke((MethodInvoker)menu.Dispose); };
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        void RenameProfile()
        {
            var p = _cfg.Current;
            if (p.IsDefault) return;
            using (var f = new PromptForm(L.T("Rename profile", "Renomear perfil"), L.T("New name", "Novo nome"), p.Name))
            {
                f.Check = delegate (string n) { return string.Equals(n, p.Name, StringComparison.Ordinal) ? null : _cfg.CheckName(n, p); };
                if (f.ShowDialog(this) != DialogResult.OK || f.Value == p.Name) return;
                if (_saveDirty) { _saveDirty = false; SaveNow(); }
                try { _cfg.RenameProfile(p, f.Value); }
                catch (Exception ex) { _game.Text = L.T("Error: ", "Erro: ") + ex.Message; return; }
                Save();
                RefreshProfiles();
            }
        }

        void DeleteProfile()
        {
            var p = _cfg.Current;
            if (p.IsDefault) return;
            if (MessageBox.Show(this, string.Format(L.T("Delete the profile \"{0}\" and its {1} panel(s)?", "Excluir o perfil \"{0}\" e seus {1} painel(is)?"), p.Name, p.Panels.Count),
                                "XR Window Panels", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (_saveDirty) { _saveDirty = false; SaveNow(); }
            try { _cfg.DeleteProfile(p); }
            catch (Exception ex) { _game.Text = L.T("Error: ", "Erro: ") + ex.Message; return; }
            EditProfile(_cfg.ProfileFor(_gameExe));
            Save();
        }

        // Shortcut: pin the next profile (Default, then the others by name), e.g. GT3 -> Formula.
        void CycleProfile()
        {
            var list = new List<Profile>(_cfg.All);
            if (list.Count < 2) return;
            Profile active = _gameProfile != null ? (_cfg.Find(_gameProfile) ?? _cfg.Default) : _cfg.ProfileFor(_gameExe);
            var next = list[(list.IndexOf(active) + 1) % list.Count];
            _cfg.Pinned = next.IsDefault ? "*" : next.Name;
            EditProfile(next);
            Save();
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
            var side = Add(this, new Panel { BackColor = Theme.Side }, 0, 0, 196, 604);
            side.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, side.Width - 1, 0, side.Width - 1, side.Height);
            };
            var capProfile = AddLabel(side, L.T("PROFILE", "PERFIL"), 12, 14, 170);
            capProfile.ForeColor = Theme.Muted;
            capProfile.Font = new Font(Font.FontFamily, 7.5f, FontStyle.Bold);
            _profiles = Add(side, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 10, 33, 142, 24);
            _profiles.SelectionChangeCommitted += delegate { var p = _profiles.SelectedItem as Profile; if (p != null) EditProfile(p); };
            tips.SetToolTip(_profiles, L.T("Profile being edited. Each profile is its own set of panels.", "Perfil em edição. Cada perfil tem seus próprios painéis."));
            var profileMenu = Add(side, new RoundButton { IconGlyph = "\uE712" }, 156, 31, 30, 28);
            tips.SetToolTip(profileMenu, L.T("New, rename, delete, games...", "Novo, renomear, excluir, jogos..."));
            profileMenu.Click += delegate { ShowProfileMenu(profileMenu); };
            _profileInfo = Add(side, new Label { Font = new Font("Segoe UI", 8.25f), ForeColor = Theme.Muted, AutoEllipsis = true }, 12, 62, 176, 34);
            var cap = AddLabel(side, L.T("PANELS", "PAINÉIS"), 12, 104, 170);
            cap.ForeColor = Theme.Muted;
            cap.Font = new Font(Font.FontFamily, 7.5f, FontStyle.Bold);
            _list = Add(side, new PanelList { BackColor = Theme.Side, Describe = DescribePanel }, 8, 124, 179, 358);
            _list.DoubleClick += delegate { RenamePanel(); };
            _list.MouseUp += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right) ShowPanelMenu(e.Location); };
            tips.SetToolTip(_list, L.T("Right-click: copy to another profile, rename, remove", "Botão direito: copiar para outro perfil, renomear, remover"));
            _list.SelectedIndexChanged += delegate
            {
                if (_loading) return;
                CloseDiagnosis();
                ShowPanel();
                HighlightSelected();
            };
            var addBtn = Add(side, new RoundButton { Text = L.T("+ Add", "+ Adicionar"), Style = ButtonStyle.Accent }, 12, 490, 84, 30);
            addBtn.Click += delegate { AddPanel(); };
            var delBtn = Add(side, new RoundButton { Text = L.T("Remove", "Remover") }, 100, 490, 84, 30);
            delBtn.Click += delegate { RemovePanel(); };
            var keysBtn = Add(side, new RoundButton { Text = L.T("⌨  Shortcuts...", "⌨  Atalhos...") }, 12, 526, 172, 30);
            keysBtn.Click += delegate { OpenBindings(); };
            var coffee = Add(side, new RoundButton { Text = "☕  Buy me a coffee", Style = ButtonStyle.Coffee }, 12, 562, 172, 30);
            tips.SetToolTip(coffee, L.T("Support the project (opens buymeacoffee.com)", "Apoie o projeto (abre buymeacoffee.com)"));
            coffee.Click += delegate
            {
                try { System.Diagnostics.Process.Start("https://buymeacoffee.com/felipescarelli"); }
                catch (Exception) { }
            };

            // ---- Header: panel name, status chip, enabled
            _name = Add(this, new Label { AutoSize = false, AutoEllipsis = true, Font = new Font("Segoe UI Semibold", 13f) }, mx - 2, 10, 10, 26);
            _name.DoubleClick += delegate { RenamePanel(); };
            _rename = Add(this, new RoundButton { IconGlyph = "\uE70F", Style = ButtonStyle.Ghost }, mx + 100, 12, 26, 26);
            tips.SetToolTip(_rename, L.T("Rename the panel", "Renomear o painel"));
            _rename.Click += delegate { RenamePanel(); };
            _panelControls.Add(_rename);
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
            tips.SetToolTip(_windows, L.T("Pick a window, a whole monitor (🖥), a web page (🌐) or a camera (📷)",
                                          "Escolha uma janela, um monitor inteiro (🖥), uma página web (🌐) ou uma câmera (📷)"));
            foreach (Control c in gWin.Controls)
                if (c != _windows && c != refresh) _windowMode.Add(c);

            // Web page mode: same rows, other fields
            _webMode.Add(Muted(gWin, L.T("Address", "Endereço"), 12, 75, 92));
            _urlField = Add(gWin, new RoundField(), 104, 70, 440, 28);
            _urlField.Box.Leave += delegate { UrlEdited(); };
            _urlField.Box.KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { UrlEdited(); e.SuppressKeyPress = true; } };
            tips.SetToolTip(_urlField.Box, L.T("e.g. localhost:8888/Dash (SimHub dashboards) or any https:// page",
                                               "ex.: localhost:8888/Dash (painéis do SimHub) ou qualquer página https://"));
            _webMode.Add(_urlField);
            _webMode.Add(Muted(gWin, L.T("Page size", "Tamanho"), 12, 113, 92));
            _webW = Add(gWin, new NumericUpDown { Minimum = 200, Maximum = 3840, Increment = 10, BorderStyle = BorderStyle.FixedSingle }, 104, 110, 62, 24);
            _webMode.Add(_webW);
            _webMode.Add(Centered(gWin, "×", 166, 113, 16));
            _webH = Add(gWin, new NumericUpDown { Minimum = 150, Maximum = 2160, Increment = 10, BorderStyle = BorderStyle.FixedSingle }, 182, 110, 62, 24);
            _webMode.Add(_webH);
            tips.SetToolTip(_webW, L.T("Page width in pixels. Smaller is lighter.", "Largura da página em pixels. Menor é mais leve."));
            tips.SetToolTip(_webH, L.T("Page height in pixels. Smaller is lighter.", "Altura da página em pixels. Menor é mais leve."));
            _webMode.Add(Muted(gWin, "Zoom", 254, 113, 40));
            _webZoom = Add(gWin, new NumericUpDown { Minimum = 25, Maximum = 300, Increment = 10, BorderStyle = BorderStyle.FixedSingle }, 294, 110, 56, 24);
            _webMode.Add(_webZoom);
            _webMode.Add(Muted(gWin, "%", 352, 113, 16));
            _webW.ValueChanged += delegate { Edit(delegate (PanelData p) { p.WebWidth = (int)_webW.Value; }); };
            _webH.ValueChanged += delegate { Edit(delegate (PanelData p) { p.WebHeight = (int)_webH.Value; }); };
            _webZoom.ValueChanged += delegate { Edit(delegate (PanelData p) { p.WebZoom = (int)_webZoom.Value; }); };
            var reload = Add(gWin, new RoundButton { IconGlyph = "\uE72C" }, 372, 107, 30, 30);
            tips.SetToolTip(reload, L.T("Reload the page", "Recarregar a página"));
            reload.Click += delegate { if (Current != null && _webHosts != null) _webHosts.Reload(Current.Section); };
            _webMode.Add(reload);
            _showPage = Add(gWin, new RoundButton { Text = L.T("Show on monitor", "Mostrar no monitor") }, 408, 107, 136, 30);
            tips.SetToolTip(_showPage, L.T("Shows the page on your monitor to log in or click it. The VR panel keeps showing it.",
                                           "Mostra a página no monitor para fazer login ou clicar nela. O painel no VR continua mostrando."));
            _showPage.Click += delegate { TogglePreview(); };
            _webMode.Add(_showPage);
            foreach (var c in _webMode) c.Visible = false;
            _panelControls.AddRange(new Control[] { _urlField, _webW, _webH, _webZoom, reload, _showPage });

            // Camera mode: same rows, other fields
            _camMode.Add(Muted(gWin, L.T("Camera", "Câmera"), 12, 75, 92));
            _camList = Add(gWin, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 104, 71, 250, 24);
            _camList.DropDown += delegate { FillCameras(); };
            _camList.SelectionChangeCommitted += delegate
            {
                string name = _camList.SelectedItem as string;
                if (name == null) return;
                Edit(delegate (PanelData p) { p.Camera = name; UseSharedFormat(p); });
                if (Current != null) FillFormats(Current);
            };
            _camMode.Add(_camList);
            _camFormat = Add(gWin, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 364, 71, 180, 24);
            _camFormat.SelectionChangeCommitted += delegate
            {
                var f = _camFormat.SelectedItem as CamFormat;
                if (f != null) Edit(delegate (PanelData p) { SetCameraFormat(p, f.W, f.H, f.Fps); });
            };
            tips.SetToolTip(_camFormat, L.T("Wanted image size and rate; the closest the camera offers is used. 1280×720 · 60 fps is light and quick; for a small crop, 3840×2160 gives more detail. Panels with the same camera share the format.",
                                            "Tamanho e ritmo desejados; a camada usa o mais próximo que a câmera oferece. 1280×720 · 60 fps é leve e rápido; para um recorte pequeno, 3840×2160 dá mais nitidez. Painéis com a mesma câmera usam o mesmo formato."));
            _camMode.Add(_camFormat);
            _camMode.Add(Muted(gWin, L.T("Crop", "Recorte"), 12, 113, 92));
            _cropBtn = Add(gWin, new RoundButton { Text = L.T("✂  Draw crop…", "✂  Desenhar recorte…") }, 104, 107, 142, 30);
            tips.SetToolTip(_cropBtn, L.T("Draw the part of the camera picture to show, as a polygon",
                                          "Desenhe, como um polígono, a parte da imagem da câmera que aparece"));
            _cropBtn.Click += delegate { OpenCropEditor(); };
            _camMode.Add(_cropBtn);
            var another = Add(gWin, new RoundButton { Text = "+" }, 250, 107, 30, 30);
            tips.SetToolTip(another, L.T("Another crop of this camera: a new panel with another part of the same picture (for example the button box), with its own place in VR",
                                         "Outro recorte desta câmera: um painel novo com outra parte da mesma imagem (por exemplo a button box), com lugar próprio no VR"));
            another.Click += delegate { AddCrop(); };
            _camMode.Add(another);
            _cropInfo = Muted(gWin, "", 286, 113, 66);
            _camMode.Add(_cropInfo);
            _mirror = Add(gWin, new Toggle { Text = L.T("Mirror", "Espelhar") }, 354, 110, 104, 24);
            _mirror.CheckedChanged += delegate { Edit(delegate (PanelData p) { p.Mirror = _mirror.Checked; }); };
            tips.SetToolTip(_mirror, L.T("Flip left/right", "Inverte esquerda e direita"));
            _camMode.Add(_mirror);
            _flip = Add(gWin, new Toggle { Text = L.T("Flip", "Virar") }, 460, 110, 84, 24);
            _flip.CheckedChanged += delegate { Edit(delegate (PanelData p) { p.Flip = _flip.Checked; }); };
            tips.SetToolTip(_flip, L.T("Flip up/down. Mirror + Flip = camera mounted upside down.",
                                       "Inverte em cima e embaixo. Espelhar + Virar = câmera montada de cabeça para baixo."));
            _camMode.Add(_flip);
            foreach (var c in _camMode) c.Visible = false;
            _panelControls.AddRange(new Control[] { _camList, _camFormat, _cropBtn, another, _mirror, _flip });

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
            var gLook = Add(this, new Card { Caption = L.T("Appearance", "Aparência") }, mx, 432, mw, 158);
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

            Muted(gLook, L.T("Show", "Mostrar"), 12, 129, 72);
            _showWhen = Add(gLook, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 86, 125, 230, 24);
            _showWhen.Items.AddRange(new object[] {
                L.T("Always", "Sempre"),
                L.T("When looking down", "Ao olhar para baixo"),
                L.T("While holding the shortcut", "Enquanto segura o atalho"),
                L.T("Looking down or shortcut", "Olhar para baixo ou atalho") });
            _showWhen.SelectedIndexChanged += delegate
            {
                _lookDeg.Enabled = (_showWhen.SelectedIndex & 1) != 0;
                Edit(delegate (PanelData p) { p.ShowWhen = Math.Max(0, _showWhen.SelectedIndex); });
            };
            tips.SetToolTip(_showWhen, L.T("The panel fades in when you tilt your head down, and/or while you hold the \"Show while held\" shortcut (⌨ Shortcuts).",
                                           "O painel aparece suavemente quando você inclina a cabeça para baixo e/ou enquanto segura o atalho \"Mostrar enquanto segura\" (⌨ Atalhos)."));
            var degLabel = Muted(gLook, L.T("below", "abaixo de"), 324, 129, 64);
            degLabel.TextAlign = ContentAlignment.MiddleRight;
            _lookDeg = Add(gLook, new NumericUpDown { Minimum = 5, Maximum = 80, BorderStyle = BorderStyle.FixedSingle }, 392, 126, 48, 24);
            _lookDeg.ValueChanged += delegate { Edit(delegate (PanelData p) { p.LookDownDeg = (int)_lookDeg.Value; }); };
            tips.SetToolTip(_lookDeg, L.T("How far below the horizon you look before the panel shows", "Quanto abaixo do horizonte você olha para o painel aparecer"));
            Muted(gLook, L.T("° of the horizon", "° do horizonte"), 442, 129, 104);
            _panelControls.AddRange(new Control[] { _showWhen, _lookDeg });

            // ---- Footer
            var foot = Add(this, new Panel { BackColor = Theme.Side }, 0, 604, 780, 34);
            foot.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, 0, 0, foot.Width, 0);
            };
            _game = Add(foot, new Label { Font = new Font(Font, FontStyle.Bold), AutoEllipsis = true }, 14, 9, 330, 18);
            var why = Add(foot, new RoundButton { Text = L.T("Why doesn't it show?", "Por que não aparece?") }, 350, 4, 156, 26);
            tips.SetToolTip(why, L.T("Checks the installation, the game and each panel, and says what to do",
                                     "Verifica a instalação, o jogo e cada painel, e diz o que fazer"));
            why.Click += delegate { OpenDiagnosis(); };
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
            if (LiveEditing && _link.PanelStatus(p.Section, out state, out w, out h, out fps))
            {
                switch (state)
                {
                    case 3: row.Dot = DotKind.Ok; row.Detail = (p.IsCamera ? L.T("camera · ", "câmera · ") : p.WindowKind == "overlay" ? "overlay · " : "") + w + "×" + h; break;
                    case 1: row.Dot = DotKind.Wait; row.Detail = p.IsCamera ? L.T("camera not found…", "câmera não encontrada…") : L.T("looking for the window…", "procurando a janela…"); break;
                    case 5: row.Dot = DotKind.Wait; row.Detail = L.T("camera in use by another program", "câmera em uso por outro programa"); break;
                    case 6: row.Dot = DotKind.Ok; row.Detail = ShowWhenText(p); break;
                    case 2: row.Dot = DotKind.Wait; row.Detail = L.T("starting capture…", "iniciando captura…"); break;
                    case 4: row.Detail = L.T("hidden (Ctrl+F12)", "escondido (Ctrl+F12)"); break;
                    default: row.Detail = ""; break;
                }
                return row;
            }
            row.Detail = p.IsWeb ? L.T("web page", "página web")
                       : p.IsCamera ? L.T("camera", "câmera")
                       : p.Monitor.Length > 0 ? L.T("whole monitor", "monitor inteiro")
                       : (p.Process.Length > 0 ? p.Process : L.T("any process", "qualquer processo"));
            return row;
        }

        static string ShowWhenText(PanelData p)
        {
            return p.ShowWhen == 1 ? L.T("shows when you look down", "aparece ao olhar para baixo")
                 : p.ShowWhen == 2 ? L.T("shows while the shortcut is held", "aparece enquanto segura o atalho")
                 : L.T("shows when looking down or holding the shortcut", "aparece ao olhar para baixo ou segurar o atalho");
        }

        // Header: panel name + status chip.
        void UpdateHeader(PanelData p)
        {
            _name.Text = p != null ? p.DisplayName : L.T("No panel", "Nenhum painel");
            _name.Width = Math.Min(TextRenderer.MeasureText(_name.Text, _name.Font).Width + 4, 250);  // long names end in "…"
            _rename.Left = _name.Right + 2;
            _rename.Visible = p != null;
            _chip.Left = (p != null ? _rename.Right : _name.Right) + 6;
            _chip.Visible = p != null;
            if (p == null) return;
            int state, w, h, fps;
            string web = p.IsWeb && _webHosts != null && (_webHosts.IsOpen(p.Section) || _webHosts.Error != null) ? _webHosts.StatusOf(p.Section) : null;
            if (p.IsWeb && p.Url.Trim().Length == 0) { _chip.Kind = ChipKind.Wait; _chip.Text = L.T("Type the page address", "Digite o endereço da página"); }
            else if (web != null && (p.Enabled || _previewSection == p.Section)) { _chip.Kind = ChipKind.Wait; _chip.Text = web; }
            else if (!p.Enabled) { _chip.Kind = ChipKind.Off; _chip.Text = L.T("Disabled", "Desativado"); }
            else if (!_connected && _previewSection == p.Section) { _chip.Kind = ChipKind.Ok; _chip.Text = L.T("Page on the monitor", "Página no monitor"); }
            else if (!_connected) { _chip.Kind = ChipKind.Off; _chip.Text = L.T("Waiting for the game", "Aguardando o jogo"); }
            else if (!LiveEditing) { _chip.Kind = ChipKind.Off; _chip.Text = L.T("Profile not in use in the game", "Perfil fora de uso no jogo"); }
            else if (!_link.PanelStatus(p.Section, out state, out w, out h, out fps)) { _chip.Kind = ChipKind.Wait; _chip.Text = L.T("Starting…", "Iniciando…"); }
            else if (state == 3) { _chip.Kind = ChipKind.Ok; _chip.Text = string.Format(L.T("● In VR · {0}×{1} · {2}/s", "● No VR · {0}×{1} · {2}/s"), w, h, fps); }
            else if (state == 4) { _chip.Kind = ChipKind.Off; _chip.Text = L.T("Hidden (Ctrl+F12)", "Escondido (Ctrl+F12)"); }
            else if (state == 5) { _chip.Kind = ChipKind.Wait; _chip.Text = L.T("Camera in use by another program", "Câmera em uso por outro programa"); }
            else if (state == 6) { _chip.Kind = ChipKind.Ok; _chip.Text = "● " + char.ToUpper(ShowWhenText(p)[0]) + ShowWhenText(p).Substring(1); }
            else if (state == 1 && p.IsCamera) { _chip.Kind = ChipKind.Wait; _chip.Text = L.T("Camera not found", "Câmera não encontrada"); }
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

        // ------------------------------------------------------------ Polygon crop (cameras)
        static List<PointF> ParseMask(string mask)
        {
            var pts = new List<PointF>();
            foreach (var part in (mask ?? "").Split(';'))
            {
                var xy = part.Split(',');
                float x, y;
                if (xy.Length == 2 && float.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                    float.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y))
                    pts.Add(new PointF(Math.Max(0, Math.Min(1, x)), Math.Max(0, Math.Min(1, y))));
            }
            return pts.Count >= 3 ? pts : new List<PointF>();
        }

        static string FormatMask(IEnumerable<PointF> pts)
        {
            var sb = new StringBuilder();
            foreach (var q in pts)
            {
                if (sb.Length > 0) sb.Append(';');
                sb.Append(q.X.ToString("0.####", CultureInfo.InvariantCulture)).Append(',').Append(q.Y.ToString("0.####", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        // The mask is stored in camera coordinates; the editor shows the picture as seen in VR.
        static PointF CamToView(PanelData p, PointF q) { return new PointF(p.Mirror ? 1 - q.X : q.X, p.Flip ? 1 - q.Y : q.Y); }

        static string CropSummary(PanelData p)
        {
            int n = ParseMask(p.Mask).Count;
            if (n >= 3) return string.Format(L.T("{0} points", "{0} pontos"), n) + (p.WheelFollow ? " ↻" : "");
            if (p.CropLeft != 0 || p.CropTop != 0 || p.CropRight != 0 || p.CropBottom != 0) return L.T("edges", "bordas");
            return L.T("none", "nenhum");
        }

        void OpenCropEditor()
        {
            var p = Current;
            if (p == null || !p.IsCamera || _cropEditor != null) return;
            _cropPanel = p;
            _cropOldMask = p.Mask; _cropOldFeather = p.MaskFeather;
            _cropOldWheel = p.WheelFollow; _cropOldInvert = p.WheelInvert; _cropOldPivX = p.WheelPivotX; _cropOldPivY = p.WheelPivotY;
            _cropOldRange = p.WheelRange; _cropOldDelay = p.WheelDelay;
            _cropOldL = p.CropLeft; _cropOldT = p.CropTop; _cropOldR = p.CropRight; _cropOldB = p.CropBottom;
            var pts = ParseMask(p.Mask);
            if (pts.Count == 0 && (p.CropLeft != 0 || p.CropTop != 0 || p.CropRight != 0 || p.CropBottom != 0))
            {
                // Start from the old crop edges.
                float l = p.CropLeft / 100f, t = p.CropTop / 100f, r = 1 - p.CropRight / 100f, b = 1 - p.CropBottom / 100f;
                pts = new List<PointF> { new PointF(l, t), new PointF(r, t), new PointF(r, b), new PointF(l, b) };
            }
            var ed = new CropEditor(string.Format(L.T("Camera crop · {0}", "Recorte da câmera · {0}"), p.DisplayName));
            ed.SetPoints(pts.Select(q => CamToView(p, q)));
            ed.Feather = p.MaskFeather;
            ed.CameraSize = new Size(p.CameraWidth, p.CameraHeight);
            ed.ViewMirrored = p.Mirror != p.Flip;
            if (p.WheelPivotX >= 0 && p.WheelPivotY >= 0) ed.Pivot = CamToView(p, new PointF(p.WheelPivotX, p.WheelPivotY));
            ed.WheelRange = p.WheelRange;
            ed.WheelInvert = p.WheelInvert;
            ed.WheelDelay = p.WheelDelay;
            ed.WheelFollow = p.WheelFollow;
            ed.SetWheelDevice(Wheel.DeviceName(), null);
            ed.SetWheel(Wheel.Pos, Wheel.Valid);
            ed.WantDetect += delegate
            {
                if (_cropEditor == null) return;
                _cropEditor.SetWheelDevice(Wheel.DeviceName(), L.T("Turn the wheel to one side and back…", "Gire o volante para um lado e volte…"));
                Wheel.StartDetect();
            };
            ed.WantBigger += delegate
            {
                var cp = _cropPanel;
                if (cp == null) return;
                SetCameraFormat(cp, 3840, 2160, 30);
                Commit(cp);
                FillFormats(cp);
                _cropEditor.CameraSize = new Size(3840, 2160);
                // The layer reopens the camera in the new format (about 1.5 s) before a new picture.
                var t = new System.Windows.Forms.Timer { Interval = 2500 };
                t.Tick += delegate { t.Stop(); t.Dispose(); if (_cropEditor != null && _cropPanel == cp) LoadCropPicture(); };
                t.Start();
            };
            ed.Changed += delegate { ApplyCrop(false); };
            ed.WantPicture += delegate { LoadCropPicture(); };
            ed.Done += delegate (bool save) { CloseCropEditor(save); };
            ed.SetBounds(0, 0, ClientSize.Width, ClientSize.Height);
            ed.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom;
            _cropEditor = ed;
            Controls.Add(ed);
            ed.BringToFront();
            ed.Focus();
            LoadCropPicture();
        }

        // Writes the editor's polygon to the panel; the layer shows it in VR right away.
        void ApplyCrop(bool final)
        {
            var p = _cropPanel;
            if (p == null || _cropEditor == null) return;
            var pts = _cropEditor.Points;
            if (pts.Count >= 3)
            {
                p.Mask = FormatMask(pts.Select(q => CamToView(p, q)));  // CamToView is its own inverse
                p.MaskFeather = _cropEditor.Feather;
                p.CropLeft = p.CropTop = p.CropRight = p.CropBottom = 0;
                p.WheelFollow = _cropEditor.WheelFollow;
                var piv = _cropEditor.Pivot;
                if (piv.X >= 0) { var cam = CamToView(p, piv); p.WheelPivotX = cam.X; p.WheelPivotY = cam.Y; }
                else p.WheelPivotX = p.WheelPivotY = -1;
                p.WheelRange = _cropEditor.WheelRange;
                p.WheelInvert = _cropEditor.WheelInvert;
                p.WheelDelay = _cropEditor.WheelDelay;
            }
            else if (final || pts.Count == 0)
            {
                p.Mask = ""; p.MaskFeather = 0;
                p.CropLeft = p.CropTop = p.CropRight = p.CropBottom = 0;
            }
            Commit(p);
        }

        void CloseCropEditor(bool save)
        {
            var p = _cropPanel;
            if (_cropEditor == null) return;
            if (save) ApplyCrop(true);
            else if (p != null)
            {
                p.Mask = _cropOldMask; p.MaskFeather = _cropOldFeather;
                p.WheelFollow = _cropOldWheel; p.WheelInvert = _cropOldInvert; p.WheelPivotX = _cropOldPivX; p.WheelPivotY = _cropOldPivY;
                p.WheelRange = _cropOldRange; p.WheelDelay = _cropOldDelay;
                p.CropLeft = _cropOldL; p.CropTop = _cropOldT; p.CropRight = _cropOldR; p.CropBottom = _cropOldB;
                Commit(p);
            }
            var ed = _cropEditor;
            _cropEditor = null;
            _cropPanel = null;
            if (Wheel.Detecting) Wheel.StopDetect(null);
            _cropPictureSeq++;
            Controls.Remove(ed);
            ed.Dispose();
            bool drop = _cropIsNew && !save;
            _cropIsNew = false;
            if (drop && p != null && _cfg.Panels.Remove(p)) { Save(); RefreshPanelList(_cropFrom); return; }
            if (p == Current && p != null) _cropInfo.Text = CropSummary(p);
        }

        // A picture of the camera for the editor: from the layer when the game is using the camera,
        // else from capture_test.exe (the camera can only be open in one program at a time).
        void LoadCropPicture()
        {
            var p = _cropPanel;
            var ed = _cropEditor;
            if (p == null || ed == null) return;
            int seq = ++_cropPictureSeq;
            ed.SetPicture(null, L.T("Taking a picture with the camera…", "Tirando uma foto com a câmera…"));
            ed.SetPhotoWheel(Wheel.Pos, Wheel.Valid);  // the polygon is drawn for the wheel as it is in the picture
            string file = Path.Combine(_cfg.Dir, "camera_snapshot.bmp");
            string app;
            int state = 0, w, h, fps;
            bool viaLayer = false;
            string section = p.Section;
            bool connected = _link.Connected(out app);
            bool known = connected && _link.PanelStatus(section, out state, out w, out h, out fps);
            if (connected && LiveEditing && state < 2)
            {
                // A panel just added (or disabled): another panel may already have this camera open.
                foreach (var o in SameCamera(p))
                {
                    int os;
                    if (!_link.PanelStatus(o.Section, out os, out w, out h, out fps) || os < 2) continue;
                    section = o.Section; state = os; known = true;
                    break;
                }
            }
            if (known)
            {
                if (state == 5) { ed.SetPicture(null, L.T("The camera is in use by another program.", "A câmera está em uso por outro programa.")); return; }
                if (state == 1) { ed.SetPicture(null, L.T("Camera not found.", "Câmera não encontrada.")); return; }
                if (state >= 2)
                {
                    try { File.Delete(file); } catch (Exception) { }
                    viaLayer = _link.RequestSnapshot(section);
                    if (!viaLayer) { ed.SetPicture(null, L.T("Update the layer (run Install.cmd) to take a picture while the game is running.", "Atualize a camada (rode o Install.cmd) para tirar a foto com o jogo aberto.")); return; }
                }
            }
            string camera = p.Camera;
            int cw = p.CameraWidth, ch = p.CameraHeight, cfps = p.CameraFps;
            bool mirror = p.Mirror, flip = p.Flip;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                Bitmap bmp = null;
                try
                {
                    if (viaLayer)
                    {
                        var until = DateTime.UtcNow.AddSeconds(4);
                        while (!File.Exists(file) && DateTime.UtcNow < until) Thread.Sleep(100);
                        if (!File.Exists(file)) error = L.T("The game did not send a picture of the camera.", "O jogo não mandou a foto da câmera.");
                    }
                    else
                    {
                        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "capture_test.exe");
                        if (!File.Exists(exe)) error = L.T("capture_test.exe was not found next to the app.", "O capture_test.exe não foi encontrado junto do app.");
                        else
                        {
                            try { File.Delete(file); } catch (Exception) { }
                            var psi = new ProcessStartInfo(exe, "--camera \"" + camera + "\" \"" + file + "\" --size " + cw + "x" + ch + " --fps " + cfps + " --quick")
                            {
                                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
                            };
                            using (var proc = Process.Start(psi))
                            {
                                string output = proc.StandardOutput.ReadToEnd();
                                if (!proc.WaitForExit(15000)) { try { proc.Kill(); } catch (Exception) { } }
                                if (!File.Exists(file))
                                    error = output.Contains("in use by another program")
                                        ? L.T("The camera is in use by another program.", "A câmera está em uso por outro programa.")
                                        : L.T("Could not get a picture from the camera.", "Não foi possível tirar uma foto da câmera.");
                            }
                        }
                    }
                    if (error == null)
                    {
                        using (var ms = new MemoryStream(File.ReadAllBytes(file)))
                        using (var raw = new Bitmap(ms))
                            bmp = new Bitmap(raw);
                        if (mirror && flip) bmp.RotateFlip(RotateFlipType.Rotate180FlipNone);
                        else if (mirror) bmp.RotateFlip(RotateFlipType.RotateNoneFlipX);
                        else if (flip) bmp.RotateFlip(RotateFlipType.RotateNoneFlipY);
                    }
                }
                catch (Exception ex) { error = ex.Message; if (bmp != null) { bmp.Dispose(); bmp = null; } }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (seq != _cropPictureSeq || _cropEditor == null) { if (bmp != null) bmp.Dispose(); return; }
                        _cropEditor.SetPicture(bmp, error);
                    });
                }
                catch (Exception) { if (bmp != null) bmp.Dispose(); }
            });
        }

        void ShowPanel()
        {
            var p = Current;
            foreach (var c in _panelControls) c.Enabled = p != null;
            if (p == null) { _pose.Text = L.T("Add a panel to get started.", "Adicione um painel para começar."); UpdateHeader(null); return; }
            _loading = true;
            bool web = p.IsWeb, cam = p.IsCamera;
            foreach (var c in _windowMode) c.Visible = !web && !cam;
            foreach (var c in _webMode) c.Visible = web;
            foreach (var c in _camMode) c.Visible = cam;
            if (cam)
            {
                FillCameras();
                FillFormats(p);
                _cropInfo.Text = CropSummary(p);
                _mirror.Checked = p.Mirror;
                _flip.Checked = p.Flip;
            }
            _showWhen.SelectedIndex = Clamp(p.ShowWhen, 0, 3);
            _lookDeg.Value = Clamp(p.LookDownDeg, 5, 80);
            _lookDeg.Enabled = (p.ShowWhen & 1) != 0;
            _urlField.Box.Text = p.Url;
            _webW.Value = Clamp(p.WebWidth, (int)_webW.Minimum, (int)_webW.Maximum);
            _webH.Value = Clamp(p.WebHeight, (int)_webH.Minimum, (int)_webH.Maximum);
            _webZoom.Value = Clamp(p.WebZoom, (int)_webZoom.Minimum, (int)_webZoom.Maximum);
            UpdatePreviewButton();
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
            if (p.IsWeb || (_webHosts != null && _webHosts.IsOpen(p.Section))) SyncWeb();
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
            if (Current != null && (Current.Monitor.Length > 0 || Current.IsWeb || Current.IsCamera)) return;
            Edit(delegate (PanelData p) { p.Window = _title.Text.Trim(); p.Process = _process.Text.Trim(); });
        }

        void UrlEdited()
        {
            var cur = Current;
            if (cur == null || !cur.IsWeb || _loading) return;
            string url = _urlField.Box.Text.Trim();
            if (url == cur.Url) return;
            Edit(delegate (PanelData p) { p.Url = url; });
            ShowPanel();
        }

        // ---------------- Web panels
        // The browser windows exist only while a VR game is connected (they cost memory), for the
        // enabled web panels of the profile the game uses. "Show on monitor" also opens one without a game.
        void SyncWeb()
        {
            var want = new List<WebHosts.Want>();
            Profile src = _connected && _gameProfile != null ? (_cfg.Find(_gameProfile) ?? _cfg.Default) : null;
            PanelData preview = null;
            if (_previewSection != null && (!_connected || LiveEditing))
                preview = _cfg.Current.Panels.Find(delegate (PanelData x) { return x.Section == _previewSection && x.IsWeb; });
            if (preview == null && _previewSection != null) { _previewSection = null; UpdatePreviewButton(); }
            if (src != null)
                foreach (var p in src.Panels)
                {
                    if (!p.IsWeb || !(p.Enabled || p == preview)) continue;
                    int state, w, h, fps;
                    bool hidden = p != preview && _link.PanelStatus(p.Section, out state, out w, out h, out fps) && state == 4;
                    want.Add(new WebHosts.Want { Panel = p, OnScreen = p == preview, Paused = hidden });
                }
            if (preview != null && !want.Exists(delegate (WebHosts.Want x) { return x.Panel == preview; }))
                want.Add(new WebHosts.Want { Panel = preview, OnScreen = true });
            if (want.Count == 0 && _webHosts == null) return;
            if (_webHosts == null) _webHosts = new WebHosts(_cfg.Dir);
            _webHosts.Sync(want);
        }

        void TogglePreview()
        {
            var p = Current;
            if (p == null || !p.IsWeb) return;
            _previewSection = _previewSection == p.Section ? null : p.Section;
            UpdatePreviewButton();
            SyncWeb();
            UpdateHeader(p);
        }

        void UpdatePreviewButton()
        {
            var p = Current;
            bool on = p != null && _previewSection == p.Section;
            _showPage.Text = on ? L.T("Hide from monitor", "Esconder do monitor") : L.T("Show on monitor", "Mostrar no monitor");
            _showPage.Style = on ? ButtonStyle.Accent : ButtonStyle.Normal;
            _showPage.Enabled = p != null && (!_connected || LiveEditing);
        }

        void PickWindow()
        {
            var w = _windows.SelectedItem as WinItem;
            if (w == null) return;
            if (w.Camera)
            {
                var cams = Cameras.List();
                Edit(delegate (PanelData p)
                {
                    p.Monitor = ""; p.Window = ""; p.Process = ""; p.WindowKind = ""; p.Url = ""; p.ShowCursor = false;
                    p.UseWindowAlpha = false; p.ChromaKey = false;
                    if (p.Camera.Length == 0) p.Camera = cams.Count > 0 ? cams[0] : L.T("(no camera found)", "(nenhuma câmera encontrada)");
                    UseSharedFormat(p);
                    if (p.MaxFps < 60) p.MaxFps = 60;  // a camera moves: show every frame
                });
                ShowPanel();
                return;
            }
            if (w.Web)
            {
                Edit(delegate (PanelData p)
                {
                    p.Camera = "";
                    p.Monitor = ""; p.WindowKind = ""; p.ShowCursor = false;
                    p.UseWindowAlpha = true; p.ChromaKey = false;  // the page's own transparency, kept as alpha
                    p.Window = WebPage.TitleFor(p.Section);
                    p.Process = WebPage.ProcessName;
                });
                ShowPanel();
                _urlField.Box.Focus();
                return;
            }
            if (w.Monitor != null)
            {
                Edit(delegate (PanelData p)
                {
                    p.Monitor = w.Monitor; p.Window = ""; p.Process = ""; p.WindowKind = ""; p.Url = ""; p.Camera = "";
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
            Edit(delegate (PanelData p) { if (p.IsCamera && p.MaxFps == 60) p.MaxFps = 30; p.Monitor = ""; p.Url = ""; p.Camera = ""; p.Window = _title.Text.Trim(); p.Process = _process.Text.Trim(); p.WindowKind = kind; });
            ShowPanel();
        }

        void FillCameras()
        {
            var p = Current;
            bool was = _loading;
            _loading = true;
            _camList.Items.Clear();
            foreach (var c in Cameras.List()) _camList.Items.Add(c);
            if (p != null && p.Camera.Length > 0)
            {
                int i = _camList.Items.IndexOf(p.Camera);
                if (i < 0) i = _camList.Items.Add(p.Camera);  // not connected now: keep showing it
                _camList.SelectedIndex = i;
            }
            _loading = was;
        }

        static readonly int[][] CamFormats = { new[] { 640, 360, 30 }, new[] { 640, 360, 60 }, new[] { 1280, 720, 30 },
            new[] { 1280, 720, 60 }, new[] { 1920, 1080, 30 }, new[] { 1920, 1080, 60 }, new[] { 2560, 1440, 30 }, new[] { 3840, 2160, 30 } };

        void FillFormats(PanelData p)
        {
            _camFormat.Items.Clear();
            int sel = -1;
            foreach (var f in CamFormats)
            {
                int i = _camFormat.Items.Add(new CamFormat { W = f[0], H = f[1], Fps = f[2] });
                if (f[0] == p.CameraWidth && f[1] == p.CameraHeight && f[2] == p.CameraFps) sel = i;
            }
            if (sel < 0) sel = _camFormat.Items.Add(new CamFormat { W = p.CameraWidth, H = p.CameraHeight, Fps = p.CameraFps });
            _camFormat.SelectedIndex = sel;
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

        // Other panels of this profile that show the same camera.
        List<PanelData> SameCamera(PanelData p)
        {
            return _cfg.Panels.FindAll(delegate (PanelData o) { return o != p && o.IsCamera && string.Equals(o.Camera, p.Camera, StringComparison.OrdinalIgnoreCase); });
        }

        // The camera is open once for all its panels, so they share its format.
        void SetCameraFormat(PanelData p, int w, int h, int fps)
        {
            var all = SameCamera(p);
            all.Add(p);
            foreach (var o in all) { o.CameraWidth = w; o.CameraHeight = h; o.CameraFps = fps; }
        }

        void UseSharedFormat(PanelData p)
        {
            var others = SameCamera(p);
            if (others.Count > 0) { p.CameraWidth = others[0].CameraWidth; p.CameraHeight = others[0].CameraHeight; p.CameraFps = others[0].CameraFps; }
        }

        // "+" next to the crop button: a new panel with another part of the same camera picture.
        PanelData _cropFrom;
        void AddCrop()
        {
            var from = Current;
            if (from == null || !from.IsCamera || _cropEditor != null) return;
            string name;
            using (var f = new PromptForm(L.T("Another crop of this camera", "Outro recorte desta câmera"),
                                          L.T("Name of the new panel (for example: Button box)", "Nome do novo painel (por exemplo: Button box)"), ""))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                name = f.Value;
            }
            var p = from.Clone();
            p.Section = _cfg.NewSectionName();
            p.Name = name;
            p.Enabled = true;
            p.RecenterSeq = 0;
            p.KeepPlace = false;
            p.Mask = ""; p.MaskFeather = 0;
            p.CropLeft = p.CropTop = p.CropRight = p.CropBottom = 0;
            p.WheelFollow = false; p.WheelPivotX = p.WheelPivotY = -1;
            p.Width = 0.35f;
            p.X = from.X + (from.Width + p.Width) / 2 + 0.03f;  // beside the first one
            _cfg.Panels.Add(p);
            Save();
            RefreshPanelList(p);
            _cropFrom = from;
            _cropIsNew = true;
            OpenCropEditor();
        }

        // Right-click on a panel of the list.
        void ShowPanelMenu(Point at)
        {
            int i = _list.IndexFromPoint(at);
            if (i < 0 || i >= _list.Items.Count || !_list.GetItemRectangle(i).Contains(at) || _cropEditor != null) return;
            _list.SelectedIndex = i;
            var menu = PanelMenu(Current);
            menu.Closed += delegate { BeginInvoke((MethodInvoker)menu.Dispose); };
            menu.Show(_list, at);
        }

        ContextMenuStrip PanelMenu(PanelData p)
        {
            var menu = new ContextMenuStrip();
            var copy = new ToolStripMenuItem(L.T("Copy to profile", "Copiar para o perfil"));
            foreach (var target in _cfg.All)
            {
                var to = target;
                if (to != _cfg.Current) copy.DropDownItems.Add(to.Label.Replace("&", "&&"), null, delegate { CopyPanelTo(p, to); });
            }
            if (copy.DropDownItems.Count > 0) copy.DropDownItems.Add(new ToolStripSeparator());
            copy.DropDownItems.Add(L.T("New profile...", "Novo perfil..."), null, delegate { CopyPanelToNewProfile(p); });
            menu.Items.Add(copy);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Rename...", "Renomear..."), null, delegate { RenamePanel(); });
            menu.Items.Add(L.T("Remove", "Remover"), null, delegate { RemovePanel(); });
            return menu;
        }

        void CopyPanelTo(PanelData p, Profile to)
        {
            var replace = to.Panels.Find(delegate (PanelData x) { return x.SameSource(p); });
            if (replace != null)
            {
                var answer = MessageBox.Show(this,
                    string.Format(L.T("The profile \"{0}\" already has the panel \"{1}\".\n\nYes: replace it with this one, position included.\nNo: keep both.",
                                      "O perfil \"{0}\" já tem o painel \"{1}\".\n\nSim: trocar por este, com a posição.\nNão: ficar com os dois."), to.Label, p.DisplayName),
                    "XR Window Panels", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) return;
                if (answer == DialogResult.No) replace = null;
            }
            try { _cfg.CopyPanel(p, _cfg.Current, to, replace); }
            catch (Exception ex) { _game.Text = L.T("Error: ", "Erro: ") + ex.Message; return; }
            Save();  // also tells the layer: the other profile may be the one in use
            Toast(string.Format(L.T("Copied to \"{0}\", same position", "Copiado para \"{0}\", na mesma posição"), to.Label));
        }

        void CopyPanelToNewProfile(PanelData p)
        {
            string game = UnmatchedGame();
            using (var f = new PromptForm(L.T("New profile", "Novo perfil"), L.T("Profile name", "Nome do perfil"), ""))
            {
                CheckBox useGame = game != null ? f.AddCheck(string.Format(L.T("Use automatically with {0}", "Usar automaticamente com {0}"), game), false) : null;
                f.Check = delegate (string n) { return _cfg.CheckName(n, null); };
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Profile to;
                try { to = _cfg.CreateProfile(f.Value, useGame != null && useGame.Checked ? game : "", null); }
                catch (Exception ex) { _game.Text = L.T("Error: ", "Erro: ") + ex.Message; return; }
                RefreshProfiles();
                CopyPanelTo(p, to);
            }
        }

        // Short confirmation next to the selected panel.
        readonly ToolTip _toast = new ToolTip();
        void Toast(string text)
        {
            var r = _list.SelectedIndex >= 0 ? _list.GetItemRectangle(_list.SelectedIndex) : Rectangle.Empty;
            _toast.Show(text, _list, r.Left + 12, r.Bottom + 2, 3000);
        }

        void RenamePanel()
        {
            var cur = Current;
            if (cur == null) return;
            using (var f = new PromptForm(L.T("Rename panel", "Renomear painel"),
                                          L.T("Name (leave empty to use the window or page name)", "Nome (deixe vazio para usar o nome da janela ou da página)"), cur.Name))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                string name = f.Value;
                Edit(delegate (PanelData p) { p.Name = name; });
            }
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
            _windows.Items.Add(new WinItem { Web = true });
            _windows.Items.Add(new WinItem { Camera = true });
            foreach (var m in Monitors.List()) _windows.Items.Add(m);
            foreach (var w in Windows.List()) _windows.Items.Add(w);
        }

        // ---------------- "Why doesn't it show?" (Diagnostics.cs)
        DiagView _diag;
        int _diagSeq;  // ignores results of an earlier check

        void OpenDiagnosis()
        {
            if (_cropEditor != null) return;  // finish the crop first
            if (_diag == null)
            {
                _diag = Add(this, new DiagView(), 196, 0, 584, 604);
                _diag.Again += RunDiagnosis;
                _diag.Closed += CloseDiagnosis;
                _diag.BringToFront();
            }
            RunDiagnosis();
        }

        void CloseDiagnosis()
        {
            if (_diag == null) return;
            _diagSeq++;
            var d = _diag;
            _diag = null;
            Controls.Remove(d);
            BeginInvoke((MethodInvoker)d.Dispose);  // this may be its own button's click
        }

        void RunDiagnosis()
        {
            UpdateStatus();
            var f = new DiagFacts { Connected = _connected, Game = _gameExe };
            if (_connected)
            {
                var active = _gameProfile != null ? (_cfg.Find(_gameProfile) ?? _cfg.Default) : _cfg.Current;
                f.Profile = active.Label;
                foreach (var p in active.Panels)
                {
                    int state, w, h, fps;
                    f.Panels.Add(new DiagFacts.PanelInfo
                    {
                        Name = p.DisplayName, Enabled = p.Enabled, IsWeb = p.IsWeb, IsCamera = p.IsCamera, IsMonitor = p.Monitor.Length > 0,
                        NoUrl = p.Url.Trim().Length == 0, Window = p.Window, Process = p.Process, Opacity = p.Opacity, ShowWhen = ShowWhenText(p),
                        State = _link.PanelStatus(p.Section, out state, out w, out h, out fps) ? state : -1
                    });
                }
            }
            int seq = ++_diagSeq;
            string dir = _cfg.Dir;
            _diag.Busy();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { f.Collect(dir); }
                catch (Exception) { }  // go on with what was found so far
                var items = Diagnosis.Evaluate(f);
                try { BeginInvoke((MethodInvoker)delegate { if (seq == _diagSeq && _diag != null) _diag.ShowResult(f, items); }); }
                catch (InvalidOperationException) { }  // app closed
            });
        }

        // ---------------- Status from the layer
        void UpdateStatus()
        {
            string app;
            _connected = _link.Connected(out app);
            if (_connected && Wheel.Valid) _link.WriteWheel(Wheel.Pos, Stopwatch.GetTimestamp());  // also while the wheel is still
            _game.Text = _connected
                ? L.T("● Connected · ", "● Conectado · ") + app
                : L.T("○ No VR game connected · changes are saved", "○ Nenhum jogo VR conectado · alterações salvas");
            _game.ForeColor = _connected ? Theme.Ok : Theme.Muted;

            // Which profile the game uses. A layer older than 0.8 only knows config.ini.
            string gp = null;
            bool pinned = false;
            if (_connected && !_link.ActiveProfile(out gp, out pinned)) gp = "";
            _gameExe = _connected ? app : "";
            if (_gameExe.Length > 0 && !_cfg.KnownGames.Exists(delegate (string g) { return string.Equals(g, _gameExe, StringComparison.OrdinalIgnoreCase); }))
            {
                _cfg.KnownGames.Add(_gameExe);  // offered later in "Games for this profile"
                Save();
            }
            _gamePinned = pinned;
            if (gp != _gameProfile)
            {
                _gameProfile = gp;
                if (gp != null)
                {
                    var p = _cfg.Find(gp);
                    if (p == null) { ReloadFromDisk(); p = _cfg.Find(gp) ?? _cfg.Default; }  // made outside the app
                    if (p != _cfg.Current)
                    {
                        if (_cropEditor != null && p.Panels.Find(delegate (PanelData x) { return x == _cropPanel; }) == null)
                            CloseCropEditor(true);  // the game switched profile: keep the crop drawn so far
                        EditProfile(p);  // edit what is on screen in VR
                    }
                }
            }
            UpdateProfileInfo();
            UpdateHeader(Current);

            // Repaint the sidebar only when some panel's status changed (avoids flicker).
            var sb = new StringBuilder(LiveEditing ? "1" : "0");
            foreach (var p in _cfg.Panels)
            {
                int state, w, h, fps;
                if (LiveEditing && _link.PanelStatus(p.Section, out state, out w, out h, out fps))
                    sb.Append('|').Append(state).Append(',').Append(w).Append('x').Append(h);
                else sb.Append("|-");
            }
            string status = sb.ToString();
            if (status != _lastStatus) { _lastStatus = status; _list.Invalidate(); }
            SyncWeb();
            if (_showPage.Visible) UpdatePreviewButton();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_saveDirty) SaveNow();  // don't lose the last change
            if (_fgHook != IntPtr.Zero) Native.UnhookWinEvent(_fgHook);
            if (_webHosts != null) _webHosts.Dispose();
            _saveTimer.Dispose();
            _link.Dispose();
            if (_poller != null) _poller.Dispose();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            base.OnFormClosed(e);
        }
    }

    // Small dialog: one text field, optional check boxes / helper buttons, inline validation.
    class PromptForm : Form
    {
        readonly RoundField _field;
        readonly Label _error;
        readonly RoundButton _ok, _cancel;
        int _y;
        public Func<string, string> Check;  // returns an error message, or null when fine
        public string Value { get { return _field.Box.Text.Trim(); } }

        public PromptForm(string title, string label, string value)
        {
            Text = title;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(440, 100);
            var l = new Label { Text = label, AutoSize = false, ForeColor = Theme.Muted };
            l.SetBounds(16, 14, 408, 18);
            Controls.Add(l);
            _field = new RoundField();
            _field.SetBounds(16, 36, 408, 28);
            _field.Box.Text = value;
            Controls.Add(_field);
            _y = 72;
            _error = new Label { AutoSize = false, ForeColor = Color.FromArgb(196, 43, 28), Visible = false };
            Controls.Add(_error);
            _ok = new RoundButton { Text = "OK", Style = ButtonStyle.Accent };
            _cancel = new RoundButton { Text = L.T("Cancel", "Cancelar"), DialogResult = DialogResult.Cancel };
            Controls.Add(_ok);
            Controls.Add(_cancel);
            AcceptButton = _ok;
            CancelButton = _cancel;
            _ok.Click += delegate
            {
                string err = Check != null ? Check(Value) : null;
                if (err != null) { _error.Text = err; _error.Visible = true; _field.Box.Focus(); return; }
                DialogResult = DialogResult.OK;
            };
            _field.Box.TextChanged += delegate { _error.Visible = false; };
            Shown += delegate { _field.Box.Focus(); _field.Box.SelectAll(); };
            Relayout();
        }

        public CheckBox AddCheck(string text, bool on)
        {
            var c = new Toggle { Text = text, Checked = on };
            c.SetBounds(16, _y, 408, 24);
            Controls.Add(c);
            _y += 28;
            Relayout();
            return c;
        }

        public RoundButton AddButton(string text, Action<TextBox> click)
        {
            var b = new RoundButton { Text = text };
            b.SetBounds(16, _y, 408, 28);
            b.Click += delegate { click(_field.Box); _field.Box.Focus(); };
            Controls.Add(b);
            _y += 34;
            Relayout();
            return b;
        }

        public void AddNote(string text)
        {
            var l = new Label { Text = text, AutoSize = false, ForeColor = Theme.Muted };
            l.SetBounds(16, _y, 408, 34);
            Controls.Add(l);
            _y += 38;
            Relayout();
        }

        void Relayout()
        {
            _error.SetBounds(16, _y, 408, 18);
            _ok.SetBounds(440 - 16 - 96 - 8 - 96, _y + 24, 96, 30);
            _cancel.SetBounds(440 - 16 - 96, _y + 24, 96, 30);
            ClientSize = new Size(440, _y + 24 + 30 + 14);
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
