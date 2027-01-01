using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace PokeCatchLauncher
{
    // Tests use disposable profiles and synthetic command lines. No browser is started or scanned.
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if(args.Length==2 && (args[0]=="--signed" || args[0]=="--live-signed"))
            {
                SignedFeedTests.Run(args[1],args[0]=="--live-signed");return 0;
            }
            var project = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (project != null && !File.Exists(Path.Combine(project.FullName, "tests", "LauncherTests.csproj")))
                project = project.Parent;
            if (project == null) throw new InvalidOperationException("Run the tests from the project build directory.");

            string work = Directory.CreateDirectory(Path.Combine(project.FullName, "work")).FullName;
            string run = Path.Combine(work, "Launcher tests 中文 " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(run);
            try
            {
                Action<AccountStore>[] tests =
                {
                    Persistence, Validation, CorruptConfig, MissingConfig, Arguments, RejectOtherProcesses, SideDock
                };
                foreach (var test in tests)
                {
                    var store = new AccountStore(Path.Combine(run, test.Method.Name));
                    store.Load();
                    test(store);
                    Console.WriteLine("PASS " + test.Method.Name);
                }
                BookmarkUpdateTests.Run();
                SelfUpdateTests.Run();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL " + ex);
                return 1;
            }
            finally
            {
                var dir = new DirectoryInfo(run);
                if (dir.Parent.FullName == work && (dir.Attributes & FileAttributes.ReparsePoint) == 0)
                    dir.Delete(true);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void SideDock(AccountStore _)
        {
            foreach (var area in new[] {
                new Rectangle(0,0,3840,2088), new Rectangle(1286,-1440,2560,1392),
                new Rectangle(3846,-1634,2160,3768), new Rectangle(-1920,-190,1920,1050)
            })
            foreach (uint dpi in new uint[]{96,120,144,168,192})
            {
                var frame = new Rectangle(area.Left+192,area.Top+40,1280,920);
                var side = DockPlacement.Calculate(frame,area,dpi,out var small);
                Check(!small && side.Right==frame.Left && side.Top==frame.Top &&
                      side.Height==frame.Height && side.Width==80*dpi/96 && area.Contains(side),"full sidebar");
                frame.X=area.Left-400;
                var handle = DockPlacement.Calculate(frame,area,dpi,out small);
                Check(small && handle.Left==area.Left && handle.Height==152*dpi/96 &&
                      area.Contains(handle),"window spanning two displays");
                handle = DockPlacement.Calculate(area,area,dpi,out small);
                Check(small && handle.Left==area.Left && area.Contains(handle),"maximized");
                frame.Location = new Point(area.Right-8,area.Bottom-40);
                handle=DockPlacement.Calculate(frame,area,dpi,out small);
                Check(small && area.Contains(handle),"keep both actions on screen");
                frame.Y=area.Bottom+10;
                Check(DockPlacement.Calculate(frame,area,dpi,out small).IsEmpty,"no detached sidebar");
            }
        }

        private static void Throws<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name + " for " + message);
        }

        private static AccountStore Reload(AccountStore store)
        {
            var result = new AccountStore(store.Root);
            result.Load();
            return result;
        }

        private static void Persistence(AccountStore store)
        {
            Check(store.Active.Count() == 2 && store.All.All(a => a.Keep), "Default accounts");
            var a = store.All[0];
            var b = store.All[1];
            string original = store.Folder(a);
            var browser = new Browser(store);
            Check(original == browser.GetDirectory(a.Id) && original != store.Folder(b), "Separate profiles");
            Check(browser.GetDirectory(Browser.Lab) == Path.Combine(store.Root, "TestBrowser"), "Separate diagnostics");
            Throws<FormatException>(() => browser.GetDirectory(@"..\escape"), "Invalid directory ID");
            Directory.CreateDirectory(original);
            string marker = Path.Combine(original, "fixture.txt");
            File.WriteAllText(marker, a.Id);
            byte[] baseline = File.ReadAllBytes(store.Config);

            a.Name = "玩家 & <分身> \"A\"";
            a.Keep = false;
            b.Archived = true;
            var extra = new Account("第三个账号", 5);
            store.All.Add(extra);
            store.Save();
            Check(File.ReadAllBytes(store.Config + ".bak").SequenceEqual(baseline), "Backup of initial settings");
            var loaded = Reload(store);
            Check(loaded.Active.Select(x => x.Id).SequenceEqual(new[] { a.Id, extra.Id }), "Order and archive");
            var renamed = loaded.All[0];
            Check(renamed.Name == a.Name && !renamed.Keep && loaded.All[2].Color == 5, "Settings round trip");
            Check(loaded.Folder(renamed) == original && File.ReadAllText(marker) == a.Id, "Stable profile after rename");
            Check(loaded.All[1].Archived && loaded.All[1].Id == b.Id, "Archived account retained");

            byte[] prior = File.ReadAllBytes(loaded.Config);
            loaded.All[1].Archived = false;
            loaded.Save();
            Check(Reload(loaded).Active.Count() == 3, "Restored account");
            Check(File.ReadAllBytes(loaded.Config + ".bak").SequenceEqual(prior), "Backup rotation");
            Check(!Directory.EnumerateFiles(store.Root, "*.tmp").Any(), "No temporary files left");
        }

        private static void Validation(AccountStore store)
        {
            var a = store.All[0];
            a.Name = "Player A";
            store.Validate("player a", a);
            store.Validate(new string('中', 20));
            foreach (string value in new[] { null, "", "  ", "a\tb", new string('a', 21), "PLAYER A" })
                Throws<ArgumentException>(() => store.Validate(value), "Empty, long, control or duplicate name");
            Throws<XmlException>(() => store.Validate("\uFFFF"), "Invalid XML character");
            a.Archived = true;
            Throws<ArgumentException>(() => store.Validate("Player A"), "Archived name collision");
        }

        private static void CorruptConfig(AccountStore store)
        {
            store.Save();
            byte[] backup = File.ReadAllBytes(store.Config + ".bak");
            void Reject<T>(string xml) where T : Exception
            {
                File.WriteAllText(store.Config, xml);
                Throws<T>(() => Reload(store), "Corrupt account list");
                Check(File.ReadAllText(store.Config) == xml, "Corrupt file preserved");
                Check(File.ReadAllBytes(store.Config + ".bak").SequenceEqual(backup), "Backup preserved");
            }

            var root = XElement.Load(store.Config);
            var first = root.Elements("account").First();
            string With(string key, object value)
            {
                var copy = new XElement(root);
                copy.Elements("account").Last().SetAttributeValue(key, value);
                return copy.ToString();
            }

            Reject<XmlException>("<accounts");
            Reject<XmlException>("<!DOCTYPE accounts><accounts version='1' />");
            Reject<XmlException>("<accounts version='1'>" + new string(' ', 1024 * 1024) + "</accounts>");
            Reject<InvalidDataException>("<accounts version='2' />");
            Reject<InvalidDataException>("<other version='1' />");
            Reject<InvalidDataException>(With("id", ((string)first.Attribute("id")).ToUpperInvariant()));
            Reject<InvalidDataException>(With("color", 6));
            Reject<InvalidDataException>(With("color", -1));
            Reject<ArgumentException>(With("name", (string)first.Attribute("name")));
            Reject<FormatException>(With("id", @"..\outside"));
            Reject<FormatException>(With("id", null));
            Reject<FormatException>(With("keep", "invalid"));
        }

        private static void MissingConfig(AccountStore store)
        {
            File.Move(store.Config, store.Config + ".bak");
            Throws<InvalidDataException>(() => Reload(store), "Backup exists without primary");
            Check(!File.Exists(store.Config) && File.Exists(store.Config + ".bak"), "Missing list preserved");

            File.Delete(store.Config + ".bak");
            string folder = Directory.CreateDirectory(store.Folder(store.All[0])).FullName;
            Throws<InvalidDataException>(() => Reload(store), "Profile exists without primary");
            Check(!File.Exists(store.Config) && Directory.Exists(folder), "Orphan profile preserved");
        }

        private static void Arguments(AccountStore store)
        {
            var browser = new Browser(store);
            Check(browser.Exe != null, "Microsoft Edge must be installed for command-line matching tests");
            Check(Browser.Url == "https://pokecatch-online.app/", "Game URL");
            const string keepFlag = "--disable-backgrounding-occluded-windows";
            foreach (string id in store.All.Select(x => x.Id).Concat(new[] { Browser.Lab }))
            foreach (bool keep in new[] { true, false })
            {
                string folder = browser.GetDirectory(id);
                string url = id == Browser.Lab ? new Uri(Path.Combine(store.Root, "Diagnostics.html")).AbsoluteUri : Browser.Url;
                string planner = id == Browser.Lab ? null : "http://127.0.0.1:48372/#pcdock=" + new string('b',64);
                string command = $"\"{browser.Exe}\" " + Browser.Arguments(folder, keep, url, planner);
                string[] args = Native.Split(command);
                Check(args.Count(x => x == "--user-data-dir=" + folder) == 1, "Quoted Unicode profile path");
                Check(args.Count(x => x == keepFlag) == (keep ? 1 : 0), "Keep flag");
                Check(args.Contains("--disable-background-mode"), "Background mode disabled");
                if (id == Browser.Lab)
                {
                    Check(!args.Any(x => x.StartsWith("--app=")) && args[args.Length - 2] == "--new-window"
                        && args.Last() == url, "Diagnostics in a normal Edge window");
                }
                else
                {
                    Check(!args.Any(x=>x.StartsWith("--app=")) && args.Contains("--profile-directory=Default")
                        && args.Skip(args.Length-3).SequenceEqual(new[]{"--new-window", Browser.Url, planner}),
                        "Game and planner in a native window, game first");
                    string legacy = $"\"{browser.Exe}\" --user-data-dir=\"{folder}\" " +
                        (keep ? keepFlag + " " : "") + $"--new-window \"{Browser.Url}\"";
                    Check(browser.Identify(legacy, out bool oldKeep) == id && oldKeep == keep, "Legacy game window");
                }
                Check(browser.Identify(command, out bool detected) == id && detected == keep, "Command round trip");
            }

            var account = store.All.First();
            string path = store.Folder(account).ToUpperInvariant();
            string mixed = $"\"{browser.Exe}\" \"--user-data-dir={path}\" \"{Browser.Url}?note={keepFlag}\"";
            Check(browser.Identify(mixed, out bool enabled) == account.Id && !enabled, "Case and switch boundaries");
        }

        private static void RejectOtherProcesses(AccountStore store)
        {
            var browser = new Browser(store);
            string exe = $"\"{browser.Exe}\" ";
            string folder = store.Folder(store.All.First());
            string profile = $"--user-data-dir=\"{folder}\"";
            string other = $"--user-data-dir=\"{store.Folder(store.All.Last())}\"";
            foreach (string command in new[]
            {
                null, "", exe + Browser.Url,
                exe + "--user-data-dir=\"C:\\Other\\Edge Data\"",
                exe + $"--user-data-dir=\"{store.Root} sibling\\Profiles\\{store.All.First().Id}\"",
                exe + $"--user-data-dir=\"{folder}\\Default\"",
                exe + profile + "-copy",
                exe + $"\"--title=--user-data-dir={folder}\"",
                exe + $"\"{Browser.Url}?--user-data-dir={folder}\"",
                exe + profile + " " + other,
                exe + "--type=renderer " + profile,
                exe + profile + " --type=gpu-process",
                exe + profile + " --type=utility",
                "\"C:\\Other\\msedge.exe\" " + profile,
                "chrome.exe " + profile
            })
                Check(browser.Identify(command, out _) == null, "Wrong process matched: " + command);
        }
    }
}
