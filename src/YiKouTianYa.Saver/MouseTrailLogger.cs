#nullable enable
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 鼠标轨迹记录：按钩子采样点写入本机 logs\mouse_trail_yyyy-MM-dd.csv（仅本机、不上传）。
    /// 单文件超过 8MB 自动分卷为 _2、_3…；自动清理 7 天前的轨迹文件；后台线程每 300ms 批量落盘。
    /// </summary>
    internal static class MouseTrailLogger
    {
        private const long MaxBytes = 8 * 1024 * 1024;
        private const int RetainDays = 7;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly ConcurrentQueue<string> Queue = new ConcurrentQueue<string>();
        private static readonly object Sync = new object();
        private static int _started;
        private static volatile bool _enabled;
        private static string _lastCleanupDay = "";

        public static bool IsEnabled => _enabled;

        public static void SetEnabled(bool enabled)
        {
            _enabled = enabled;
        }

        /// <summary>记录一个采样点：event 取值 move / down / up。</summary>
        public static void Record(string evt, int x, int y)
        {
            if (!_enabled) return;
            Queue.Enqueue(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                + "," + x.ToString(CultureInfo.InvariantCulture) + "," + y.ToString(CultureInfo.InvariantCulture) + "," + evt);
            EnsureStarted();
        }

        private static void EnsureStarted()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            var thread = new Thread(WriterLoop) { IsBackground = true, Name = "MouseTrailLogger" };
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
            while (Queue.TryDequeue(out string? line))
            {
                sb.Append(line).Append('\n');
            }
            if (sb.Length == 0) return;
            lock (Sync)
            {
                try { Directory.CreateDirectory(AppPaths.LogDir); } catch { }
                CleanupOldFiles();
                string path = ResolvePath();
                try
                {
                    if (!File.Exists(path)) File.AppendAllText(path, "time,x,y,event\n", Utf8NoBom);
                    File.AppendAllText(path, sb.ToString(), Utf8NoBom);
                }
                catch { /* 轨迹记录失败不影响运行 */ }
            }
        }

        /// <summary>进程退出前落盘剩余队列。</summary>
        public static void Shutdown()
        {
            _enabled = false;
            try { Flush(); } catch { }
        }

        private static string ResolvePath()
        {
            string day = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string path = Path.Combine(AppPaths.LogDir, "mouse_trail_" + day + ".csv");
            for (int part = 2; File.Exists(path) && new FileInfo(path).Length >= MaxBytes; part++)
                path = Path.Combine(AppPaths.LogDir, "mouse_trail_" + day + "_" + part + ".csv");
            return path;
        }

        private static void CleanupOldFiles()
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (_lastCleanupDay == today) return;
            _lastCleanupDay = today;
            try
            {
                DateTime cutoff = DateTime.Now.AddDays(-RetainDays);
                foreach (string file in Directory.EnumerateFiles(AppPaths.LogDir, "mouse_trail_*.csv"))
                {
                    try
                    {
                        if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}
