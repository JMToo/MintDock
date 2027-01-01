using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace PokeCatchLauncher
{
    // Store the signed release, never an account-specific URL. Only DockExport.Prepare
    // writes to a profile, when the launcher has checked that its Edge is closed.
    internal static class BookmarkUpdates
    {
        internal const int EmbeddedRevision = 196;
        const int MaxManifest = SignedFeed.MaxEnvelope, MaxPayload = SignedFeed.MaxSync;
        static readonly object Gate = new object();
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static string root;
        static Func<byte[],string,byte[],int> verify;
        static string Folder => Path.Combine(root, "BookmarkUpdates");
        static string FileOf(int n) => Path.Combine(Folder, n.ToString(CultureInfo.InvariantCulture) + ".bundle");

        internal static void Initialize(string directory) => Initialize(directory, SignedFeed.VerifyAsset);
        internal static void Initialize(string directory, Func<byte[],string,byte[],int> verifier)
        {
            if (verifier == null) throw new ArgumentNullException(nameof(verifier));
            lock (Gate)
            {
                root = Path.GetFullPath(directory);
                verify = verifier;
            }
        }

        sealed class Package
        {
            internal int Number;
            internal string Normal, Card;
        }

        static bool Template(string s, bool card)
        {
            // Validate the format of the signed pair, including the consent boundary.
            // DOCKTAG will be replaced by 16 ASCII digits/letters on the target profile.
            return s != null && s.Length + 9 <= 32767 && s.StartsWith("javascript:void (", StringComparison.Ordinal)
                && s.Contains("https:%2F%2Fpokecatch-online.app") && s.Contains("DOCKTAG")
                && s.IndexOf("DOCKTAG", StringComparison.Ordinal) == s.LastIndexOf("DOCKTAG", StringComparison.Ordinal)
                && s.Contains("exportPublicTrainer") == card && s.All(c => c >= 32 && c <= 126);
        }

        static Package Decode(byte[] envelope, byte[] payload)
        {
            if (envelope == null || payload == null || envelope.Length == 0 || envelope.Length > MaxManifest
                || payload.Length == 0 || payload.Length > MaxPayload)
                throw new InvalidDataException("同步组件大小异常。");
            int number = verify(envelope, "bookmarks", payload);
            var data = new JavaScriptSerializer { MaxJsonLength = MaxPayload, RecursionLimit = 3 }
                .DeserializeObject(Utf8.GetString(payload).TrimStart('\uFEFF')) as Dictionary<string,object>;
            if (number <= 0 || data == null || data.Count != 2 || !data.TryGetValue("normal", out var normal)
                || !data.TryGetValue("card", out var card) || !Template(normal as string, false) || !Template(card as string, true))
                throw new InvalidDataException("同步组件格式不符合要求。");
            return new Package { Number = number, Normal = (string)normal, Card = (string)card };
        }

        static IEnumerable<int> Revisions()
        {
            if (root == null || !Directory.Exists(Folder)) return Enumerable.Empty<int>();
            Browser.CheckFolder(root);
            Browser.CheckFolder(Folder);
            return Directory.EnumerateFiles(Folder, "*.bundle")
                .Select(p => int.TryParse(Path.GetFileNameWithoutExtension(p), NumberStyles.None, CultureInfo.InvariantCulture,
                    out int n) && n > 0 && p == FileOf(n) ? n : 0)
                .Where(n => n != 0).OrderByDescending(n => n);
        }

        static Package Read(int number)
        {
            try
            {
                string path = FileOf(number);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
                using (var stream = File.OpenRead(path))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length < 6 || stream.Length > 4 + MaxManifest + MaxPayload) return null;
                    int count = reader.ReadInt32(), rest = (int)stream.Length - 4 - count;
                    if (count < 1 || count > MaxManifest || rest < 1 || rest > MaxPayload) return null;
                    var pack = Decode(reader.ReadBytes(count), reader.ReadBytes(rest));
                    return pack.Number == number ? pack : null;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
        }

        static Package Latest(bool required)
        {
            int latest = Revisions().FirstOrDefault();
            if (latest <= EmbeddedRevision) return null;
            var pack = Read(latest);
            if (required && pack == null)
                throw new InvalidDataException("同步组件未通过验证。请在启动器中重新检查更新，原收藏栏已保留。");
            return pack;
        }

        // A corrupt newest file may be repaired by the same signed release. Never
        // return an older cached script to a profile or write a lower revision.
        internal static int Revision
        {
            get
            {
                // A failed read during startup must not take down the tray or
                // settings dialog. Template and Install still enforce all checks.
                try { lock (Gate) return Latest(false)?.Number ?? EmbeddedRevision; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                           ex is System.Security.SecurityException) { return EmbeddedRevision; }
            }
        }

        internal static string Template(bool card)
        {
            lock (Gate)
            {
                var p = Latest(true);
                return card ? p?.Card : p?.Normal;
            }
        }

        // Some profiles may not be opened for many releases. Even after an EXE
        // upgrade, keep old signed packages for exact matching, never for execution.
        internal static bool Recognizes(string tag, string url)
        {
            lock (Gate)
            {
                foreach (int n in Revisions())
                {
                    var p = Read(n);
                    if (p != null && (url == p.Normal.Replace("DOCKTAG", tag) || url == p.Card.Replace("DOCKTAG", tag)))
                        return true;
                }
                return false;
            }
        }

        internal static void Install(byte[] envelope, byte[] payload)
        {
            lock (Gate)
            {
                if (root == null) throw new InvalidOperationException("尚未初始化同步组件。");
                int n = Decode(envelope, payload).Number;
                int current = Math.Max(EmbeddedRevision, Revisions().FirstOrDefault());
                if (n < current || n == EmbeddedRevision || (n == current && Read(current) != null))
                    throw new InvalidDataException("同步组件已更新，无需安装旧版或同版。");
                Browser.CheckFolder(root);
                Directory.CreateDirectory(Folder);
                Browser.CheckFolder(Folder);
                string file = FileOf(n), temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new BinaryWriter(stream))
                    {
                        writer.Write(envelope.Length);
                        writer.Write(envelope);
                        writer.Write(payload);
                        writer.Flush();
                        stream.Flush(true);
                    }
                    if (n == current)
                    {
                        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("同步组件缓存路径异常。");
                        File.Replace(temp, file, null);
                    }
                    else File.Move(temp, file);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
    }
}
