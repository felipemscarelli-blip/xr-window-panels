// Web panels: a page from an address, shown in VR. The control app opens each page in a
// borderless browser window (WebView2) placed off-screen, and the layer captures that window
// like any other (its title is "XRWP Web [PanelN]"). Only WebHostForm touches WebView2, so a
// missing DLL or runtime turns web panels off without breaking the rest of the app.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace XRWindowPanels
{
    static class WebPage
    {
        public const string TitlePrefix = "XRWP Web [";
        public static string TitleFor(string section) { return TitlePrefix + section + "]"; }
        public static bool IsHostTitle(string title) { return title != null && title.StartsWith(TitlePrefix, StringComparison.Ordinal); }
        public static string ProcessName { get { return Path.GetFileName(Application.ExecutablePath); } }

        // "localhost:8888/Dash" -> http://localhost:8888/Dash, "example.com" -> https://example.com
        public static Uri Normalize(string url)
        {
            url = (url ?? "").Trim();
            if (url.Length == 0) return null;
            bool path = (url.Length > 2 && url[1] == ':' && (url[2] == '\\' || url[2] == '/')) || url.StartsWith("\\\\");
            if (path) url = new Uri(url).AbsoluteUri;  // C:\pages\dash.html -> file:///C:/pages/dash.html
            if (url.IndexOf("://", StringComparison.Ordinal) < 0 && !url.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                string host = url.Split('/', ':', '?', '#')[0].ToLowerInvariant();
                bool local = host == "localhost" || host.EndsWith(".local") || (host.Length > 0 && char.IsDigit(host[0]));
                url = (local ? "http://" : "https://") + url;
            }
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return null;
            bool web = u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps;
            if (web && u.Host.Length == 0) return null;
            if (!web && u.Scheme != Uri.UriSchemeFile && u.Scheme != "about") return null;
            return u;
        }

        // For labels: the page's own name when the address carries one (".../Overlay/benofficial2%20-%20Standings"
        // -> "benofficial2 - Standings", ".../Dash#SimHub%20-%20DDU8" -> "SimHub - DDU8"), else host and path.
        public static string Short(string url)
        {
            Uri u = Normalize(url);
            if (u != null && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            {
                string frag = u.Fragment.TrimStart('#');
                string[] segs = u.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                string name = frag.Length > 0 ? frag : (segs.Length > 0 ? segs[segs.Length - 1] : "");
                try { name = Uri.UnescapeDataString(name).Trim(); } catch (Exception) { }
                if (name.Length > 0) return name;
                return u.Authority;
            }
            return ShortRaw(url);
        }

        static string ShortRaw(string url)
        {
            string s = (url ?? "").Trim();
            if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || (s.Length > 2 && s[1] == ':'))
                return Path.GetFileName(s.Replace('/', '\\'));
            int i = s.IndexOf("://", StringComparison.Ordinal);
            if (i >= 0) s = s.Substring(i + 3);
            return s.TrimEnd('/');
        }
    }

    interface IWebHost : IDisposable
    {
        void Apply(PanelData p, Point offScreen, bool onScreen, bool paused);
        void Reload();
        string Status { get; }  // null = page loaded
    }

    // Opens, updates and closes the browser windows. UI thread only.
    class WebHosts : IDisposable
    {
        public class Want { public PanelData Panel; public bool OnScreen, Paused; }

        readonly Dictionary<string, IWebHost> _hosts = new Dictionary<string, IWebHost>(StringComparer.OrdinalIgnoreCase);
        readonly string _dataDir;
        public string Error { get; private set; }  // why web panels can't run at all

        public WebHosts(string dataDir) { _dataDir = dataDir; }

        public void Sync(List<Want> wanted)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Off-screen slots side by side to the left of every monitor, so pages never cover each other.
            Rectangle vs = SystemInformation.VirtualScreen;
            int x = vs.Left - 200;
            foreach (var w in wanted)
            {
                keep.Add(w.Panel.Section);
                IWebHost h;
                if (!_hosts.TryGetValue(w.Panel.Section, out h))
                {
                    if (Error != null) continue;
                    try { h = Create(w.Panel.Section); }
                    catch (Exception ex) { Error = Describe(ex); continue; }
                    _hosts[w.Panel.Section] = h;
                }
                x -= Math.Max(w.Panel.WebWidth, 200) + 50;
                h.Apply(w.Panel, new Point(x, vs.Top), w.OnScreen, w.Paused);
            }
            foreach (string key in new List<string>(_hosts.Keys))
                if (!keep.Contains(key)) { _hosts[key].Dispose(); _hosts.Remove(key); }
        }

        public bool IsOpen(string section) { return _hosts.ContainsKey(section); }

        public string StatusOf(string section)
        {
            if (Error != null) return Error;
            IWebHost h;
            return _hosts.TryGetValue(section, out h) ? h.Status : null;
        }

        public void Reload(string section)
        {
            IWebHost h;
            if (_hosts.TryGetValue(section, out h)) h.Reload();
        }

        // Kept out of Sync so that loading the WebView2 assemblies fails here, where it is caught.
        [MethodImpl(MethodImplOptions.NoInlining)]
        IWebHost Create(string section) { return new WebHostForm(section, _dataDir); }

        static string Describe(Exception ex)
        {
            if (ex is FileNotFoundException || ex is FileLoadException || ex is DllNotFoundException || ex is BadImageFormatException)
                return L.T("WebView2 files are missing next to the app - run the installer again",
                           "Arquivos do WebView2 faltando ao lado do app - rode o instalador de novo");
            return ex.Message;
        }

        public void Dispose()
        {
            foreach (var h in _hosts.Values) h.Dispose();
            _hosts.Clear();
        }
    }

    class WebHostForm : Form, IWebHost
    {
        // Caps requestAnimationFrame at window.__xrwpFps on any page (injected before the page's
        // own scripts). Without it a page animates at the monitor's refresh rate even though the
        // panel only copies it a few dozen times per second.
        const string Throttle = @"(() => {
  if (window.__xrwpCap) return;
  window.__xrwpCap = true;
  const raf = window.requestAnimationFrame.bind(window), caf = window.cancelAnimationFrame.bind(window);
  const pending = new Map();
  let next = 0, seq = 0;
  window.requestAnimationFrame = (cb) => {
    const id = ++seq, entry = {};
    const run = () => {
      entry.timer = 0;
      entry.rafId = raf((t) => {
        pending.delete(id);
        next = t + 1000 / (window.__xrwpFps || 30) - 2;  // every callback of a frame gets the same t
        cb(t);
      });
    };
    const wait = next - performance.now();
    if (wait > 1) entry.timer = setTimeout(run, wait); else run();
    pending.set(id, entry);
    return id;
  };
  window.cancelAnimationFrame = (id) => {
    const e = pending.get(id);
    if (!e) return;
    if (e.timer) clearTimeout(e.timer);
    if (e.rafId) caf(e.rafId);
    pending.delete(id);
  };
})();";

        // One browser for every web panel (the first costs ~180 MB, each extra page ~75 MB).
        static Task<CoreWebView2Environment> s_env;

        // The page is drawn through DirectComposition (WebView2 "visual hosting") into a window with
        // no redirection surface, so transparent parts of the page stay transparent and the layer
        // receives them as window alpha. A normal WebView2 control would paint them a solid color.
        CoreWebView2CompositionController _ctl;
        Dcomp.IDCompositionDevice _dcomp;
        Dcomp.IDCompositionTarget _target;
        Dcomp.IDCompositionVisual _visual;
        bool _ready, _busy, _disposed, _placed, _invalid;
        string _status;

        // Wanted vs applied
        string _wantUrl = "", _url;
        int _wantFps = 30, _fps;
        int _wantZoom = 100, _zoom;
        bool _wantPaused, _paused;
        string _scriptId;

        public WebHostForm(string section, string dataDir)
        {
            Text = WebPage.TitleFor(section);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            _status = L.T("Opening the page…", "Abrindo a página…");
            if (s_env == null)
            {
                // Native occlusion tracking would treat an off-screen window as hidden and stop drawing it.
                var opts = new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion");
                s_env = CoreWebView2Environment.CreateAsync(null, Path.Combine(dataDir, "WebView2"), opts);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00200000;  // WS_EX_NOREDIRECTIONBITMAP: the window shows only its composition visuals
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaintBackground(PaintEventArgs e) { }  // nothing to paint: DirectComposition draws the page

        public string Status { get { return _status; } }

        public void Apply(PanelData p, Point offScreen, bool onScreen, bool paused)
        {
            var size = new Size(Clamp(p.WebWidth, 200, 3840), Clamp(p.WebHeight, 150, 2160));
            Point where = onScreen ? OnScreen(size) : offScreen;
            if (ClientSize != size) ClientSize = size;
            if (Location != where) Location = where;
            if (TopMost != onScreen) TopMost = onScreen;
            if (!_placed) { _placed = true; Show(); }

            _wantUrl = p.Url ?? "";
            _wantFps = Clamp(p.MaxFps, 5, 90);
            _wantZoom = Clamp(p.WebZoom, 25, 300);
            _wantPaused = paused;
            SyncBrowser();
        }

        static Point OnScreen(Size size)
        {
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            return new Point(wa.Left + Math.Max(0, (wa.Width - size.Width) / 2), wa.Top + Math.Max(0, (wa.Height - size.Height) / 2));
        }

        public void Reload()
        {
            if (_ready && !_disposed) { _url = null; SyncBrowser(); }
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                var env = await s_env;
                _ctl = await env.CreateCoreWebView2CompositionControllerAsync(Handle);
                if (_disposed) { _ctl.Close(); return; }

                object dev;
                Dcomp.Check(Dcomp.DCompositionCreateDevice2(IntPtr.Zero, typeof(Dcomp.IDCompositionDevice).GUID, out dev));
                _dcomp = (Dcomp.IDCompositionDevice)dev;
                Dcomp.Check(_dcomp.CreateTargetForHwnd(Handle, true, out _target));
                Dcomp.Check(_dcomp.CreateVisual(out _visual));
                Dcomp.Check(_target.SetRoot(_visual));
                _ctl.RootVisualTarget = _visual;
                Dcomp.Check(_dcomp.Commit());

                _ctl.DefaultBackgroundColor = Color.Transparent;  // empty parts of the page stay see-through
                _ctl.ShouldDetectMonitorScaleChanges = false;     // page size in real pixels, wherever the window is
                _ctl.RasterizationScale = 1.0;
                _ctl.Bounds = new Rectangle(Point.Empty, ClientSize);
                _ctl.IsVisible = true;
                _ctl.CursorChanged += delegate { if (!_disposed) Native.SetCursor(_ctl.Cursor); };

                var core = _ctl.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                // Links that open a new window load in this one: a second window would be invisible.
                core.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs a) { a.Handled = true; core.Navigate(a.Uri); };
                core.NavigationCompleted += delegate (object s, CoreWebView2NavigationCompletedEventArgs a)
                {
                    if (_invalid) return;  // about:blank in place of a bad address: keep the message
                    _status = a.IsSuccess || a.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled ? null
                            : string.Format(L.T("Page did not load ({0})", "A página não carregou ({0})"), a.WebErrorStatus);
                };
                _ready = true;
                SyncBrowser();
            }
            catch (WebView2RuntimeNotFoundException)
            {
                _status = L.T("WebView2 Runtime is not installed (get it from microsoft.com/edge/webview2)",
                              "O WebView2 Runtime não está instalado (baixe em microsoft.com/edge/webview2)");
            }
            catch (Exception ex) { _status = ex.Message; }
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            if (_ctl != null && !_disposed) _ctl.Bounds = new Rectangle(Point.Empty, ClientSize);
        }

        // With visual hosting the browser gets no mouse input of its own: forward it, so the page can
        // be clicked (and logged into) while it is shown on the monitor.
        protected override void WndProc(ref Message m)
        {
            int msg = m.Msg;
            if (_ctl != null && !_disposed && ((msg >= 0x200 && msg <= 0x20E) || msg == 0x2A3))
            {
                long wp = m.WParam.ToInt64(), lp = m.LParam.ToInt64();
                var keys = (CoreWebView2MouseEventVirtualKeys)(wp & 0xFFFF);
                uint data = 0;
                var pt = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                if (msg == 0x20A || msg == 0x20E) { data = (uint)(short)((wp >> 16) & 0xFFFF); pt = PointToClient(pt); }  // wheel: screen coordinates
                else if (msg == 0x20B || msg == 0x20C || msg == 0x20D) data = (uint)((wp >> 16) & 0xFFFF);              // X buttons
                if (msg == 0x2A3) { keys = CoreWebView2MouseEventVirtualKeys.None; pt = Point.Empty; }
                if (msg == 0x201 || msg == 0x204 || msg == 0x207 || msg == 0x20B)
                {
                    Capture = true;
                    _ctl.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);  // so typing reaches the page
                }
                else if (msg == 0x202 || msg == 0x205 || msg == 0x208 || msg == 0x20C) Capture = false;
                if (msg == 0x200) Native.TrackLeave(Handle);
                try { _ctl.SendMouseInput((CoreWebView2MouseEventKind)msg, keys, data, pt); } catch (Exception) { }
                if (msg != 0x2A3) { m.Result = IntPtr.Zero; return; }
            }
            if (msg == 0x20 /*WM_SETCURSOR*/ && _ctl != null && !_disposed && (m.LParam.ToInt64() & 0xFFFF) == 1 /*HTCLIENT*/)
            {
                Native.SetCursor(_ctl.Cursor);
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }

        // Brings the browser in line with the wanted values, one async step at a time.
        async void SyncBrowser()
        {
            if (!_ready || _busy || _disposed) return;
            _busy = true;
            try
            {
                var core = _ctl.CoreWebView2;
                while (!_disposed)
                {
                    if (_wantFps != _fps)
                    {
                        _fps = _wantFps;
                        string set = "window.__xrwpFps=" + _fps + ";";
                        if (_scriptId != null) core.RemoveScriptToExecuteOnDocumentCreated(_scriptId);
                        _scriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(set + Throttle);
                        await core.ExecuteScriptAsync(set + Throttle);  // the page already open
                    }
                    else if (_wantZoom != _zoom)
                    {
                        _zoom = _wantZoom;
                        _ctl.ZoomFactor = _zoom / 100.0;
                    }
                    else if (_wantUrl != _url)
                    {
                        _url = _wantUrl;
                        Uri u = WebPage.Normalize(_url);
                        _invalid = u == null;
                        if (u == null)
                        {
                            _status = _url.Trim().Length == 0 ? L.T("Type the page address", "Digite o endereço da página")
                                                              : L.T("Invalid address", "Endereço inválido");
                            core.Navigate("about:blank");
                        }
                        else
                        {
                            _status = L.T("Loading…", "Carregando…");
                            core.Navigate(u.AbsoluteUri);
                        }
                    }
                    else if (_wantPaused != _paused)
                    {
                        // Hidden in VR (Ctrl+F12): stop the page so it costs nothing.
                        _paused = _wantPaused;
                        if (_paused)
                        {
                            _ctl.IsVisible = false;
                            try { await core.TrySuspendAsync(); } catch (Exception) { }
                        }
                        else
                        {
                            if (core.IsSuspended) core.Resume();
                            _ctl.IsVisible = true;
                        }
                    }
                    else break;
                }
            }
            catch (Exception ex) { if (!_disposed) _status = ex.Message; }
            finally { _busy = false; }
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (_ctl != null) { try { _ctl.Close(); } catch (Exception) { } _ctl = null; }
                foreach (object o in new object[] { _visual, _target, _dcomp })
                    if (o != null) try { Marshal.ReleaseComObject(o); } catch (Exception) { }
                _visual = null; _target = null; _dcomp = null;
            }
            base.Dispose(disposing);
        }

        static class Native
        {
            [DllImport("user32.dll")] public static extern IntPtr SetCursor(IntPtr cursor);
            [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize, dwFlags; public IntPtr hwnd; public int dwHoverTime; }
            [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
            public static void TrackLeave(IntPtr hwnd)
            {
                var e = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)), dwFlags = 2 /*TME_LEAVE*/, hwnd = hwnd };
                TrackMouseEvent(ref e);
            }
        }
    }

    // The few DirectComposition calls the web host needs (dcomp.h). Methods are listed in vtable
    // order up to the last one used; the others are placeholders.
    static class Dcomp
    {
        [DllImport("dcomp.dll")]
        public static extern int DCompositionCreateDevice2(IntPtr renderingDevice, [In] ref Guid iid,
            [MarshalAs(UnmanagedType.IUnknown)] out object device);
        public static int DCompositionCreateDevice2(IntPtr renderingDevice, Guid iid, out object device)
        {
            return DCompositionCreateDevice2(renderingDevice, ref iid, out device);
        }

        public static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        [ComImport, Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDCompositionDevice
        {
            [PreserveSig] int Commit();
            [PreserveSig] int WaitForCommitCompletion();
            [PreserveSig] int GetFrameStatistics(IntPtr statistics);
            [PreserveSig] int CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IDCompositionTarget target);
            [PreserveSig] int CreateVisual(out IDCompositionVisual visual);
        }

        [ComImport, Guid("4D93059D-097B-4651-9A60-F0F25116E2F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDCompositionVisual { }  // only passed around

        [ComImport, Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDCompositionTarget
        {
            [PreserveSig] int SetRoot(IDCompositionVisual visual);
        }
    }
}
