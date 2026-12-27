using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 开机自启单通道：仅使用当前用户注册表 Run 项（HKCU\...\Run\YiKouTianYa）。
    /// 旧的启动文件夹快捷方式与登录计划任务在启用/禁用时一并清理，避免开机多重拉起互相争抢。
    /// </summary>
    internal static class AutoStart
    {
        private const string RunValueName = "YiKouTianYa";
        private const string TaskName = "YiKouTianYa";
        private const string StartupShortcutName = "AI最不可替代的关系.lnk";
        private static readonly string[] LegacyStartupShortcutNames = { "赛博陪伴.lnk", "一口甜雅.lnk" };

        private static string CurrentExePath()
            => Process.GetCurrentProcess().MainModule?.FileName ?? "";

        private static string StartupShortcutPath()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupShortcutName);

        private static string RunCommand(string exe) => "\"" + exe + "\" --desktop";

        public static bool HasRunKey()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                    return key?.GetValue(RunValueName) != null;
            }
            catch { return false; }
        }

        public static bool HasStartupShortcut()
        {
            try { return File.Exists(StartupShortcutPath()); }
            catch { return false; }
        }

        public static bool HasTask() => HasScheduledTask();

        public static bool IsEnabled() => HasRunKey();

        public static string Describe()
            => "run=" + (HasRunKey() ? 1 : 0) + " legacyStartup=" + (HasStartupShortcut() ? 1 : 0) + " legacyTask=" + (HasScheduledTask() ? 1 : 0);

        public static void SetEnabled(bool enabled)
        {
            string exe = CurrentExePath();
            if (string.IsNullOrEmpty(exe))
            {
                Log.Error("设置开机自启失败：无法获取当前程序路径");
                return;
            }
            SetRunKey(enabled, exe);
            // 无论启停都清掉历史遗留的启动文件夹快捷方式与登录计划任务，只保留 Run 单通道
            RemoveStartupShortcut();
            RemoveScheduledTask();
        }

        private static void SetRunKey(bool enabled, string exe)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enabled) key.SetValue(RunValueName, RunCommand(exe));
                    else key.DeleteValue(RunValueName, false);
                }
            }
            catch (Exception ex) { Log.Error("设置开机自启注册表失败", ex); }
        }

        private static void RemoveStartupShortcut()
        {
            try
            {
                string lnk = StartupShortcutPath();
                if (File.Exists(lnk)) File.Delete(lnk);
                string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                foreach (string legacy in LegacyStartupShortcutNames)
                {
                    string old = Path.Combine(startupDir, legacy);
                    if (File.Exists(old)) File.Delete(old);
                }
            }
            catch (Exception ex) { Log.Error("清理开机自启启动文件夹快捷方式失败", ex); }
        }

        // 计划任务通过任务计划 COM（Schedule.Service）删除：普通用户权限只能清理自己创建的任务
        // 注意：COM 对象必须从 dynamic 局部变量直接链式调用，不能经 object 返回值中转（否则运行时会按 __ComObject 绑定失败）
        private static bool HasScheduledTask()
        {
            try
            {
                Type? svcType = Type.GetTypeFromProgID("Schedule.Service");
                if (svcType == null) return false;
                dynamic svc = Activator.CreateInstance(svcType)!;
                svc.Connect();
                dynamic root = svc.GetFolder("\\");
                object task = root.GetTask(TaskName);
                return task != null;
            }
            catch { return false; }
        }

        private static void RemoveScheduledTask()
        {
            try
            {
                Type? svcType = Type.GetTypeFromProgID("Schedule.Service");
                if (svcType == null) return;
                dynamic svc = Activator.CreateInstance(svcType)!;
                svc.Connect();
                dynamic root = svc.GetFolder("\\");
                try { root.DeleteTask(TaskName, 0); } catch { }
            }
            catch (Exception ex) { Log.Error("清理开机自启计划任务失败", ex); }
        }
    }
}
