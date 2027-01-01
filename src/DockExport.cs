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
        internal static string Bookmark(string id) => ReadFavorite(id, "DockBookmark.txt");
        internal static string CardBookmark(string id) => ReadFavorite(id, "DockBookmark.card.txt");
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

        // Called only while the launcher-owned user data directory is closed. Keep all existing
        // favorites verbatim. Never change Preferences, sync settings, or Edge's own .bak.
        internal static void Prepare(string folder, string id, string url)
        {
            if (!String.Equals(Path.GetFileName(folder), Guid.ParseExact(id,"N").ToString("N"), StringComparison.Ordinal))
                throw new InvalidOperationException("账号目录不匹配。");
            Browser.CheckFolder(folder);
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
                if (legacy == url && legacy != null) return;
                if (legacy == null || (url != Bookmark(id) && url != CardBookmark(id)) ||
                    (legacy != Bookmark(id) && legacy != CardBookmark(id) && legacy != ReadFavorite(id,"DockBookmark.v192.txt") && legacy != ReadFavorite(id,"DockBookmark.v191.txt") && legacy != ReadFavorite(id,"DockBookmark.v190.txt") &&
                     legacy != ReadFavorite(id,"DockBookmark.v180.txt") && legacy != ReadFavorite(id,"DockBookmark.v171.txt") &&
                     legacy != ReadFavorite(id,"DockBookmark.v170.txt") && legacy != ReadFavorite(id,"DockBookmark.v160.txt") &&
                     legacy != ReadFavorite(id,"DockBookmark.v152.txt") && legacy != ReadFavorite(id,"DockBookmark.v1.txt")))
                    throw new InvalidDataException("同步书签重名或已被编辑。请核对专用 Edge 的「" + Label(id) + "」书签。");
                var hits = Regex.Matches(text, @"""url""\s*:\s*(?<value>""(?:\\.|[^""\\])*"")")
                    .Cast<Match>().Select(m => m.Groups["value"])
                    .Where(g => js.Deserialize<string>(g.Value) == legacy).ToArray();
                if (hits.Length != 1) throw new InvalidDataException("旧版同步书签存在副本，已保留原文件。");
                next = text.Remove(hits[0].Index,hits[0].Length).Insert(hits[0].Index,js.Serialize(url));
            }
            else
            {
                // Only insert into the unique top-level bar, never guess at a nested folder.
                var start = Regex.Matches(text, @"""bookmark_bar""\s*:\s*\{\s*""children""\s*:\s*\[");
                if (start.Count != 1) throw new InvalidDataException("此版本的 Edge 收藏夹布局无法自动添加书签。");
                long max = 3;
                foreach (Match m in Regex.Matches(text, @"""id""\s*:\s*""([0-9]+)"""))
                    if (long.TryParse(m.Groups[1].Value, out var value)) max = Math.Max(max,value);
                string json = js.Serialize(new {id=checked(max+1).ToString(), type="url", guid=Guid.NewGuid().ToString("D"),
                    name=Label(id), url, date_added=(DateTime.UtcNow.ToFileTimeUtc()/10).ToString(), date_last_used="0"});
                next = text.Insert(start[0].Index+start[0].Length,json + (items.Length == 0 ? "" : ","));
            }
            var check = Bar(ReadObject(next));
            if (check.Length != items.Length+(matches.Length==0?1:0) ||
                check.OfType<Map>().Count(m=>(Get(m,"name") as string)==Label(id) && (Get(m,"url") as string)==url)!=1)
                throw new InvalidDataException("创建同步书签失败。");
            string temp = file + ".pc-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp,next,Utf8);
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
                                    int pid, string origin, CancellationToken stop)
        {
            string dir = DownloadFolder(folder);
            if (String.IsNullOrWhiteSpace(dir) || dir.StartsWith(@"\\") || !Directory.Exists(dir))
                throw new IOException("请检查专用 Edge 的本机下载目录。");
            string prefix = "pcbox-" + Tag(id) + "-";
            string pattern = prefix + "*.json";
            var before = new HashSet<string>(Directory.EnumerateFiles(dir,pattern),StringComparer.OrdinalIgnoreCase);
            stop.ThrowIfCancellationRequested();
            DockInvoke.Invoke(window,pid,Label(id),origin);
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 15000)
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
            throw new IOException("未收到新文件。请确认游戏已存档，查看 Edge 的下载提示。如果连续同步被拦截，请核对官网的「自动下载多个文件」权限后重试。");
        }
    }
}
