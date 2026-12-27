using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 单块显示器上的动态桌面窗口：作为子窗口挂到桌面壁纸层 WorkerW，
    /// 只显示人物素材（无时钟/标题/台词），支持点击动作与左右看。
    /// </summary>
    internal sealed partial class DesktopWindow : IDisposable
    {
        private static readonly string[] VideoExtensions = { ".mp4", ".m4v", ".wmv", ".mov", ".avi" };
        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };
        private static readonly Random Rng = new Random();

        private ScreenInteractionSnapshot _interaction = new ScreenInteractionSnapshot();
        private string _lastInteractionLogKey = "";
        private int _lastInteractionLogTick;
        private readonly TranslateTransform _characterShift = new TranslateTransform();

        /// <summary>角色水平视觉偏移（相对屏幕宽度比例），供鼠标注视锚点同步校正。</summary>
        public double CharacterOffsetX => _actions.CharacterOffsetX;

        /// <summary>当前屏幕的交互关系快照（角色区、鼠标区、图标分区统计、最近图标），供注视/动作及后续骨骼渲染消费。</summary>
        public ScreenInteractionSnapshot InteractionState => _interaction;

        /// <summary>屏幕分区配置（来自 actions.json 的 screenLayout）。</summary>
        public ScreenLayoutConfig ScreenLayout => _actions.ScreenLayout;

        /// <summary>按当前鼠标位置与桌面图标矩形更新屏幕分区和图标关系；关系摘要变化时写日志便于验证。</summary>
        public ScreenInteractionSnapshot UpdateInteraction(int mouseX, int mouseY, IReadOnlyList<Drawing.Rectangle>? iconRects,
            bool hasMouse, double anchorX, double anchorY, bool iconHover)
        {
            var snapshot = ScreenInteraction.Build(_bounds, iconRects, mouseX, mouseY, hasMouse, anchorX, anchorY, _actions.ScreenLayout, iconHover);
            _interaction = snapshot;
            UpdateFlashPointer(mouseX, mouseY, hasMouse);
            int nowTick = Environment.TickCount;
            if (!string.Equals(snapshot.SummaryKey, _lastInteractionLogKey, StringComparison.Ordinal)
                && unchecked(nowTick - _lastInteractionLogTick) >= 1000)
            {
                _lastInteractionLogKey = snapshot.SummaryKey;
                _lastInteractionLogTick = nowTick;
                Log.Info(ScreenTag() + " " + snapshot.SummaryText);
            }
            return snapshot;
        }

        // 预载待机、点击动作与 4 张注视过渡帧（体积小、切换必用）；注视图仍按需加载，避免启动时全部解码进内存
        public IEnumerable<string> ImagePaths
            => _playlist.Concat(_reactionClips)
                .Concat(string.IsNullOrEmpty(_frownClipPath) ? Array.Empty<string>() : new[] { _frownClipPath })
                .Concat(string.IsNullOrEmpty(_mouthPressClipPath) ? Array.Empty<string>() : new[] { _mouthPressClipPath })
                .Concat(string.IsNullOrEmpty(_frownMildClipPath) ? Array.Empty<string>() : new[] { _frownMildClipPath })
                .Concat(_gazeTransitionLibrary.AllFrames)
                .Where(p => !IsVideoFile(p)).Distinct(StringComparer.OrdinalIgnoreCase);

        private enum MediaKind
        {
            Idle,
            ClickReaction,
            GazeReaction,
            GazeTransition,
            DragFrown,
            Debug
        }

        private sealed class Layer
        {
            public Grid Host = null!;
            public MediaElement VideoElement = null!;
            public Image Picture = null!;
            public bool IsVideo;
            public bool IsActive;
            public int LoadToken;
        }

        private readonly SaverConfig _config;
        private readonly string _planKey;
        private readonly Drawing.Rectangle _bounds;
        private readonly HwndSource _source;
        private readonly Grid _root = new Grid();
        private readonly Image _backdropImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        private string _backdropPath = "";
        private readonly Layer[] _layers = new Layer[2];
        private readonly FlashBubbleLayer _flashHost = new FlashBubbleLayer { Visibility = Visibility.Collapsed };
        private DispatcherTimer? _flashEmitTimer;
        private DateTime _flashEmitLastUtc;
        private double _flashEmitCountdownMs = -1;
        private string _flashClipPath = "";
        private string _flashEmitLogKey = "";
        private int _flashSpawnLogCounter;
        private int _flashWaveLogCount;
        private readonly List<double> _flashPendingBirthMs = new List<double>();
        private readonly List<FlashBubbleState> _flashAlive = new List<FlashBubbleState>();
        private bool _lastMouseOnThisScreen;
        private double _lastMouseLayoutX;
        private double _lastMouseLayoutY;

        /// <summary>单层自绘气泡画布：所有气泡在 OnRender 中一次绘制，避免为每个气泡创建 UIElement / Transform / 动画。</summary>
        private sealed class FlashBubbleLayer : FrameworkElement
        {
            public Action<DrawingContext>? Draw { get; set; }

            public FlashBubbleLayer()
            {
                IsHitTestVisible = false;
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                Draw?.Invoke(drawingContext);
            }
        }

        private sealed class FlashBubbleState
        {
            public double StartX { get; }
            public double StartY { get; }
            public double DeltaX { get; }
            public double DeltaY { get; }
            public double InitialSize { get; }
            public double FinalSize { get; }
            public double PeakOpacity { get; }
            public int TotalMs { get; }
            public int ExpandMs { get; }
            public DateTime StartUtc { get; }
            public DateTime ExpireUtc { get; }
            public double AvoidX;
            public double AvoidY;
            public double DrawX;
            public double DrawY;
            public double DrawRadius;
            public double DrawOpacity;

            public FlashBubbleState(double startX, double startY, double deltaX, double deltaY, double initialSize, double finalSize,
                double peakOpacity, int totalMs, int expandMs, DateTime startUtc, DateTime expireUtc)
            {
                StartX = startX;
                StartY = startY;
                DeltaX = deltaX;
                DeltaY = deltaY;
                InitialSize = initialSize;
                FinalSize = finalSize;
                PeakOpacity = peakOpacity;
                TotalMs = totalMs;
                ExpandMs = expandMs;
                StartUtc = startUtc;
                ExpireUtc = expireUtc;
            }
        }
        private readonly List<string> _playlist = new List<string>();
        private readonly List<string> _thinkSequence = new List<string>();
        private readonly List<string> _stretchSequence = new List<string>();
        private List<string> _idleActionSequence = new List<string>();
        private int _idleActionIndex = -1;
        private bool _pendingIdleAction;
        private string _thinkStaticPath = "";
        private bool _iconHover;
        private string _frownClipPath = "";
        private string _mouthPressClipPath = "";
        private string _frownMildClipPath = "";
        private readonly List<string> _startupWaveSequence = new List<string>();
        private int _startupWaveIndex = -1;
        private bool _pendingStartupWave;
        private bool _startupWavePlaying;
        // 各动作帧的停留间隔与待机随机切换间隔由 ActionManifest（actions.json）提供
        private readonly List<string> _reactionClips = new List<string>();
        private readonly Dictionary<string, string> _gazeClips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<int> _bag = new Queue<int>();
        private int _currentIdleIndex = -1;
        private int _currentLayer = -1;
        private int _loadingLayer = -1;
        private int _token;
        private int _failStreak;
        private MediaKind _loadingKind = MediaKind.Idle;
        private MediaKind _activeKind = MediaKind.Idle;
        private string _loadingClipPath = "";
        private string _activeClipPath = "";
        private readonly GazeStateMachine _gaze = new GazeStateMachine();
        private GazeMode _gazeMode => _gaze.Mode;
        private string _gazeState => _gaze.State;
        private GazeMode _pendingGazeMode => _gaze.PendingMode;
        private string _pendingGaze => _gaze.PendingState;
        private bool _gazeTransitionActive => _gaze.TransitionActive;
        private const int GazeTransitionFrameMs = 200;
        private const int GazeModeSwitchDebounceMs = 100;
        private readonly GazeTransitionLibrary _gazeTransitionLibrary;
        private readonly GazeClipResolver _gazeClipResolver;
        private int _lastClickTick;
        private bool _disposed;

        private readonly DispatcherTimer _imageTimer = new DispatcherTimer();
        private readonly DispatcherTimer _hideTimer = new DispatcherTimer();
        private readonly DispatcherTimer _gazeTimer = new DispatcherTimer();
        private readonly DispatcherTimer _gazeIdleTimer = new DispatcherTimer();
        private readonly DispatcherTimer _gazeDwellTimer = new DispatcherTimer();
        private readonly DispatcherTimer _idleSwitchTimer = new DispatcherTimer();
        private int _gazeShownTick;

        private string ScreenTag() => "屏" + _bounds.Width + "x" + _bounds.Height + " @" + _bounds.Left + "," + _bounds.Top;

        /// <summary>鼠标是否悬浮在桌面应用图标上：悬停时暂停静止超时，保持当前注视动作；离开后恢复超时计时。</summary>
        public void SetIconHover(bool hover)
        {
            if (_disposed || _iconHover == hover) return;
            if (_listenActive) return;
            if (IsRestActionInProgress) return;
            _iconHover = hover;
            if (hover)
            {
                _gazeIdleTimer.Stop();
                Log.Info(ScreenTag() + " 鼠标悬浮桌面图标，切站立注视" + (IsGazeDirection(_gazeState) ? " region=" + _gazeState : ""));
                if (_pendingGaze == _gazeState && _pendingGazeMode == GazeMode.Standing && _gazeMode == GazeMode.Standing
                    && (_activeKind == MediaKind.Idle || _activeKind == MediaKind.GazeReaction))
                    ApplyGaze();
            }
            else
            {
                Log.Info(ScreenTag() + " 鼠标离开桌面图标");
                if (IsGazeDirection(_gazeState))
                {
                    _gazeIdleTimer.Stop();
                    _gazeIdleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, _config.GazeIdleTimeoutMs));
                    _gazeIdleTimer.Start();
                }
            }
        }

        public IntPtr Handle => _source.Handle;
        public Drawing.Rectangle Bounds => _bounds;

        public DesktopWindow(SaverConfig config, Drawing.Rectangle bounds, IntPtr workerW, NativeMethods.RECT workerRect)
        {
            _config = config;
            _planKey = PlanCatalog.Normalize(config.Plan);
            _bounds = bounds;
            _lastClickTick = Environment.TickCount;

            var parameters = new HwndSourceParameters("YiKouTianYaWallpaper")
            {
                ParentWindow = workerW,
                WindowStyle = unchecked((int)(0x40000000 | 0x10000000 | 0x02000000 | 0x04000000)),
                ExtendedWindowStyle = 0x08000000,
                PositionX = bounds.Left - workerRect.Left,
                PositionY = bounds.Top - workerRect.Top,
                Width = Math.Max(1, bounds.Width),
                Height = Math.Max(1, bounds.Height)
            };
            _source = new HwndSource(parameters);
            BuildVisualTree();
            _source.RootVisual = _root;
            _actions = ActionManifest.Load(ResolveMediaDir());
            GazeMap.TryLoadCatalog(ResolveMediaDir(), out _);
            _characterShift.X = _bounds.Width * _actions.CharacterOffsetX;
            InitDragState();
            LoadPlaylist();
            LoadStretchSequence();
            LoadThinkSequence();
            LoadReactions();
            LoadFrown();
            LoadGazeClips();
            LoadWaveSequence();
            BuildIdleActionSequence();
            _gazeTransitionLibrary = GazeTransitionLibrary.Load(ResolveMediaDir(), msg => Log.Info(ScreenTag() + " " + msg), IsPlanAllowedPath);
            _gazeClipResolver = new GazeClipResolver(_gazeClips, _reactionClips, ResolveMediaDir(), RandomInt, _planKey);
            Log.Info(ScreenTag() + " 套餐生效 plan=" + _planKey + " 名称=" + PlanCatalog.DisplayName(_planKey)
                + " 过渡帧=" + _gazeTransitionLibrary.AllFrames.Count());
            var planAudit = PlanCatalog.Audit(ResolveMediaDir(), _planKey);
            Log.Info(ScreenTag() + " 套餐校验 " + planAudit.ToLogLine());
            foreach (var issue in planAudit.Issues)
                Log.Info(ScreenTag() + " 套餐校验异常 " + issue);
            Log.Info("创建壁纸窗口 screen=" + bounds + " media=" + _playlist.Count + " stretch=" + _stretchSequence.Count
                + " think=" + _thinkSequence.Count + " wave=" + _startupWaveSequence.Count
                + " reactions=" + _reactionClips.Count + " gaze=" + _gazeClips.Count
                + " idleStatic=" + Path.GetFileName(_thinkStaticPath) + " idleAction=" + _idleActionSequence.Count
                + " idleGroups=" + _idleActionSequences.Count
                + " manifest=" + (_actions.Exists ? "actions.json" : "default"));
            SetupRestTimer();
            // 启动时先播一次摆手连续动作（含过渡到托腮），随后静止在托腮主画面
            _pendingStartupWave = _startupWaveSequence.Count > 0;
            if (_playlist.Count > 0 || _thinkSequence.Count > 0 || _stretchSequence.Count > 0) PlayNextIdle();
        }

        private static int RandomInt(int minInclusive, int maxExclusive)
        {
            lock (Rng) return Rng.Next(minInclusive, maxExclusive);
        }

        private static double RandomUnit()
        {
            lock (Rng) return Rng.NextDouble();
        }

        /// <summary>透明素材底层的空间感影棚渐变：以配置的背景色为基准，左上偏中提亮、四周压暗形成纵深。</summary>
        private Brush BuildBackdropBrush()
        {
            Color baseColor = ParseBackdropColor(_config.BackdropColor);
            var brush = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.42, 0.45),
                Center = new Point(0.48, 0.46),
                RadiusX = 1.0,
                RadiusY = 1.08
            };
            brush.GradientStops.Add(new GradientStop(BlendColor(baseColor, Colors.White, 0.18), 0.0));
            brush.GradientStops.Add(new GradientStop(BlendColor(baseColor, Colors.White, 0.06), 0.36));
            brush.GradientStops.Add(new GradientStop(baseColor, 0.72));
            brush.GradientStops.Add(new GradientStop(BlendColor(baseColor, Colors.Black, 0.62), 1.0));
            brush.Freeze();
            return brush;
        }

        private static Color BlendColor(Color a, Color b, double t)
        {
            return Color.FromRgb(
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        private static Color ParseBackdropColor(string? raw)
        {
            try { return (Color)ColorConverter.ConvertFromString(ConfigLimits.NormalizeHexColor(raw)); }
            catch { return Color.FromRgb(27, 33, 46); }
        }

        /// <summary>底层背景：开启时绘制可调色影棚渐变；关闭时按系统壁纸填充方式显示当前桌面壁纸（视觉透出系统壁纸）。</summary>
        private UIElement BuildBackgroundLayer()
        {
            if (_config.BackgroundEnabled)
                return new Border { Background = BuildBackdropBrush() };
            return BuildSystemWallpaperLayer();
        }

        /// <summary>读取当前系统壁纸（图片路径/填充方式/底色）并在窗口内按 Windows 相同规则呈现。</summary>
        private UIElement BuildSystemWallpaperLayer()
        {
            var layer = new Grid
            {
                Background = new SolidColorBrush(ReadSystemWallpaperColor()),
                ClipToBounds = true,
                IsHitTestVisible = false
            };
            string path = ReadSystemWallpaperPath();
            if (path.Length == 0) return layer;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                if (_bounds.Width > 0) bmp.DecodePixelWidth = _bounds.Width;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                if (ReadSystemWallpaperTile())
                {
                    double dipW = bmp.PixelWidth * 96.0 / Math.Max(1.0, bmp.DpiX);
                    double dipH = bmp.PixelHeight * 96.0 / Math.Max(1.0, bmp.DpiY);
                    var brush = new ImageBrush(bmp)
                    {
                        Stretch = Stretch.None,
                        TileMode = TileMode.Tile,
                        ViewportUnits = BrushMappingMode.Absolute,
                        Viewport = new Rect(0, 0, dipW, dipH)
                    };
                    brush.Freeze();
                    layer.Children.Add(new Border { Background = brush, IsHitTestVisible = false });
                    return layer;
                }
                Stretch stretch;
                switch (ReadSystemWallpaperStyle())
                {
                    case 2: stretch = Stretch.Fill; break;            // 拉伸
                    case 6: stretch = Stretch.Uniform; break;         // 适应
                    case 0: stretch = Stretch.None; break;            // 居中
                    default: stretch = Stretch.UniformToFill; break;  // 10 填充 / 22 跨区
                }
                layer.Children.Add(new Image
                {
                    Source = bmp,
                    Stretch = stretch,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                });
            }
            catch (Exception ex)
            {
                Log.Error("加载系统壁纸失败，回退纯色底", ex);
            }
            return layer;
        }

        private static string ReadRegistryString(string subKey, string name)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey))
                {
                    if (key == null) return "";
                    object? v = key.GetValue(name);
                    return v == null ? "" : Convert.ToString(v) ?? "";
                }
            }
            catch { return ""; }
        }

        private static string ReadSystemWallpaperPath()
        {
            string path = ReadRegistryString(@"Control Panel\Desktop", "WallPaper").Trim();
            if (path.Length > 0 && File.Exists(path)) return path;
            try
            {
                string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (File.Exists(transcoded)) return transcoded;
            }
            catch { }
            return "";
        }

        private static int ReadSystemWallpaperStyle()
        {
            int style;
            return int.TryParse(ReadRegistryString(@"Control Panel\Desktop", "WallpaperStyle").Trim(), out style) ? style : 10;
        }

        private static bool ReadSystemWallpaperTile()
            => ReadRegistryString(@"Control Panel\Desktop", "TileWallpaper").Trim() == "1";

        private static Color ReadSystemWallpaperColor()
        {
            string[] parts = ReadRegistryString(@"Control Panel\Colors", "Background")
                .Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int r, g, b;
            if (parts.Length >= 3 && int.TryParse(parts[0], out r) && int.TryParse(parts[1], out g) && int.TryParse(parts[2], out b))
            {
                return Color.FromRgb(
                    (byte)Math.Max(0, Math.Min(255, r)),
                    (byte)Math.Max(0, Math.Min(255, g)),
                    (byte)Math.Max(0, Math.Min(255, b)));
            }
            return Colors.Black;
        }

        private void BuildVisualTree()
        {
            UIElement background = BuildBackgroundLayer();
            Panel.SetZIndex(background, 0);
            _root.Children.Add(background);

            // 背景叠加层：位于可调色渐变之上、人物层之下，用于椅子等透明背景道具；可调色设置仍通过底层渐变生效
            RenderOptions.SetBitmapScalingMode(_backdropImage, BitmapScalingMode.HighQuality);
            Panel.SetZIndex(_backdropImage, 1);
            _root.Children.Add(_backdropImage);

            for (int i = 0; i < 2; i++)
            {
                int index = i;
                var video = new MediaElement
                {
                    LoadedBehavior = MediaState.Manual,
                    UnloadedBehavior = MediaState.Manual,
                    Stretch = Stretch.UniformToFill,
                    IsMuted = true,
                    Volume = 0,
                    Visibility = Visibility.Collapsed,
                    ScrubbingEnabled = false
                };
                video.MediaOpened += (s, e) => OnVideoOpened(index);
                video.MediaEnded += (s, e) => OnVideoEnded(index);
                video.MediaFailed += (s, e) => OnVideoFailed(index, e.ErrorException);

                var picture = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    Visibility = Visibility.Collapsed
                };
                RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);

                // 人物固定不动：直接叠放图片/视频，不再保留推拉/平移变换层
                var host = new Grid
                {
                    Opacity = 0,
                    Visibility = Visibility.Collapsed
                };
                host.Children.Add(video);
                host.Children.Add(picture);
                host.RenderTransform = _characterShift;
                Panel.SetZIndex(host, 2);
                _root.Children.Add(host);

                _layers[i] = new Layer
                {
                    Host = host,
                    VideoElement = video,
                    Picture = picture
                };
            }

            // 独立文字水印层：不叠加到图片素材上；位置按屏幕宽高百分比定位（默认屏宽 37.5%、屏高 77.78%，即原底部偏左位置），
            // 并自动夹紧到屏幕内避免文字被裁切；位置与字号按根视觉实际 DIP 尺寸计算，兼容系统 DPI 缩放
            // 开关、文字与位置来自 config.json 的 watermarkEnabled / watermarkText / watermarkXPercent / watermarkYPercent（设置页「常规」可编辑）
            bool showWatermark = _config.WatermarkEnabled && !string.IsNullOrWhiteSpace(_config.WatermarkText);
            var watermarkLayer = new Grid
            {
                IsHitTestVisible = false,
                Visibility = showWatermark ? Visibility.Visible : Visibility.Collapsed
            };
            var watermarkText = new TextBlock
            {
                Text = showWatermark ? _config.WatermarkText.Trim() : "",
                Foreground = Brushes.White,
                FontSize = 32,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.85,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            watermarkLayer.Children.Add(watermarkText);
            void UpdateWatermarkLayout()
            {
                double w = _root.ActualWidth;
                double h = _root.ActualHeight;
                if (w <= 0 || h <= 0) return;
                watermarkText.FontSize = Math.Max(22, Math.Round(h * 0.036));
                watermarkText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double textWidth = watermarkText.DesiredSize.Width;
                double textHeight = watermarkText.DesiredSize.Height;
                double xPercent = Math.Max(0, Math.Min(100, _config.WatermarkXPercent));
                double yPercent = Math.Max(0, Math.Min(100, _config.WatermarkYPercent));
                double left = w * xPercent / 100.0 - textWidth / 2.0;
                double top = h * yPercent / 100.0 - textHeight / 2.0;
                if (left < 0) left = 0;
                else if (left + textWidth > w) left = Math.Max(0, w - textWidth);
                if (top < 0) top = 0;
                else if (top + textHeight > h) top = Math.Max(0, h - textHeight);
                watermarkText.Margin = new Thickness(left, top, 0, 0);
            }
            _root.SizeChanged += (s, e) => UpdateWatermarkLayout();
            Panel.SetZIndex(watermarkLayer, 3);
            _root.Children.Add(watermarkLayer);

            // 切换过渡：白色气泡从角色轮廓周边向外扩散并淡出（单层自绘，位于人物层之下，不遮挡角色，不参与命中）
            _flashHost.Draw = DrawFlashBubbles;
            Panel.SetZIndex(_flashHost, 1);
            _root.Children.Add(_flashHost);

            _imageTimer.Tick += (s, e) =>
            {
                _imageTimer.Stop();
                if (_disposed || _currentLayer < 0 || _loadingLayer >= 0) return;
                if (_layers[_currentLayer].IsVideo) return;
                if (_thinkCircleActive) return;
                if (_activeKind == MediaKind.ClickReaction) PlayNextClick();
                else if (_activeKind == MediaKind.GazeTransition) PlayNextGazeTransition();
                else if (_activeKind == MediaKind.Idle) PlayNextIdle();
            };
            _hideTimer.Tick += (s, e) =>
            {
                _hideTimer.Stop();
                HideInactiveLayers();
            };
            _gazeTimer.Tick += (s, e) =>
            {
                _gazeTimer.Stop();
                CommitGaze(_pendingGaze);
            };
            _gazeIdleTimer.Tick += (s, e) =>
            {
                _gazeIdleTimer.Stop();
                if (_disposed) return;
                if (_iconDragActive) return;
                _gazeTimer.Stop();
                bool hadGaze = _gaze.HasGaze;
                _gaze.ClearPending();
                if (!hadGaze) return;
                bool wasGazeReaction = _activeKind == MediaKind.GazeReaction || _activeKind == MediaKind.GazeTransition
                    || _activeKind == MediaKind.DragFrown;
                GazeMode timedOutMode = _gazeMode;
                ResetGazeState();
                Log.Info(ScreenTag() + " 鼠标静止超时，恢复待机");
                if (wasGazeReaction && timedOutMode == GazeMode.Thinking && _thinkStaticPath.Length > 0)
                {
                    // 托腮注视静止超时后停在静态托腮主画面，不再启动 12 帧「托腮」动作组，避免非图标区出现托腮动作动画
                    _pendingIdleAction = false;
                    _idleActionIndex = -1;
                    _gazeReturnIndex = -1;
                    _currentIdleDef = null;
                    _idleSwitchTimer.Stop();
                    SetBackdrop("");
                    StartItem(_thinkStaticPath, MediaKind.Idle);
                }
                else if (wasGazeReaction)
                {
                    if (!TriggerNamedIdleAction(ActionNames.Think)) PlayNextIdle();
                }
                else ApplyGaze();
            };
            _gazeDwellTimer.Tick += (s, e) =>
            {
                _gazeDwellTimer.Stop();
                if (_disposed) return;
                ApplyGaze();
            };
            _idleSwitchTimer.Tick += (s, e) =>
            {
                _idleSwitchTimer.Stop();
                if (_disposed) return;
                bool busy = _activeKind != MediaKind.Idle || (_gazeMode == GazeMode.Standing && IsGazeDirection(_gazeState))
                    || _pendingIdleAction || _pendingStartupWave || _loadingLayer >= 0
                    || (_thinkStaticPath.Length > 0 && !string.Equals(_activeClipPath, _thinkStaticPath, StringComparison.OrdinalIgnoreCase));
                if (busy) { ScheduleIdleActionLoop(); return; }
                if (_idleActionSequences.Count == 0 && _idleActionSequence.Count == 0) return;
                TriggerRandomIdleAction();
            };
        }

        private string ResolveMediaDir() => _config.ResolveMediaDir();

        /// <summary>当前套餐是否允许该素材绝对路径（仅动态桌面生效；设置页预览仍展示全部素材）。</summary>
        private bool IsPlanAllowedPath(string fullPath)
            => PlanCatalog.IsFileAllowed(_planKey, PlanCatalog.RelativePath(ResolveMediaDir(), fullPath));

        /// <summary>背景叠加层按当前动作组切换：仅待机动作组帧显示其 background，其余（静态主画面/注视/点击）清空。</summary>
        private void UpdateIdleBackdrop(MediaKind kind, string clipPath)
        {
            var def = _currentIdleDef;
            bool isStaticMain = _thinkStaticPath.Length > 0
                && string.Equals(clipPath, _thinkStaticPath, StringComparison.OrdinalIgnoreCase);
            if (kind == MediaKind.Idle && def != null && !isStaticMain && ContainsPath(def.Frames, clipPath))
                SetBackdrop(def.Background);
            else
                SetBackdrop("");
        }

        /// <summary>设置/清空背景叠加层（透明 PNG 道具，叠在可调色渐变之上、人物层之下）。</summary>
        private void SetBackdrop(string path)
        {
            // 关闭背景显示（透出系统壁纸）时不叠加动作组背景道具
            string next = _config.BackgroundEnabled ? (path ?? "") : "";
            if (next.Length > 0 && !File.Exists(next)) next = "";
            if (string.Equals(next, _backdropPath, StringComparison.OrdinalIgnoreCase)) return;
            _backdropPath = next;
            if (next.Length == 0)
            {
                if (_backdropImage.Visibility != Visibility.Collapsed)
                    Log.Info(ScreenTag() + " 背景切换 清空");
                _backdropImage.Visibility = Visibility.Collapsed;
                _backdropImage.Source = null;
                return;
            }
            try
            {
                _backdropImage.Source = ImageCache.Load(next);
                _backdropImage.Visibility = Visibility.Visible;
                Log.Info(ScreenTag() + " 背景切换 file=" + Path.GetFileName(next));
            }
            catch (Exception ex)
            {
                Log.Error("背景叠加层加载失败 " + next, ex);
                _backdropPath = "";
                _backdropImage.Visibility = Visibility.Collapsed;
                _backdropImage.Source = null;
            }
        }

        private void LoadPlaylist()
        {
            string dir = ResolveMediaDir();
            try { Directory.CreateDirectory(dir); } catch { }
            try
            {
                if (!Directory.Exists(dir)) return;
                _playlist.AddRange(Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(IsSupportedMedia)
                    .Where(IsPlanAllowedPath)
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase));
                // 互动动作图也加入待机轮播（reactions 目录作为待机画面的一部分）
                string reactionsDir = Path.Combine(dir, "reactions");
                if (Directory.Exists(reactionsDir))
                {
                    foreach (string file in Directory.EnumerateFiles(reactionsDir, "*.*", SearchOption.TopDirectoryOnly)
                        .Where(IsSupportedMedia)
                        .Where(IsPlanAllowedPath)
                        .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                    {
                        if (!_playlist.Contains(file, StringComparer.OrdinalIgnoreCase)) _playlist.Add(file);
                    }
                }
            }
            catch (Exception ex) { Log.Error("扫描素材目录失败", ex); }
        }

        private void LoadReactions()
        {
            string dir = Path.Combine(ResolveMediaDir(), "reactions");
            try { Directory.CreateDirectory(dir); } catch { }
            try
            {
                if (!Directory.Exists(dir)) return;
                _reactionClips.AddRange(Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(IsSupportedMedia)
                    .Where(IsPlanAllowedPath)
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) { Log.Error("扫描互动镜头目录失败", ex); }
        }

        private void LoadFrown()
        {
            _frownClipPath = "";
            _mouthPressClipPath = "";
            _frownMildClipPath = "";
            if (!_actions.IsInteractionEnabled(ActionManifest.InteractionFrownExpressions))
            {
                Log.Info(ScreenTag() + " 皱眉/抿嘴表情已停用，跳过表情素材");
                return;
            }
            string dir = Path.Combine(ResolveMediaDir(), "frown");
            try
            {
                if (!Directory.Exists(dir)) { Log.Info("未找到表情素材目录 " + dir); return; }
                // 默认皱眉用新版 frown_02（真实皱眉）；frown_01 保留作备用；frown_mild 用于脸前安全距离轻微皱眉
                string frown2 = Path.Combine(dir, "frown_02.png");
                string frown1 = Path.Combine(dir, "frown_01.png");
                string mouth = Path.Combine(dir, "mouth_press.png");
                string mild = Path.Combine(dir, "frown_mild.png");
                if (File.Exists(frown2) && IsPlanAllowedPath(frown2)) _frownClipPath = frown2;
                else if (File.Exists(frown1) && IsPlanAllowedPath(frown1)) _frownClipPath = frown1;
                if (File.Exists(mouth) && IsPlanAllowedPath(mouth)) _mouthPressClipPath = mouth;
                if (File.Exists(mild) && IsPlanAllowedPath(mild)) _frownMildClipPath = mild;
                Log.Info("加载表情素材 frown=" + (string.IsNullOrEmpty(_frownClipPath) ? "无" : Path.GetFileName(_frownClipPath))
                    + " mouth=" + (string.IsNullOrEmpty(_mouthPressClipPath) ? "无" : Path.GetFileName(_mouthPressClipPath))
                    + " mild=" + (string.IsNullOrEmpty(_frownMildClipPath) ? "无" : Path.GetFileName(_frownMildClipPath)));
            }
            catch (Exception ex) { Log.Error("扫描表情素材目录失败", ex); }
        }

        private void LoadGazeClips()
        {
            string dir = Path.Combine(ResolveMediaDir(), "gaze");
            try { Directory.CreateDirectory(dir); } catch { }
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string file in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(IsSupportedMedia)
                    .Where(IsPlanAllowedPath)
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                {
                    string baseName = Path.GetFileNameWithoutExtension(file);
                    string key = GazeMap.AngleKeyFromName(baseName);
                    if (key.Length == 0) key = GazeMap.DirectionKeyFromName(baseName);
                    if (key.Length > 0)
                    {
                        // 同一角度键可能同时存在精确图与区域备用图：规范文件名（gaze_{角度键}_{规范XY}.png）优先
                        string fileName = Path.GetFileName(file);
                        bool isCanonical = string.Equals(fileName, GazeMap.FileNameForKey(key), StringComparison.OrdinalIgnoreCase);
                        if (!_gazeClips.ContainsKey(key) || isCanonical) _gazeClips[key] = file;
                    }
                }
                Log.Info("扫描注视目录 " + dir + " 共 " + _gazeClips.Count + " 个素材（套餐=" + _planKey + "）");
            }
            catch (Exception ex) { Log.Error("扫描注视目录失败", ex); }
        }

        private static bool IsGazeDirection(string direction)
            => direction == "left" || direction == "right" || direction == "up" || direction == "down"
               || direction == "upleft" || direction == "upright" || direction == "downleft" || direction == "downright"
               || GazeMap.IsGazeAngleKey(direction) || GazeMap.IsThinkRegionKey(direction)
               || GazeMap.IsStandingRegionKey(direction);

        private static bool IsSupportedMedia(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return VideoExtensions.Contains(ext) || ImageExtensions.Contains(ext);
        }

        private static bool IsVideoFile(string path)
            => VideoExtensions.Contains((Path.GetExtension(path) ?? "").ToLowerInvariant());

        private int NextIdleIndex()
        {
            int count = _playlist.Count;
            if (count == 0) return -1;
            if (count == 1) return 0;
            if (string.Equals(_config.Order, "sequential", StringComparison.OrdinalIgnoreCase))
                return (_currentIdleIndex + 1) % count;

            while (_bag.Count == 0)
            {
                var indices = Enumerable.Range(0, count).ToList();
                for (int i = indices.Count - 1; i > 0; i--)
                {
                    int j = RandomInt(0, i + 1);
                    int tmp = indices[i];
                    indices[i] = indices[j];
                    indices[j] = tmp;
                }
                if (indices[0] == _currentIdleIndex)
                {
                    int tmp = indices[0];
                    indices[0] = indices[1];
                    indices[1] = tmp;
                }
                foreach (int idx in indices) _bag.Enqueue(idx);
            }
            return _bag.Dequeue();
        }

        private void StartItem(string path, MediaKind kind)
        {
            if (_disposed) return;
            int token = ++_token;
            _loadingKind = kind;
            _loadingClipPath = path;

            int nextLayerIndex = _currentLayer < 0 ? 0 : 1 - _currentLayer;
            if (_loadingLayer >= 0 && _loadingLayer != nextLayerIndex)
                ResetLayer(_layers[_loadingLayer]);
            _loadingLayer = nextLayerIndex;
            var layer = _layers[nextLayerIndex];
            ResetLayer(layer);
            layer.LoadToken = token;

            if (IsVideoFile(path))
            {
                layer.IsVideo = true;
                layer.Picture.Visibility = Visibility.Collapsed;
                layer.VideoElement.Visibility = Visibility.Visible;
                try
                {
                    layer.VideoElement.Source = new Uri(path, UriKind.Absolute);
                    layer.VideoElement.Play();
                }
                catch (Exception ex)
                {
                    Log.Error("视频加载异常 " + path, ex);
                    HandleItemFailure(nextLayerIndex, token);
                }
                return;
            }

            layer.IsVideo = false;
            layer.VideoElement.Visibility = Visibility.Collapsed;
            // 已解码缓存直接同步激活，省去异步任务与线程切换往返（环视快速跟随切帧时收益明显）
            if (ImageCache.TryGetCached(path, out BitmapImage? cachedImage))
            {
                try
                {
                    layer.Picture.Source = cachedImage!;
                    layer.Picture.Visibility = Visibility.Visible;
                    ActivateLayer(nextLayerIndex, token);
                }
                catch (Exception ex)
                {
                    Log.Error("图片显示失败 " + path, ex);
                    HandleItemFailure(nextLayerIndex, token);
                }
                return;
            }
            // 异步解码：不阻塞壁纸窗口创建与首帧显示，解码完成后回 UI 线程激活图层
            Task<BitmapImage> loadTask;
            try
            {
                loadTask = ImageCache.LoadAsync(path);
            }
            catch (Exception ex)
            {
                Log.Error("图片加载失败 " + path, ex);
                HandleItemFailure(nextLayerIndex, token);
                return;
            }
            loadTask.ContinueWith(t =>
            {
                try
                {
                    _source.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_disposed || nextLayerIndex != _loadingLayer || layer.LoadToken != token) return;
                        if (t.IsFaulted || t.IsCanceled)
                        {
                            Log.Error("图片加载失败 " + path, t.Exception?.GetBaseException());
                            HandleItemFailure(nextLayerIndex, token);
                            return;
                        }
                        try
                        {
                            layer.Picture.Source = t.Result;
                            layer.Picture.Visibility = Visibility.Visible;
                            ActivateLayer(nextLayerIndex, token);
                        }
                        catch (Exception ex)
                        {
                            Log.Error("图片显示失败 " + path, ex);
                            HandleItemFailure(nextLayerIndex, token);
                        }
                    }));
                }
                catch { }
            }, TaskScheduler.Default);
        }

        private void OnVideoOpened(int index)
        {
            var layer = _layers[index];
            if (_disposed || index != _loadingLayer || layer.LoadToken != _token) return;
            try { layer.VideoElement.Play(); } catch { }
            ActivateLayer(index, _token);
        }

        private void OnVideoEnded(int index)
        {
            if (_disposed || _loadingLayer >= 0) return;
            var layer = _layers[index];
            if (index != _currentLayer || !layer.IsActive) return;

            if (_activeKind == MediaKind.ClickReaction)
            {
                PlayNextClick();
                return;
            }
            if (_activeKind == MediaKind.GazeReaction)
            {
                LoopVideo(layer);
                return;
            }

            if (_playlist.Count == 0) return;
            if (_playlist.Count == 1)
            {
                LoopVideo(layer);
                return;
            }
            PlayNextIdle();
        }

        private void LoopVideo(Layer layer)
        {
            try
            {
                layer.VideoElement.Position = TimeSpan.Zero;
                layer.VideoElement.Play();
            }
            catch (Exception ex)
            {
                Log.Error("单视频循环失败", ex);
                PlayNextIdle();
            }
        }

        private void OnVideoFailed(int index, Exception? ex)
        {
            if (_disposed) return;
            var layer = _layers[index];
            if (index != _loadingLayer || layer.LoadToken != _token) return;
            Log.Error("视频播放失败", ex);
            HandleItemFailure(index, _token);
        }

        private void HandleItemFailure(int index, int token)
        {
            if (_disposed || index != _loadingLayer || _layers[index].LoadToken != token) return;
            MediaKind wasKind = _loadingKind;
            _loadingLayer = -1;
            ResetLayer(_layers[index]);

            if (wasKind == MediaKind.GazeReaction)
            {
                Log.Error("左右看素材加载失败，恢复待机");
                ResetGazeState();
                PlayNextIdle();
                return;
            }
            if (wasKind == MediaKind.GazeTransition)
            {
                Log.Error("注视过渡素材加载失败，直接切换目标注视");
                _gaze.CancelTransition();
                ApplyGaze();
                return;
            }
            if (wasKind == MediaKind.DragFrown)
            {
                Log.Error("表情素材加载失败，恢复托腮注视");
                _dragFrownActive = false;
                _dragFaceMode = 0;
                if (_iconDragActive) SetIconDragThinkGaze(_dragLastThinkDirection);
                else { ResetGazeState(); PlayNextIdle(); }
                return;
            }
            if (wasKind == MediaKind.ClickReaction)
            {
                Log.Error("点击动作素材加载失败，恢复待机");
                AbortClickSequence();
                return;
            }
            if (_listenActive && wasKind == MediaKind.Idle)
            {
                string failedListenPath = _loadingClipPath;
                bool isListenActionFrame = false;
                for (int i = 0; i < _listenFramePaths.Length; i++)
                {
                    if (string.Equals(_listenFramePaths[i], failedListenPath, StringComparison.OrdinalIgnoreCase))
                    {
                        isListenActionFrame = true;
                        break;
                    }
                }
                if (!isListenActionFrame)
                {
                    bool isVariantFrame = false;
                    for (int i = 0; i < _listenVariantPaths.Length; i++)
                    {
                        if (string.Equals(_listenVariantPaths[i], failedListenPath, StringComparison.OrdinalIgnoreCase))
                        {
                            isVariantFrame = true;
                            break;
                        }
                    }
                    // 一起听歌注视帧/听歌变体帧加载失败：回退当前等待动作帧（05 正面），不跳过听歌动作帧
                    Log.Error("听歌注视或变体帧加载失败，回退当前听歌帧 file=" + Path.GetFileName(failedListenPath));
                    _listenGazeKey = "";
                    if (isVariantFrame)
                    {
                        StopListenVariantTimer();
                        _listenVariantStep = 0;
                        _listenVariantPaths = Array.Empty<string>();
                    }
                    if (_listenFrameIndex >= 0 && _listenFrameIndex < _listenFramePaths.Length)
                        StartItem(_listenFramePaths[_listenFrameIndex], MediaKind.Idle);
                    return;
                }
                Log.Error("听歌动作帧加载失败，跳过该帧 file=" + Path.GetFileName(failedListenPath));
                int nextListen = _listenFrameIndex + 1;
                if (nextListen >= _listenFramePaths.Length) FinishListenAction();
                else ShowListenFrame(_listenSessionToken, nextListen);
                return;
            }

            _failStreak++;
            if (_failStreak >= Math.Max(_playlist.Count, 3))
            {
                Log.Error("所有待机素材均无法显示，仅保留背景");
                _failStreak = 0;
                return;
            }
            _source.Dispatcher.BeginInvoke(new Action(PlayNextIdle), DispatcherPriority.Background);
        }

        private int GetImageHoldMs()
        {
            double baseMs = Math.Max(1, _config.ImageSeconds) * 1000.0;
            double factor = 0.75 + RandomUnit() * 0.6;
            return (int)Math.Round(baseMs * factor);
        }

        private void ActivateLayer(int index, int token)
        {
            if (_disposed) return;
            var layer = _layers[index];
            if (index != _loadingLayer || layer.LoadToken != token) return;

            MediaKind kind = _loadingKind;
            string clipPath = _loadingClipPath;
            _loadingLayer = -1;
            _failStreak = 0;
            if (_listenActive && kind != MediaKind.Idle && kind != MediaKind.Debug)
                AbortListenAction("其他互动打断");

            int oldIndex = _currentLayer;
            string oldClip = _activeClipPath;
            MediaKind oldKind = _activeKind;
            _currentLayer = index;
            _activeKind = kind;
            _activeClipPath = clipPath;
            if (kind == MediaKind.Idle) HandleIdleFrameForDragChain(clipPath);
            // 透明图：同一动作/注视序列内逐帧切换直接硬切，避免叠层时新旧人物重叠；
            // 只有待机↔注视/点击等场景切换才用短渐显（旧帧保持不透明在底层，新帧淡入完成后收起旧帧，避免露底色）
            bool sceneChange = oldIndex >= 0 && oldIndex != index && oldKind != kind;
            bool transparentImage = ImageCache.HasTransparentBackground(clipPath)
                || (oldIndex >= 0 && oldIndex != index && ImageCache.HasTransparentBackground(oldClip));
            // 注视↔托腮/待机动作都是透明人物图，叠层渐显会让旧注视姿势与新动作同时可见造成重叠，改为直接硬切
            bool gazeScene = sceneChange && (oldKind == MediaKind.GazeReaction || oldKind == MediaKind.GazeTransition
                || oldKind == MediaKind.DragFrown || kind == MediaKind.GazeReaction || kind == MediaKind.GazeTransition
                || kind == MediaKind.DragFrown);
            // 待机正面/托腮正面 ↔ 左右侧注视：旧图淡出 + 新图淡入交叉淡化，避免正面与大幅侧看之间硬切生硬
            bool crossfadeFront = kind != MediaKind.Debug && transparentImage && oldIndex >= 0 && oldIndex != index
                && (oldKind == MediaKind.GazeReaction || kind == MediaKind.GazeReaction)
                && (IsFrontCharacterClip(oldClip) || IsFrontCharacterClip(clipPath));
            bool hardCut = kind == MediaKind.Debug || kind == MediaKind.DragFrown
                || (transparentImage && (!sceneChange || gazeScene) && !crossfadeFront);
            bool transparentFade = !hardCut && transparentImage && sceneChange;
            bool thinkGaze = kind == MediaKind.GazeReaction && _gazeMode == GazeMode.Thinking;
            string faceExprTag = string.Equals(clipPath, _mouthPressClipPath, StringComparison.OrdinalIgnoreCase) ? "抿嘴"
                : ((string.Equals(clipPath, _frownMildClipPath, StringComparison.OrdinalIgnoreCase)
                    || clipPath.IndexOf("frown_drag", StringComparison.OrdinalIgnoreCase) >= 0) ? "轻微皱眉" : "皱眉");
            string kindTag = kind == MediaKind.Debug ? "调试"
                : (kind == MediaKind.DragFrown ? faceExprTag
                : (kind == MediaKind.GazeTransition ? "注视过渡"
                : (kind == MediaKind.GazeReaction ? "注视" : (kind == MediaKind.ClickReaction ? "点击" : (_listenActive ? "听歌" : "待机")))));
            Log.Info(ScreenTag() + " 显示=" + kindTag + " file=" + Path.GetFileName(clipPath)
                + (kind == MediaKind.GazeReaction ? " region=" + (thinkGaze && _gazeState.Length == 0 ? "正面" : _gazeState) + (thinkGaze ? " mode=托腮" : "") : ""));
            if (kind == MediaKind.GazeReaction)
            {
                _gazeShownTick = Environment.TickCount;
                _gazeDwellTimer.Stop();
            }
            if (kind == MediaKind.GazeReaction || kind == MediaKind.GazeTransition || kind == MediaKind.ClickReaction
                || kind == MediaKind.DragFrown || kind == MediaKind.Debug)
            {
                // 注视/点击打断待机动作，并暂停随机切换计时（点击动作自身的过渡序列状态不清）
                _idleActionIndex = -1;
                _pendingIdleAction = false;
                _pendingStartupWave = false;
                _startupWaveIndex = -1;
                _startupWavePlaying = false;
                _gazeReturnIndex = -1;
                _idleSwitchTimer.Stop();
                _currentIdleDef = null;
                CancelRestState();
            }
            UpdateIdleBackdrop(kind, clipPath);
            layer.IsActive = true;
            if (oldIndex >= 0 && oldIndex != index) _layers[oldIndex].IsActive = false;

            bool gazeFadeKind = kind == MediaKind.GazeReaction || kind == MediaKind.GazeTransition || kind == MediaKind.DragFrown;
            int fadeMin = kind == MediaKind.Debug ? 0 : (gazeFadeKind ? _config.GazeFadeMinMs : _config.IdleFadeMinMs);
            int fadeMax = kind == MediaKind.Debug ? 0 : (gazeFadeKind ? _config.GazeFadeMaxMs : _config.IdleFadeMaxMs);
            if (fadeMax < fadeMin) fadeMax = fadeMin;
            int durationMs = fadeMax > fadeMin ? RandomInt(fadeMin, fadeMax + 1) : fadeMin;
            Panel.SetZIndex(layer.Host, 3);
            if (oldIndex >= 0 && oldIndex != index)
            {
                // 上一次淡入可能还没结束：先把旧图层固定为不透明放在下层，避免新图层从透明淡入时透出背景造成闪屏
                var old = _layers[oldIndex];
                old.Host.BeginAnimation(UIElement.OpacityProperty, null);
                if (hardCut)
                {
                    old.IsActive = false;
                    old.Host.Opacity = 0;
                    old.Host.Visibility = Visibility.Collapsed;
                }
                else
                {
                    old.Host.Opacity = 1;
                    old.Host.Visibility = Visibility.Visible;
                    Panel.SetZIndex(old.Host, 2);
                    if (crossfadeFront)
                    {
                        // 与下方新图淡入同时进行：旧图 1→0 淡出（稍慢起步，保持画面重心）
                        var oldFade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(durationMs))
                        {
                            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                        };
                        old.Host.BeginAnimation(UIElement.OpacityProperty, oldFade);
                    }
                }
            }
            layer.Host.BeginAnimation(UIElement.OpacityProperty, null);
            if (hardCut)
            {
                layer.Host.Opacity = 1;
                layer.Host.Visibility = Visibility.Visible;
                if (kind == MediaKind.Debug)
                    Log.Info(ScreenTag() + " 调试硬切 file=" + Path.GetFileName(clipPath));
                else if (transparentImage && !_thinkCircleActive)
                    Log.Info(ScreenTag() + (gazeScene ? " 透明背景注视场景硬切 file=" : " 透明背景帧间硬切 file=") + Path.GetFileName(clipPath));
            }
            else
            {
                layer.Host.Opacity = 0;
                layer.Host.Visibility = Visibility.Visible;
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                layer.Host.BeginAnimation(UIElement.OpacityProperty, fade);
                if (crossfadeFront)
                    Log.Info(ScreenTag() + " 透明背景注视正侧切换交叉淡化 duration=" + durationMs + "ms file=" + Path.GetFileName(clipPath));
                else if (transparentFade)
                    Log.Info(ScreenTag() + " 透明背景场景渐显 duration=" + durationMs + "ms file=" + Path.GetFileName(clipPath));
            }
            if (!_thinkCircleActive) PlaySwitchFlash(kind, clipPath);
            // 待机动作与设置页「动作」调试/预览（MediaKind.Debug）都按帧播放动作音效
            if (kind == MediaKind.Idle || kind == MediaKind.Debug) PlayActionSoundIfNeeded(clipPath);
            // 听歌/共享听歌帧落到画面时同步起播音乐或切换共享声道音量
            if (_listenActive && kind == MediaKind.Idle) OnListenFrameActivated(clipPath);

            // 人物固定不动：不做推拉 / 平移 / 转场缩放，只保留淡入淡出
            if (!layer.IsVideo)
            {
                int holdMs;
                if (_thinkCircleActive)
                {
                    // 环视跟随模式：当前帧保持到鼠标角度变化再切帧，不按固定计时自动推进
                    holdMs = -1;
                    _pendingIdleAction = false;
                    _idleActionIndex = -1;
                    _idleSwitchTimer.Stop();
                }
                else if (kind == MediaKind.Debug) holdMs = -1;
                else if (_listenActive) holdMs = -1; // 听歌/共享听歌帧由 Listen 定时器按音乐进度推进
                else if (kind == MediaKind.GazeTransition) holdMs = GazeTransitionFrameMs;
                else if (kind == MediaKind.GazeReaction || kind == MediaKind.DragFrown) holdMs = -1;
                else if (kind == MediaKind.ClickReaction)
                    holdMs = IsClickMainClip(clipPath) ? RandomInt(ClickHoldMinMs, ClickHoldMaxMs + 1) : ClickTransitionMs;
                else if (_startupWavePlaying && IsStartupWaveFrame(clipPath))
                {
                    if (_startupWaveSequence.Count <= 1) holdMs = StartupWaveMs;
                    else if (TryGetStartupHold(clipPath, out int startupHoldMs)) holdMs = startupHoldMs;
                    else holdMs = StartupWaveFrameMs;
                    _startupWavePlaying = false;
                }
                else if (_thinkStaticPath.Length > 0 && string.Equals(clipPath, _thinkStaticPath, StringComparison.OrdinalIgnoreCase))
                {
                    // 待机主画面静止不动，直到下一次随机切换触发；动作序列到此结束，清空序列状态以便后续随机切换与注视响应
                    holdMs = -1;
                    _pendingIdleAction = false;
                    _idleActionIndex = -1;
                    _pendingStartupWave = false;
                    _startupWaveIndex = -1;
                    _startupWavePlaying = false;
                    _gazeReturnIndex = -1;
                    _stretchJitterDebt = 0;
                    _currentIdleDef = null;
                    SetBackdrop("");
                    ScheduleIdleActionLoop();
                    HandleRestActionFinishedOnStaticMain();
                }
                else if (TryGetIdleDefHold(clipPath, out int defHoldMs)) holdMs = defHoldMs;
                else if (IsStretchFrame(clipPath))
                {
                    // 伸懒腰保持固定顺序，仅让关键帧停留时长轻微浮动，避免节奏机械
                    holdMs = StretchFrameMs + (StretchHoldJitterMs > 0 ? RandomInt(-StretchHoldJitterMs, StretchHoldJitterMs + 1) : 0);
                    if (holdMs < 100) holdMs = 100;
                }
                else if (IsIdleExpressionFrame(clipPath)) holdMs = IdleExpressionMs;
                else if (IsThinkFrame(clipPath)) holdMs = ThinkFrameMs;
                else holdMs = GetImageHoldMs();

                _imageTimer.Stop();
                if (kind != MediaKind.Idle) _actionDueTick = 0;
                if (holdMs > 0)
                {
                    if (kind == MediaKind.Idle)
                    {
                        // 按计划时间点补回切帧延迟（解码/界面调度），让整组动作实际总时长贴合 durationMs
                        int nowTick = Environment.TickCount;
                        int lateness = 0;
                        if (_actionDueTick > 0)
                        {
                            lateness = unchecked(nowTick - _actionDueTick);
                            if (lateness < 0) lateness = 0;
                            int maxLateness = Math.Max(0, holdMs - 50);
                            if (lateness > maxLateness) lateness = maxLateness;
                        }
                        int interval = Math.Max(50, holdMs - lateness);
                        _actionDueTick = unchecked(nowTick + interval);
                        _imageTimer.Interval = TimeSpan.FromMilliseconds(interval);
                        _imageTimer.Start();
                    }
                    else
                    {
                        _imageTimer.Interval = TimeSpan.FromMilliseconds(holdMs);
                        _imageTimer.Start();
                    }
                }
                else
                {
                    _actionDueTick = 0;
                }
            }
            else
            {
                _imageTimer.Stop();
            }

            _hideTimer.Stop();
            _hideTimer.Interval = TimeSpan.FromMilliseconds(durationMs + 140);
            _hideTimer.Start();

            if (!_thinkCircleActive && !_listenActive) PrefetchNextIdleFrames();

            if (_thinkCircleActive)
                OnThinkCircleFrameActivated();
            else if (!_listenActive && kind == MediaKind.Idle && (_gazeMode != GazeMode.None || IsGazeDirection(_gazeState)))
                _source.Dispatcher.BeginInvoke(new Action(ApplyGaze), DispatcherPriority.Background);
            else if (_iconDragActive && !_dragFrownActive && _gazeMode == GazeMode.Thinking && kind == MediaKind.GazeReaction)
                _source.Dispatcher.BeginInvoke(new Action(ApplyGaze), DispatcherPriority.Background);
            if (_crossScreenWatching) TryApplyCrossScreenGaze();
        }

        /// <summary>更新当前角色素材并确保持续气泡发射器运行；气泡不再随换图一次性爆发，而是按发射速度持续从轮廓法线方向出生。</summary>
        private void PlaySwitchFlash(MediaKind kind, string clipPath)
        {
            if (_disposed) return;
            if (kind == MediaKind.Debug || kind == MediaKind.DragFrown) return;
            // 关闭气泡后不预取轮廓、不启动发射定时器，避免空转与无谓的后台解码
            if (!_config.FlashEnabled)
            {
                StopFlashEmitter();
                return;
            }
            if (!string.IsNullOrWhiteSpace(clipPath))
            {
                _flashClipPath = clipPath;
                // 图片切换时提前在线程池生成轮廓，避免首次发射气泡时在 UI 线程同步解码导致卡顿
                if (!IsVideoFile(clipPath)) SilhouetteMaskCache.Prefetch(clipPath);
            }
            EnsureFlashEmitter();
        }

        /// <summary>停止气泡发射定时器并清空现存气泡（关闭气泡或窗口释放时调用）。</summary>
        private void StopFlashEmitter()
        {
            try { _flashEmitTimer?.Stop(); } catch { }
            _flashEmitCountdownMs = -1;
            _flashPendingBirthMs.Clear();
            if (_flashAlive.Count > 0) _flashAlive.Clear();
            if (_flashHost.Visibility != Visibility.Collapsed) _flashHost.Visibility = Visibility.Collapsed;
        }

        private void EnsureFlashEmitter()
        {
            if (_disposed) return;
            if (_flashEmitTimer == null)
            {
                // 20ms（约 50fps）统一驱动物理与避让，避免 60fps 下大量 WPF 动画时钟和属性刷新抢占 UI 线程
                _flashEmitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                _flashEmitTimer.Tick += OnFlashEmitTick;
            }
            if (!_flashEmitTimer.IsEnabled)
            {
                _flashEmitLastUtc = DateTime.UtcNow;
                _flashEmitCountdownMs = -1;
                _flashEmitTimer.Start();
            }
        }

        private static int ClampFlashInt(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private void OnFlashEmitTick(object? sender, EventArgs e)
        {
            if (_disposed) return;
            DateTime nowUtc = DateTime.UtcNow;
            double dtMs = (nowUtc - _flashEmitLastUtc).TotalMilliseconds;
            _flashEmitLastUtc = nowUtc;
            if (dtMs <= 0) return;
            if (dtMs > 500) dtMs = 500;
            // 统一按到期时间移除气泡（不依赖动画 Completed 事件，确保同屏数量能真正释放并持续发射）
            ExpireFlashBubbles(nowUtc);
            UpdateFlashBubbleVisuals(nowUtc);
            if (!_config.FlashEnabled || string.IsNullOrEmpty(_flashClipPath))
            {
                _flashEmitCountdownMs = -1;
                _flashPendingBirthMs.Clear();
                // 无存活气泡需要淡出时停止定时器，避免关闭气泡后 20ms 空转
                if (_flashAlive.Count == 0) try { _flashEmitTimer?.Stop(); } catch { }
                return;
            }
            double opacity = Math.Max(0, Math.Min(1.0, _config.FlashOpacityPercent / 100.0));
            if (opacity <= 0.001)
            {
                _flashEmitCountdownMs = -1;
                _flashPendingBirthMs.Clear();
                if (_flashAlive.Count == 0) try { _flashEmitTimer?.Stop(); } catch { }
                return;
            }
            int rate = ClampFlashInt(_config.FlashEmitRate, ConfigLimits.FlashEmitRateMin, ConfigLimits.FlashEmitRateMax);
            int randomPct = ClampFlashInt(_config.FlashEmitRandom, ConfigLimits.FlashEmitRandomMin, ConfigLimits.FlashEmitRandomMax);
            int emitCount = ClampFlashInt(_config.FlashEmitCount, ConfigLimits.FlashEmitCountMin, ConfigLimits.FlashEmitCountMax);
            // 持续发射不使用旧“气泡数量”作为同屏上限（那会让高速度/长时长时提前占满而停发），只保留 300 个的硬保护
            const int hardMaxConcurrent = 300;
            string key = rate + "|" + randomPct + "|" + emitCount + "|" + _config.FlashSpreadRadius + "|"
                + _config.FlashBubbleInitialSize + "|" + _config.FlashBubbleInitialRandom + "|" + _config.FlashBubbleFinalSize + "|" + _config.FlashExpandMs + "|"
                + _config.FlashFadeMs + "|" + _config.FlashBlur + "|" + _config.FlashOpacityPercent + "|" + _config.FlashMouseAvoidRadius;
            if (key != _flashEmitLogKey)
            {
                _flashEmitLogKey = key;
                _flashEmitCountdownMs = -1;
                _flashPendingBirthMs.Clear();
                _flashSpawnLogCounter = 0;
                _flashWaveLogCount = 0;
                Log.Info("气泡发射器 配置 速度=" + rate + "次/秒 发射随机值=" + randomPct + "% 气泡数量=" + emitCount + "个/次"
                    + " 半径=" + _config.FlashSpreadRadius + " 大小=" + _config.FlashBubbleInitialSize + "(" + _config.FlashBubbleInitialRandom + "%)->" + _config.FlashBubbleFinalSize
                    + " 扩散=" + _config.FlashExpandMs + "ms 淡出=" + _config.FlashFadeMs + "ms 模糊=" + _config.FlashBlur + " 透明=" + _config.FlashOpacityPercent + "%"
                    + " 鼠标避让=" + _config.FlashMouseAvoidRadius + "px"
                    + " 文件=" + Path.GetFileName(_flashClipPath));
            }
            double baseIntervalMs = 1000.0 / rate;
            if (_flashEmitCountdownMs < 0)
            {
                // 第一次出生加随机相位，避免所有气泡从同一时刻开始显得整齐
                double phase = 0.1 + RandomUnit() * 0.9;
                _flashEmitCountdownMs = baseIntervalMs * phase;
            }
            _flashEmitCountdownMs -= dtMs;
            int guard = 0;
            while (_flashEmitCountdownMs <= 0 && guard < 16)
            {
                double next = NextFlashWaveIntervalMs(baseIntervalMs, randomPct);
                double offsetWindowMs = next * (randomPct / 100.0);
                if (randomPct <= 0 || emitCount <= 1)
                {
                    // 发射随机值为 0：本次气泡数量全部在同一时刻一起出生
                    for (int k = 0; k < emitCount; k++)
                        _flashPendingBirthMs.Add(0.0);
                }
                else
                {
                    // 发射随机值越大：各气泡在本波间隔内的随机错开范围越大，避免同一刻齐发
                    for (int k = 0; k < emitCount; k++)
                        _flashPendingBirthMs.Add(RandomUnit() * offsetWindowMs);
                }
                if (_flashWaveLogCount < 12)
                {
                    _flashWaveLogCount++;
                    Log.Info("气泡发射波 #" + _flashWaveLogCount + " 间隔=" + next.ToString("0.#") + "ms 基础间隔=" + baseIntervalMs.ToString("0.#") + "ms 随机值=" + randomPct + "% 错开窗口=" + offsetWindowMs.ToString("0.#") + "ms 数量=" + emitCount);
                }
                _flashEmitCountdownMs += next;
                guard++;
            }
            for (int i = _flashPendingBirthMs.Count - 1; i >= 0; i--)
                _flashPendingBirthMs[i] -= dtMs;
            for (int i = _flashPendingBirthMs.Count - 1; i >= 0; i--)
            {
                if (_flashPendingBirthMs[i] > 0) continue;
                _flashPendingBirthMs.RemoveAt(i);
                if (_flashAlive.Count < hardMaxConcurrent)
                    SpawnContinuousBubble(_flashClipPath, opacity);
            }
        }

        /// <summary>
        /// 计算下一波发射间隔：随机值为 0 时严格等于基础间隔（均匀发射）；
        /// 随机值越大，越容易插入 2~16 倍的长停顿并用更短间隔补偿，使视觉上出现明显的成簇/停顿感，同时保持平均发射速度不变。
        /// </summary>
        private double NextFlashWaveIntervalMs(double baseIntervalMs, int randomPct)
        {
            if (randomPct <= 0) return baseIntervalMs;
            double r = randomPct / 100.0;
            double p = 0.10 * r;
            double next;
            if (RandomUnit() < p)
            {
                // 长间隔 2~16 倍（期望约 9 倍）
                next = baseIntervalMs * (2.0 + RandomUnit() * 14.0);
            }
            else
            {
                // 短间隔补偿，使总体期望仍为 1 倍基础间隔
                double shortFactor = (1.0 - p * 9.0) / (1.0 - p);
                if (shortFactor < 0.03) shortFactor = 0.03;
                next = baseIntervalMs * shortFactor;
            }
            return Math.Max(1.0, next);
        }

        private void ExpireFlashBubbles(DateTime nowUtc)
        {
            if (_flashAlive.Count == 0) return;
            for (int i = _flashAlive.Count - 1; i >= 0; i--)
            {
                if (nowUtc >= _flashAlive[i].ExpireUtc) _flashAlive.RemoveAt(i);
            }
            if (_flashAlive.Count == 0)
            {
                _flashHost.Visibility = Visibility.Collapsed;
                _flashHost.InvalidateVisual();
            }
        }

        /// <summary>
        /// 单层绘制所有存活气泡：每帧只触发一次 OnRender，不再为每个气泡维护 UIElement / Transform / BlurEffect。
        /// 模糊半径大于 0 时用少量同心层叠画近似柔边，避免 WPF 全窗口 BlurEffect 的高昂开销。
        /// </summary>
        private void DrawFlashBubbles(DrawingContext dc)
        {
            double blur = Math.Max(0, _config.FlashBlur);
            for (int i = 0; i < _flashAlive.Count; i++)
            {
                var st = _flashAlive[i];
                if (st.DrawOpacity <= 0.002 || st.DrawRadius <= 0.05) continue;
                var center = new Point(st.DrawX, st.DrawY);
                if (blur <= 0.01)
                {
                    dc.PushOpacity(st.DrawOpacity);
                    dc.DrawEllipse(Brushes.White, null, center, st.DrawRadius, st.DrawRadius);
                    dc.Pop();
                    continue;
                }
                const int layers = 5;
                double outerRadius = st.DrawRadius + blur;
                double innerRadius = Math.Max(0.1, st.DrawRadius - blur * 0.5);
                double layerOpacity = 1.0 - Math.Pow(Math.Max(0.0, 1.0 - st.DrawOpacity), 1.0 / layers);
                for (int k = 0; k < layers; k++)
                {
                    double radius = outerRadius + (innerRadius - outerRadius) * (k / (double)(layers - 1));
                    if (radius <= 0.05) continue;
                    dc.PushOpacity(layerOpacity);
                    dc.DrawEllipse(Brushes.White, null, center, radius, radius);
                    dc.Pop();
                }
            }
        }

        /// <summary>更新气泡避让所用的鼠标布局坐标；拖拽桌面图标等提前返回的流程也可直接调用。</summary>
        public void UpdateFlashPointer(int screenX, int screenY, bool hasMouse)
        {
            _lastMouseOnThisScreen = hasMouse
                && screenX >= _bounds.X && screenX < _bounds.Right
                && screenY >= _bounds.Y && screenY < _bounds.Bottom;
            if (_lastMouseOnThisScreen)
            {
                double layoutW = _root.ActualWidth > 0 ? _root.ActualWidth : _bounds.Width;
                double layoutH = _root.ActualHeight > 0 ? _root.ActualHeight : _bounds.Height;
                _lastMouseLayoutX = (screenX - _bounds.X) * (layoutW / Math.Max(1, _bounds.Width));
                _lastMouseLayoutY = (screenY - _bounds.Y) * (layoutH / Math.Max(1, _bounds.Height));
            }
        }

        /// <summary>
        /// 统一刷新所有现有气泡的位移、缩放、透明度与鼠标避让（逐帧解析计算，替代每气泡 5 组 WPF 动画时钟，降低 UI 线程与合成开销）。
        /// </summary>
        private void UpdateFlashBubbleVisuals(DateTime nowUtc)
        {
            if (_flashAlive.Count == 0) return;
            double avoidRadius = ClampFlashInt(_config.FlashMouseAvoidRadius, ConfigLimits.FlashMouseAvoidRadiusMin, ConfigLimits.FlashMouseAvoidRadiusMax);
            bool mouseAvoid = _lastMouseOnThisScreen && avoidRadius > 0.5;
            double avoidRadiusSq = avoidRadius * avoidRadius;
            const double pushStrength = 0.85;
            const double smooth = 0.35;
            for (int i = 0; i < _flashAlive.Count; i++)
            {
                var st = _flashAlive[i];
                double elapsed = (nowUtc - st.StartUtc).TotalMilliseconds;
                double t = elapsed <= 0 ? 0 : (elapsed >= st.TotalMs ? 1 : elapsed / st.TotalMs);
                // 与原先 CubicEase(EaseOut) 一致的缓出：1-(1-t)^3
                double inv = 1.0 - t;
                double eased = 1.0 - inv * inv * inv;
                double baseX = st.StartX + st.DeltaX * eased;
                double baseY = st.StartY + st.DeltaY * eased;

                // 透明度关键帧：0 -> 峰值（扩散前 35%，QuadraticEaseOut）-> 保持到扩散结束 -> 0（淡出阶段 QuadraticEaseIn）
                double op;
                double riseMs = st.ExpandMs * 0.35;
                if (elapsed <= 0) op = 0;
                else if (elapsed < riseMs)
                {
                    double rt = elapsed / Math.Max(1.0, riseMs);
                    double re = 1.0 - (1.0 - rt) * (1.0 - rt);
                    op = st.PeakOpacity * re;
                }
                else if (elapsed <= st.ExpandMs) op = st.PeakOpacity;
                else if (elapsed >= st.TotalMs) op = 0;
                else
                {
                    double ft = (elapsed - st.ExpandMs) / Math.Max(1.0, st.TotalMs - st.ExpandMs);
                    op = st.PeakOpacity * (1.0 - ft * ft);
                }

                double targetX = 0, targetY = 0;
                if (mouseAvoid)
                {
                    // 当前基础位置（沿轮廓法线的位移）+ 当前避让偏移
                    double bx = baseX + st.AvoidX;
                    double by = baseY + st.AvoidY;
                    double dx = bx - _lastMouseLayoutX;
                    double dy = by - _lastMouseLayoutY;
                    double distSq = dx * dx + dy * dy;
                    if (distSq < avoidRadiusSq)
                    {
                        double dist = Math.Sqrt(distSq);
                        double nx, ny;
                        if (dist > 0.5)
                        {
                            nx = dx / dist;
                            ny = dy / dist;
                        }
                        else
                        {
                            // 正好压在鼠标中心时沿用当前避让方向，否则默认向上
                            double prevLen = Math.Sqrt(st.AvoidX * st.AvoidX + st.AvoidY * st.AvoidY);
                            if (prevLen > 0.5) { nx = st.AvoidX / prevLen; ny = st.AvoidY / prevLen; }
                            else { nx = 0; ny = -1; }
                        }
                        double push = (avoidRadius - dist) * pushStrength;
                        targetX = nx * push;
                        targetY = ny * push;
                    }
                }
                if (targetX != 0 || targetY != 0 || st.AvoidX != 0 || st.AvoidY != 0)
                {
                    st.AvoidX += (targetX - st.AvoidX) * smooth;
                    st.AvoidY += (targetY - st.AvoidY) * smooth;
                    if (Math.Abs(st.AvoidX) < 0.01 && targetX == 0) st.AvoidX = 0;
                    if (Math.Abs(st.AvoidY) < 0.01 && targetY == 0) st.AvoidY = 0;
                }
                double diameter = st.InitialSize + (st.FinalSize - st.InitialSize) * eased;
                st.DrawX = baseX + st.AvoidX;
                st.DrawY = baseY + st.AvoidY;
                st.DrawRadius = diameter * 0.5;
                st.DrawOpacity = op;
            }
            _flashHost.InvalidateVisual();
        }

        private void SpawnContinuousBubble(string clipPath, double peakOpacity)
        {
            if (_disposed || string.IsNullOrEmpty(clipPath)) return;
            int expandMs = Math.Max(50, _config.FlashExpandMs);
            int fadeMs = Math.Max(50, _config.FlashFadeMs);
            int totalMs = expandMs + fadeMs;
            double spread = Math.Max(ConfigLimits.FlashSpreadRadiusMin, _config.FlashSpreadRadius);
            double baseInitialSize = Math.Max(ConfigLimits.FlashBubbleInitialSizeMin, _config.FlashBubbleInitialSize);
            int initialRandomPct = ClampFlashInt(_config.FlashBubbleInitialRandom, ConfigLimits.FlashBubbleInitialRandomMin, ConfigLimits.FlashBubbleInitialRandomMax);
            double initialSize = baseInitialSize;
            if (initialRandomPct > 0)
            {
                // 出生大小随机值：围绕初始大小上下浮动，分别乘以 (1 - 随机值%) ~ (1 + 随机值%)
                double factor = 1.0 + (RandomUnit() * 2.0 - 1.0) * (initialRandomPct / 100.0);
                initialSize = baseInitialSize * factor;
                if (initialSize < 1.0) initialSize = 1.0;
            }
            double finalSize = Math.Max(ConfigLimits.FlashBubbleFinalSizeMin, _config.FlashBubbleFinalSize);

            SilhouetteMaskInfo? silhouette = null;
            if (!IsVideoFile(clipPath))
            {
                // 轮廓遮罩在线程池预生成：未就绪时直接跳过本次出生，避免在 UI 线程同步解码导致互动卡顿
                if (!SilhouetteMaskCache.TryGetReady(clipPath, out silhouette)) return;
            }
            // 注意：Canvas 坐标使用 WPF 布局单位（DIP），必须用 _root 实际尺寸而不是物理像素 _bounds，否则高分屏下会整体偏移
            double screenW = _root.ActualWidth > 0 ? _root.ActualWidth : _bounds.Width;
            double screenH = _root.ActualHeight > 0 ? _root.ActualHeight : _bounds.Height;
            double aspect = silhouette != null && silhouette.Aspect > 0.01 ? silhouette.Aspect : screenW / Math.Max(1.0, screenH);
            double coverScale = Math.Max(screenW / aspect, screenH);
            double shownW = aspect * coverScale;
            double shownH = coverScale;
            double offsetX = (screenW - shownW) / 2.0 + _characterShift.X;
            double offsetY = (screenH - shownH) / 2.0;
            var contour = silhouette != null ? silhouette.Contour : null;
            bool useContour = contour != null && contour.Length > 0;

            double startX, startY, dirX, dirY;
            ContourPoint p = default;
            if (useContour)
            {
                // 每次从轮廓线随机位置出生，方向沿该处轮廓曲线外法线
                var points = contour!;
                int idx = (int)(RandomUnit() * points.Length);
                if (idx >= points.Length) idx = points.Length - 1;
                if (idx < 0) idx = 0;
                p = points[idx];
                startX = offsetX + p.U * shownW;
                startY = offsetY + p.V * shownH;
                dirX = p.Nx;
                dirY = p.Ny;
            }
            else
            {
                double angle = RandomUnit() * Math.PI * 2.0;
                dirX = Math.Cos(angle);
                dirY = Math.Sin(angle);
                startX = screenW * 0.5 + _characterShift.X + dirX * screenW * 0.16;
                startY = screenH * 0.5 + dirY * screenH * 0.32;
            }
            double deltaX = dirX * spread;
            double deltaY = dirY * spread;

            _flashHost.Visibility = Visibility.Visible;
            DateTime startUtc = DateTime.UtcNow;
            _flashAlive.Add(new FlashBubbleState(startX, startY, deltaX, deltaY, initialSize, finalSize,
                peakOpacity, totalMs, expandMs, startUtc, startUtc.AddMilliseconds(totalMs + 40)));

            _flashSpawnLogCounter++;
            if (_flashSpawnLogCounter <= 3 || _flashSpawnLogCounter % 20 == 0)
            {
                Log.Info("气泡发射 #" + _flashSpawnLogCounter
                    + (useContour
                        ? " UV=" + p.U.ToString("0.000") + "," + p.V.ToString("0.000") + " N=" + p.Nx.ToString("0.000") + "," + p.Ny.ToString("0.000")
                        : " fallback")
                    + " S=" + startX.ToString("0.#") + "," + startY.ToString("0.#")
                    + " D=" + deltaX.ToString("0.#") + "," + deltaY.ToString("0.#")
                    + " 大小=" + initialSize.ToString("0.#") + "->" + finalSize.ToString("0")
                    + " 出生随机=" + initialRandomPct + "%"
                    + " 半径=" + spread.ToString("0") + "px/" + totalMs + "ms 文件=" + Path.GetFileName(clipPath));
            }
        }

        private void HideInactiveLayers()
        {
            if (_disposed) return;
            // 当前图层还在淡入（未到完全不透明）时不要收起旧图层，否则会透出背景闪一下
            if (_currentLayer >= 0)
            {
                var cur = _layers[_currentLayer];
                if (cur.Host.Visibility == Visibility.Visible && cur.Host.Opacity < 0.999)
                {
                    _hideTimer.Interval = TimeSpan.FromMilliseconds(80);
                    _hideTimer.Start();
                    return;
                }
            }
            for (int i = 0; i < _layers.Length; i++)
            {
                if (i == _currentLayer || i == _loadingLayer) continue;
                var layer = _layers[i];
                if (layer.IsActive || layer.Host.Visibility == Visibility.Visible)
                    ResetLayer(layer);
            }
        }

        private void ResetLayer(Layer layer)
        {
            layer.IsActive = false;
            layer.LoadToken = 0;
            try
            {
                layer.VideoElement.Stop();
                layer.VideoElement.Close();
                layer.VideoElement.Source = null;
            }
            catch { }
            layer.VideoElement.Visibility = Visibility.Collapsed;
            layer.Picture.Source = null;
            layer.Picture.Visibility = Visibility.Collapsed;

            layer.Host.BeginAnimation(UIElement.OpacityProperty, null);
            layer.Host.Opacity = 0;
            layer.Host.Visibility = Visibility.Collapsed;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _imageTimer.Stop(); _hideTimer.Stop(); _gazeTimer.Stop(); _gazeIdleTimer.Stop(); _gazeDwellTimer.Stop();
                _idleSwitchTimer.Stop(); _flashEmitTimer?.Stop(); _restTimer?.Stop(); _crossScreenPhaseTimer?.Stop(); _listenTimer?.Stop();
            }
            catch { }
            DisposeListen();
            DisposeActionSounds();
            foreach (var layer in _layers)
            {
                try { ResetLayer(layer); } catch { }
            }
            try { _source.Dispose(); } catch { }
        }
    }
}
