using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;

namespace PokeCatchLauncher
{
    internal sealed class Session
    {
        public int Pid;
        public bool Keep;
        public bool AppMode;
        public IntPtr[] Windows = Array.Empty<IntPtr>();
        public bool Visible => Windows.Length > 0;
        public bool Minimized => Visible && Windows.All(Native.IsIconic);
        public void Activate()
        {
            IntPtr h = Windows.FirstOrDefault(w => !Native.IsIconic(w));
            if (h == IntPtr.Zero) h = Windows.FirstOrDefault();
            if (h == IntPtr.Zero || !Native.BelongsTo(h, Pid)) return;
            if (Native.IsIconic(h)) Native.ShowWindowAsync(h, 9);
            Native.SetForegroundWindow(h);
        }
    }

    internal sealed partial class Browser
    {
        internal const string Url = "https://pokecatch-online.app/";
        internal const string Switch = "--disable-backgrounding-occluded-windows";
        internal const string Lab = "Diagnostics";
        public string Exe { get; }
        private readonly AccountStore store;
        private readonly int sessionId = Process.GetCurrentProcess().SessionId;
        public Browser(AccountStore store)
        {
            this.store = store;
            Exe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.LocalApplicationData }.Select(f => Environment.GetFolderPath(f))
                .Where(x => !string.IsNullOrEmpty(x))
                .Select(p => Path.Combine(p, @"Microsoft\Edge\Application\msedge.exe"))
                .FirstOrDefault(File.Exists);
        }
        internal static void CheckPolicy()
        {
            var views = Environment.Is64BitOperatingSystem
                ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Default };
            foreach (var view in views)
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            using (var root = RegistryKey.OpenBaseKey(hive, view))
            using (var policy = root.OpenSubKey(@"Software\Policies\Microsoft\Edge"))
            {
                if (policy?.GetValue("UserDataDir") != null)
                    throw new InvalidOperationException("系统策略已指定 Edge 用户数据目录，无法保证账号隔离。已停止启动，请检查 edge://policy 中的 UserDataDir。");
            }
        }

        // Do not share a user data root between accounts, even if an account is renamed.
        public string GetDirectory(string id)
        {
            if (id == Lab) return Path.Combine(store.Root, "TestBrowser");
            return Path.Combine(store.Browsers, Guid.ParseExact(id, "N").ToString("N"));
        }
        internal static void CheckFolder(string folder)
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new SecurityException("账号目录经过重定向，无法保证隔离。请检查 " + folder);
        }
        public string PrepareDiagnostics()
        {
            string file = Path.Combine(store.Root, "Diagnostics.html");
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Diagnostics.html"))
            using (var f = File.Create(file)) s.CopyTo(f);
            return new Uri(file).AbsoluteUri;
        }

        internal static string Arguments(string directory, bool keep, string url, string planner = null)
        {
            string target = "--new-window \"" + url + "\"";
            if (planner != null) target = "--profile-directory=Default " + target + " \"" + planner + "\"";
            return "--user-data-dir=\"" + directory + "\" --no-first-run --no-default-browser-check " +
                   "--disable-background-mode " + (keep ? Switch + " " : "") + target;
        }

        internal void Launch(string id, bool keep, string planner = null, Action<string> prepare = null)
        {
            if (Exe == null) throw new FileNotFoundException("未找到 Microsoft Edge，请安装或修复 Edge。");
            CheckPolicy();
            string folder = GetDirectory(id);
            Directory.CreateDirectory(store.Root);
            CheckFolder(store.Root);
            if (id != Lab)
            {
                Directory.CreateDirectory(store.Browsers);
                CheckFolder(store.Browsers);
            }
            Directory.CreateDirectory(folder);
            CheckFolder(folder);
            string url = id == Lab ? PrepareDiagnostics() : Url;
            if (id != Lab) prepare?.Invoke(folder);
            var start = new ProcessStartInfo(Exe, Arguments(folder, keep, url, planner))
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe) };
            using (var p = Process.Start(start))
                if (p == null) throw new InvalidOperationException("Edge 没有响应启动请求。");
        }

        // Match a whole argument, never a substring, a tab title, or a child renderer.
        internal string Identify(string command, out bool keep)
        {
            keep = false;
            if (string.IsNullOrEmpty(command) ||
                command.IndexOf(store.Root, StringComparison.OrdinalIgnoreCase) < 0) return null;
            var args = Native.Split(command);
            if (args.Length < 2 || !string.Equals(args[0], Exe, StringComparison.OrdinalIgnoreCase)) return null;
            string folder = null;
            const string arg = "--user-data-dir=";
            foreach (string part in args.Skip(1))
            {
                if (part.StartsWith("--type=", StringComparison.OrdinalIgnoreCase)) return null;
                if (part == Switch) keep = true;
                if (part.StartsWith(arg, StringComparison.OrdinalIgnoreCase))
                {
                    if (folder != null) return null;
                    folder = part.Substring(arg.Length).TrimEnd('\\');
                }
            }
            if (folder == null) return null;
            if (folder.Equals(GetDirectory(Lab), StringComparison.OrdinalIgnoreCase)) return Lab;
            string id = folder.Substring(folder.LastIndexOf('\\') + 1);
            if (!Guid.TryParseExact(id, "N", out Guid guid)) return null;
            return folder.Equals(GetDirectory(id), StringComparison.OrdinalIgnoreCase) ? guid.ToString("N") : null;
        }

        public Dictionary<string, Session> Scan()
        {
            var result = new Dictionary<string, Session>();
            if (Exe == null) return result;
            var query = "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='msedge.exe' " +
                "AND SessionId=" + sessionId + " AND CommandLine LIKE '%--user-data-dir=%' AND NOT (CommandLine LIKE '%--type=%')";
            using (var search = new ManagementObjectSearcher(query))
            using (var processes = search.Get())
            {
                foreach (ManagementObject item in processes)
                using (item)
                {
                    var command = item["CommandLine"] as string;
                    var id = Identify(command, out bool keep);
                    if (id == null) continue;
                    int pid = Convert.ToInt32(item["ProcessId"]);
                    IntPtr[] windows = Native.Windows(pid);
                    if (!result.ContainsKey(id) || windows.Length > result[id].Windows.Length)
                        result[id] = new Session { Pid = pid, Windows = windows, Keep = keep,
                            AppMode = Native.Split(command).Any(a => a.StartsWith("--app=", StringComparison.OrdinalIgnoreCase)) };
                }
            }
            return result;
        }

        public void RequestClose(string id, int expectedPid)
        {
            // Never terminate processes. A save dialog or a user refusing to close remains in control.
            if (!Scan().TryGetValue(id, out var current) || current.Pid != expectedPid) return;
            foreach (var window in current.Windows)
                if (Native.BelongsTo(window, current.Pid))
                    Native.PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }

        internal void OpenPlanner(string id, string url)
        {
            CheckPolicy();
            if (!Scan().TryGetValue(id,out var session) || !session.Visible || session.AppMode)
                throw new InvalidOperationException("请先打开此账号的双分页窗口。");
            string dir = GetDirectory(id);
            CheckFolder(dir);
            var args = "--user-data-dir=\"" + dir + "\" --profile-directory=Default \"" + url + "\"";
            using (var p = Process.Start(new ProcessStartInfo(Exe,args) {UseShellExecute=false}))
                if (p==null) throw new InvalidOperationException("无法打开配队分页。");
        }
    }

    internal static class Native
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CommandLineToArgvW(string cmd, out int count);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint esFlags);
        [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int bytes);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(IntPtr hwnd, int how);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        internal static void SendToBack(IntPtr hwnd)
        {
            if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 4); // SW_SHOWNOACTIVATE
            // HWND_BOTTOM, no move, no resize, no focus change. A covered window can still render.
            SetWindowPos(hwnd, new IntPtr(1), 0, 0, 0, 0, 0x4013);
        }
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr h, uint msg, IntPtr wparam, IntPtr lparam);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint flag);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder buf, int size);
        delegate bool EnumCallback(IntPtr hwnd, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumCallback callback, IntPtr param);

        public static string[] Split(string command)
        {
            var argv = CommandLineToArgvW(command, out int count);
            if (argv == IntPtr.Zero) return Array.Empty<string>();
            try
            {
                var values = new string[count];
                for (int i = 0; i < count; i++) values[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return values;
            }
            finally { LocalFree(argv); }
        }
        public static bool BelongsTo(IntPtr h, int pid) =>
            GetWindowThreadProcessId(h, out int owner) != 0 && pid == owner;
        internal static IntPtr[] Windows(int pid)
        {
            var list = new List<IntPtr>();
            EnumWindows((h, unused) =>
            {
                if (BelongsTo(h, pid) && IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero)
                {
                    var name = new System.Text.StringBuilder(80);
                    GetClassName(h, name, 80);
                    if (name.ToString().StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal)) list.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return list.ToArray();
        }
        // ES_CONTINUOUS | ES_SYSTEM_REQUIRED. Leave display timeout and the lock screen alone.
        public static bool KeepSystemAwake(bool enable) =>
            SetThreadExecutionState(enable ? 0x80000001u : 0x80000000u) != 0;
    }
}
