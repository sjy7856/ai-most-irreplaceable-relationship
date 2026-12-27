using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    internal static class AppPaths
    {
        /// <summary>面向用户的品牌文件夹名：%LOCALAPPDATA% 下的数据/素材目录与安装器目录统一使用该名称。</summary>
        public const string BrandFolderName = "AI Most Irreplaceable Relationship";

        public static string Root => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), BrandFolderName);

        public static string ConfigFile => Path.Combine(Root, "config.json");
        public static string LogDir => Path.Combine(Root, "logs");
        public static string LogFile => Path.Combine(LogDir, "saver.log");
        public static string DefaultMediaDir => Path.Combine(Root, "videos");

        public static void EnsureDirectories()
        {
            try
            {
                Directory.CreateDirectory(Root);
                Directory.CreateDirectory(DefaultMediaDir);
            }
            catch (Exception ex) { Log.Error("创建目录失败", ex); }
        }
    }

    /// <summary>配置范围与默认值的单一来源：AppConfig.Normalize 与 SettingsWindow 共用，新增参数只改这里。</summary>
    internal static class ConfigLimits
    {
        public const int ImageSecondsMin = 1;
        public const int ImageSecondsMax = 300;
        public const int ImageSecondsDefault = 1;
        public const int MouseSampleMin = 10;
        public const int MouseSampleMax = 500;
        public const int MouseSampleDefault = 10;
        public const int GazeIdleTimeoutMin = 500;
        public const int GazeIdleTimeoutMax = 60000;
        public const int GazeIdleTimeoutDefault = 1500;
        public const int GazeDebounceMin = 10;
        public const int GazeDebounceMax = 2000;
        public const int GazeDebounceDefault = 10;
        public const int GazeFadeMin = 30;
        public const int GazeFadeMax = 3000;
        public const int GazeFadeMinDefault = 30;
        public const int GazeFadeMaxDefault = 30;
        public const int IdleFadeMin = 50;
        public const int IdleFadeMax = 5000;
        public const int IdleFadeMinDefault = 50;
        public const int IdleFadeMaxDefault = 1000;
        public const int FlashOpacityMin = 0;
        public const int FlashOpacityMax = 100;
        public const int FlashOpacityDefault = 88;
        public const int FlashExpandMin = 50;
        public const int FlashExpandMax = 2000;
        public const int FlashExpandDefault = 220;
        public const int FlashFadeMin = 50;
        public const int FlashFadeMax = 3000;
        public const int FlashFadeDefault = 260;
        public const int FlashBubbleCountMin = 1;
        public const int FlashBubbleCountMax = 30;
        /// <summary>同屏最多同时存在的气泡数量（持续发射时防止无限堆积）。</summary>
        public const int FlashBubbleCountDefault = 24;
        public const int FlashEmitRateMin = 1;
        public const int FlashEmitRateMax = 60;
        public const int FlashEmitRateDefault = 8;
        public const int FlashEmitRandomMin = 0;
        public const int FlashEmitRandomMax = 100;
        public const int FlashEmitRandomDefault = 50;
        public const int FlashEmitCountMin = 1;
        public const int FlashEmitCountMax = 20;
        public const int FlashEmitCountDefault = 1;
        public const int FlashSpreadRadiusMin = 20;
        public const int FlashSpreadRadiusMax = 800;
        public const int FlashSpreadRadiusDefault = 220;
        public const int FlashBubbleInitialSizeMin = 2;
        public const int FlashBubbleInitialSizeMax = 200;
        public const int FlashBubbleInitialSizeDefault = 28;
        public const int FlashBubbleInitialRandomMin = 0;
        public const int FlashBubbleInitialRandomMax = 100;
        public const int FlashBubbleInitialRandomDefault = 0;
        public const int FlashBubbleFinalSizeMin = 4;
        public const int FlashBubbleFinalSizeMax = 400;
        public const int FlashBubbleFinalSizeDefault = 8;
        public const int FlashBlurMin = 0;
        public const int FlashBlurMax = 60;
        public const int FlashBlurDefault = 28;
        public const int FlashMouseAvoidRadiusMin = 0;
        public const int FlashMouseAvoidRadiusMax = 500;
        public const int FlashMouseAvoidRadiusDefault = 150;
        /// <summary>休息动作「击掌」触发间隔（分钟）：默认 30 分钟一次，范围 1–720 分钟。</summary>
        public const int RestIntervalMinutesMin = 1;
        public const int RestIntervalMinutesMax = 720;
        public const int RestIntervalMinutesDefault = 30;
        /// <summary>听歌时用户听到的音量百分比（0~100，默认 40）：戴双耳时仅输出该音量的 20% 漏音，递出右耳后右声道按该音量正常播放。</summary>
        public const int MusicUserVolumeMin = 0;
        public const int MusicUserVolumeMax = 100;
        public const int MusicUserVolumeDefault = 40;
        public const string BackdropColorDefault = "#1B212E";
        public const string WatermarkTextDefault = "一口甜雅";
        public const int WatermarkTextMaxLength = 40;
        /// <summary>水印中心点在屏幕中的默认位置百分比（沿用原底部偏左：屏宽 3/8、屏高 7/9）。</summary>
        public const double WatermarkXDefault = 37.5;
        public const double WatermarkYDefault = 77.78;

        /// <summary>把颜色输入规范为 #RRGGBB（支持 RRGGBB / #RGB 简写），非法时回退默认深蓝黑。</summary>
        public static string NormalizeHexColor(string? raw)
        {
            string s = (raw ?? "").Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length == 3) s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            if (s.Length != 6) return BackdropColorDefault;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return BackdropColorDefault;
            }
            return "#" + s.ToUpperInvariant();
        }
    }

    public sealed class SaverConfig
    {
        public string MediaDir { get; set; } = "";
        public string Order { get; set; } = "shuffle";
        public int ImageSeconds { get; set; } = ConfigLimits.ImageSecondsDefault;
        public bool InteractEnabled { get; set; } = true;
        public int MouseSampleMs { get; set; } = ConfigLimits.MouseSampleDefault;
        public bool MouseTrailEnabled { get; set; } = true;
        /// <summary>匿名使用统计上报开关（默认开启；客户端仅上报匿名 ID、版本与当日使用秒数；服务端按请求 IP 记录 IP 并解析省/市级归属地用于统计）。</summary>
        public bool UsageReportEnabled { get; set; } = true;
        public int GazeIdleTimeoutMs { get; set; } = ConfigLimits.GazeIdleTimeoutDefault;
        public int GazeDebounceMs { get; set; } = ConfigLimits.GazeDebounceDefault;
        public int GazeFadeMinMs { get; set; } = ConfigLimits.GazeFadeMinDefault;
        public int GazeFadeMaxMs { get; set; } = ConfigLimits.GazeFadeMaxDefault;
        public int IdleFadeMinMs { get; set; } = ConfigLimits.IdleFadeMinDefault;
        public int IdleFadeMaxMs { get; set; } = ConfigLimits.IdleFadeMaxDefault;
        public bool ShowGazeGrid { get; set; } = false;
        public bool BreathSoundEnabled { get; set; } = true;
        public bool WatermarkEnabled { get; set; } = true;
        public string WatermarkText { get; set; } = ConfigLimits.WatermarkTextDefault;
        /// <summary>桌面水印签名中心点在屏幕中的位置百分比（0~100，X 向右、Y 向下）。</summary>
        public double WatermarkXPercent { get; set; } = ConfigLimits.WatermarkXDefault;
        public double WatermarkYPercent { get; set; } = ConfigLimits.WatermarkYDefault;
        public string Plan { get; set; } = PlanCatalog.Lab;
        /// <summary>是否绘制影棚渐变背景；默认关闭，改为按系统壁纸填充方式显示当前桌面壁纸（视觉透出系统壁纸）。</summary>
        public bool BackgroundEnabled { get; set; } = false;
        public string BackdropColor { get; set; } = ConfigLimits.BackdropColorDefault;
        public bool FlashEnabled { get; set; } = true;
        public bool FlashOnGaze { get; set; } = true;
        public int FlashOpacityPercent { get; set; } = ConfigLimits.FlashOpacityDefault;
        public int FlashExpandMs { get; set; } = ConfigLimits.FlashExpandDefault;
        public int FlashFadeMs { get; set; } = ConfigLimits.FlashFadeDefault;
        /// <summary>切换扩散白色气泡数量（1~30）。</summary>
        public int FlashBubbleCount { get; set; } = ConfigLimits.FlashBubbleCountDefault;
        /// <summary>持续气泡发射速度（个/秒）。</summary>
        public int FlashEmitRate { get; set; } = ConfigLimits.FlashEmitRateDefault;
        /// <summary>气泡出生时间随机值（百分比，0 为固定间隔，越大间隔抖动越明显）。</summary>
        public int FlashEmitRandom { get; set; } = ConfigLimits.FlashEmitRandomDefault;
        /// <summary>每次发射波次的气泡数量（每个气泡在该波间隔内随机时刻出生）。</summary>
        public int FlashEmitCount { get; set; } = ConfigLimits.FlashEmitCountDefault;
        /// <summary>气泡向外扩散半径（像素）。</summary>
        public int FlashSpreadRadius { get; set; } = ConfigLimits.FlashSpreadRadiusDefault;
        /// <summary>气泡初始直径（像素）。</summary>
        public int FlashBubbleInitialSize { get; set; } = ConfigLimits.FlashBubbleInitialSizeDefault;
        /// <summary>气泡出生大小随机值（百分比，围绕初始直径上下浮动；0 为固定大小）。</summary>
        public int FlashBubbleInitialRandom { get; set; } = ConfigLimits.FlashBubbleInitialRandomDefault;
        /// <summary>气泡结束直径（像素）。</summary>
        public int FlashBubbleFinalSize { get; set; } = ConfigLimits.FlashBubbleFinalSizeDefault;
        public int FlashBlur { get; set; } = ConfigLimits.FlashBlurDefault;
        /// <summary>气泡对鼠标的避让距离（像素，0 为关闭避让）。</summary>
        public int FlashMouseAvoidRadius { get; set; } = ConfigLimits.FlashMouseAvoidRadiusDefault;
        /// <summary>休息动作开关：定时播放「击掌」动作后再接托腮动作，默认开启。</summary>
        public bool RestEnabled { get; set; } = true;
        /// <summary>休息动作触发间隔（分钟），默认 30 分钟一次。</summary>
        public int RestIntervalMinutes { get; set; } = ConfigLimits.RestIntervalMinutesDefault;
        /// <summary>听歌时用户听到的音量百分比（0~100，默认 40）；戴双耳时用户仅听到该音量的 20% 漏音，共享听歌时右耳按该音量正常播放。</summary>
        public int MusicUserVolumePercent { get; set; } = ConfigLimits.MusicUserVolumeDefault;

        public string ResolveMediaDir()
        {
            string dir = string.IsNullOrWhiteSpace(MediaDir) ? AppPaths.DefaultMediaDir : MediaDir.Trim();
            try { return Path.GetFullPath(dir); }
            catch { return AppPaths.DefaultMediaDir; }
        }

        public void Normalize()
        {
            MediaDir = string.IsNullOrWhiteSpace(MediaDir) ? AppPaths.DefaultMediaDir : MediaDir.Trim();
            Order = string.Equals(Order, "sequential", StringComparison.OrdinalIgnoreCase) ? "sequential" : "shuffle";
            if (ImageSeconds < ConfigLimits.ImageSecondsMin) ImageSeconds = ConfigLimits.ImageSecondsMin;
            if (ImageSeconds > ConfigLimits.ImageSecondsMax) ImageSeconds = ConfigLimits.ImageSecondsMax;
            if (MouseSampleMs < ConfigLimits.MouseSampleMin) MouseSampleMs = ConfigLimits.MouseSampleMin;
            if (MouseSampleMs > ConfigLimits.MouseSampleMax) MouseSampleMs = ConfigLimits.MouseSampleMax;
            if (GazeIdleTimeoutMs < ConfigLimits.GazeIdleTimeoutMin) GazeIdleTimeoutMs = ConfigLimits.GazeIdleTimeoutMin;
            if (GazeIdleTimeoutMs > ConfigLimits.GazeIdleTimeoutMax) GazeIdleTimeoutMs = ConfigLimits.GazeIdleTimeoutMax;
            if (GazeDebounceMs < ConfigLimits.GazeDebounceMin) GazeDebounceMs = ConfigLimits.GazeDebounceMin;
            if (GazeDebounceMs > ConfigLimits.GazeDebounceMax) GazeDebounceMs = ConfigLimits.GazeDebounceMax;
            if (GazeFadeMinMs < ConfigLimits.GazeFadeMin) GazeFadeMinMs = ConfigLimits.GazeFadeMin;
            if (GazeFadeMinMs > ConfigLimits.GazeFadeMax) GazeFadeMinMs = ConfigLimits.GazeFadeMax;
            if (GazeFadeMaxMs < GazeFadeMinMs) GazeFadeMaxMs = GazeFadeMinMs;
            if (GazeFadeMaxMs > ConfigLimits.GazeFadeMax) GazeFadeMaxMs = ConfigLimits.GazeFadeMax;
            if (IdleFadeMinMs < ConfigLimits.IdleFadeMin) IdleFadeMinMs = ConfigLimits.IdleFadeMin;
            if (IdleFadeMinMs > ConfigLimits.IdleFadeMax) IdleFadeMinMs = ConfigLimits.IdleFadeMax;
            if (IdleFadeMaxMs < IdleFadeMinMs) IdleFadeMaxMs = IdleFadeMinMs;
            if (IdleFadeMaxMs > ConfigLimits.IdleFadeMax) IdleFadeMaxMs = ConfigLimits.IdleFadeMax;
            if (FlashOpacityPercent < ConfigLimits.FlashOpacityMin) FlashOpacityPercent = ConfigLimits.FlashOpacityMin;
            if (FlashOpacityPercent > ConfigLimits.FlashOpacityMax) FlashOpacityPercent = ConfigLimits.FlashOpacityMax;
            if (FlashExpandMs < ConfigLimits.FlashExpandMin) FlashExpandMs = ConfigLimits.FlashExpandMin;
            if (FlashExpandMs > ConfigLimits.FlashExpandMax) FlashExpandMs = ConfigLimits.FlashExpandMax;
            if (FlashFadeMs < ConfigLimits.FlashFadeMin) FlashFadeMs = ConfigLimits.FlashFadeMin;
            if (FlashFadeMs > ConfigLimits.FlashFadeMax) FlashFadeMs = ConfigLimits.FlashFadeMax;
            if (FlashBubbleCount < ConfigLimits.FlashBubbleCountMin) FlashBubbleCount = ConfigLimits.FlashBubbleCountMin;
            if (FlashBubbleCount > ConfigLimits.FlashBubbleCountMax) FlashBubbleCount = ConfigLimits.FlashBubbleCountMax;
            if (FlashEmitRate < ConfigLimits.FlashEmitRateMin) FlashEmitRate = ConfigLimits.FlashEmitRateMin;
            if (FlashEmitRate > ConfigLimits.FlashEmitRateMax) FlashEmitRate = ConfigLimits.FlashEmitRateMax;
            if (FlashEmitRandom < ConfigLimits.FlashEmitRandomMin) FlashEmitRandom = ConfigLimits.FlashEmitRandomMin;
            if (FlashEmitRandom > ConfigLimits.FlashEmitRandomMax) FlashEmitRandom = ConfigLimits.FlashEmitRandomMax;
            if (FlashEmitCount < ConfigLimits.FlashEmitCountMin) FlashEmitCount = ConfigLimits.FlashEmitCountMin;
            if (FlashEmitCount > ConfigLimits.FlashEmitCountMax) FlashEmitCount = ConfigLimits.FlashEmitCountMax;
            if (FlashSpreadRadius < ConfigLimits.FlashSpreadRadiusMin) FlashSpreadRadius = ConfigLimits.FlashSpreadRadiusMin;
            if (FlashSpreadRadius > ConfigLimits.FlashSpreadRadiusMax) FlashSpreadRadius = ConfigLimits.FlashSpreadRadiusMax;
            if (FlashBubbleInitialSize < ConfigLimits.FlashBubbleInitialSizeMin) FlashBubbleInitialSize = ConfigLimits.FlashBubbleInitialSizeMin;
            if (FlashBubbleInitialSize > ConfigLimits.FlashBubbleInitialSizeMax) FlashBubbleInitialSize = ConfigLimits.FlashBubbleInitialSizeMax;
            if (FlashBubbleInitialRandom < ConfigLimits.FlashBubbleInitialRandomMin) FlashBubbleInitialRandom = ConfigLimits.FlashBubbleInitialRandomMin;
            if (FlashBubbleInitialRandom > ConfigLimits.FlashBubbleInitialRandomMax) FlashBubbleInitialRandom = ConfigLimits.FlashBubbleInitialRandomMax;
            if (FlashBubbleFinalSize < ConfigLimits.FlashBubbleFinalSizeMin) FlashBubbleFinalSize = ConfigLimits.FlashBubbleFinalSizeMin;
            if (FlashBubbleFinalSize > ConfigLimits.FlashBubbleFinalSizeMax) FlashBubbleFinalSize = ConfigLimits.FlashBubbleFinalSizeMax;
            if (FlashBlur < ConfigLimits.FlashBlurMin) FlashBlur = ConfigLimits.FlashBlurMin;
            if (FlashBlur > ConfigLimits.FlashBlurMax) FlashBlur = ConfigLimits.FlashBlurMax;
            if (FlashMouseAvoidRadius < ConfigLimits.FlashMouseAvoidRadiusMin) FlashMouseAvoidRadius = ConfigLimits.FlashMouseAvoidRadiusMin;
            if (FlashMouseAvoidRadius > ConfigLimits.FlashMouseAvoidRadiusMax) FlashMouseAvoidRadius = ConfigLimits.FlashMouseAvoidRadiusMax;
            if (RestIntervalMinutes < ConfigLimits.RestIntervalMinutesMin) RestIntervalMinutes = ConfigLimits.RestIntervalMinutesMin;
            if (RestIntervalMinutes > ConfigLimits.RestIntervalMinutesMax) RestIntervalMinutes = ConfigLimits.RestIntervalMinutesMax;
            if (MusicUserVolumePercent < ConfigLimits.MusicUserVolumeMin) MusicUserVolumePercent = ConfigLimits.MusicUserVolumeMin;
            if (MusicUserVolumePercent > ConfigLimits.MusicUserVolumeMax) MusicUserVolumePercent = ConfigLimits.MusicUserVolumeMax;
            BackdropColor = ConfigLimits.NormalizeHexColor(BackdropColor);
            WatermarkText = (WatermarkText ?? ConfigLimits.WatermarkTextDefault).Trim();
            if (WatermarkText.Length > ConfigLimits.WatermarkTextMaxLength)
                WatermarkText = WatermarkText.Substring(0, ConfigLimits.WatermarkTextMaxLength);
            if (double.IsNaN(WatermarkXPercent) || double.IsInfinity(WatermarkXPercent)) WatermarkXPercent = ConfigLimits.WatermarkXDefault;
            if (double.IsNaN(WatermarkYPercent) || double.IsInfinity(WatermarkYPercent)) WatermarkYPercent = ConfigLimits.WatermarkYDefault;
            if (WatermarkXPercent < 0) WatermarkXPercent = 0;
            else if (WatermarkXPercent > 100) WatermarkXPercent = 100;
            if (WatermarkYPercent < 0) WatermarkYPercent = 0;
            else if (WatermarkYPercent > 100) WatermarkYPercent = 100;
            Plan = PlanCatalog.Normalize(Plan);
        }
    }

    internal static class ConfigStore
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static SaverConfig Defaults()
        {
            var cfg = new SaverConfig();
            cfg.Normalize();
            return cfg;
        }

        public static SaverConfig Load()
        {
            try
            {
                if (!File.Exists(AppPaths.ConfigFile)) return Defaults();
                string text = File.ReadAllText(AppPaths.ConfigFile, Encoding.UTF8);
                var cfg = Json.Deserialize<SaverConfig>(text);
                if (cfg == null) return Defaults();
                cfg.Normalize();
                return cfg;
            }
            catch (Exception ex)
            {
                Log.Error("读取配置失败，使用默认配置", ex);
                return Defaults();
            }
        }

        public static void Save(SaverConfig cfg)
        {
            try
            {
                cfg.Normalize();
                Directory.CreateDirectory(AppPaths.Root);
                File.WriteAllText(AppPaths.ConfigFile, Json.Serialize(cfg), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Error("保存配置失败", ex); }
        }
    }

    /// <summary>运行日志：UI 线程只入队，后台线程每 300ms 批量落盘，避免气泡/鼠标高频日志同步写文件阻塞界面。</summary>
    internal static class Log
    {
        private static readonly ConcurrentQueue<string> Queue = new ConcurrentQueue<string>();
        private static readonly object Sync = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const long MaxBytes = 512 * 1024;
        private static int _started;

        public static void Info(string message) => Write("INFO", message);

        public static void Error(string message, Exception? ex = null)
            => Write("ERROR", ex == null ? message : message + " | " + ex);

        private static void Write(string level, string message)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + message + Environment.NewLine;
                Queue.Enqueue(line);
                EnsureStarted();
            }
            catch { /* 日志失败不影响运行 */ }
        }

        private static void EnsureStarted()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            var thread = new Thread(WriterLoop) { IsBackground = true, Name = "AsyncLog" };
            thread.Start();
        }

        private static void WriterLoop()
        {
            while (true)
            {
                try { Thread.Sleep(300); Flush(); }
                catch { }
            }
        }

        public static void Flush()
        {
            if (Queue.IsEmpty) return;
            var sb = new StringBuilder();
            while (Queue.TryDequeue(out string? line)) sb.Append(line);
            if (sb.Length == 0) return;
            lock (Sync)
            {
                try
                {
                    Directory.CreateDirectory(AppPaths.LogDir);
                    var fi = new FileInfo(AppPaths.LogFile);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = AppPaths.LogFile + ".old";
                        try
                        {
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(AppPaths.LogFile, old);
                        }
                        catch { }
                    }
                    File.AppendAllText(AppPaths.LogFile, sb.ToString(), Utf8NoBom);
                }
                catch { /* 日志失败不影响运行 */ }
            }
        }

        /// <summary>进程退出前同步落盘队列中剩余日志。</summary>
        public static void Shutdown()
        {
            try { Flush(); } catch { }
        }
    }
}
