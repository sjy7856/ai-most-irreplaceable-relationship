using System;
using System.Windows.Media.Imaging;

namespace YiKouTianYa.Saver
{
    /// <summary>应用图标与界面 logo：资源内嵌在程序集中，窗口与设置页共用。</summary>
    internal static class AppIcon
    {
        private static BitmapImage? _windowIcon;
        private static BitmapImage? _headerLogo;

        /// <summary>窗口标题栏/任务栏图标（白底方形应用图标）。</summary>
        public static BitmapImage? WindowIcon => _windowIcon ??= Load("pack://application:,,,/Assets/app.png");

        /// <summary>浅色界面使用的透明背景 logo（用于设置页/关于页标题）。</summary>
        public static BitmapImage? HeaderLogo => _headerLogo ??= Load("pack://application:,,,/Assets/logo.png");

        private static BitmapImage? Load(string uri)
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(uri, UriKind.Absolute);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
        }
    }
}
