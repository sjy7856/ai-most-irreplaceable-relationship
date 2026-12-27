using System;
using System.Threading;
using System.Windows;

namespace YiKouTianYa.Saver
{
    internal enum RunMode
    {
        Desktop,
        Settings
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                AppPaths.EnsureDirectories();
                string joined = string.Join(" ", args);
                if (joined.IndexOf("--autostart-install", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AutoStart.SetEnabled(true);
                    Log.Info("开机自启登记完成 " + AutoStart.Describe());
                    return 0;
                }
                if (joined.IndexOf("--autostart-remove", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AutoStart.SetEnabled(false);
                    Log.Info("开机自启已移除 " + AutoStart.Describe());
                    return 0;
                }
                RunMode mode = ParseMode(args);
                Log.Info("启动 args=[" + string.Join(" ", args) + "] mode=" + mode);
                if (mode == RunMode.Desktop) Log.Info("开机自启状态 " + AutoStart.Describe());
                if (mode == RunMode.Settings) return RunSettings();
                return RunDesktop();
            }
            catch (Exception ex)
            {
                Log.Error("程序异常退出", ex);
                return 1;
            }
            finally
            {
                try { Log.Shutdown(); } catch { }
            }
        }

        private static RunMode ParseMode(string[] args)
        {
            foreach (string raw in args)
            {
                string low = (raw ?? "").Trim().ToLowerInvariant();
                if (low == "/c" || low == "-c" || low == "--settings" || low == "settings")
                    return RunMode.Settings;
            }
            return RunMode.Desktop;
        }

        private static int RunSettings()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log.Error("设置窗口未处理异常", e.Exception);
                e.Handled = true;
            };
            var window = new SettingsWindow();
            return app.Run(window);
        }

        private static int RunDesktop()
        {
            Mutex? mutex = null;
            bool createdNew = true;
            try
            {
                mutex = new Mutex(true, "Local\\YiKouTianYa.Desktop", out createdNew);
                if (!createdNew)
                {
                    Log.Info("已有动态桌面实例在运行，退出");
                    mutex.Dispose();
                    return 0;
                }
            }
            catch (Exception ex)
            {
                Log.Error("创建单实例互斥体失败", ex);
            }

            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                DesktopSession? session = null;
                app.DispatcherUnhandledException += (s, e) =>
                {
                    Log.Error("动态桌面未处理异常", e.Exception);
                    e.Handled = true;
                };
                session = new DesktopSession(app.Dispatcher, () => app.Shutdown());
                app.Exit += (s, e) =>
                {
                    try { session?.Dispose(); } catch { }
                };
                session.Start();
                int code = app.Run();
                session.Dispose();
                return code;
            }
            finally
            {
                if (mutex != null)
                {
                    if (createdNew)
                    {
                        try { mutex.ReleaseMutex(); } catch { }
                    }
                    mutex.Dispose();
                }
            }
        }
    }
}
