using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Drawing = System.Drawing;

namespace YiKouTianYa.Saver
{
    /// <summary>注视网格调试层：覆盖在屏幕最上层（点击穿透、不抢焦点），透明底 + 32×18（576 格，16×9 基准每格 2×2）细网格线 + 每格方向键，鼠标所在格显示半透明黑色遮罩。</summary>
    internal sealed class GazeGridOverlay : IDisposable
    {
        private readonly Drawing.Rectangle _bounds;
        private readonly Grid _root = new Grid { Background = Brushes.Transparent };
        // 鼠标悬停格的半透明黑色遮罩
        private readonly Brush _hoverBg = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0));
        private readonly Border?[,] _cells = new Border?[GazeMap.FineCols + 1, GazeMap.FineRows + 1];
        private HwndSource? _source;
        private int _activeCol, _activeRow;

        public GazeGridOverlay(Drawing.Rectangle bounds, CharacterManifest manifest, double anchorX)
        {
            _bounds = bounds;
            BuildGrid(manifest, anchorX);
        }

        private void BuildGrid(CharacterManifest manifest, double anchorX)
        {
            for (int c = 1; c <= GazeMap.FineCols; c++)
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 1; r <= GazeMap.FineRows; r++)
                _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var lineBrush = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));
            lineBrush.Freeze();
            double fontSize = _bounds.Width >= 2200 ? 10 : 8;
            for (int r = 1; r <= GazeMap.FineRows; r++)
            {
                for (int c = 1; c <= GazeMap.FineCols; c++)
                {
                    string key = GazeMap.ComputeCellKey(c, r, anchorX, manifest.AnchorY, manifest.NearDistance);
                    var text = new TextBlock
                    {
                        // 576 格统一方向键（正面格显示「正面」）
                        Text = key.Length > 0 ? key : "正面",
                        FontSize = fontSize,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Effect = new DropShadowEffect
                        {
                            Color = Colors.Black,
                            BlurRadius = 2,
                            ShadowDepth = 0,
                            Opacity = 0.95
                        }
                    };
                    var border = new Border
                    {
                        Background = null,
                        BorderBrush = lineBrush,
                        BorderThickness = new Thickness(0.7),
                        Child = text
                    };
                    Grid.SetColumn(border, c - 1);
                    Grid.SetRow(border, r - 1);
                    _cells[c, r] = border;
                    _root.Children.Add(border);
                }
            }
        }

        /// <summary>用 HwndSource 直接按物理像素创建分层窗口，避免 WPF Window 跨不同 DPI 显示器时被按 DIP 缩小导致铺不满。</summary>
        public void Show()
        {
            if (_source != null) return;
            try
            {
                var parameters = new HwndSourceParameters("GazeGridOverlay")
                {
                    PositionX = _bounds.Left,
                    PositionY = _bounds.Top,
                    Width = _bounds.Width,
                    Height = _bounds.Height,
                    WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                    ExtendedWindowStyle = 0x00000008 | 0x00000020 | 0x00000080 | 0x08000000, // TOPMOST | TRANSPARENT | TOOLWINDOW | NOACTIVATE
                    UsesPerPixelOpacity = true
                };
                _source = new HwndSource(parameters);
                _source.RootVisual = _root;
                NativeMethods.SetWindowPos(_source.Handle, new IntPtr(-1), _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                Log.Info("注视网格层创建 rect=" + _bounds.Left + "," + _bounds.Top + "," + _bounds.Width + "x" + _bounds.Height
                    + " hwnd=0x" + _source.Handle.ToInt64().ToString("X"));
            }
            catch (Exception ex)
            {
                Log.Error("初始化注视网格调试层失败", ex);
            }
        }

        public void UpdatePointer(int x, int y)
        {
            int col = 0, row = 0;
            if (x >= _bounds.Left && x < _bounds.Right && y >= _bounds.Top && y < _bounds.Bottom)
            {
                double nx = (x - _bounds.Left) / (double)_bounds.Width;
                double ny = (y - _bounds.Top) / (double)_bounds.Height;
                col = Math.Min(GazeMap.FineCols, (int)(Math.Max(0, Math.Min(0.999999, nx)) * GazeMap.FineCols)) + 1;
                row = Math.Min(GazeMap.FineRows, (int)(Math.Max(0, Math.Min(0.999999, ny)) * GazeMap.FineRows)) + 1;
            }
            if (col == _activeCol && row == _activeRow) return;
            if (_activeCol >= 1 && _activeRow >= 1)
            {
                var old = _cells[_activeCol, _activeRow];
                if (old != null) old.Background = null;
            }
            _activeCol = col;
            _activeRow = row;
            if (col >= 1 && row >= 1)
            {
                var cur = _cells[col, row];
                if (cur != null) cur.Background = _hoverBg;
            }
        }

        public void Close() => Dispose();

        public void Dispose()
        {
            try { _source?.Dispose(); } catch { }
            _source = null;
        }
    }
}
