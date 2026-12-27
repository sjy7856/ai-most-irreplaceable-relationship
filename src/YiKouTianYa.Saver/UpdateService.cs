using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    /// <summary>版本号比较：按「.」分段数字比较（1.0.100 > 1.0.7），忽略前缀 v 与非数字后缀。</summary>
    internal static class VersionComparer
    {
        public static string CurrentVersion()
        {
            try { return typeof(VersionComparer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"; }
            catch { return "0.0.0"; }
        }

        /// <summary>界面显示版本号：优先读取程序集信息版本（如 1.1.6-open），缺失时回退数字版本。</summary>
        public static string DisplayVersion()
        {
            try
            {
                var attr = typeof(VersionComparer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (attr != null && !string.IsNullOrWhiteSpace(attr.InformationalVersion))
                    return attr.InformationalVersion.Trim();
            }
            catch { }
            return CurrentVersion();
        }

        public static bool IsNewer(string current, string latest)
        {
            int[] a = Parse(current);
            int[] b = Parse(latest);
            int n = Math.Max(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                int x = i < a.Length ? a[i] : 0;
                int y = i < b.Length ? b[i] : 0;
                if (y != x) return y > x;
            }
            return false;
        }

        private static int[] Parse(string raw)
        {
            string s = (raw ?? "").Trim().TrimStart('v', 'V');
            var parts = new List<int>();
            foreach (string seg in s.Split('.'))
            {
                string digits = "";
                foreach (char c in seg)
                {
                    if (c >= '0' && c <= '9') digits += c;
                    else break;
                }
                parts.Add(digits.Length > 0 && int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0);
            }
            return parts.ToArray();
        }
    }

    internal sealed class UpdateCheckResult
    {
        public bool HasUpdate { get; set; }
        public string CurrentVersion { get; set; } = "";
        public UpdateInfo? Info { get; set; }
    }

    /// <summary>版本检查与静默更新安装：检查走网站软件下载接口，更新包下载后运行 Inno 安装包并重启主程序。</summary>
    internal static class UpdateService
    {
        private static readonly object PromptLock = new object();
        private static string StateFile => Path.Combine(AppPaths.Root, "update-state.txt");

        public static string CurrentVersion => VersionComparer.CurrentVersion();

        public static async Task<UpdateCheckResult> CheckAsync()
        {
            var res = new UpdateCheckResult { CurrentVersion = CurrentVersion };
            var info = await BackendApi.CheckUpdateAsync().ConfigureAwait(false);
            if (info == null || string.IsNullOrEmpty(info.Version))
                throw new BackendException("更新服务暂不可用");
            res.Info = info;
            res.HasUpdate = VersionComparer.IsNewer(res.CurrentVersion, info.Version);
            return res;
        }

        /// <summary>启动后延迟静默检查：发现新版本且当天未提醒过时在 UI 线程回调（每天最多提醒一次）。</summary>
        public static void StartSilentCheck(Dispatcher dispatcher, Action<UpdateInfo> onUpdate)
        {
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(10000).ConfigureAwait(false);
                    var result = await CheckAsync().ConfigureAwait(false);
                    if (!result.HasUpdate || result.Info == null) return;
                    if (!MarkPromptedToday()) return;
                    Log.Info("静默检查发现新版本 " + result.Info.Version + "（当前 " + result.CurrentVersion + "）");
                    _ = dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { onUpdate(result.Info!); }
                        catch (Exception ex) { Log.Error("显示更新窗口失败", ex); }
                    }));
                }
                catch (Exception ex)
                {
                    Log.Info("静默检查更新跳过：" + ex.Message);
                }
            });
        }

        private static bool MarkPromptedToday()
        {
            try
            {
                string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                lock (PromptLock)
                {
                    if (File.Exists(StateFile) && File.ReadAllText(StateFile).Trim() == today) return false;
                    Directory.CreateDirectory(AppPaths.Root);
                    File.WriteAllText(StateFile, today);
                    return true;
                }
            }
            catch { return true; }
        }

        /// <summary>静默运行下载好的安装包并在安装完成后重启主程序；调用方随后退出当前进程。
        /// 用环境变量把路径传给 cmd，避免中文路径编码问题；已勾选开机自启时显式带 /TASKS=autostart，防止静默安装默认不勾选任务而触发清理自启项。</summary>
        public static void LaunchSilentInstall(string setupPath)
        {
            // 安装目录可能因历史版本不同而不同：优先用当前程序所在目录；安装包会将新版 exe 写回同一目录
            string currentDir = "";
            try { currentDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule?.FileName ?? "") ?? ""; } catch { }
            if (string.IsNullOrEmpty(currentDir))
                currentDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppPaths.BrandFolderName, "Desktop");
            string exe = Path.Combine(currentDir, "AI最不可替代的关系.exe");
            string tasksArg = AutoStart.IsEnabled() ? " /TASKS=autostart" : "";
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/d /c start \"\" /wait \"%YK_SETUP%\" /SILENT /CLOSEAPPLICATIONS /NORESTART" + tasksArg + " && start \"\" \"%YK_EXE%\" --desktop",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            psi.EnvironmentVariables["YK_SETUP"] = setupPath;
            psi.EnvironmentVariables["YK_EXE"] = exe;
            Log.Info("启动静默安装：" + setupPath + " tasks=" + (tasksArg.Length > 0 ? "autostart" : "(默认)"));
            Process.Start(psi);
        }
    }
}
