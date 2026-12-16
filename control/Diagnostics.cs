// "Why doesn't it show?": finds out why the panels are not in VR and says what to do.
// DiagFacts.Collect looks at the PC, Diagnosis.Evaluate turns the facts into a list of findings
// (no Windows calls there, so every case can be tested), DiagView shows them.
//
// Which programs use OpenXR and which ones loaded the layer comes from asking Windows who has the
// runtime's and the layer's DLL open. The game's memory is never read and nothing is put into it,
// so this is safe with anti-cheat and also works for games running as administrator.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace XRWindowPanels
{
    enum DiagLevel { Problem, Warn, Ok, Info }

    class DiagItem
    {
        public DiagLevel Level;
        public string Title, Text;
    }

    // ------------------------------------------------------------------ Facts
    class DiagFacts
    {
        public class Layer { public bool Machine, Enabled, FilesOk; public string Manifest; }
        public class App { public int Pid; public string Exe; public bool HasLayer; }
        public class PanelInfo
        {
            public string Name;
            public bool Enabled, IsWeb, IsCamera, IsMonitor, NoUrl;
            public int State = -1;          // PanelState of src/shared.h, -1 = the layer doesn't list it
            public float Opacity = 1;
            public string Window = "", Process = "", ShowWhen = "";
            public bool ProcessOpen, TitleOpen, Minimized;  // what is open on the desktop for it
        }

        public List<Layer> Ours = new List<Layer>();      // our registrations
        public List<string> Others = new List<string>();  // other layers (for the report)
        public string Windows = "";     // version (for the report)
        public string DisabledBy;       // environment variable that turns the layer off everywhere
        public string SimQvfrFile;      // Sim-QVFR settings file that switches the layer off
        public string Runtime, RuntimeName = "";  // active OpenXR runtime (manifest path, null = none)
        public bool RuntimeOk, RuntimeIsSteamVr;
        public List<App> XrApps = new List<App>();      // programs running with OpenXR
        public List<App> OpenVrApps = new List<App>();  // programs using SteamVR directly

        public string LogExe = "", LogVersion = "", LogApi = "";  // last program the layer loaded into (layer.log)
        public bool LogReady, LogFailed, LogEnded;
        public DateTime LogDate;

        // From the app's link with the layer
        public bool Connected;
        public string Game = "", Profile = "";
        public List<PanelInfo> Panels = new List<PanelInfo>();

        const string LayerName = "XR_APILAYER_NOVENDOR_window_panels";
        const string LayerDll = "XRWindowPanels.dll";
        const string DisableVar = "DISABLE_XR_WINDOW_PANELS";
        const string LayersKey = @"SOFTWARE\Khronos\OpenXR\1\ApiLayers\Implicit";

        // Reads files, registry and windows: run it off the UI thread.
        public void Collect(string dataDir)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                if (key != null) Windows = key.GetValue("DisplayVersion") + " (" + key.GetValue("CurrentBuild") + ")";

            var simQvfr = new List<string>();
            foreach (bool machine in new[] { true, false })
                using (var hive = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var key = hive.OpenSubKey(LayersKey))
                {
                    if (key == null) continue;
                    foreach (string path in key.GetValueNames())
                    {
                        object v = key.GetValue(path);
                        bool on = v is int && (int)v == 0;
                        string file = path.Substring(path.LastIndexOf('\\') + 1);
                        if (string.Equals(file, LayerName + ".json", StringComparison.OrdinalIgnoreCase))
                            Ours.Add(new Layer { Machine = machine, Enabled = on, Manifest = path,
                                                 FilesOk = File.Exists(path) && File.Exists(Path.Combine(Path.GetDirectoryName(path), LayerDll)) });
                        else
                        {
                            Others.Add(file + (on ? "" : " (off)"));
                            if (string.Equals(file, "XR_APILAYER_SIM_qvfr.json", StringComparison.OrdinalIgnoreCase)) simQvfr.Add(path);
                        }
                    }
                }

            foreach (var where in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                if (Environment.GetEnvironmentVariable(DisableVar, where) != null) DisabledBy = DisableVar;

            foreach (string path in simQvfr) CheckSimQvfr(Path.GetDirectoryName(Path.GetDirectoryName(path)));

            CollectApps(FindRuntime());
            ReadLog(Path.Combine(dataDir, "layer.log"));
            CheckWindows();
        }

        // The Sim-QVFR launcher has its own list of layers to switch off for the games it starts.
        void CheckSimQvfr(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            var files = new List<string> { Path.Combine(dir, "sim-qvfr.ini") };
            string games = Path.Combine(dir, "games");
            if (Directory.Exists(games))
                foreach (string game in Directory.GetDirectories(games)) files.AddRange(Directory.GetFiles(game, "sim-qvfr-*.ini"));
            foreach (string f in files)
            {
                var sb = new StringBuilder(2048);
                Native.GetPrivateProfileString("launcher", "off_layers", "", sb, sb.Capacity, f);
                if (SimQvfrFile == null && sb.ToString().IndexOf(LayerName, StringComparison.OrdinalIgnoreCase) >= 0) SimQvfrFile = f;
            }
        }

        // Active runtime. Returns its DLL, null when there is none.
        string FindRuntime()
        {
            Runtime = Environment.GetEnvironmentVariable("XR_RUNTIME_JSON");
            if (string.IsNullOrEmpty(Runtime))
                using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hive.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1"))
                    Runtime = key != null ? key.GetValue("ActiveRuntime") as string : null;
            if (string.IsNullOrEmpty(Runtime)) { Runtime = null; return null; }
            try
            {
                string json = File.ReadAllText(Runtime);
                RuntimeName = JsonString(json, "name");
                string dll = JsonString(json, "library_path");
                if (dll.Length == 0) return null;
                dll = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Runtime), dll));
                if (RuntimeName.Length == 0) RuntimeName = Path.GetFileNameWithoutExtension(dll);
                RuntimeOk = File.Exists(dll);
                RuntimeIsSteamVr = string.Equals(Path.GetFileName(dll), "vrclient_x64.dll", StringComparison.OrdinalIgnoreCase);
                return RuntimeOk ? dll : null;
            }
            catch (Exception) { return null; }  // missing or unreadable: RuntimeOk stays false
        }

        static string JsonString(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? Unescape(m.Groups[1].Value) : "";
        }
        static string Unescape(string s) { return s.Replace("\\\\", "\\").Replace("\\/", "/"); }

        void CollectApps(string runtimeDll)
        {
            var withLayer = new HashSet<int>();
            foreach (var l in Ours)
                if (l.FilesOk) withLayer.UnionWith(FileUsers.Of(Path.Combine(Path.GetDirectoryName(l.Manifest), LayerDll)));
            var windows = VisibleWindowPids();
            var seen = new HashSet<int>();
            foreach (int pid in withLayer) AddApp(XrApps, seen, pid, true, null);
            if (runtimeDll != null)
                foreach (int pid in FileUsers.Of(runtimeDll))
                    if (windows.Contains(pid)) AddApp(XrApps, seen, pid, false, Path.GetDirectoryName(runtimeDll));
            if (RuntimeIsSteamVr) return;  // same DLL for OpenXR and OpenVR: can't tell them apart
            foreach (string root in SteamVrFolders())
                foreach (int pid in FileUsers.Of(Path.Combine(root, "bin", "win64", "vrclient_x64.dll")))
                    if (windows.Contains(pid)) AddApp(OpenVrApps, seen, pid, false, root);
        }

        // skipDir: the headset's own programs live next to the runtime.
        static void AddApp(List<App> list, HashSet<int> seen, int pid, bool hasLayer, string skipDir)
        {
            if (seen.Contains(pid)) return;
            string path = XRWindowPanels.Windows.ProcessPath((uint)pid);
            if (path == null) return;
            if (skipDir != null && path.StartsWith(skipDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return;
            string exe = Path.GetFileName(path);
            switch (exe.ToLowerInvariant())
            {
                case "steam.exe": case "steamwebhelper.exe": case "vrmonitor.exe": case "vrserver.exe": case "vrcompositor.exe":
                case "vrdashboard.exe": case "vrwebhelper.exe": case "vrstartup.exe": case "explorer.exe": return;
            }
            seen.Add(pid);
            list.Add(new App { Pid = pid, Exe = exe, HasLayer = hasLayer });
        }

        static List<string> SteamVrFolders()
        {
            var list = new List<string>();
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"openvr\openvrpaths.vrpath");
            if (!File.Exists(file)) return list;
            var m = Regex.Match(File.ReadAllText(file), "\"runtime\"\\s*:\\s*\\[([^\\]]*)\\]");
            foreach (Match s in Regex.Matches(m.Groups[1].Value, "\"((?:[^\"\\\\]|\\\\.)*)\"")) list.Add(Unescape(s.Groups[1].Value));
            return list;
        }

        static HashSet<int> VisibleWindowPids()
        {
            var pids = new HashSet<int>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                uint pid;
                if (Native.IsWindowVisible(h) && Native.GetWindowThreadProcessId(h, out pid) != 0) pids.Add((int)pid);
                return true;
            }, IntPtr.Zero);
            return pids;
        }

        // The layer starts a new layer.log in each program it loads into.
        void ReadLog(string file)
        {
            if (!File.Exists(file)) return;
            LogDate = File.GetLastWriteTime(file);
            using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(s, Encoding.UTF8))
                ParseLog(r.ReadToEnd());
        }

        public void ParseLog(string text)
        {
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                var m = Regex.Match(line, @"XR Window Panels v(\S+) loaded into (.+)$");
                if (m.Success)
                {
                    LogVersion = m.Groups[1].Value;
                    string path = m.Groups[2].Value;
                    LogExe = path.Substring(path.LastIndexOf('\\') + 1);
                    LogApi = "";
                    LogReady = LogFailed = LogEnded = false;
                    continue;
                }
                m = Regex.Match(line, @"Session uses (.+) - only D3D11 and D3D12 are supported");
                if (m.Success) { LogApi = m.Groups[1].Value; LogReady = LogFailed = LogEnded = false; }
                else if (line.EndsWith(" session ready")) { LogApi = ""; LogReady = true; LogFailed = LogEnded = false; }
                else if (line.Contains("Session init failed") || line.Contains("Exception during session init")) { LogFailed = true; LogReady = false; }
                else if (line.EndsWith("Session destroyed")) LogEnded = true;
            }
        }

        // For panels whose window the layer can't find: what is open on the desktop.
        void CheckWindows()
        {
            if (Panels.Exists(delegate (PanelInfo p) { return p.State == 1; })) MatchWindows(XRWindowPanels.Windows.List());
        }

        public void MatchWindows(List<WinItem> open)
        {
            foreach (var p in Panels)
                foreach (var w in open)
                {
                    bool process = p.Process.Length == 0 || string.Equals(w.Process, p.Process, StringComparison.OrdinalIgnoreCase);
                    bool title = p.Window.Length == 0 || w.Title.IndexOf(p.Window, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (p.Process.Length > 0 && process) p.ProcessOpen = true;
                    if (!process || !title) continue;
                    p.TitleOpen = true;
                    p.Minimized = w.Minimized;
                }
        }
    }

    // Processes that have a file open or loaded as a DLL: a question to Windows about the file.
    static class FileUsers
    {
        [StructLayout(LayoutKind.Sequential)] struct IoStatus { public IntPtr Status, Information; }
        [DllImport("ntdll.dll")]
        static extern int NtQueryInformationFile(SafeFileHandle file, out IoStatus io, IntPtr buffer, int length, int infoClass);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        public static List<int> Of(string file)
        {
            var pids = new List<int>();
            if (!File.Exists(file)) return pids;
            const int size = 64 * 1024, ProcessIdsUsingFile = 47;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                using (var h = CreateFile(file, 0x80 /*FILE_READ_ATTRIBUTES*/, 7, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0, IntPtr.Zero))
                {
                    IoStatus io;
                    if (h.IsInvalid || NtQueryInformationFile(h, out io, buf, size, ProcessIdsUsingFile) < 0) return pids;
                    int n = Math.Min(Marshal.ReadInt32(buf), size / IntPtr.Size - 1);
                    for (int i = 0; i < n; i++) pids.Add((int)Marshal.ReadIntPtr(buf, IntPtr.Size * (i + 1)));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return pids;
        }
    }

    // ------------------------------------------------------------------ Findings
    static class Diagnosis
    {
        // Worst first.
        public static List<DiagItem> Evaluate(DiagFacts f)
        {
            var list = new List<DiagItem>();
            Install(f, list);
            bool setupBroken = list.Exists(delegate (DiagItem i) { return i.Level == DiagLevel.Problem; });
            Game(f, setupBroken, list);
            if (f.Connected) Panels(f, list);
            var sorted = new List<DiagItem>();
            foreach (DiagLevel level in new[] { DiagLevel.Problem, DiagLevel.Warn, DiagLevel.Ok, DiagLevel.Info })
                sorted.AddRange(list.FindAll(delegate (DiagItem i) { return i.Level == level; }));
            return sorted;
        }

        public static string Headline(DiagFacts f, List<DiagItem> items)
        {
            int problems = items.FindAll(delegate (DiagItem i) { return i.Level == DiagLevel.Problem; }).Count;
            int warns = items.FindAll(delegate (DiagItem i) { return i.Level == DiagLevel.Warn; }).Count;
            if (problems == 1) return L.T("Found a problem", "Encontrei um problema");
            if (problems > 1) return string.Format(L.T("Found {0} problems", "Encontrei {0} problemas"), problems);
            if (warns == 1) return L.T("One thing to check", "Um ponto para conferir");
            if (warns > 1) return string.Format(L.T("{0} things to check", "{0} pontos para conferir"), warns);
            if (f.Connected) return L.T("Everything is working", "Está tudo funcionando");
            return L.T("Nothing wrong with the installation", "Nada de errado na instalação");
        }

        static void Add(List<DiagItem> list, DiagLevel level, string title, string text)
        {
            list.Add(new DiagItem { Level = level, Title = title, Text = text });
        }

        static void Install(DiagFacts f, List<DiagItem> list)
        {
            string again = L.T("Run Install.cmd again (it is in the release zip) and reopen the game.",
                               "Rode o Install.cmd de novo (ele está no zip da versão) e abra o jogo outra vez.");
            var on = f.Ours.FindAll(delegate (DiagFacts.Layer l) { return l.Enabled; });
            var good = on.FindAll(delegate (DiagFacts.Layer l) { return l.FilesOk; });
            if (f.Ours.Count == 0)
                Add(list, DiagLevel.Problem, L.T("The layer is not installed", "A camada não está instalada"),
                    L.T("It is not in Windows' list of OpenXR layers, so no game loads it. ",
                        "Ela não está na lista de camadas OpenXR do Windows, então nenhum jogo a carrega. ") + again);
            else if (on.Count == 0)
                Add(list, DiagLevel.Problem, L.T("The layer is switched off in Windows", "A camada está desligada no Windows"),
                    L.T("Another program that manages OpenXR layers switched it off for every game. Switch it back on in that program, or fix it here: ",
                        "Outro programa que gerencia camadas OpenXR a desligou para todos os jogos. Ligue de novo nesse programa, ou resolva assim: ") + again);
            else if (good.Count == 0)
                Add(list, DiagLevel.Problem, L.T("Files of the layer are missing", "Faltam arquivos da camada"),
                    string.Format(L.T("They should be in {0}. An antivirus may have removed them. ", "Eles deveriam estar em {0}. Um antivírus pode ter apagado. "),
                                  Path.GetDirectoryName(on[0].Manifest)) + again);
            else if (good.Count > 1)
                Add(list, DiagLevel.Warn, L.T("The layer is registered twice", "A camada está registrada duas vezes"),
                    L.T("Games may load it twice. ", "Os jogos podem carregá-la duas vezes. ") + again);
            else if (!good[0].Machine)
                Add(list, DiagLevel.Warn, L.T("The layer is installed for your user only", "A camada está instalada só para o seu usuário"),
                    L.T("Some games, such as iRacing, only look at the list for all users. ", "Alguns jogos, como o iRacing, só olham a lista de todos os usuários. ") + again);
            else
                Add(list, DiagLevel.Ok, L.T("Layer installed and switched on", "Camada instalada e ligada"), "");

            if (f.DisabledBy != null)
                Add(list, DiagLevel.Problem, L.T("An environment variable switches the layer off", "Uma variável de ambiente desliga a camada"),
                    string.Format(L.T("Remove {0} in Windows (search for \"environment variables\" in the Start menu), then restart the PC.",
                                      "Apague {0} no Windows (procure \"variáveis de ambiente\" no menu Iniciar) e reinicie o PC."), f.DisabledBy));

            // Not the cause when a game has the layer right now: it was started another way.
            bool loaded = f.Connected || f.XrApps.Exists(delegate (DiagFacts.App a) { return a.HasLayer; });
            if (f.SimQvfrFile != null)
                Add(list, loaded ? DiagLevel.Warn : DiagLevel.Problem, L.T("Sim-QVFR switches the layer off", "O Sim-QVFR desliga a camada"),
                    L.T("Games started from its launcher don't load XR Window Panels. In the launcher, on the Game tab, open OpenXR layers, switch XR Window Panels on and start the game again.",
                        "Os jogos abertos pelo launcher dele não carregam o XR Window Panels. No launcher, na aba Jogo, abra Camadas OpenXR, ligue o XR Window Panels e abra o jogo de novo."));

            if (f.Runtime == null)
                Add(list, DiagLevel.Problem, L.T("No OpenXR runtime is active", "Nenhum runtime OpenXR está ativo"),
                    L.T("In your headset's software (Pimax Play, SteamVR, Meta...), choose it as the system's OpenXR runtime.",
                        "No programa do seu headset (Pimax Play, SteamVR, Meta...), escolha-o como o runtime OpenXR do sistema."));
            else if (!f.RuntimeOk)
                Add(list, DiagLevel.Problem, L.T("The active OpenXR runtime can't be used", "O runtime OpenXR ativo não pode ser usado"),
                    string.Format(L.T("Windows points to {0}, but the file or its DLL is missing. Choose the OpenXR runtime again in your headset's software.",
                                      "O Windows aponta para {0}, mas falta esse arquivo ou a DLL dele. Escolha de novo o runtime OpenXR no programa do seu headset."), f.Runtime));
            else
                Add(list, DiagLevel.Info, L.T("OpenXR runtime: ", "Runtime OpenXR: ") + f.RuntimeName, "");
        }

        static void Game(DiagFacts f, bool setupBroken, List<DiagItem> list)
        {
            if (f.Connected)
            {
                Add(list, DiagLevel.Ok, string.Format(L.T("Connected to {0}", "Conectado ao {0}"), f.Game),
                    string.Format(L.T("Profile in use: {0}", "Perfil em uso: {0}"), f.Profile));
                return;
            }
            foreach (var a in f.XrApps)
            {
                if (!a.HasLayer)
                {
                    string text = setupBroken
                        ? L.T("Fix the problem above, then close and reopen the game.", "Resolva o problema acima, depois feche e abra o jogo.")
                        : L.T("If you have just installed the layer or switched it on, close and reopen the game. If it stays like this, whatever starts the game (a launcher or a mod) is switching the layer off.",
                              "Se você acabou de instalar ou ligar a camada, feche e abra o jogo. Se continuar assim, quem abre o jogo (um launcher ou um mod) está desligando a camada.");
                    if (f.RuntimeIsSteamVr)
                        text += L.T(" It may also be using SteamVR directly (OpenVR): if the game offers OpenXR, choose it.",
                                    " Ele também pode estar usando o SteamVR direto (OpenVR): se o jogo oferecer OpenXR, escolha essa opção.");
                    Add(list, f.RuntimeIsSteamVr ? DiagLevel.Warn : DiagLevel.Problem,
                        string.Format(L.T("{0} is open without the layer", "{0} está aberto sem a camada"), a.Exe), text);
                    continue;
                }
                bool log = string.Equals(a.Exe, f.LogExe, StringComparison.OrdinalIgnoreCase);
                if (log && f.LogApi.Length > 0)
                    Add(list, DiagLevel.Problem, string.Format(L.T("{0} uses {1}", "{0} usa {1}"), a.Exe, f.LogApi),
                        L.T("The panels only work in Direct3D 11 and Direct3D 12 games. If the game lets you choose, pick DirectX.",
                            "Os painéis só funcionam em jogos Direct3D 11 e Direct3D 12. Se o jogo deixar escolher, use DirectX."));
                else if (log && f.LogFailed)
                    Add(list, DiagLevel.Problem, string.Format(L.T("The layer could not start in {0}", "A camada não conseguiu iniciar no {0}"), a.Exe),
                        L.T("Close and reopen the game. If it happens again, copy the report below and send it with the file layer.log.",
                            "Feche e abra o jogo. Se acontecer de novo, copie o relatório abaixo e envie junto com o arquivo layer.log."));
                else if (log && f.LogReady && !f.LogEnded)
                    Add(list, DiagLevel.Warn, string.Format(L.T("{0} is not drawing in VR right now", "{0} não está desenhando no VR agora"), a.Exe),
                        L.T("The layer is loaded. Put the headset on, or wait for the game to finish loading, and check again.",
                            "A camada está carregada. Coloque o headset, ou espere o jogo terminar de carregar, e verifique de novo."));
                else
                    Add(list, DiagLevel.Warn, string.Format(L.T("{0} has not started VR", "{0} não iniciou o VR"), a.Exe),
                        L.T("The layer is loaded and waiting. Start the game in VR mode, or wait for it to finish loading, and check again.",
                            "A camada está carregada e esperando. Inicie o jogo no modo VR, ou espere ele terminar de carregar, e verifique de novo."));
            }
            if (f.XrApps.Count > 0) return;

            if (f.OpenVrApps.Count > 0)
            {
                var names = new List<string>();
                foreach (var a in f.OpenVrApps) if (!names.Contains(a.Exe)) names.Add(a.Exe);
                Add(list, DiagLevel.Warn, string.Format(L.T("Using SteamVR directly, not OpenXR: {0}", "Usando o SteamVR direto, e não o OpenXR: {0}"), string.Join(", ", names.ToArray())),
                    L.T("If one of these is your game, choose OpenXR in its options or when starting it from Steam. The panels only appear in OpenXR.",
                        "Se um deles é o seu jogo, escolha OpenXR nas opções dele ou ao abrir pela Steam. Os painéis só aparecem em OpenXR."));
                return;
            }
            string last = "";
            if (f.LogExe.Length > 0)
            {
                last = " " + string.Format(L.T("The last game with the layer was {0} ({1}).", "O último jogo com a camada foi o {0} ({1})."), f.LogExe, f.LogDate.ToString("g", CultureInfo.CurrentCulture));
                if (f.LogApi.Length > 0) last += " " + string.Format(L.T("It used {0}, which the panels don't support.", "Ele usou {0}, que os painéis não suportam."), f.LogApi);
            }
            Add(list, DiagLevel.Info, L.T("No VR game is open", "Nenhum jogo VR aberto"),
                L.T("Open the game in VR and click Check again to test the rest. If your game is already open, it is not using OpenXR.",
                    "Abra o jogo em VR e clique em Verificar de novo para testar o resto. Se o seu jogo já está aberto, ele não está usando OpenXR.") + last);
        }

        static void Panels(DiagFacts f, List<DiagItem> list)
        {
            var on = f.Panels.FindAll(delegate (DiagFacts.PanelInfo p) { return p.Enabled; });
            if (on.Count == 0)
            {
                Add(list, DiagLevel.Problem, string.Format(L.T("The profile \"{0}\" has no enabled panel", "O perfil \"{0}\" não tem painel ativo"), f.Profile),
                    f.Panels.Count == 0
                        ? L.T("Add a panel to it, or right-click a panel of another profile and copy it here.", "Adicione um painel nele, ou clique com o botão direito num painel de outro perfil e copie para cá.")
                        : L.T("Select a panel and switch on Enabled.", "Selecione um painel e ligue a opção Ativo."));
                return;
            }
            if (on.Exists(delegate (DiagFacts.PanelInfo p) { return p.State == 4; }))
            {
                Add(list, DiagLevel.Problem, L.T("The panels are hidden", "Os painéis estão escondidos"), L.T("Press Ctrl+F12 to show them.", "Aperte Ctrl+F12 para mostrar."));
                return;
            }
            var showing = new List<string>();
            foreach (var p in on)
            {
                switch (p.State)
                {
                    case 3:
                        if (p.Opacity >= 0.3f) { showing.Add(p.Name); break; }
                        Add(list, DiagLevel.Warn, string.Format(L.T("{0}: almost transparent", "{0}: quase transparente"), p.Name),
                            string.Format(L.T("It is in VR with {0:0}% opacity. Raise the opacity.", "Está no VR com {0:0}% de opacidade. Aumente a opacidade."), p.Opacity * 100));
                        break;
                    case 6:
                        Add(list, DiagLevel.Info, string.Format(L.T("{0}: waiting", "{0}: esperando"), p.Name),
                            string.Format(L.T("This panel {0} (option Show).", "Este painel {0} (opção Mostrar)."), p.ShowWhen));
                        break;
                    case 5:
                        Add(list, DiagLevel.Problem, string.Format(L.T("{0}: camera in use", "{0}: câmera em uso"), p.Name),
                            L.T("Another program (Discord, OBS, Camo...) has the camera. Close it there and the panel comes back by itself.",
                                "Outro programa (Discord, OBS, Camo...) está com a câmera. Feche por lá e o painel volta sozinho."));
                        break;
                    case 1:
                        Add(list, DiagLevel.Problem, string.Format(L.T("{0}: not found", "{0}: não encontrado"), p.Name), NotFound(p));
                        break;
                    default:
                        Add(list, DiagLevel.Warn, string.Format(L.T("{0}: no image yet", "{0}: ainda sem imagem"), p.Name),
                            L.T("The capture is starting. If it stays like this, check that the window is not minimized.",
                                "A captura está iniciando. Se continuar assim, confira se a janela não está minimizada."));
                        break;
                }
            }
            if (showing.Count > 0)
                Add(list, DiagLevel.Ok, L.T("In VR now: ", "No VR agora: ") + string.Join(", ", showing.ToArray()),
                    L.T("Can't see a panel? Look straight ahead and press Ctrl+F11 to bring them all in front of you.",
                        "Não está vendo algum? Olhe para a frente e aperte Ctrl+F11 para trazer todos para a sua frente."));
        }

        static string NotFound(DiagFacts.PanelInfo p)
        {
            if (p.IsCamera)
                return L.T("The camera is not connected, or Windows gave it another name. Connect it, or choose it again in the list.",
                           "A câmera não está conectada, ou o Windows mudou o nome dela. Conecte, ou escolha de novo na lista.");
            if (p.IsMonitor)
                return L.T("This monitor is off, unplugged or duplicating another one. Choose Extend in the Windows display settings.",
                           "Este monitor está desligado, desconectado ou duplicando outro. Escolha Estender nas configurações de tela do Windows.");
            if (p.IsWeb)
                return p.NoUrl ? L.T("Type the page address.", "Digite o endereço da página.")
                               : L.T("The page is still opening. If it stays like this, click the reload button on the panel.",
                                     "A página ainda está abrindo. Se continuar assim, clique no botão de recarregar do painel.");
            if (p.TitleOpen && p.Minimized)
                return L.T("The window is minimized. Restore it: it can stay behind the game.", "A janela está minimizada. Restaure: ela pode ficar atrás do jogo.");
            if (p.TitleOpen)
                return L.T("The window is open, but it is of another type. Set Window type to Any.", "A janela está aberta, mas é de outro tipo. Mude o Tipo de janela para Qualquer.");
            if (p.ProcessOpen)
                return string.Format(L.T("{0} is open, but none of its windows has \"{1}\" in the title. Choose the window again, or clear the title to use any window of the program.",
                                         "O {0} está aberto, mas nenhuma janela dele tem \"{1}\" no título. Escolha a janela de novo, ou apague o título para usar qualquer janela do programa."), p.Process, p.Window);
            return string.Format(L.T("Open the program: {0}", "Abra o programa: {0}"), p.Process.Length > 0 ? p.Process : p.Window);
        }

        // Text to paste in a request for help. The user's folder becomes %USERPROFILE%.
        public static string Report(DiagFacts f, List<DiagItem> items)
        {
            var sb = new StringBuilder();
            sb.AppendLine("XR Window Panels v" + AppVersion.Text + " · Windows " + f.Windows);
            sb.AppendLine(Headline(f, items));
            sb.AppendLine();
            foreach (var i in items)
            {
                string mark = i.Level == DiagLevel.Problem ? "[X] " : i.Level == DiagLevel.Warn ? "[!] " : i.Level == DiagLevel.Ok ? "[ok] " : "[i] ";
                sb.AppendLine(mark + i.Title + (i.Text.Length > 0 ? " - " + i.Text : ""));
            }
            sb.AppendLine();
            foreach (var l in f.Ours)
                sb.AppendLine("Layer: " + (l.Machine ? "HKLM" : "HKCU") + (l.Enabled ? " on " : " off ") + (l.FilesOk ? "" : "(files missing) ") + l.Manifest);
            if (f.Others.Count > 0) sb.AppendLine("Other layers: " + string.Join(", ", f.Others.ToArray()));
            sb.AppendLine("Runtime: " + (f.Runtime ?? "none"));
            if (f.LogExe.Length > 0)
                sb.AppendLine("Last log: " + f.LogExe + ", layer v" + f.LogVersion + ", " + f.LogDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                              (f.LogReady ? ", ready" : "") + (f.LogApi.Length > 0 ? ", " + f.LogApi : "") + (f.LogFailed ? ", failed" : "") + (f.LogEnded ? ", ended" : ""));
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Regex.Replace(sb.ToString(), Regex.Escape(home), "%USERPROFILE%", RegexOptions.IgnoreCase);
        }
    }

    // ------------------------------------------------------------------ View
    // Covers the main column of the app instead of being a window of its own, so it also shows in VR.
    class DiagView : Panel
    {
        readonly Label _title;
        readonly DiagList _rows = new DiagList();
        readonly RoundButton _again, _copy;
        string _report = "";
        public event Action Again, Closed;

        public DiagView()
        {
            BackColor = Theme.Bg;
            _title = new Label { AutoSize = false, Font = new Font("Segoe UI Semibold", 13f), ForeColor = Theme.Fg };
            _again = new RoundButton { Text = L.T("Check again", "Verificar de novo"), Style = ButtonStyle.Accent };
            _copy = new RoundButton { Text = L.T("Copy report", "Copiar relatório") };
            var close = new RoundButton { Text = L.T("Close", "Fechar") };
            _again.Click += delegate { if (Again != null) Again(); };
            close.Click += delegate { if (Closed != null) Closed(); };
            _copy.Click += delegate
            {
                try { Clipboard.SetText(_report); _copy.Text = L.T("Copied", "Copiado"); }
                catch (ExternalException) { }  // another program has the clipboard
            };
            _title.SetBounds(12, 10, 556, 28);
            _rows.SetBounds(14, 46, 556, 500);
            _again.SetBounds(14, 558, 150, 32);
            _copy.SetBounds(172, 558, 150, 32);
            close.SetBounds(470, 558, 100, 32);
            Controls.AddRange(new Control[] { _title, _rows, _again, _copy, close });
            Busy();
        }

        public void Busy()
        {
            _title.Text = L.T("Checking...", "Verificando...");
            _again.Enabled = _copy.Enabled = false;
        }

        public void ShowResult(DiagFacts f, List<DiagItem> items)
        {
            _title.Text = Diagnosis.Headline(f, items);
            _report = Diagnosis.Report(f, items);
            _copy.Text = L.T("Copy report", "Copiar relatório");
            _again.Enabled = _copy.Enabled = true;
            _rows.SetItems(items);
        }
    }

    // Findings as cards, with a scroll bar when they don't fit.
    class DiagList : Panel
    {
        List<DiagItem> _items = new List<DiagItem>();

        public DiagList()
        {
            AutoScroll = true;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetItems(List<DiagItem> items)
        {
            _items = items;
            AutoScrollPosition = Point.Empty;
            using (var g = CreateGraphics()) AutoScrollMinSize = new Size(0, Draw(g, false));
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Focus(); }  // for the mouse wheel
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics, true); }

        // Returns the total height.
        int Draw(Graphics g, bool paint)
        {
            float s = Theme.Scale(this);
            int pad = (int)(12 * s), gap = (int)(8 * s), left = (int)(44 * s), line = (int)(3 * s);
            int width = Width - SystemInformation.VerticalScrollBarWidth - 2;  // same layout with and without the bar
            int top = paint ? AutoScrollPosition.Y : 0, y = top;
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            if (paint) Theme.Smooth(g);
            using (var bold = new Font(Font, FontStyle.Bold))
            using (var icon = new Font(Theme.IconFont, Font.SizeInPoints * 1.3f))
                foreach (var i in _items)
                {
                    var room = new Size(width - left - pad, int.MaxValue);
                    int th = TextRenderer.MeasureText(g, i.Title, bold, room, flags).Height;
                    int bh = i.Text.Length > 0 ? TextRenderer.MeasureText(g, i.Text, Font, room, flags).Height : 0;
                    int h = 2 * pad + th + (bh > 0 ? line + bh : 0);
                    if (paint)
                    {
                        Color c = i.Level == DiagLevel.Problem ? Color.FromArgb(196, 43, 28) : i.Level == DiagLevel.Warn ? Theme.Wait
                                : i.Level == DiagLevel.Ok ? Theme.Ok : Theme.Muted;
                        string glyph = i.Level == DiagLevel.Problem ? "" : i.Level == DiagLevel.Warn ? ""
                                     : i.Level == DiagLevel.Ok ? "" : "";
                        Theme.Fill(g, new RectangleF(0.5f, y + 0.5f, width - 1, h - 1), 8 * s, Theme.Card, Theme.Line);
                        TextRenderer.DrawText(g, glyph, icon, new Rectangle(0, y + pad, left, Font.Height + line), c,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        TextRenderer.DrawText(g, i.Title, bold, new Rectangle(left, y + pad, room.Width, th), Theme.Fg, flags);
                        if (bh > 0) TextRenderer.DrawText(g, i.Text, Font, new Rectangle(left, y + pad + th + line, room.Width, bh), Theme.Muted, flags);
                    }
                    y += h + gap;
                }
            return y - top;
        }
    }
}
