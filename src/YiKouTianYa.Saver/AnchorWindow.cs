using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    /// <summary>面部锚点标定：在待机图上点击面部位置，写入当前角色 manifest.json，用于注视网格定位。</summary>
    internal sealed class AnchorWindow : Window
    {
        private readonly string _characterDir;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly Image _image = new Image { Stretch = Stretch.Uniform };
        private readonly Canvas _canvas = new Canvas();
        private readonly Ellipse _marker = new Ellipse { Width = 16, Height = 16, Stroke = Brushes.Red, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(80, 255, 0, 0)), Visibility = Visibility.Collapsed };
        private readonly TextBlock _label = new TextBlock();
        private double _anchorX = GazeMap.AnchorX;
        private double _anchorY = GazeMap.AnchorY;
        private double _srcW = 16, _srcH = 9;
        private string _title = "";

        public AnchorWindow(string characterDir)
        {
            _characterDir = characterDir;
            Title = "AI最不可替代的关系 · 标定面部锚点";
            Icon = AppIcon.WindowIcon;
            Width = 700;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(246, 248, 252));
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            _title = Path.GetFileName(characterDir);
            var mf = CharacterManifest.Load(characterDir);
            _anchorX = mf.AnchorX;
            _anchorY = mf.AnchorY;
            if (!string.IsNullOrEmpty(mf.Name)) _title = mf.Name;
            BuildUi();
            LoadImage();
            Loaded += (s, e) => UpdateLabel();
        }

        private void BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(24, 18, 24, 18) };
            root.Children.Add(new TextBlock
            {
                Text = "标定面部锚点 · " + _title,
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(23, 32, 51)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "在下方待机图上点击人物面部中心位置；锚点用于注视网格定位，未标定时使用默认 68%, 19%。",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            var host = new Border
            {
                Width = 640,
                Height = 360,
                Background = new SolidColorBrush(Color.FromRgb(20, 26, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Cross
            };
            var grid = new Grid();
            grid.Children.Add(_image);
            grid.Children.Add(_canvas);
            _canvas.Children.Add(_marker);
            host.Child = grid;
            host.MouseLeftButtonDown += OnImageClick;
            root.Children.Add(host);

            _label.FontSize = 12;
            _label.Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85));
            _label.Margin = new Thickness(0, 8, 0, 12);
            root.Children.Add(_label);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "取消", Height = 32, MinWidth = 76, Margin = new Thickness(0, 0, 10, 0) };
            cancel.Click += (s, e) => Close();
            var save = new Button { Content = "保存锚点", Height = 32, MinWidth = 90 };
            save.Click += (s, e) => Save();
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            root.Children.Add(buttons);
            Content = root;
            UpdateLabel();
        }

        private void LoadImage()
        {
            string path = "";
            try
            {
                string[] preferred = { "01_待机_定妆.png", "01_待机_定妆.jpg", "gaze_a01_x15y7.png", "gaze_a01_x15y7.jpg" };
                foreach (string name in preferred)
                {
                    string p = Path.Combine(_characterDir, name);
                    if (File.Exists(p)) { path = p; break; }
                }
                if (path.Length == 0)
                {
                    string dir = _characterDir;
                    if (Directory.Exists(dir))
                    {
                        path = Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                            .FirstOrDefault(f => { string e = Path.GetExtension(f).ToLowerInvariant(); return e == ".png" || e == ".jpg" || e == ".jpeg"; }) ?? "";
                    }
                }
                if (path.Length == 0) return;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                _image.Source = bmp;
                _srcW = Math.Max(1, bmp.PixelWidth);
                _srcH = Math.Max(1, bmp.PixelHeight);
            }
            catch (Exception ex) { Log.Error("标定窗口加载底图失败", ex); }
        }

        private void OnImageClick(object sender, MouseButtonEventArgs e)
        {
            if (_image.Source == null) return;
            var pos = e.GetPosition(_image);
            double iw = _image.ActualWidth, ih = _image.ActualHeight;
            if (iw <= 0 || ih <= 0) return;
            double scale = Math.Min(iw / _srcW, ih / _srcH);
            double dw = _srcW * scale, dh = _srcH * scale;
            double ox = (iw - dw) / 2, oy = (ih - dh) / 2;
            double nx = (pos.X - ox) / dw;
            double ny = (pos.Y - oy) / dh;
            if (nx < 0.05) nx = 0.05;
            if (nx > 0.95) nx = 0.95;
            if (ny < 0.05) ny = 0.05;
            if (ny > 0.95) ny = 0.95;
            _anchorX = nx;
            _anchorY = ny;
            UpdateLabel();
            PlaceMarker(ox, oy, dw, dh);
        }

        private void UpdateLabel()
        {
            _label.Text = "当前锚点：横向 " + Math.Round(_anchorX * 100) + "%，纵向 " + Math.Round(_anchorY * 100) + "%（对应面部格 r" + (Math.Min(9, (int)(_anchorY * 9)) + 1) + "c" + (Math.Min(16, (int)(_anchorX * 16)) + 1) + "）";
            if (_image.Source != null && _image.ActualWidth > 0)
            {
                double iw = _image.ActualWidth, ih = _image.ActualHeight;
                double scale = Math.Min(iw / _srcW, ih / _srcH);
                double dw = _srcW * scale, dh = _srcH * scale;
                double ox = (iw - dw) / 2, oy = (ih - dh) / 2;
                PlaceMarker(ox, oy, dw, dh);
            }
        }

        private void PlaceMarker(double ox, double oy, double dw, double dh)
        {
            _marker.Visibility = Visibility.Visible;
            Canvas.SetLeft(_marker, ox + _anchorX * dw - _marker.Width / 2);
            Canvas.SetTop(_marker, oy + _anchorY * dh - _marker.Height / 2);
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(_characterDir);
                string mf = Path.Combine(_characterDir, "manifest.json");
                Dictionary<string, object> dict = new Dictionary<string, object>();
                if (File.Exists(mf))
                {
                    try { dict = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf)) ?? new Dictionary<string, object>(); } catch { }
                }
                if (!dict.ContainsKey("version")) dict["version"] = 1;
                if (!dict.ContainsKey("id")) dict["id"] = Path.GetFileName(_characterDir);
                if (!dict.ContainsKey("name")) dict["name"] = _title;
                if (!dict.ContainsKey("createdAt")) dict["createdAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                dict["anchorX"] = Math.Round(_anchorX, 4);
                dict["anchorY"] = Math.Round(_anchorY, 4);
                if (!dict.ContainsKey("nearDistance")) dict["nearDistance"] = GazeMap.NearDistance;
                File.WriteAllText(mf, _json.Serialize(dict), new System.Text.UTF8Encoding(false));
                Log.Info("保存角色锚点 dir=" + _characterDir + " anchor=" + _anchorX.ToString("0.###") + "," + _anchorY.ToString("0.###"));
                try
                {
                    if (EventWaitHandle.TryOpenExisting("Local\\YiKouTianYa.DesktopReload", out var handle))
                    {
                        using (handle) handle.Set();
                    }
                }
                catch { }
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存锚点失败：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
