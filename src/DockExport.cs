using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace PokeCatchLauncher
{
    // One deterministic favorite and a separate, short-lived download namespace per launcher profile.
    internal static class DockExport
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal static string Tag(string id) => Guid.ParseExact(id, "N").ToString("N").Substring(0, 16);
        internal static string Label(string id) => "PC Box " + Tag(id);
        internal static string Bookmark(string id) => BookmarkUpdates.Template(false)?.Replace("DOCKTAG", Tag(id))
            ?? ReadFavorite(id, "DockBookmark.txt");
        internal static string CardBookmark(string id) => BookmarkUpdates.Template(true)?.Replace("DOCKTAG", Tag(id))
            ?? ReadFavorite(id, "DockBookmark.card.txt");
        static string ReadFavorite(string id, string resource)
        {
            using (var stream = typeof(DockExport).Assembly.GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream, Utf8))
                return reader.ReadToEnd().Replace("DOCKTAG", Tag(id));
        }

        static Map ReadObject(string text)
        {
            return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 160 }
                .DeserializeObject(text) as Map ?? throw new InvalidDataException("无法识别 Edge 配置。");
        }
        static object Get(Map map, string key) => map != null && map.TryGetValue(key, out var value) ? value : null;
        static Map Folder(string name, int id)
        {
            return new Map {{"children",new object[0]}, {"id",id.ToString()}, {"name",name}, {"type","folder"},
                {"guid", "00000000-0000-4000-a000-00000000000" + (id + 1)}, {"date_added","0"}, {"date_modified","0"}};
        }
        static object[] Bar(Map root) => Get(Get(Get(root,"roots") as Map,"bookmark_bar") as Map,"children") as object[]
            ?? throw new InvalidDataException("无法识别 Edge 收藏栏，已保留原文件。");

        internal enum FavoriteState { Ready, Missing, Outdated, Conflict, Unavailable }

        static bool Released(string id, string url)
        {
            return url != null && (url == ReadFavorite(id, "DockBookmark.txt") || url == ReadFavorite(id, "DockBookmark.card.txt") ||
                new[] { "v195.card", "v195", "v194.card", "v194", "v192", "v191", "v190", "v180", "v171", "v170", "v160", "v152", "v1" }
                    .Any(version => url == ReadFavorite(id, "DockBookmark." + version + ".txt")) ||
                BookmarkUpdates.Recognizes(Tag(id), url));
        }

        // Read-only, also safe while Edge is running. Never create an empty profile on a read.
        internal static FavoriteState Inspect(string folder, string id, string expected)
            => Inspect(folder,id,expected,out _);
        static FavoriteState Inspect(string folder, string id, string expected, out bool behind)
        {
            behind = false;
            if (!Guid.TryParseExact(id, "N", out var account) || string.IsNullOrEmpty(folder) ||
                Path.GetFileName(folder) != account.ToString("N") || string.IsNullOrEmpty(expected))
                return FavoriteState.Unavailable;
            try
            {
                string profile = Path.Combine(folder,"Default");
                string file = Path.Combine(profile,"Bookmarks");
                Browser.CheckFolder(folder);
                Browser.CheckFolder(profile);
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(file).Length > 16 * 1024 * 1024) return FavoriteState.Unavailable;
                var bar = Bar(ReadObject(Utf8.GetString(File.ReadAllBytes(file)).TrimStart('\uFEFF')));
                var hits = bar
                    .OfType<Map>().Where(entry => (Get(entry,"name") as string) == Label(id)).Take(2).ToArray();
                if (hits.Length == 0) return FavoriteState.Missing;
                if (hits.Length != 1 || (Get(hits[0],"type") as string) != "url") return FavoriteState.Conflict;
                var actual = Get(hits[0],"url") as string;
                if (actual == expected)
                {
                    behind = !ReferenceEquals(bar[0],hits[0]);
                    return FavoriteState.Ready;
                }
                return Released(id,actual) ? FavoriteState.Outdated : FavoriteState.Conflict;
            }
            catch (FileNotFoundException) { return FavoriteState.Missing; }
            catch (DirectoryNotFoundException) { return FavoriteState.Missing; }
            catch (Exception) { return FavoriteState.Unavailable; }
        }

        internal static string Guidance(FavoriteState status)
        {
            if (status == FavoriteState.Conflict)
                return "此账号的 PC Box 书签重名或已被编辑。请先核对收藏栏，启动器不会覆盖这些内容。";
            var reason = status == FavoriteState.Missing ? "收藏栏缺少此账号的 PC Box 书签。" :
                status == FavoriteState.Outdated ? "此账号的 PC Box 书签版本或名片设置不符。" :
                "未能核对这个账号的收藏栏。";
            return reason + "请保存游戏，完全退出该账号的专用 Edge，再到启动器的账号菜单「…」选择「修复同步书签」。";
        }

        // Only a known missing, old or obstructed favorite warrants a repair prompt.
        // A failed download, stale tab, duplicate or untrusted script is not a repair.
        internal sealed class FavoriteIssue : InvalidOperationException
        {
            internal FavoriteIssue(string text) : base(text) {}
        }
        internal static FavoriteIssue RepairIssue(string folder, string id, string expected)
        {
            var status = Inspect(folder,id,expected,out var behind);
            return RepairIssue(status, behind);
        }
        static FavoriteIssue RepairIssue(FavoriteState status, bool obscured)
        {
            if (status == FavoriteState.Missing) return new FavoriteIssue("收藏栏里没有此账号的 PC Box 书签。");
            if (status == FavoriteState.Outdated) return new FavoriteIssue("PC Box 书签版本或名片设置与当前账号不符。");
            if (status == FavoriteState.Ready && obscured)
                return new FavoriteIssue("本次未能自动点到 PC Box，也未收到手动导出。书签排在其他收藏后面，可能被折叠。");
            return null;
        }
        static void CheckForSync(string folder, string id, string expected, CancellationToken stop)
        {
            // Edge can briefly hold or replace this file while saving a favorite.
            var status = Inspect(folder,id,expected);
            if (status == FavoriteState.Unavailable || status == FavoriteState.Missing)
            {
                stop.WaitHandle.WaitOne(300);
                stop.ThrowIfCancellationRequested();
                status = Inspect(folder,id,expected);
            }
            if (status == FavoriteState.Unavailable)
                throw new IOException("暂时读不到此账号的收藏夹，请稍后重试。若持续失败，请保存游戏并退出该账号的专用 Edge，再从账号菜单「…」修复同步书签。");
            var issue = RepairIssue(status,false);
            if (issue != null) throw issue;
            if (status != FavoriteState.Ready) throw new InvalidOperationException(Guidance(status));
        }

        static int BarStart(string text)
        {
            var start = Regex.Matches(text, @"""bookmark_bar""\s*:\s*\{\s*""children""\s*:\s*\[");
            if (start.Count != 1) throw new InvalidDataException("此版本的 Edge 收藏夹布局无法自动添加书签。");
            return start[0].Index + start[0].Length;
        }

        // Splice only the selected top-level item. Preserve unrelated JSON verbatim,
        // including nested folders and escaped delimiters in names and URLs.
        static string MoveFirst(string text, int index)
        {
            int start = BarStart(text), left = start, depth = 0;
            bool quoted = false;
            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted && c == '\\') { i++; continue; }
                if (c == '"') { quoted = !quoted; continue; }
                if (quoted) continue;
                if (depth == 0 && (c == ',' || c == ']'))
                {
                    if (index-- == 0)
                        return text.Substring(0,start) + text.Substring(left,i-left) + "," +
                            text.Substring(start,left-start-1) + text.Substring(i);
                    if (c == ']') break;
                    left = i + 1;
                }
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
            }
            throw new InvalidDataException("无法确认书签位置，已保留原文件。");
        }

        // Called only while the launcher-owned user data directory is closed. Keep all existing
        // favorites verbatim. Never change Preferences, sync settings, or Edge's own .bak.
        internal static void Prepare(string folder, string id, string url) => PrepareCore(folder,id,url,false);
        internal static void Prepare(string folder, string id, string url, Func<bool> blocked)
        {
            if (blocked == null) throw new ArgumentNullException(nameof(blocked));
            PrepareCore(folder,id,url,false,blocked);
        }
        internal static void Repair(string folder, string id, string url) => PrepareCore(folder,id,url,true);
        internal static void RepairClosed(string folder, string id, string url, Func<bool> blocked)
        {
            if (blocked == null || blocked())
                throw new InvalidOperationException("请先保存游戏，手动关闭这个账号的专用 Edge，等后台进程退出后再修复。");
            PrepareCore(folder,id,url,true,blocked);
            if (Inspect(folder,id,url,out var behind) != FavoriteState.Ready || behind)
                throw new InvalidOperationException("未能核实修复结果，请检查该账号的收藏栏。");
        }
        static void PrepareCore(string folder, string id, string url, bool first, Func<bool> blocked = null)
        {
            if (!String.Equals(Path.GetFileName(folder), Guid.ParseExact(id,"N").ToString("N"), StringComparison.Ordinal))
                throw new InvalidOperationException("账号目录不匹配。");
            Browser.CheckFolder(folder);
            if (blocked != null && !Directory.Exists(Path.Combine(folder,"Default")) && blocked())
                throw new InvalidOperationException("该账号的专用 Edge 仍在运行，未修改收藏栏。");
            string profile = Directory.CreateDirectory(Path.Combine(folder, "Default")).FullName;
            Browser.CheckFolder(profile);
            string file = Path.Combine(profile,"Bookmarks");
            var js = new JavaScriptSerializer();
            bool exists = File.Exists(file);
            if (exists && ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                           new FileInfo(file).Length > 16 * 1024 * 1024))
                throw new InvalidDataException("收藏夹路径或大小异常，已保留原文件。");
            byte[] original = exists ? File.ReadAllBytes(file) : null;
            string text = exists ? Utf8.GetString(original).TrimStart('\uFEFF') :
                js.Serialize(new { version=1, roots=new { bookmark_bar=Folder("Favorites bar",1),
                    other=Folder("Other favorites",2), synced=Folder("Mobile favorites",3) } });
            var items = Bar(ReadObject(text));
            var matches = items.OfType<Map>().Where(entry => (Get(entry,"name") as string) == Label(id)).ToArray();
            string next;
            if (matches.Length != 0)
            {
                // Match only the exact released script for this account after JSON
                // unescaping. Do not URI-decode or match just a label or script prefix.
                string legacy = matches.Length == 1 && (Get(matches[0],"type") as string) == "url"
                    ? Get(matches[0],"url") as string : null;
                int index = Array.IndexOf(items,matches[0]);
                if (legacy == url && legacy != null && (!first || index == 0)) return;
                if (legacy == null || (legacy != url && !Released(id,legacy)))
                    throw new InvalidDataException("同步书签重名或已被编辑。请核对专用 Edge 的「" + Label(id) + "」书签。");
                var hits = Regex.Matches(text, @"""url""\s*:\s*(?<value>""(?:\\.|[^""\\])*"")")
                    .Cast<Match>().Select(m => m.Groups["value"])
                    .Where(g => js.Deserialize<string>(g.Value) == legacy).ToArray();
                if (hits.Length != 1) throw new InvalidDataException("旧版同步书签存在副本，已保留原文件。");
                next = legacy == url ? text :
                    text.Remove(hits[0].Index,hits[0].Length).Insert(hits[0].Index,js.Serialize(url));
                if (first && index > 0) next = MoveFirst(next,index);
            }
            else
            {
                // Only insert into the unique top-level bar, never guess at a nested folder.
                int start = BarStart(text);
                long max = 3;
                foreach (Match m in Regex.Matches(text, @"""id""\s*:\s*""([0-9]+)"""))
                    if (long.TryParse(m.Groups[1].Value, out var value)) max = Math.Max(max,value);
                string json = js.Serialize(new {id=checked(max+1).ToString(), type="url", guid=Guid.NewGuid().ToString("D"),
                    name=Label(id), url, date_added=(DateTime.UtcNow.ToFileTimeUtc()/10).ToString(), date_last_used="0"});
                next = text.Insert(start,json + (items.Length == 0 ? "" : ","));
            }
            var check = Bar(ReadObject(next));
            if (check.Length != items.Length+(matches.Length==0?1:0) ||
                (first && (Get(check[0] as Map,"name") as string) != Label(id)) ||
                check.OfType<Map>().Count(m=>(Get(m,"name") as string)==Label(id) && (Get(m,"url") as string)==url)!=1)
                throw new InvalidDataException("创建同步书签失败。");
            if (url != Bookmark(id) && url != CardBookmark(id))
                throw new InvalidDataException("同步组件版本或账号已变化。请重新打开该账号。");
            if (blocked != null && blocked())
                throw new InvalidOperationException("该账号的专用 Edge 仍在运行，未修改收藏栏。");
            string temp = file + ".pc-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp,next,Utf8);
                if (blocked != null && blocked())
                    throw new InvalidOperationException("账号状态已变化，未修改收藏栏。请完全退出该账号的专用 Edge 后重试。");
                if (!exists) File.Move(temp,file);
                else
                {
                    if (!File.ReadAllBytes(file).SequenceEqual(original)) throw new IOException("收藏夹发生变动，请稍后再试。");
                    File.Replace(temp,file,file+".before-pcbox-"+Guid.NewGuid().ToString("N")+".bak");
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid folder,uint flags,IntPtr token,out IntPtr path);
        internal static string DownloadFolder(string folder)
        {
            string pref = Path.Combine(folder,"Default","Preferences");
            if (File.Exists(pref))
            {
                var prefs = ReadObject(File.ReadAllText(pref, Utf8));
                string dir = Get(Get(prefs,"download") as Map, "default_directory") as string;
                if (!String.IsNullOrEmpty(dir))
                {
                    if (!Regex.IsMatch(dir,@"^[A-Za-z]:[\\/]")) throw new IOException("请将此账号的 Edge 下载目录设为本机文件夹。");
                    return Path.GetFullPath(dir);
                }
            }
            var key = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref key,0,IntPtr.Zero,out var p));
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        internal sealed class Result
        {
            public string Revision;
            public bool Retained;
        }

        internal static Result Sync(PlannerHost host, string folder, string id, IntPtr window,
                                    int pid, string origin, CancellationToken stop, bool card, IProgress<string> progress)
        {
            stop.ThrowIfCancellationRequested();
            string expected = card ? CardBookmark(id) : Bookmark(id);
            CheckForSync(folder,id,expected,stop);
            string dir = DownloadFolder(folder);
            if (String.IsNullOrWhiteSpace(dir) || dir.StartsWith(@"\\") || !Directory.Exists(dir))
                throw new IOException("请检查专用 Edge 的本机下载目录。");
            string prefix = "pcbox-" + Tag(id) + "-";
            string pattern = prefix + "*.json";
            var before = new HashSet<string>(Directory.EnumerateFiles(dir,pattern),StringComparer.OrdinalIgnoreCase);
            stop.ThrowIfCancellationRequested();
            bool manual = !DockInvoke.TryInvoke(window,pid,Label(id),origin,stop);
            if (manual)
            {
                stop.ThrowIfCancellationRequested();
                CheckForSync(folder,id,expected,stop);
                progress.Report("已找到书签，无法自动点击。请在 45 秒内留在游戏页，从收藏栏或「»」手动点一次「" +
                    Label(id) + "」。按 Ctrl+Shift+B 可显示收藏栏。");
            }
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < (manual ? 45000 : 15000))
            {
                stop.ThrowIfCancellationRequested();
                foreach (string file in Directory.EnumerateFiles(dir,pattern))
                {
                    string name = Path.GetFileName(file);
                    if (before.Contains(file) || !Regex.IsMatch(name,"^"+prefix+@"[0-9]{13}\.json$")) continue;
                    if ((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) continue;
                    string payload;
                    try
                    {
                        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var reader = new StreamReader(stream,Utf8,false))
                        {
                            if (stream.Length == 0 || stream.Length > 2097152) continue;
                            payload = reader.ReadToEnd();
                        }
                    }
                    catch(IOException) { continue; } // the Edge download manager may still hold the file
                    stop.ThrowIfCancellationRequested();
                    if (manual && !DockInvoke.IsGame(window,pid,origin))
                        throw new InvalidOperationException("游戏标签已切换，未导入。请回到对应游戏页重新同步。");
                    var result = new Result { Revision = host.Publish(id,payload) };
                    // Never clean the Downloads directory by pattern. Only remove the fresh validated transfer.
                    try
                    {
                        if (File.ReadAllText(file, Utf8) == payload) File.Delete(file);
                        else result.Retained = true;
                    }
                    catch (IOException) { result.Retained = true; }
                    catch (UnauthorizedAccessException) { result.Retained = true; }
                    return result;
                }
                stop.WaitHandle.WaitOne(120);
            }
            if (manual)
            {
                stop.ThrowIfCancellationRequested();
                if (!DockInvoke.IsGame(window,pid,origin))
                    throw new InvalidOperationException("请回到对应游戏页重新同步。");
                var issue = RepairIssue(folder,id,expected);
                if (issue != null) throw issue;
                throw new IOException("未收到手动导出的文件。请检查下载提示，或在游戏页按 Ctrl+Shift+B 显示收藏栏，再点一次 PC Box。");
            }
            throw new IOException("未收到新文件。请确认游戏已存档，查看 Edge 的下载提示。如果连续同步被拦截，请核对官网的「自动下载多个文件」权限后重试。");
        }
    }
}
