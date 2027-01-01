using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace PokeCatchLauncher
{
    // Only the running executable may be replaced. Neither the command line nor the
    // release manifest specifies a target path, an executable to run, or a command.
    internal static class SelfUpdate
    {
        private const string Apply = "--mintdock-apply", Confirm = "--mintdock-confirm", Restore = "--mintdock-restored";
        private const int MaxExe = SignedFeed.MaxApp, MaxManifest = SignedFeed.MaxEnvelope;
        private static readonly string Image = Assembly.GetExecutingAssembly().Location;
        private static readonly Version Installed = Assembly.GetExecutingAssembly().GetName().Version;
        private static int started;
        private static EventWaitHandle pending;
        private static Process updater;
        private static string helper;
        private static bool restored;
        internal static Action<string> Warning = _ => { };
        internal static bool IsPending { get { return pending != null; } }

        private static string Prefix(string id) { return Path.Combine(Path.GetDirectoryName(Image), "MintDock-update-" + id); }
        private static string Signal(string id) { return @"Local\MintDock.Update." + id; }
        private static bool Same(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("更新文件或启动器路径验证失败，已停止更新。");
        }

        private static Version Verify(byte[] manifest, byte[] payload)
        {
            var version = SignedFeed.VerifyExe(manifest, payload);
            Require(version != null && Normalize(version) > Installed);
            return Normalize(version);
        }
        private static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        }

        private static byte[] Read(string file, int maximum = MaxExe)
        {
            Require((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0);
            using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Require(stream.Length > 0 && stream.Length <= maximum);
                using (var reader = new BinaryReader(stream)) return reader.ReadBytes((int)stream.Length);
            }
        }
        private static void Create(string file, byte[] bytes)
        {
            using (var stream = File.Open(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }
        private static void Remove(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        private static Process Start(string file, string mode, string id, byte[] expected)
        {
            // Hold a read-only handle through CreateProcess to prevent a verified file
            // being renamed or rewritten before the child maps it.
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var me = Process.GetCurrentProcess())
            {
                Require(Read(file).SequenceEqual(expected));
                var p = Process.Start(new ProcessStartInfo(file, mode + " " + id + " " + me.Id)
                {
                    WorkingDirectory = Path.GetDirectoryName(file), UseShellExecute = false, CreateNoWindow = true
                });
                if (p == null) throw new IOException("更新助手未能启动。");
                return p;
            }
        }
        private static bool Wait(EventWaitHandle signal, Process process, int timeout)
        {
            var watch = Stopwatch.StartNew();
            do
            {
                if (signal.WaitOne(100)) return true;
                if (process.HasExited) return signal.WaitOne(0);
            } while (watch.ElapsedMilliseconds < timeout);
            return false;
        }

        // Runs while the original instance is alive. It should exit normally only
        // after this returns successfully. A failed handshake never authorizes a swap.
        internal static void Begin(byte[] envelope, byte[] payload)
        {
            Verify(envelope, payload);
            Require(payload.Length <= MaxExe && envelope.Length <= MaxManifest && !new Uri(Image).IsUnc);
            using (var me = Process.GetCurrentProcess()) Require(Same(me.MainModule.FileName, Image));
            if (Interlocked.CompareExchange(ref started, 1, 0) != 0)
                throw new InvalidOperationException("更新正在进行。");
            string id = Guid.NewGuid().ToString("N"), prefix = Prefix(id);
            bool committed = false;
            try
            {
                var current = Read(Image);
                Create(prefix + ".exe", current);
                Create(prefix + ".next", payload);
                Create(prefix + ".signed", envelope);
                using (var ready = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(id) + ".Ready"))
                using (var commit = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(id) + ".Commit"))
                using (var process = Start(prefix + ".exe", Apply, id, current))
                {
                    if (!Wait(ready, process, 25000))
                        throw new IOException("更新助手未能确认安装文件，当前版本未更换。");
                    committed = commit.Set();
                    Require(committed);
                }
            }
            finally
            {
                if (!committed)
                {
                    Remove(prefix + ".signed"); Remove(prefix + ".next"); Remove(prefix + ".exe");
                    Interlocked.Exchange(ref started, 0);
                }
            }
        }

        // Invoked before the normal single-instance check. Only a sibling process
        // with a live parent and the matching handshake may enter update mode.
        internal static bool TryHandleStartup(string[] args)
        {
            if (args.Length == 0 || (args[0] != Apply && args[0] != Confirm && args[0] != Restore)) return false;
            Guid id;
            int pid;
            if (args.Length != 3 || !Guid.TryParseExact(args[1], "N", out id) || !Int32.TryParse(args[2], out pid)) return true;
            try
            {
                string key = id.ToString("N"), file = Prefix(key) + ".exe";
                if (args[0] == Apply)
                {
                    Require(Same(Image, file));
                    using (var parent = Process.GetProcessById(pid)) ApplyAfterExit(parent, key);
                    return true;
                }
                updater = Process.GetProcessById(pid);
                Require(Same(updater.MainModule.FileName, file));
                helper = file;
                pending = EventWaitHandle.OpenExisting(Signal(key) + ".Started");
                restored = args[0] == Restore;
                return false;
            }
            catch (Exception) { return true; }
        }

        // Called once the replacement's main window has rendered. A process that
        // crashes, exits early or loses the single-instance race cannot signal this.
        internal static void Ready()
        {
            var signal = Interlocked.Exchange(ref pending, null);
            if (signal == null) return;
            using (signal) signal.Set();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    using (updater) if (updater.WaitForExit(30000)) Remove(helper);
                }
                catch (InvalidOperationException) { }
            });
            if (restored) Warning("本次更新未完成，已重新打开原版。账号和游戏资料保持不变。");
        }

        private static void ApplyAfterExit(Process parent, string id)
        {
            string target = parent.MainModule.FileName;
            Require(!Same(Image, target) && Same(Path.GetDirectoryName(Image), Path.GetDirectoryName(target))
                && Same(Path.GetExtension(target), ".exe") && !new Uri(target).IsUnc);
            string root = Prefix(id), next = root + ".next", signed = root + ".signed", backup = root + ".bak";
            var original = Read(Image);
            Require(Read(target).SequenceEqual(original) && !File.Exists(backup));
            byte[] manifest = Read(signed, MaxManifest), payload = Read(next);
            var version = Verify(manifest, payload);
            var name = AssemblyName.GetAssemblyName(next);
            Require(name.Name == Assembly.GetExecutingAssembly().GetName().Name && name.Version == version);
            bool acquired;
            using (var gate = new Mutex(false, @"Local\MintDock.Update.Switch." +
                System.Security.Principal.WindowsIdentity.GetCurrent().User.Value, out acquired))
            using (var ready = EventWaitHandle.OpenExisting(Signal(id) + ".Ready"))
            using (var commit = EventWaitHandle.OpenExisting(Signal(id) + ".Commit"))
            {
                Require(acquired);
                ready.Set();
                if (!Wait(commit, parent, 30000)) return;
                try
                {
                    if (!parent.WaitForExit(45000))
                    {
                        Warning("原启动器未退出，已取消更新，请稍后重试。");
                        return;
                    }
                    ReplaceAndStart(target, next, backup, id, original, payload);
                }
                catch (Exception)
                {
                    Warning("更新未能完成。请检查目录写入权限，并手动打开原启动器。若已生成备份，请保留它。\n" + backup);
                }
                finally { Remove(signed); Remove(next); }
            }
        }

        private static void Swap(string source, string destination, string backup, byte[] before, byte[] after)
        {
            // Windows can briefly retain the image after process exit. Never kill a
            // process, and stop if a different binary took the place of either file.
            for (int i = 0; ; ++i)
            {
                try
                {
                    Require(Read(destination).SequenceEqual(before) && Read(source).SequenceEqual(after));
                    File.Replace(source, destination, backup);
                    return;
                }
                catch (IOException) { if (i >= 25) throw; Thread.Sleep(120); }
                catch (UnauthorizedAccessException) { if (i >= 25) throw; Thread.Sleep(120); }
            }
        }

        private static bool Restart(string target, string mode, string id, byte[] image)
        {
            using (var ok = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id) + ".Started"))
            using (var child = Start(target, mode, id, image))
            {
                if (Wait(ok, child, 45000)) return true;
                if (child.HasExited) return ok.WaitOne(0);
                // A slow/hung UI can still own the file. Do not terminate it or
                // launch another copy. Wait for a late ready signal or its exit.
                Warning("新版启动较慢。若一直没有响应，请关闭该启动器，更新助手将恢复原版。无需关闭游戏。");
                while (!child.HasExited) if (ok.WaitOne(500)) return true;
                return ok.WaitOne(0);
            }
        }
        private static void ReplaceAndStart(string target, string next, string backup, string id, byte[] original, byte[] payload)
        {
            try
            {
                Swap(next, target, backup, original, payload);
                if (Restart(target, Confirm, id, payload)) return;
            }
            catch (Exception) { /* Reconcile the actual file state before recovery. */ }
            if (!File.Exists(target) && Read(backup).SequenceEqual(original)) File.Move(backup, target);
            if (Read(target).SequenceEqual(payload)) Swap(backup, target, null, payload, original);
            Require(Restart(target, Restore, id, original));
        }
    }
}
