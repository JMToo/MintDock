using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace PokeCatchLauncher
{
    // Shared static HTML only. Account tokens, the browser's storage and
    // /dock requests never enter the HTTPS client.
    internal sealed class PlannerPages : IDisposable
    {
        internal const string Site = "https://pokecatch-boxsync.pages.dev/";
        // Keep the same uncompressed page budget as the v1.5.2 loader.
        private const int MaxHtmlBytes = 24 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly object gate = new object();
        private readonly HttpClient client;
        private readonly byte[] fallback;
        private readonly string adapter;
        private readonly int waitMs;
        private Task<byte[]> loading;
        private Snapshot last;
        private bool disposed;

        private sealed class Snapshot
        {
            internal EntityTagHeaderValue Tag;
            internal byte[] Online, Cached;
        }

        internal PlannerPages(byte[] fallback) : this(fallback, new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }) {}

        internal PlannerPages(byte[] fallback, HttpMessageHandler transport, int waitMs = 4500)
        {
            this.fallback = fallback;
            this.waitMs = waitMs;
            using (var stream = typeof(PlannerPages).Assembly.GetManifestResourceStream("DockClient.js"))
            using (var reader = new StreamReader(stream, Utf8)) adapter = reader.ReadToEnd();
            client = new HttpClient(transport)
            {
                Timeout = TimeSpan.FromSeconds(15),
                MaxResponseContentBufferSize = MaxHtmlBytes
            };
        }

        // Called only for a top-level planner GET on a relay worker. Parallel
        // accounts share an in-flight download, never a Box. A slow download
        // may finish after this navigation and be used on the next refresh.
        internal byte[] GetPage()
        {
            Task<byte[]> task;
            lock (gate)
            {
                if (disposed) return fallback;
                if (loading == null || loading.IsCompleted)
                    loading = Task.Run(RefreshAsync);
                task = loading;
            }
            if (task.Wait(waitMs)) return task.Result;
            lock (gate) return last?.Cached ?? fallback;
        }

        private async Task<byte[]> RefreshAsync()
        {
            Snapshot previous;
            lock (gate) previous = last;
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, Site))
                {
                    if (previous?.Tag != null) req.Headers.IfNoneMatch.Add(previous.Tag);
                    req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                    using (var response = await client.SendAsync(req).ConfigureAwait(false))
                    {
                        if (response.StatusCode == HttpStatusCode.NotModified && previous?.Tag != null)
                            return previous.Online;
                        if (response.StatusCode != HttpStatusCode.OK ||
                            !string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html",
                                           StringComparison.OrdinalIgnoreCase))
                            return previous?.Cached ?? fallback;
                        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (bytes.Length > MaxHtmlBytes) return previous?.Cached ?? fallback;
                        var html = Utf8.GetString(bytes);
                        var page = Prepare(html, response.Headers.ETag);
                        lock (gate) if (!disposed) last = page;
                        return page.Online;
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException ||
                ex is IOException || ex is InvalidDataException || ex is DecoderFallbackException ||
                ex is ObjectDisposedException || ex is WebException || ex is FormatException)
            {
                return previous?.Cached ?? fallback;
            }
        }

        // This is a fixed, first-party, single-file site. Reject redirects,
        // error/challenge HTML, incomplete downloads and incompatible layouts.
        // Use the embedded page while the deployment cache still serves a
        // version that cannot read the levels in borrowed member records.
        // The relay's second CSP remains in force independently of this page.
        private Snapshot Prepare(string html, EntityTagHeaderValue tag)
        {
            int script = html.IndexOf("<script>", StringComparison.Ordinal);
            int end = html.LastIndexOf("</script>", StringComparison.Ordinal);
            if (script < 0 || end < script ||
                html.LastIndexOf("<script", StringComparison.OrdinalIgnoreCase) != script ||
                html.IndexOf("</script", StringComparison.OrdinalIgnoreCase) != end ||
                html.IndexOf("<script", StringComparison.OrdinalIgnoreCase) != script ||
                !html.TrimEnd().EndsWith("</html>", StringComparison.OrdinalIgnoreCase) ||
                !html.Contains("connect-src 'none'") || !html.Contains("const DATA=") ||
                !html.Contains("pokecatch.underground.profiles.v1") ||
                !html.Contains("function swapSnapshot(") || !html.Contains("function restoreSnapshot(") ||
                !html.Contains("function decodeExpedition(") || !html.Contains("function summaryCounts(") ||
                html.IndexOf("function profileSync(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function decodeTraining(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function decodeInventory(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function decodeLoanLevel(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function trainerPublicCard(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function snapshotRaidAndDex(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function decodeWildProjection(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function huntRoster(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function gameSlots(", script, end-script, StringComparison.Ordinal) < 0 ||
                html.IndexOf("function personalEngine(", script, end-script, StringComparison.Ordinal) < 0 ||
                !html.Contains("function makeProfile(") || !html.Contains("render();"))
                throw new InvalidDataException("助手页面与启动器不兼容。");
            string head = html.Substring(0, script).Replace("connect-src 'none'", "connect-src 'self'");
            // Stream the adapter after the script instead of duplicating the full
            // document to insert it. The data section can be tens of MB in UTF-16.
            int start = script + "<script>".Length;
            string body = html.Substring(start, end - start);
            string footer = html.Substring(end);
            return new Snapshot
            {
                Tag = tag,
                Online = Compress(head, "online", body, footer),
                Cached = Compress(head, "cached", body, footer)
            };
        }

        private byte[] Compress(string head, string source, string body, string footer)
        {
            using (var buffer = new MemoryStream())
            {
                using (var zip = new GZipStream(buffer, CompressionLevel.Fastest, true))
                using (var writer = new StreamWriter(zip, Utf8))
                {
                    writer.Write(head);
                    writer.Write("<script data-planner=\"" + source + "\">");
                    writer.Write(body);
                    writer.Write("\n;");
                    writer.Write(adapter);
                    writer.Write("\n");
                    writer.Write(footer);
                }
                return buffer.ToArray();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                last = null;
                loading = null;
            }
            client.Dispose();
        }
    }
}
