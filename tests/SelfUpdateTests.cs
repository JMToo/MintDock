using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

#if SELF_UPDATE_FIXTURE
// This executable is compiled only in an isolated test directory. Both images
// contain the real replacement logic but no UI, storage, network or browser code.
#if SELF_UPDATE_NEW
[assembly: AssemblyVersion("2.0.0.0")]
#else
[assembly: AssemblyVersion("1.0.0.0")]
#endif
namespace PokeCatchLauncher
{
    internal static class SignedFeed
    {
        internal const int MaxApp = 24 * 1024 * 1024, MaxEnvelope = 8192;
        internal static Version VerifyExe(byte[] envelope, byte[] payload)
        {
            var pair = System.Text.Encoding.ASCII.GetString(envelope).Split('|');
            using (var hash = System.Security.Cryptography.SHA256.Create())
                if (!hash.ComputeHash(payload).SequenceEqual(Convert.FromBase64String(pair[1])))
                    throw new InvalidDataException("Test package does not match.");
            return new Version(pair[0]);
        }
    }
    internal static class Fixture
    {
        private static int Main(string[] args)
        {
            try
            {
                string mode = File.ReadAllText("mode");
                SelfUpdate.Warning = text => File.AppendAllText("warn", text);
                if (SelfUpdate.TryHandleStartup(args)) return 0;
                if (SelfUpdate.IsPending)
                {
#if SELF_UPDATE_NEW
                    if (mode == "crash") return 11;
                    string state = "installed";
#else
                    string state = "restored";
#endif
                    SelfUpdate.Ready();
                    SelfUpdate.Ready();
                    for (int i = 0; i < 160 && Directory.GetFiles(".", "MintDock-update-*.exe").Any(); i++)
                        Thread.Sleep(50);
                    File.WriteAllText("result", state);
                    return 0;
                }
                var payload = File.ReadAllBytes("candidate");
                byte[] manifest;
                string version = mode == "same" ? "1.0.0" : mode == "wrong-version" ? "3.0.0" : "2.0.0";
                using (var h = System.Security.Cryptography.SHA256.Create())
                    manifest = System.Text.Encoding.ASCII.GetBytes(version + "|" + Convert.ToBase64String(h.ComputeHash(payload)));
                if (mode == "tampered") payload[123] ^= 1;
                try { SelfUpdate.Begin(manifest, payload); }
                catch (Exception ex)
                {
                    File.WriteAllText("error", ex.ToString());
                    File.WriteAllText("result", "rejected");
                    return 0;
                }
                if (mode == "race")
                {
                    try { SelfUpdate.Begin(manifest, payload); return 12; }
                    catch (InvalidOperationException) { File.WriteAllText("duplicate", "refused"); }
                }
                if (mode == "late-change") File.WriteAllText(Directory.GetFiles(".", "MintDock-update-*.next").Single(), "unexpected");
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText("error", ex.ToString());
                return 13;
            }
        }
    }
}
#else
namespace PokeCatchLauncher
{
    internal static class SelfUpdateTests
    {
        internal static void Run()
        {
            var project = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (project != null && !File.Exists(Path.Combine(project.FullName, "tests", "SelfUpdateTests.cs")))
                project = project.Parent;
            if (project == null) throw new Exception("Test project not found.");
            string root = Path.Combine(project.FullName, "work", "Self update 中文 " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string old = Compile(project.FullName, root, false), next = Compile(project.FullName, root, true);
                foreach (string mode in new[] { "ok", "crash", "same", "tampered", "wrong-version", "race", "late-change" })
                {
                    string dir = Directory.CreateDirectory(Path.Combine(root, mode)).FullName;
                    string file = Path.Combine(dir, "Portable with spaces 便携.exe");
                    File.Copy(old, file);
                    File.Copy(next, Path.Combine(dir, "candidate"));
                    File.WriteAllText(Path.Combine(dir, "mode"), mode);
                    File.WriteAllText(Path.Combine(dir, "accounts.xml"), "untouched");
                    using (var p = Process.Start(new ProcessStartInfo(file) {
                        WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true
                    }))
                    {
                        if (!p.WaitForExit(35000) || p.ExitCode != 0) throw new Exception("Test launcher failed: " + mode);
                    }
                    string result = Path.Combine(dir, "result");
                    for (int i = 0; i < 300 && !File.Exists(result); ++i) Thread.Sleep(50);
                    bool changed = mode == "ok" || mode == "race";
                    string expected = changed ? "installed" : mode == "crash" || mode == "late-change" ? "restored" : "rejected";
                    string actual = File.Exists(result) ? File.ReadAllText(result) : "timeout";
                    if (actual != expected)
                        throw new Exception(mode + ": " + actual + " " + String.Join(" ", new[] { "error", "warn" }
                            .Select(f => Path.Combine(dir, f)).Where(File.Exists).Select(File.ReadAllText)));
                    if (!File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(changed ? next : old)))
                        throw new Exception("Executable mismatch: " + mode);
                    string[] backups = Directory.GetFiles(dir, "MintDock-update-*.bak");
                    if (backups.Length != (changed ? 1 : 0) || (changed && !File.ReadAllBytes(backups[0]).SequenceEqual(File.ReadAllBytes(old))))
                        throw new Exception("Backup mismatch: " + mode);
                    if (File.ReadAllText(Path.Combine(dir, "accounts.xml")) != "untouched" ||
                        (mode == "race" && !File.Exists(Path.Combine(dir, "duplicate"))))
                        throw new Exception("Update isolation failed: " + mode);
                    if (Directory.GetFiles(dir, "MintDock-update-*").Except(backups).Any())
                        throw new Exception("Unclean transaction: " + mode);
                    Console.WriteLine("PASS SelfUpdate " + mode + " -> " + actual);
                }
            }
            finally
            {
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                    for (int i = 0; i < 20; ++i)
                    {
                        try { Directory.Delete(root, true); break; }
                        catch (IOException) { Thread.Sleep(100); }
                        catch (UnauthorizedAccessException) { Thread.Sleep(100); }
                    }
            }
        }

        private static string Compile(string project, string root, bool next)
        {
            string path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, next ? "new" : "old")).FullName, "Portable.exe");
            using (var c = new Microsoft.CSharp.CSharpCodeProvider())
            {
                var options = new System.CodeDom.Compiler.CompilerParameters(new[] { "System.dll", "System.Core.dll" }, path)
                {
                    GenerateExecutable = true,
                    CompilerOptions = "/codepage:65001 /define:SELF_UPDATE_FIXTURE" + (next ? ";SELF_UPDATE_NEW" : "")
                };
                var build = c.CompileAssemblyFromFile(options, Path.Combine(project, "src", "SelfUpdate.cs"), Path.Combine(project, "tests", "SelfUpdateTests.cs"));
                if (build.Errors.HasErrors) throw new Exception(String.Join("\n", build.Errors.Cast<System.CodeDom.Compiler.CompilerError>()));
            }
            return path;
        }
    }
}
#endif
