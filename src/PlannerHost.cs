using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace PokeCatchLauncher
{
    // One launcher instance, one loopback port, one independently authorized snapshot per account.
    internal sealed class PlannerHost : IDisposable
    {
        private const int Port = 48372;
        private const string Host = "127.0.0.1:48372", Origin = "http://" + Host;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string root;
        private readonly object gate = new object();
        private readonly Dictionary<string, Channel> channels = new Dictionary<string, Channel>();
        private readonly HashSet<TcpClient> active = new HashSet<TcpClient>();
        private TcpListener listener;
        private PlannerPages planner;
        private bool disposed;

        private sealed class Channel
        {
            internal string Secret, Revision;
            internal bool Ack;
            internal byte[] Response;
        }

        internal PlannerHost(string root)
        {
            this.root = Path.GetFullPath(root);
        }

        internal string Url(string id)
        {
            lock (gate)
            {
                Channel channel = GetChannel(id);
                if (channel.Secret == null)
                {
                    string key = LoadSecret(id);
                    foreach (Channel existing in channels.Values)
                        if (existing.Secret == key) throw new InvalidDataException("助手页面的授权文件重复。");
                    channel.Secret = key;
                }
                if (listener == null) Start();
                return Origin + "/#pcdock=" + channel.Secret;
            }
        }

        private readonly HashSet<string> publicCards = new HashSet<string>();
        internal void AllowCard(string id, bool allow)
        {
            if (!Hex(id, 32)) throw new ArgumentException("无效的账号编号。", "id");
            lock (gate)
            {
                if (allow) publicCards.Add(id);
                else
                {
                    publicCards.Remove(id);
                    if (channels.TryGetValue(id, out var c)) { c.Response = null; c.Revision = null; c.Ack = false; }
                }
            }
        }

        internal string Publish(string id, string json)
        {
            bool enabled;
            lock (gate) enabled = publicCards.Contains(id);
            string box = new Payload(json).ReadBox(enabled);
            string revision = Guid.NewGuid().ToString("N");
            byte[] data = Utf8.GetBytes("{\"revision\":\"" + revision + "\",\"box\":" + box + "}");
            lock (gate)
            {
                Channel channel = GetChannel(id);
                if (enabled && !publicCards.Contains(id)) throw new InvalidDataException("名片授权已变化，请重新同步。");
                channel.Revision = revision;
                channel.Response = data;
                channel.Ack = false;
            }
            return revision;
        }

        // A sidebar can be recreated while the tab is still acknowledging an import.
        internal bool HasUnacknowledged
        {
            get
            {
                lock(gate)
                    foreach(var channel in channels.Values)
                        if(channel.Response!=null && !channel.Ack) return true;
                return false;
            }
        }

        internal bool Acknowledged(string id, string revision)
        {
            lock (gate)
            {
                Channel channel;
                return !disposed && id != null && channels.TryGetValue(id, out channel) &&
                       channel.Ack && channel.Revision == revision;
            }
        }

        // Must be called under gate. Only launcher account GUIDs may select a directory.
        private Channel GetChannel(string id)
        {
            if (disposed) throw new ObjectDisposedException("PlannerHost");
            if (!Hex(id, 32)) throw new ArgumentException("无效的账号编号。", "id");
            Channel channel;
            if (!channels.TryGetValue(id, out channel)) channels.Add(id, channel = new Channel());
            return channel;
        }

        private static bool Hex(string value, int length)
        {
            if (value == null || value.Length != length) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return false;
            return true;
        }

        private string LoadSecret(string id)
        {
            string folder = root;
            foreach (string part in new[] { "Dock", id })
            {
                folder = Path.Combine(folder, part);
                if ((Directory.CreateDirectory(folder).Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("助手页面目录不可使用链接。");
            }
            string file = Path.Combine(folder, "key");
            if (File.Exists(file))
            {
                var info = new FileInfo(file);
                if (info.Length != 64 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("助手页面的授权文件无效。");
                string key = File.ReadAllText(file, Utf8);
                if (!Hex(key, 64)) throw new InvalidDataException("助手页面的授权文件无效。");
                return key;
            }
            var random = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
            string secret = BitConverter.ToString(random).Replace("-", "").ToLowerInvariant();
            byte[] bytes = Utf8.GetBytes(secret);
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            return secret;
        }

        private void Start()
        {
            byte[] fallback;
            using (Stream stream = typeof(PlannerHost).Assembly.GetManifestResourceStream("DockPlanner.gz"))
            using (var memory = new MemoryStream())
            {
                if (stream == null) throw new InvalidDataException("找不到内置助手页面。");
                stream.CopyTo(memory);
                fallback = memory.ToArray();
            }
            var server = new TcpListener(IPAddress.Loopback, Port) { ExclusiveAddressUse = true };
            try
            {
                server.Start(16);
                planner = new PlannerPages(fallback);
                listener = server;
                new Thread(() => Accept(server)) { IsBackground = true, Name = "PlannerHost" }.Start();
            }
            catch
            {
                server.Stop();
                listener = null;
                if (planner != null) planner.Dispose();
                planner = null;
                throw;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                if (listener != null) listener.Stop();
                listener = null;
                foreach (var client in active) client.Close();
                active.Clear();
                channels.Clear();
                if (planner != null) planner.Dispose();
                planner = null;
            }
        }

        private void Accept(TcpListener server)
        {
            while (true)
            {
                TcpClient client;
                try { client = server.AcceptTcpClient(); }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { return; }
                catch (SocketException)
                {
                    lock (gate) if (disposed) return;
                    Thread.Sleep(40);
                    continue;
                }
                lock (gate)
                {
                    if (disposed) { client.Close(); return; }
                    if (active.Count >= 16) { client.Close(); continue; }
                    active.Add(client);
                    if (!ThreadPool.QueueUserWorkItem(Serve, client)) { active.Remove(client); client.Close(); }
                }
            }
        }

        private sealed class Fault : Exception
        {
            internal readonly int Status;
            internal Fault(int status) { Status = status; }
        }

        private void Serve(object state)
        {
            var client = (TcpClient)state;
            try
            {
                client.SendTimeout = 4000;
                client.NoDelay = true;
                var remote = client.Client.RemoteEndPoint as IPEndPoint;
                if (remote == null || !IPAddress.Loopback.Equals(remote.Address)) return;
                using (var stream = client.GetStream())
                {
                    try { Handle(stream); }
                    catch (Fault error) { Write(stream, error.Status, Utf8.GetBytes("{\"error\":\"request rejected\"}")); }
                    client.Client.Shutdown(SocketShutdown.Send);
                }
            }
            catch (Exception) { /* Closed, timed out or disconnected. Never log the request or token. */ }
            finally
            {
                lock (gate) active.Remove(client);
                client.Close();
            }
        }

        private static int Read(NetworkStream stream, byte[] buffer, int start, Stopwatch elapsed)
        {
            int remaining = 4000 - (int)elapsed.ElapsedMilliseconds;
            if (remaining <= 0) throw new Fault(408);
            stream.ReadTimeout = remaining;
            int n = stream.Read(buffer, start, buffer.Length - start);
            if (n == 0) throw new Fault(400);
            return n;
        }

        private static string Header(Dictionary<string,string> h, string name)
        {
            string value;
            return h.TryGetValue(name, out value) ? value : "";
        }

        private Channel Authenticate(string token)
        {
            if (!Hex(token, 64)) throw new Fault(403);
            lock (gate)
            {
                foreach (var channel in channels.Values)
                {
                    if (channel.Secret == null) continue;
                    int diff = 0;
                    for (int i = 0; i < token.Length; i++) diff |= channel.Secret[i] ^ token[i];
                    if (diff == 0) return channel;
                }
            }
            throw new Fault(403);
        }

        // One framed request per connection. Only the planner and these two API paths exist.
        private void Handle(NetworkStream stream)
        {
            var elapsed = Stopwatch.StartNew();
            byte[] raw = new byte[8192];
            int n = 0, end = 0;
            while (end == 0)
            {
                if (n == raw.Length) throw new Fault(431);
                int start = Math.Max(0, n - 3);
                n += Read(stream, raw, n, elapsed);
                for (int i = start; i <= n - 4; i++)
                    if (raw[i] == 13 && raw[i+1] == 10 && raw[i+2] == 13 && raw[i+3] == 10)
                    { end = i + 4; break; }
            }
            for (int i = 0; i < end; i++)
                if ((raw[i] < 32 && raw[i] != 13 && raw[i] != 10 && raw[i] != 9) || raw[i] >= 127)
                    throw new Fault(400);
            string[] lines = Encoding.ASCII.GetString(raw, 0, end - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (lines.Length > 64 || first.Length != 3 || first[2] != "HTTP/1.1") throw new Fault(400);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                int colon = line.IndexOf(':');
                if (colon < 1 || line.IndexOf('\r') >= 0 || line.IndexOf('\n') >= 0) throw new Fault(400);
                string key = line.Substring(0, colon);
                foreach (char c in key)
                    if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_')) throw new Fault(400);
                if (headers.ContainsKey(key)) throw new Fault(400);
                headers.Add(key, line.Substring(colon + 1).Trim(' ', '\t'));
            }
            if (Header(headers, "Host") != Host) throw new Fault(403);
            if (headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Content-Encoding") ||
                headers.ContainsKey("Expect")) throw new Fault(400);
            string origin = Header(headers, "Origin"), path = first[1];
            string site = Header(headers, "Sec-Fetch-Site"), dest = Header(headers, "Sec-Fetch-Dest");
            if (dest == "iframe" || dest == "frame" || dest == "object" || dest == "embed") throw new Fault(403);
            if (path == "/" || path == "/index.html")
            {
                if (first[0] != "GET") throw new Fault(405);
                if ((headers.ContainsKey("Origin") && origin != Origin) ||
                    (site != "" && site != "none" && site != "same-origin")) throw new Fault(403);
                if (n != end || (headers.ContainsKey("Content-Length") && Header(headers, "Content-Length") != "0"))
                    throw new Fault(400);
                PlannerPages pages;
                lock (gate) { if (disposed) return; pages = planner; }
                // Never wait on the network while holding the account/relay lock.
                Write(stream, 200, pages.GetPage(), true);
                return;
            }
            if (path != "/dock/poll" && path != "/dock/ack") throw new Fault(404);
            if (first[0] != "POST") throw new Fault(405);
            if (origin != Origin || (site != "" && site != "same-origin")) throw new Fault(403);
            Channel channel = Authenticate(Header(headers, "X-PC-Dock"));
            if (!string.Equals(Header(headers, "Content-Type"), "application/json", StringComparison.OrdinalIgnoreCase))
                throw new Fault(415);
            int size;
            if (!int.TryParse(Header(headers,"Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out size)
                || size < 2 || n - end > size) throw new Fault(400);
            if (size > 512) throw new Fault(413);
            byte[] body = new byte[size];
            int have = n - end;
            Buffer.BlockCopy(raw, end, body, 0, have);
            while (have < size) have += Read(stream, body, have, elapsed);
            string revision;
            try { revision = new Payload(Utf8.GetString(body)).ReadCursor(); }
            catch (DecoderFallbackException) { throw new Fault(400); }
            catch (InvalidDataException) { throw new Fault(400); }

            byte[] response = null;
            lock (gate)
            {
                if (disposed) return;
                if (path == "/dock/poll")
                {
                    if (channel.Revision != revision) response = channel.Response;
                }
                else if (channel.Revision == revision) channel.Ack = true;
            }
            Write(stream, response == null ? 204 : 200, response);
        }

        private static void Write(NetworkStream stream, int status, byte[] body, bool html = false)
        {
            string head = "HTTP/1.1 " + status + (status == 200 ? " OK" : status == 204 ? " No Content" : " Error") +
                "\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n" +
                "X-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nCross-Origin-Resource-Policy: same-origin\r\n" +
                "Cross-Origin-Opener-Policy: same-origin\r\nContent-Security-Policy: frame-ancestors 'none'; " +
                "base-uri 'none'; object-src 'none'; form-action 'none'; default-src 'none'; " +
                "script-src 'unsafe-inline'; worker-src blob:; style-src 'unsafe-inline'; img-src data:; connect-src 'self'\r\n";
            if (body != null)
            {
                head += "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                    (html ? "Content-Type: text/html; charset=utf-8\r\nContent-Encoding: gzip\r\n"
                          : "Content-Type: application/json; charset=utf-8\r\n");
            }
            byte[] bytes = Encoding.ASCII.GetBytes(head + "\r\n");
            if (body != null && body.Length < 4096)
            {
                int offset = bytes.Length;
                Array.Resize(ref bytes, offset + body.Length);
                Buffer.BlockCopy(body, 0, bytes, offset, body.Length);
                body = null;
            }
            stream.Write(bytes, 0, bytes.Length);
            if (body != null) stream.Write(body, 0, body.Length);
        }

        // Strict, bounded scanner for the two fixed JSON schemas. Do not retain arbitrary user fields.
        private sealed class Payload
        {
            private readonly string text;
            private int pos;
            internal Payload(string json)
            {
                Check(json != null && json.Length <= 2 * 1024 * 1024);
                text = json;
            }

            private static void Check(bool ok)
            {
                if (!ok) throw new InvalidDataException("Box 格式无效。请使用非空的 pc-box-1 数据，最多 20000 条。");
            }

            private char Peek { get { return pos < text.Length ? text[pos] : '\0'; } }
            private void Skip() { while (Peek == ' ' || Peek == '\t' || Peek == '\r' || Peek == '\n') pos++; }
            private bool Eat(char c)
            {
                Skip();
                if (Peek != c) return false;
                pos++;
                return true;
            }

            private void Expect(char c) { Check(Eat(c)); }
            private string Word(int limit = 64)
            {
                Expect('"');
                int start = pos;
                while (Peek != '"')
                {
                    Check(pos - start < limit && Peek >= 32 && Peek <= 126 && Peek != '\\');
                    pos++;
                }
                string result = text.Substring(start, pos - start);
                pos++;
                return result;
            }

            // Validate the unpadded base64url envelope here. The planner
            // validates the versioned expedition and training records.
            private string EncodedField(int limit)
            {
                var value = Word(limit);
                Check(value.Length > 0 && value.Length % 4 != 1);
                const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
                foreach (char c in value) Check(alphabet.IndexOf(c) >= 0);
                int last = alphabet.IndexOf(value[value.Length - 1]);
                if (value.Length % 4 == 2) Check((last & 15) == 0);
                if (value.Length % 4 == 3) Check((last & 3) == 0);
                return value;
            }

            private bool Flag()
            {
                Skip();
                string word = Peek == 't' ? "true" : "false";
                foreach (char c in word) { Check(Peek == c); pos++; }
                return word == "true";
            }

            private int Number()
            {
                Skip();
                Check(Peek >= '1' && Peek <= '9');
                long n = 0;
                while (Peek >= '0' && Peek <= '9')
                {
                    n = n * 10 + (Peek - '0');
                    Check(n <= int.MaxValue);
                    pos++;
                }
                return (int)n;
            }

            internal string ReadCursor()
            {
                Expect('{'); Check(Word() == "revision"); Expect(':');
                string revision = Word();
                Expect('}'); Skip(); Check(pos == text.Length);
                return revision;
            }

            internal string ReadBox(bool allowCard = false)
            {
                var b = new StringBuilder("{\"format\":\"pc-box-1\",\"ownedOnly\":true,\"mons\":[");
                bool format = false, owned = false, mons = false;
                string expedition = null, training = null, card = null;
                Expect('{');
                do
                {
                    string key = Word();
                    Expect(':');
                    if (key == "format" && !format) { Check(Word() == "pc-box-1"); format = true; }
                    else if (key == "ownedOnly" && !owned) { Check(Flag()); owned = true; }
                    else if (key == "expedition" && expedition == null) expedition = EncodedField(8192);
                    else if (key == "training" && training == null) training = EncodedField(1024 * 1024);
                    else if (key == "publicCard" && allowCard && card == null) card = EncodedField(20480);
                    else if (key == "mons" && !mons)
                    {
                        Expect('[');
                        int count = 0;
                        do
                        {
                            Check(++count <= 20000);
                            if (count > 1) b.Append(',');
                            ReadRow(b);
                        } while (Eat(','));
                        Expect(']');
                        mons = true;
                    }
                    else Check(false);
                } while (Eat(','));
                Expect('}'); Skip();
                Check(pos == text.Length && format && owned && mons);
                b.Append(']');
                if (card != null)
                {
                    Check(training != null && expedition != null);
                    b.Append(",\"publicCard\":\"").Append(card).Append('"');
                }
                if (expedition != null) b.Append(",\"expedition\":\"").Append(expedition).Append('"');
                if (training != null) b.Append(",\"training\":\"").Append(training).Append('"');
                return b.Append('}').ToString();
            }

            private void ReadRow(StringBuilder b)
            {
                int id = 0;
                bool? shiny = null;
                string source = null;
                Expect('{');
                do
                {
                    string key = Word();
                    Expect(':');
                    if (key == "id" && id == 0) id = Number();
                    else if (key == "shiny" && shiny == null) shiny = Flag();
                    else if (key == "source" && source == null) source = Word();
                    else Check(false);
                } while (Eat(','));
                Expect('}');
                Check(id != 0 && shiny != null && (source == "box" || source == "under" || source == "daycare"));
                b.Append("{\"id\":").Append(id.ToString(CultureInfo.InvariantCulture)).Append(",\"shiny\":")
                 .Append(shiny == true ? "true" : "false").Append(",\"source\":\"").Append(source).Append("\"}");
            }
        }
    }
}
