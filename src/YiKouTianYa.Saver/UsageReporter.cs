#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 匿名会话与归属地上报：启动/每 5 分钟/退出时向官网公开遥测端点上报匿名 ID、版本与当日使用秒数；
    /// 客户端不上报账号、手机号、文件路径或设备定位；服务端按请求来源 IP 记录 IP 地址并解析省/市级归属地用于地区分布统计。
    /// </summary>
    internal static class UsageReporter
    {
        private const string ProductId = "saibo";
        private const int HeartbeatMs = 5 * 60 * 1000;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly object Gate = new object();
        private static HttpClient? _http;
        private static Timer? _timer;
        private static Stopwatch? _stopwatch;
        private static string _anonymousId = "";
        private static string _day = "";
        private static double _baseSeconds;
        private static bool _started;
        private static int _stopped;

        private static string IdFile => Path.Combine(AppPaths.Root, "anonymous_id.txt");
        private static string UsageFile => Path.Combine(AppPaths.Root, "usage_day.txt");

        public static void Start()
        {
            if (!ConfigStore.Load().UsageReportEnabled)
            {
                Log.Info("匿名使用统计=关（不上报）");
                return;
            }
            try
            {
                lock (Gate)
                {
                    if (_started) return;
                    _started = true;
                    _anonymousId = LoadOrCreateAnonymousId();
                    LoadUsageDay();
                    _stopwatch = Stopwatch.StartNew();
                }
                EnsureHttp();
                Task.Run(() => SendAsync("session_start"));
                _timer = new Timer(_ => Task.Run(Heartbeat), null, HeartbeatMs, HeartbeatMs);
            }
            catch (Exception ex) { Log.Error("启动使用上报失败", ex); }
        }

        /// <summary>设置页切换匿名使用统计开关：关闭时停掉心跳计时器，开启时重新启动上报。</summary>
        public static void SetEnabled(bool enabled)
        {
            try
            {
                if (!enabled)
                {
                    lock (Gate)
                    {
                        try { _timer?.Dispose(); } catch { }
                        _timer = null;
                        if (_started)
                        {
                            SaveUsageDayLocked(CurrentDaySecondsLocked());
                            _started = false;
                        }
                    }
                    return;
                }
                Interlocked.Exchange(ref _stopped, 0);
                Start();
            }
            catch (Exception ex) { Log.Error("切换匿名使用统计失败", ex); }
        }

        public static void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            try
            {
                try { _timer?.Dispose(); } catch { }
                _timer = null;
                double seconds;
                lock (Gate)
                {
                    if (!_started) return;
                    seconds = CurrentDaySecondsLocked();
                    SaveUsageDayLocked(seconds);
                    _started = false;
                }
                // 退出时给 session_end 最多 1.5 秒，不阻塞主程序退出
                Task send = Task.Run(() => SendAsync("session_end", seconds));
                try { send.Wait(1500); } catch { }
            }
            catch (Exception ex) { Log.Error("结束使用上报失败", ex); }
        }

        private static void Heartbeat()
        {
            try
            {
                double seconds;
                lock (Gate)
                {
                    if (!_started) return;
                    seconds = CurrentDaySecondsLocked();
                    SaveUsageDayLocked(seconds);
                }
                SendAsync("heartbeat", seconds).GetAwaiter().GetResult();
            }
            catch { }
        }

        private static double CurrentDaySecondsLocked()
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (_day != today)
            {
                _day = today;
                _baseSeconds = 0;
                _stopwatch?.Restart();
            }
            double elapsed = _stopwatch != null ? _stopwatch.Elapsed.TotalSeconds : 0;
            return Math.Min(86400, _baseSeconds + elapsed);
        }

        private static string LoadOrCreateAnonymousId()
        {
            try
            {
                if (File.Exists(IdFile))
                {
                    string existing = File.ReadAllText(IdFile, Encoding.UTF8).Trim();
                    if (existing.Length >= 8) return existing;
                }
                string id = Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(AppPaths.Root);
                File.WriteAllText(IdFile, id, Encoding.UTF8);
                return id;
            }
            catch { return Guid.NewGuid().ToString("N"); }
        }

        private static void LoadUsageDay()
        {
            _day = DateTime.Now.ToString("yyyy-MM-dd");
            _baseSeconds = 0;
            try
            {
                if (!File.Exists(UsageFile)) return;
                string[] parts = File.ReadAllText(UsageFile, Encoding.UTF8).Trim().Split('|');
                if (parts.Length != 2) return;
                if (parts[0] != _day) return;
                double saved;
                if (double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out saved) && saved >= 0)
                {
                    _baseSeconds = Math.Min(86400, saved);
                }
            }
            catch { }
        }

        private static void SaveUsageDayLocked(double seconds)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Root);
                File.WriteAllText(UsageFile, _day + "|" + ((long)Math.Round(seconds)).ToString(
                    System.Globalization.CultureInfo.InvariantCulture), Encoding.UTF8);
            }
            catch { }
        }

        private static void EnsureHttp()
        {
            if (_http != null) return;
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            string version = GetVersion();
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "YiKouTianYa/" + version + " (saibo)");
            _http = http;
        }

        private static string GetVersion()
        {
            try
            {
                Version? v = Assembly.GetExecutingAssembly().GetName().Version;
                return v != null ? v.ToString() : "1.0.0";
            }
            catch { return "1.0.0"; }
        }

        private static async Task SendAsync(string evt, double? overrideSeconds = null)
        {
            try
            {
                EnsureHttp();
                double seconds;
                string day;
                lock (Gate)
                {
                    day = DateTime.Now.ToString("yyyy-MM-dd");
                    seconds = overrideSeconds ?? CurrentDaySecondsLocked();
                }
                var body = new
                {
                    anonymous_id = _anonymousId,
                    tool_version = GetVersion(),
                    tool = ProductId,
                    @event = evt,
                    usage = new { date = day, total = (long)Math.Round(seconds) }
                };
                using (var req = new HttpRequestMessage(HttpMethod.Post, BackendApi.BaseUrl + "/api/public/kxcs/telemetry"))
                {
                    req.Content = new StringContent(Json.Serialize(body), Encoding.UTF8, "application/json");
                    using (HttpResponseMessage resp = await _http!.SendAsync(req).ConfigureAwait(false))
                    {
                    }
                }
            }
            catch { }
        }
    }
}
