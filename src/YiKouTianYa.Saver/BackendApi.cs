using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    internal sealed class BackendException : Exception
    {
        public int StatusCode { get; }
        public BackendException(string message, int statusCode = 0, Exception? inner = null)
            : base(message, inner)
        {
            StatusCode = statusCode;
        }
    }

    internal sealed class UpdateInfo
    {
        public string Version { get; set; } = "";
        public string Url { get; set; } = "";
        public string Notes { get; set; } = "";
        public long Size { get; set; }
    }

    /// <summary>
    /// 客户端官网公开接口：更新检查与下载，以及账号登录、AI 点数充值与角色生成（方舟 Key、提示词与扣点校验均在私有服务端）。
    /// </summary>
    internal static partial class BackendApi
    {
        public const string BaseUrl = "https://kexuezhuangxiu.com";
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly HttpClient Http = CreateClient();
        private static readonly HttpClient DownloadHttp = CreateDownloadClient();

        private static HttpClient CreateClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "YiKouTianYa/1.0");
            return c;
        }

        private static HttpClient CreateDownloadClient()
        {
            var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "YiKouTianYa/1.0");
            return c;
        }

        private static Dictionary<string, object?> ParseObj(string text)
        {
            try
            {
                var obj = Json.DeserializeObject(text) as Dictionary<string, object?>;
                return obj ?? new Dictionary<string, object?>();
            }
            catch { return new Dictionary<string, object?>(); }
        }

        private static string Str(Dictionary<string, object?> d, string key)
            => d.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";

        private static int Int(Dictionary<string, object?> d, string key)
        {
            if (!d.TryGetValue(key, out var v) || v == null) return 0;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        private static long Long(Dictionary<string, object?> d, string key)
        {
            if (!d.TryGetValue(key, out var v) || v == null) return 0;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        // 更新包走官网「软件下载」公开列表：与官网下载同一份数据。
        public static async Task<UpdateInfo?> CheckUpdateAsync()
        {
            string text;
            try
            {
                using (var resp = await Http.GetAsync(BaseUrl + "/api/public/downloads").ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                        throw new BackendException("检查更新失败（HTTP " + (int)resp.StatusCode + "）", (int)resp.StatusCode);
                    text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (BackendException) { throw; }
            catch (Exception ex) { throw new BackendException("检查更新失败：" + ex.Message, 0, ex); }

            var d = ParseObj(text);
            if (!d.TryGetValue("items", out var io) || io is not object?[] items) return null;
            UpdateInfo? best = null;
            foreach (var raw in items)
            {
                if (raw is not Dictionary<string, object?> item) continue;
                string name = Str(item, "name").Trim();
                if (name != "AI最不可替代的关系" && name != "赛博陪伴" && name != "一口甜雅") continue;
                string version = Str(item, "version").Trim().TrimStart('v', 'V');
                if (string.IsNullOrEmpty(version)) continue;
                int id = Int(item, "id");
                string url = "";
                if (id > 0 && !string.IsNullOrEmpty(Str(item, "file_name")))
                    url = BaseUrl + "/api/downloads/" + id + "/file/" + Uri.EscapeDataString(version);
                if (string.IsNullOrEmpty(url)) url = Str(item, "pan_url");
                var info = new UpdateInfo
                {
                    Version = version,
                    Url = url,
                    Notes = ReadUpdateNotes(item),
                    Size = Long(item, "file_size")
                };
                if (best == null || VersionComparer.IsNewer(best.Version, info.Version)) best = info;
            }
            return best;
        }

        private static string ReadUpdateNotes(Dictionary<string, object?> item)
        {
            var lines = new List<string>();
            if (item.TryGetValue("changelog_items", out var co) && co is object?[] arr)
            {
                foreach (var raw in arr)
                {
                    if (raw is Dictionary<string, object?> it)
                    {
                        string t = Str(it, "text").Trim();
                        if (t.Length > 0) lines.Add(t);
                    }
                    else
                    {
                        string t = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim() ?? "";
                        if (t.Length > 0) lines.Add(t);
                    }
                }
            }
            if (lines.Count > 0) return string.Join("\n", lines.ToArray());
            return Str(item, "changelog").Trim();
        }

        /// <summary>下载更新安装包：已下载部分用 Range 断点续传，完成后按服务端文件大小校验。</summary>
        public static async Task DownloadUpdateAsync(string url, string destPath, long expectedSize, IProgress<long>? progress, CancellationToken ct)
        {
            string dir = Path.GetDirectoryName(destPath) ?? "";
            if (dir.Length > 0) Directory.CreateDirectory(dir);
            long existing = File.Exists(destPath) ? new FileInfo(destPath).Length : 0;
            if (expectedSize > 0 && existing > expectedSize) existing = 0;
            if (expectedSize > 0 && existing == expectedSize)
            {
                progress?.Report(existing);
                return;
            }
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);
                HttpResponseMessage resp;
                try { resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { throw new BackendException("下载更新失败：" + ex.Message, 0, ex); }
                using (resp)
                {
                    if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && expectedSize > 0 && existing == expectedSize)
                    {
                        progress?.Report(existing);
                        return;
                    }
                    if (!resp.IsSuccessStatusCode)
                        throw new BackendException("下载更新失败（HTTP " + (int)resp.StatusCode + "）", (int)resp.StatusCode);
                    bool append = existing > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                    long done = append ? existing : 0;
                    long total = resp.Content.Headers.ContentLength.HasValue
                        ? (append ? existing : 0) + resp.Content.Headers.ContentLength.Value
                        : expectedSize;
                    try
                    {
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = new FileStream(destPath, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            byte[] buffer = new byte[81920];
                            long lastReport = 0;
                            int read;
                            while ((read = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                await dst.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                                done += read;
                                if (done - lastReport >= 512 * 1024 || (total > 0 && done == total))
                                {
                                    lastReport = done;
                                    progress?.Report(done);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { throw new BackendException("下载更新失败：" + ex.Message, 0, ex); }
                    progress?.Report(done);
                    if (expectedSize > 0 && done != expectedSize)
                        throw new BackendException("更新包大小校验失败（已下载 " + done + " / 预期 " + expectedSize + " 字节）");
                }
            }
        }
    }
}
