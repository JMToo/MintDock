using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PokeCatchLauncher
{
    internal static class GitHubReleases
    {
        private const string Site = "https://github.com/";
        private const int MaxBytes = 1024 * 1024;
        private const string BadResponse = "GitHub 返回的版本信息不完整，请稍后重试。";

        // Validate the literal components before building either URL. Never take a URL
        // from a release body, asset, redirect or tag.
        internal static string Normalize(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string value = input.Trim();
            if (value.StartsWith(Site, StringComparison.OrdinalIgnoreCase)) value = value.Substring(Site.Length);
            if (value.EndsWith("/", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 1);
            if (value.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) value = value.Substring(0, value.Length - 4);
            if (value.Length > 140 || value.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) return null;
            string[] parts = value.Split('/');
            if (parts.Length != 2 || parts[0].Length > 39 ||
                !Regex.IsMatch(parts[0], @"\A[A-Za-z0-9]+(?:-[A-Za-z0-9]+)*\z") ||
                !Regex.IsMatch(parts[1], @"\A[A-Za-z0-9._-]{1,100}\z") ||
                parts[1] == "." || parts[1] == "..") return null;
            return value;
        }

        internal static string ReleaseUrl(string repository)
        {
            string name = Normalize(repository);
            return name == null ? null : Site + name + "/releases/latest";
        }

        internal static Task<Version> LatestAsync(string repository, CancellationToken token)
        {
            return LatestAsync(repository, token, new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseDefaultCredentials = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            });
        }

        internal static async Task<Version> LatestAsync(string repository, CancellationToken token, HttpMessageHandler handler)
        {
            using (var client = new HttpClient(handler))
            {
                string name = Normalize(repository);
                if (name == null) throw new InvalidOperationException("请填写有效的 GitHub 仓库地址。");
                token.ThrowIfCancellationRequested();
                client.Timeout = TimeSpan.FromSeconds(10);
                client.MaxResponseContentBufferSize = MaxBytes;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("PokeCatchLauncher");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                try
                {
                    string uri = "https://api.github.com/repos/" + name + "/releases/latest";
                    using (var response = await client.GetAsync(uri, token).ConfigureAwait(false))
                    {
                        int code = (int)response.StatusCode;
                        if (code == 404)
                            throw new InvalidOperationException("未找到正式版。请确认仓库已公开，并已发布正式版本。");
                        if (code == 403 || code == 429)
                            throw new InvalidOperationException("GitHub 暂时限制了访问，请稍后再试。");
                        if (code != 200)
                            throw new InvalidOperationException("GitHub 请求失败（HTTP " + code + "），请稍后再试。");
                        var type = response.Content == null ? null : response.Content.Headers.ContentType;
                        if (type == null || !(string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(type.MediaType, "application/vnd.github+json", StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException(BadResponse);
                        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        return ReadVersion(bytes);
                    }
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("连接 GitHub 超时，请稍后重试。");
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is WebException)
                {
                    throw new InvalidOperationException("暂时无法访问 GitHub，请检查网络后重试。");
                }
            }
        }

        private static Version ReadVersion(byte[] bytes)
        {
            if (bytes.Length == 0 || bytes.Length > MaxBytes) throw new InvalidOperationException(BadResponse);
            Dictionary<string, object> values;
            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 32 };
                values = json.DeserializeObject(new UTF8Encoding(false, true).GetString(bytes)) as Dictionary<string, object>;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is FormatException || ex is OverflowException)
            {
                throw new InvalidOperationException(BadResponse);
            }
            object draft, prerelease, tag;
            if (values == null || !values.TryGetValue("draft", out draft) || !Equals(draft, false) ||
                !values.TryGetValue("prerelease", out prerelease) || !Equals(prerelease, false) ||
                !values.TryGetValue("tag_name", out tag) || !(tag is string))
                throw new InvalidOperationException(BadResponse);
            string label = (string)tag;
            Version number;
            if (!Regex.IsMatch(label, @"\A[vV]?[0-9]{1,10}(?:\.[0-9]{1,10}){2,3}\z") ||
                !Version.TryParse(label.TrimStart('v', 'V'), out number))
                throw new InvalidOperationException("无法识别正式版的版本号，请使用 v1.2.3 或 v1.2.3.4 格式的标签。");
            return new Version(number.Major, number.Minor, number.Build, Math.Max(0, number.Revision));
        }
    }
}
