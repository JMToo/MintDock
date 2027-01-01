using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace PokeCatchLauncher
{
    // A fake verifier isolates cache behavior. No release secrets, live profiles or browser processes.
    internal static class BookmarkUpdateTests
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new Exception("Bookmark update: " + detail);
        }

        static void Reject(Action attempt, string detail)
        {
            try { attempt(); }
            catch (InvalidDataException) { return; }
            catch (InvalidOperationException) { return; }
            throw new Exception("Accepted " + detail);
        }

        static string ReadEmbedded(string path)
        {
            using (var stream = typeof(DockExport).Assembly.GetManifestResourceStream(path))
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
        }

        static byte[] Pair(string normal, string card) =>
            Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new { normal, card }));

        internal static void Run()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bookmarks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var accepted = new Dictionary<int, byte[]>();
                int calls = 0;
                Func<byte[],string,byte[],int> verify = (data, kind, payload) =>
                {
                    ++calls;
                    if (kind != "bookmarks" || data.Length != 4 ||
                        !accepted.TryGetValue(BitConverter.ToInt32(data,0),out byte[] expected) ||
                        !expected.SequenceEqual(payload)) throw new InvalidDataException("Rejected fixture");
                    return BitConverter.ToInt32(data,0);
                };
                BookmarkUpdates.Initialize(dir, verify);
                int baseRev = BookmarkUpdates.EmbeddedRevision;
                string normal = ReadEmbedded("DockBookmark.txt"), card = ReadEmbedded("DockBookmark.card.txt");
                string a = Guid.NewGuid().ToString("N"), b = Guid.NewGuid().ToString("N");
                string fa = Directory.CreateDirectory(Path.Combine(dir,a)).FullName;
                string fb = Directory.CreateDirectory(Path.Combine(dir,b)).FullName;
                string file = Path.Combine(fa,"Default","Bookmarks");
                string old = DockExport.Bookmark(a), oldCard = DockExport.CardBookmark(b);
                DockExport.Prepare(fa,a,old,()=>false);
                DockExport.Prepare(fb,b,oldCard,()=>false);
                string before = File.ReadAllText(file);
                Check(BookmarkUpdates.Revision == baseRev && old == normal.Replace("DOCKTAG",DockExport.Tag(a)), "initial version");
                var serializer = new JavaScriptSerializer();
                string barWith(string url) => before.Replace(serializer.Serialize(old),serializer.Serialize(url));
                foreach (string resource in new[] {"DockBookmark.v195.txt","DockBookmark.v195.card.txt"})
                {
                    string legacy = ReadEmbedded(resource).Replace("DOCKTAG", DockExport.Tag(a));
                    File.WriteAllText(file,barWith(legacy));
                    Check(DockExport.Inspect(fa,a,old)==DockExport.FavoriteState.Outdated, "unrecognized 1.9.5 "+resource);
                    DockExport.Prepare(fa,a,old,()=>false);
                    Check(File.ReadAllText(file)==before, "1.9.5 upgrade "+resource);
                }
                // Simulate an EXE upgrade overtaking a previously installed component.
                string cache = Directory.CreateDirectory(Path.Combine(dir,"BookmarkUpdates")).FullName;
                accepted[baseRev-1] = Pair(normal+"/*previous*/",card+"/*previous*/");
                using (var writer = new BinaryWriter(File.Create(Path.Combine(cache,(baseRev-1)+".bundle"))))
                {
                    writer.Write(4);
                    writer.Write(baseRev-1);
                    writer.Write(accepted[baseRev-1]);
                }
                File.WriteAllText(file,barWith(old+"/*previous*/"));
                Check(DockExport.Bookmark(a)==old && DockExport.Inspect(fa,a,old)==DockExport.FavoriteState.Outdated,
                    "old signed component after EXE upgrade");
                DockExport.Prepare(fa,a,old,()=>false);
                Check(File.ReadAllText(file)==before,"old signed component migration");
                Action<int,byte[]> install = (n,asset) => BookmarkUpdates.Install(BitConverter.GetBytes(n), asset);
                accepted[baseRev] = Pair(normal,card);
                Reject(()=>install(baseRev,accepted[baseRev]), "embedded version replay");
                int first = baseRev + 1, second = first + 1;
                accepted[first] = Pair(normal+"/*1*/",card+"/*1*/");
                Reject(()=>install(first, Pair(normal,card)), "untrusted payload");
                install(first,accepted[first]);
                Check(File.ReadAllText(file)==before, "install touched profile");
                int initial = calls;
                string newUrl = DockExport.Bookmark(a), newCard = DockExport.CardBookmark(b);
                Check(calls >= initial + 2 && newUrl == old+"/*1*/" && newCard == oldCard+"/*1*/", "per-read verification or card choice");
                Check(DockExport.Inspect(fa,a,newUrl) == DockExport.FavoriteState.Outdated, "old embedded not recognized");
                Reject(()=>DockExport.Prepare(fa,a,newUrl,()=>true), "busy user profile");
                int checks = 0;
                Reject(()=>DockExport.Prepare(fa,a,newUrl,()=>++checks >= 2), "Edge reopened");
                Check(File.ReadAllText(file)==before, "changed busy account");
                DockExport.Prepare(fa,a,newUrl,()=>false);
                Check(DockExport.Inspect(fa,a,newUrl)==DockExport.FavoriteState.Ready &&
                    Directory.GetFiles(Path.GetDirectoryName(file),"Bookmarks.before-pcbox-*.bak").Any(x=>File.ReadAllText(x)==before),
                    "failed upgrade or backup");
                Check(DockExport.Inspect(fb,b,oldCard)==DockExport.FavoriteState.Ready, "other account auto-written");
                BookmarkUpdates.Initialize(dir,verify);
                Check(BookmarkUpdates.Revision==first && DockExport.Bookmark(a)==newUrl, "cache lost after restart");
                accepted[second] = Pair(card,normal);
                Reject(()=>install(second,accepted[second]), "reversed card consent");
                accepted[second] = Pair(normal.Replace("DOCKTAG",""),card);
                Reject(()=>install(second,accepted[second]), "missing tag");
                accepted[second] = Pair(normal+"/*2*/",card+"/*2*/");
                install(second,accepted[second]);
                Reject(()=>install(first,accepted[first]), "downgrade");
                Reject(()=>install(second,accepted[second]), "revision collision");
                string next = DockExport.Bookmark(a);
                Check(DockExport.Inspect(fa,a,next)==DockExport.FavoriteState.Outdated, "previous signed version not recognized");
                Check(!BookmarkUpdates.Recognizes(DockExport.Tag(b),newUrl) &&
                      !BookmarkUpdates.Recognizes(DockExport.Tag(a),newUrl+"edit"), "matched other account or custom URL");
                var saved = File.ReadAllText(file);
                File.WriteAllText(file,saved.Replace("/*1*/","/*x*/"));
                Check(File.ReadAllText(file)!=saved, "test edit failed");
                Reject(()=>DockExport.Prepare(fa,a,next,()=>false), "custom URL");
                File.WriteAllText(file,saved);
                DockExport.Prepare(fa,a,next,()=>false);
                DockExport.Prepare(fb,b,DockExport.CardBookmark(b),()=>false);
                Check(DockExport.Inspect(fb,b,oldCard+"/*2*/")==DockExport.FavoriteState.Ready, "skipped version, card");
                string corrupt = Path.Combine(dir,"BookmarkUpdates",second+".bundle");
                var bytes = File.ReadAllBytes(corrupt);
                bytes[bytes.Length-1] ^= 1;
                File.WriteAllBytes(corrupt,bytes);
                Reject(()=>DockExport.Bookmark(a), "tampered disk cache");
                Reject(()=>install(first,accepted[first]), "downgrade after damage");
                install(second,accepted[second]);
                Check(DockExport.Bookmark(a)==next, "repair with valid copy");
                Check(!Directory.EnumerateFiles(dir,"*.tmp",SearchOption.AllDirectories).Any(), "leftover temp");
                Console.WriteLine("PASS signed bookmark cache, profile isolation, consent, release history, Edge guards and rollback protection");
            }
            finally
            {
                BookmarkUpdates.Initialize(dir);
                var info = new DirectoryInfo(dir);
                if (info.Name.StartsWith("bookmarks-",StringComparison.Ordinal) &&
                    info.Parent.FullName == AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) &&
                    (info.Attributes & FileAttributes.ReparsePoint) == 0) info.Delete(true);
            }
        }
    }
}
