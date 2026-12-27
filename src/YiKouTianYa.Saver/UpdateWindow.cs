using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace YiKouTianYa.Saver
{
    /// <summary>发现新版本窗口：展示版本号/大小/更新说明；站内直链支持断点续传下载安装包，
    /// 下载完成后静默运行 Inno 安装包并重启主程序。</summary>
    internal sealed class UpdateWindow : Window
    {
        private readonly UpdateInfo _info;
        private readonly bool _directDownload;
        private readonly TextBlock _statusText = new TextBlock
        {
            Text = "",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105))
        };
        private readonly ProgressBar _progress = new ProgressBar { Height = 16, Minimum = 0, Maximum = 100, Value = 0 };
        private readonly Button _actionButton = new Button { Content = "立即更新", Height = 34, MinWidth = 112 };
        private readonly Button _closeButton = new Button { Content = "稍后再说", Height = 34, MinWidth = 96 };
        private CancellationTokenSource? _cts;
        private bool _busy;
        private bool _installing;

        public UpdateWindow(UpdateInfo info)
        {
            _info = info;
            _directDownload = !string.IsNullOrEmpty(info.Url)
                && info.Url.IndexOf("/api/downloads/", StringComparison.OrdinalIgnoreCase) >= 0;
            Title = "AI最不可替代的关系 · 发现新版本";
            Icon = AppIcon.WindowIcon;
            Width = 540;
            Height = 440;
            MinWidth = 480;
            MinHeight = 380;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(246, 248, 252));
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            BuildUi();
            Closing += (s, e) =>
            {
                if (_busy && !_installing)
                {
                    try { _cts?.Cancel(); } catch { }
                }
            };
        }

        private static Brush Muted => new SolidColorBrush(Color.FromRgb(100, 116, 139));

        private void BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };

            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new Image
            {
                Source = AppIcon.HeaderLogo,
                Width = 48,
                Height = 48,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            headerText.Children.Add(new TextBlock
            {
                Text = "发现新版本",
                FontSize = 21,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(23, 32, 51))
            });
            headerText.Children.Add(new TextBlock
            {
                Text = "当前版本 v" + VersionComparer.DisplayVersion() + "  →  最新版本 v" + _info.Version,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                Margin = new Thickness(0, 6, 0, 0)
            });
            header.Children.Add(headerText);
            root.Children.Add(header);

            string sizeLine = _info.Size > 0 ? "安装包大小：" + FormatSize(_info.Size) : "安装包大小以实际下载为准";
            if (_directDownload) sizeLine += "；下载完成后自动静默安装并重启，保留开机自启设置。";
            else sizeLine += "；点击下方按钮打开下载页面。";
            root.Children.Add(new TextBlock
            {
                Text = sizeLine,
                FontSize = 12,
                Foreground = Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 10)
            });

            root.Children.Add(new TextBlock
            {
                Text = "更新说明",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 160,
                Padding = new Thickness(10),
                FontSize = 12,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                Text = string.IsNullOrEmpty(_info.Notes) ? "暂无更新说明" : _info.Notes
            });

            _progress.Margin = new Thickness(0, 14, 0, 6);
            root.Children.Add(_progress);
            _statusText.Text = _directDownload ? "点击「立即更新」开始下载。" : "点击「打开下载页面」前往官网下载安装包。";
            _statusText.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(_statusText);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _actionButton.Content = _directDownload ? "立即更新" : "打开下载页面";
            _actionButton.Padding = new Thickness(14, 0, 14, 0);
            _actionButton.Click += async (s, e) => await OnActionClickedAsync();
            buttons.Children.Add(_actionButton);
            _closeButton.Margin = new Thickness(10, 0, 0, 0);
            _closeButton.Padding = new Thickness(14, 0, 14, 0);
            _closeButton.Click += (s, e) => Close();
            buttons.Children.Add(_closeButton);
            root.Children.Add(buttons);

            Content = root;
        }

        private async Task OnActionClickedAsync()
        {
            if (_busy)
            {
                try { _cts?.Cancel(); } catch { }
                return;
            }
            if (!_directDownload)
            {
                try { Process.Start(new ProcessStartInfo(BackendApi.BaseUrl + "/downloads") { UseShellExecute = true }); } catch { }
                Close();
                return;
            }
            await StartDownloadAsync();
        }

        private async Task StartDownloadAsync()
        {
            string dir = Path.Combine(AppPaths.Root, "updates");
            string setupPath = Path.Combine(dir, "AI最不可替代的关系_安装包_v" + _info.Version + ".exe");
            var cts = new CancellationTokenSource();
            _cts = cts;
            _busy = true;
            _actionButton.Content = "取消下载";
            _closeButton.IsEnabled = false;
            _progress.Value = 0;
            _statusText.Text = "正在下载安装包…";
            Log.Info("开始下载更新 v" + _info.Version + " size=" + _info.Size + " url=" + _info.Url);
            var progress = new Progress<long>(bytes =>
            {
                double percent = _info.Size > 0 ? Math.Min(100, bytes * 100.0 / _info.Size) : 0;
                _progress.Value = percent;
                _statusText.Text = "正在下载安装包：" + FormatSize(bytes)
                    + (_info.Size > 0 ? " / " + FormatSize(_info.Size) + "（" + percent.ToString("0.0", CultureInfo.InvariantCulture) + "%）" : "");
            });
            try
            {
                await BackendApi.DownloadUpdateAsync(_info.Url, setupPath, _info.Size, progress, cts.Token);
                Log.Info("更新包下载完成：" + setupPath);
                _installing = true;
                _statusText.Text = "下载完成，正在启动安装并重启…";
                UpdateService.LaunchSilentInstall(setupPath);
                Application.Current?.Shutdown();
            }
            catch (OperationCanceledException)
            {
                _busy = false;
                _actionButton.Content = "立即更新";
                _closeButton.IsEnabled = true;
                _statusText.Text = "已取消下载，可再次点击「立即更新」继续（支持断点续传）。";
                Log.Info("更新包下载已取消");
            }
            catch (Exception ex)
            {
                _busy = false;
                _actionButton.Content = "重试";
                _closeButton.IsEnabled = true;
                _statusText.Text = "更新失败：" + ex.Message;
                Log.Error("下载/安装更新失败", ex);
            }
            finally
            {
                if (ReferenceEquals(_cts, cts)) _cts = null;
                cts.Dispose();
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= 1024L * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return bytes + " B";
        }
    }
}
