#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace YiKouTianYa.Saver
{
    // 设置窗口「动作」标签页：每个动作一条独立时间轴（25帧/秒），可调总时长（秒）、逐帧停留（帧）并预览播放
    internal sealed partial class SettingsWindow
    {
        private sealed class ActionEditState
        {
            public string Kind = ""; // startup / idle
            public int DefIndex = -1;
            public string Name = "";
            public string Next = "";
            public string StaticPath = "";
            public int FrameMs; // 无 durationMs 时的兜底帧时长
            public int DurationFrames;
            public List<string> Frames = new List<string>();
            public List<int> HoldFrames = new List<int>();
            public Func<string, int>? Weight;
            public bool Disabled;
            public string InteractionKey = "";
            public TextBlock? ListText;
            public Button? ListToggleButton;
            public bool IsInteraction => string.Equals(Kind, "interaction", StringComparison.Ordinal);
            public int DurationMs => ActionTimeline.FramesToMs(DurationFrames);
        }

        private static readonly Color[] BlockColors =
        {
            Color.FromRgb(219, 234, 254),
            Color.FromRgb(224, 242, 254),
            Color.FromRgb(237, 233, 254),
            Color.FromRgb(220, 252, 231),
            Color.FromRgb(254, 243, 199),
            Color.FromRgb(255, 237, 213)
        };
        private static readonly Brush BlockSelectedBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235));
        private static readonly Brush BlockSelectedBg = new SolidColorBrush(Color.FromRgb(191, 219, 254));
        private static readonly Brush BlockBorderBrush = new SolidColorBrush(Color.FromRgb(147, 197, 253));
        private static readonly Brush RulerLineBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        private static readonly JavaScriptSerializer ActionJson = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private TabItem? _actionsTabItem;
        private bool _actionsTabBuilt;
        private ListBox _actionListBox = new ListBox();
        private readonly List<ActionEditState> _actionEdits = new List<ActionEditState>();
        // 已从列表删除、待保存时真正移出 actions.json 的动作（支持“删除”直接移除）
        private readonly List<ActionEditState> _removedActionEdits = new List<ActionEditState>();
        private ActionManifest _actionsManifest = new ActionManifest();
        private string _actionsMediaDir = "";

        private TextBlock _actionTitleText = new TextBlock();
        private TextBox _actionDurationBox = new TextBox();
        private TextBlock _actionSummaryText = new TextBlock();
        private Button _previewButton = new Button();
        private ComboBox _actionScreenBox = new ComboBox();
        private Button _debugButton = new Button();
        private readonly DebugPipeClient _actionDebugPipe = new DebugPipeClient();
        private bool _actionDebugActive;
        private DebugScreen? _actionDebugScreen;
        private Slider _timelineSlider = new Slider();
        private bool _suppressSlider;
        private Rectangle? _playheadLine;
        private Rectangle? _playheadCap;
        private Canvas _timelineCanvas = new Canvas();
        private ScrollViewer _timelineScroll = new ScrollViewer();
        private readonly List<Border> _frameBlocks = new List<Border>();
        private readonly List<TextBlock> _frameHoldTexts = new List<TextBlock>();
        private double _timelineWidth = 620;
        private double[] _frameStartPx = new double[0];
        private double[] _frameEndPx = new double[0];
        private int _selectedFrameIndex = -1;
        private int _dragBoundaryIndex = -1;
        private Point _dragStartPoint;
        private int[] _dragStartHolds = new int[0];
        private bool _suppressActionSelection;

        private readonly DispatcherTimer _previewTimer = new DispatcherTimer();
        private bool _previewPlaying;
        private int _previewReturnFrameIndex = -1;

        private Image _framePreviewImage = new Image();
        private TextBlock _frameNameDetail = new TextBlock();
        private TextBlock _frameTimeDetail = new TextBlock();
        private TextBox _frameHoldBox = new TextBox();
        private Button _frameHoldApplyButton = new Button();
        private readonly Dictionary<string, BitmapImage?> _thumbCache = new Dictionary<string, BitmapImage?>(StringComparer.OrdinalIgnoreCase);

        private FrameworkElement BuildActionsTab()
        {
            var grid = new Grid { Margin = new Thickness(12, 12, 12, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(292) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var left = new DockPanel();
            var leftTitle = new TextBlock
            {
                Text = "动作列表",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 0, 8)
            };
            DockPanel.SetDock(leftTitle, Dock.Top);
            left.Children.Add(leftTitle);
            _actionListBox = new ListBox
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                Background = Brushes.White,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            _actionListBox.SelectionChanged += (s, e) =>
            {
                if (!_suppressActionSelection) OnActionSelectionChanged();
            };
            left.Children.Add(_actionListBox);
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var sep = new Border { Background = new SolidColorBrush(Color.FromRgb(226, 232, 240)) };
            Grid.SetColumn(sep, 1);
            grid.Children.Add(sep);

            var right = new Grid();
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            // 顶部工具栏：动作名 + 总时长（秒）+ 屏幕/调试 + 播放 + 恢复默认
            var bar = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _actionTitleText = new TextBlock
            {
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            };
            bar.Children.Add(_actionTitleText);
            bar.Children.Add(new TextBlock
            {
                Text = "总时长",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 6, 0)
            });
            _actionDurationBox.Width = 68;
            _actionDurationBox.Height = 30;
            _actionDurationBox.HorizontalContentAlignment = HorizontalAlignment.Center;
            _actionDurationBox.VerticalContentAlignment = VerticalAlignment.Center;
            _actionDurationBox.Margin = new Thickness(0, 0, 4, 0);
            bar.Children.Add(_actionDurationBox);
            bar.Children.Add(new TextBlock
            {
                Text = "秒",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 10, 0)
            });
            var applyDurationBtn = MakeButton("应用");
            applyDurationBtn.Height = 30;
            applyDurationBtn.MinWidth = 54;
            applyDurationBtn.Margin = new Thickness(0, 0, 8, 0);
            applyDurationBtn.Click += (s, e) => ApplyActionDuration();
            bar.Children.Add(applyDurationBtn);
            bar.Children.Add(new TextBlock
            {
                Text = "屏幕",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 4, 0)
            });
            _actionScreenBox.Width = 150;
            _actionScreenBox.Height = 30;
            _actionScreenBox.VerticalContentAlignment = VerticalAlignment.Center;
            _actionScreenBox.DisplayMemberPath = "Label";
            _actionScreenBox.Margin = new Thickness(0, 0, 6, 0);
            bar.Children.Add(_actionScreenBox);
            _debugButton = MakeButton("调试");
            _debugButton.Height = 30;
            _debugButton.MinWidth = 58;
            _debugButton.Margin = new Thickness(0, 0, 8, 0);
            _debugButton.Click += (s, e) => ToggleActionDebug();
            bar.Children.Add(_debugButton);
            _previewButton = MakeButton("▶ 播放");
            _previewButton.Height = 30;
            _previewButton.MinWidth = 72;
            _previewButton.Margin = new Thickness(0, 0, 8, 0);
            _previewButton.Click += (s, e) => ToggleActionPreview();
            bar.Children.Add(_previewButton);
            var resetBtn = MakeButton("恢复默认");
            resetBtn.Height = 30;
            resetBtn.MinWidth = 72;
            resetBtn.Click += (s, e) => ResetActionTimeline();
            bar.Children.Add(resetBtn);
            Grid.SetRow(bar, 0);
            right.Children.Add(bar);

            // 说明与静态/接续提示
            var info = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            _actionSummaryText = new TextBlock
            {
                FontSize = 12,
                Foreground = LabelBrush,
                TextWrapping = TextWrapping.Wrap
            };
            info.Children.Add(_actionSummaryText);
            info.Children.Add(new TextBlock
            {
                Text = "时间轴按 25 帧/秒：总时长以秒为单位，帧停留以帧为单位。拖动帧块边界调整相邻两帧，点选帧块可输入精确帧数；修改总时长会按原比例缩放整条时间轴。",
                FontSize = 11,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetRow(info, 1);
            right.Children.Add(info);

            // 时间轴
            var timelineBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 8, 0, 10)
            };
            _timelineCanvas = new Canvas
            {
                Height = 116,
                Background = Brushes.Transparent,
                ClipToBounds = false
            };
            _timelineCanvas.MouseDown += TimelineCanvas_MouseDown;
            _timelineCanvas.MouseMove += TimelineCanvas_MouseMove;
            _timelineCanvas.MouseUp += TimelineCanvas_MouseUp;
            _timelineCanvas.MouseLeave += TimelineCanvas_MouseLeave;
            _timelineSlider = new Slider
            {
                Minimum = 0,
                Maximum = 0,
                SmallChange = 1,
                LargeChange = 1,
                Height = 22,
                // 与时间轴同宽并左右各外扩半个滑块宽度，使滑块圆心精确落在红色播放轴像素位置
                Margin = new Thickness(-6, 4, -6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsMoveToPointEnabled = true,
                IsEnabled = false
            };
            _timelineSlider.ValueChanged += TimelineSlider_ValueChanged;
            // 时间轴与滑块放在同一个横向滚动容器里，滚动时保持上下对齐
            var timelineStack = new StackPanel { Orientation = Orientation.Vertical };
            timelineStack.Children.Add(_timelineCanvas);
            timelineStack.Children.Add(_timelineSlider);
            _timelineScroll = new ScrollViewer
            {
                Content = timelineStack,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Height = 162
            };
            var timelineContent = new StackPanel();
            timelineContent.Children.Add(_timelineScroll);
            timelineBorder.Child = timelineContent;
            Grid.SetRow(timelineBorder, 2);
            right.Children.Add(timelineBorder);

            // 选中帧详情
            var detailBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var detailGrid = new Grid();
            detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _framePreviewImage.Width = 220;
            _framePreviewImage.Height = 124;
            _framePreviewImage.Stretch = Stretch.Uniform;
            _framePreviewImage.HorizontalAlignment = HorizontalAlignment.Left;
            _framePreviewImage.VerticalAlignment = VerticalAlignment.Top;
            _framePreviewImage.Margin = new Thickness(0, 0, 14, 0);
            detailGrid.Children.Add(_framePreviewImage);

            var detailInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            _frameNameDetail = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                TextWrapping = TextWrapping.Wrap
            };
            detailInfo.Children.Add(_frameNameDetail);
            _frameTimeDetail = new TextBlock
            {
                FontSize = 11,
                Foreground = MutedBrush,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            detailInfo.Children.Add(_frameTimeDetail);
            var holdRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            holdRow.Children.Add(new TextBlock
            {
                Text = "停留",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 6, 0)
            });
            _frameHoldBox.Width = 64;
            _frameHoldBox.Height = 30;
            _frameHoldBox.HorizontalContentAlignment = HorizontalAlignment.Center;
            _frameHoldBox.VerticalContentAlignment = VerticalAlignment.Center;
            _frameHoldBox.Margin = new Thickness(0, 0, 4, 0);
            holdRow.Children.Add(_frameHoldBox);
            holdRow.Children.Add(new TextBlock
            {
                Text = "帧",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 10, 0)
            });
            _frameHoldApplyButton = MakeButton("应用");
            _frameHoldApplyButton.Height = 30;
            _frameHoldApplyButton.MinWidth = 54;
            _frameHoldApplyButton.Margin = new Thickness(0, 0, 10, 0);
            _frameHoldApplyButton.Click += (s, e) => ApplySelectedFrameHold();
            holdRow.Children.Add(_frameHoldApplyButton);
            holdRow.Children.Add(new TextBlock
            {
                Text = "修改后相邻帧自动补偿，总时长不变（最小 1 帧）",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            detailInfo.Children.Add(holdRow);
            Grid.SetColumn(detailInfo, 1);
            detailGrid.Children.Add(detailInfo);
            detailBorder.Child = detailGrid;
            Grid.SetRow(detailBorder, 3);
            right.Children.Add(detailBorder);

            _previewTimer.Tick += (s, e) => OnPreviewTick();
            FillScreenCombo(_actionScreenBox);
            _actionScreenBox.SelectionChanged += (s, e) => OnActionDebugScreenChanged();
            return grid;
        }

        // ===== 屏幕选择与调试同步 =====

        private static void FillScreenCombo(ComboBox box)
        {
            string prevToken = (box.SelectedItem as DebugScreen)?.BoundsToken ?? "";
            var screens = DebugScreenList.All();
            box.Items.Clear();
            int selected = 0;
            for (int i = 0; i < screens.Count; i++)
            {
                box.Items.Add(screens[i]);
                if (prevToken.Length > 0 && screens[i].BoundsToken == prevToken) selected = i;
            }
            box.SelectedIndex = screens.Count > 0 ? selected : -1;
        }

        private static DebugScreen? SelectedDebugScreen(ComboBox box) => box.SelectedItem as DebugScreen;

        private void OnActionDebugScreenChanged()
        {
            if (!_actionDebugActive) return;
            var old = _actionDebugScreen;
            var cur = SelectedDebugScreen(_actionScreenBox);
            if (old != null && (cur == null || old.BoundsToken != cur.BoundsToken))
                _actionDebugPipe.SendStop(old);
            _actionDebugScreen = cur;
            if (cur != null) ApplyActionDebugFrame();
        }

        private void ToggleActionDebug()
        {
            if (_actionDebugActive)
            {
                StopActionDebug();
                return;
            }
            var st = CurrentAction();
            if (st == null || st.Frames.Count == 0) return;
            var screen = SelectedDebugScreen(_actionScreenBox);
            if (screen == null)
            {
                MessageBox.Show(this, "没有可用的显示器。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _actionDebugActive = true;
            _actionDebugScreen = screen;
            if (_debugButton != null) _debugButton.Content = "停止调试";
            if (_selectedFrameIndex < 0 || _selectedFrameIndex >= st.Frames.Count) _selectedFrameIndex = 0;
            ApplyTimelineGeometry();
            ApplyActionDebugFrame();
            Log.Info("动作调试开始 screen=" + screen.BoundsToken + " action=" + st.Name);
        }

        private void ApplyActionDebugFrame()
        {
            if (!_actionDebugActive || _actionDebugScreen == null) return;
            var st = CurrentAction();
            if (st == null || st.Frames.Count == 0) return;
            int idx = _selectedFrameIndex;
            if (idx < 0 || idx >= st.Frames.Count) idx = 0;
            _actionDebugPipe.SendShow(_actionDebugScreen, st.Frames[idx]);
        }

        private void SyncActionDebug() => ApplyActionDebugFrame();

        private void StopActionDebug()
        {
            if (!_actionDebugActive) return;
            _actionDebugActive = false;
            var screen = _actionDebugScreen;
            _actionDebugScreen = null;
            if (_debugButton != null) _debugButton.Content = "调试";
            if (screen != null) _actionDebugPipe.SendStop(screen);
            Log.Info("动作调试停止");
        }

        private void StopAllDebug()
        {
            StopActionDebug();
            StopAllGazeDebug();
            try { _actionDebugPipe.Dispose(); } catch { }
        }

        // ===== 读取 actions.json 并构建各动作编辑状态 =====

        private void LoadActionTimelineData()
        {
            StopActionPreview(false);
            _actionEdits.Clear();
            _removedActionEdits.Clear();
            _thumbCache.Clear();
            _selectedFrameIndex = -1;
            _dragBoundaryIndex = -1;
            try { _actionsMediaDir = ConfigStore.Load().ResolveMediaDir(); }
            catch { _actionsMediaDir = AppPaths.DefaultMediaDir; }
            _actionsManifest = ActionManifest.Load(_actionsMediaDir);

            if (_actionsManifest.Exists)
            {
                string staticPath = _actionsManifest.Resolve(_actionsManifest.IdleStatic);
                var startupFrames = ActionTimeline.TimelineFrames(_actionsManifest.ResolveList(_actionsManifest.Startup), "");
                if (startupFrames.Count > 0)
                {
                    int frameMs = _actionsManifest.Timings.StartupWaveFrameMs;
                    var explicitHolds = _actionsManifest.ResolveStartupFrameHolds();
                    var resolved = ActionTimeline.Resolve(startupFrames, explicitHolds, _actionsManifest.Timings.StartupDurationMs, frameMs, f => frameMs);
                    var holdFrames = resolved.Select(x => ActionTimeline.MsToFrames(x.HoldMs)).ToList();
                    _actionEdits.Add(new ActionEditState
                    {
                        Kind = "startup",
                        Name = "启动摆手",
                        Disabled = _actionsManifest.StartupDisabled,
                        DurationFrames = holdFrames.Sum(),
                        FrameMs = frameMs,
                        Frames = startupFrames,
                        HoldFrames = holdFrames,
                        Weight = f => frameMs
                    });
                }

                var defs = _actionsManifest.ResolveIdleActions();
                var weight = ActionTimeline.BuildIdleWeight(_actionsManifest, _actionsMediaDir);
                for (int i = 0; i < defs.Count; i++)
                {
                    var def = defs[i];
                    if (def.Frames.Count == 0) continue;
                    var timeline = ActionTimeline.TimelineFrames(def.Frames, staticPath);
                    if (timeline.Count == 0) continue;
                    var resolved = ActionTimeline.Resolve(timeline, def.FrameHolds, def.DurationMs, def.FrameMs, weight);
                    var holdFrames = resolved.Select(x => ActionTimeline.MsToFrames(x.HoldMs)).ToList();
                    _actionEdits.Add(new ActionEditState
                    {
                        Kind = "idle",
                        DefIndex = i,
                        Name = string.IsNullOrEmpty(def.Name) ? ("动作" + (i + 1)) : def.Name,
                        Disabled = def.Disabled,
                        Next = def.Next,
                        StaticPath = staticPath,
                        DurationFrames = holdFrames.Sum(),
                        FrameMs = def.FrameMs,
                        Frames = timeline,
                        HoldFrames = holdFrames,
                        Weight = weight
                    });
                }
                AddInteractionActionEdits(staticPath);
            }
            RefreshActionList();
        }

        private static List<string> SortedFiles(string dir, string pattern)
        {
            try
            {
                if (!Directory.Exists(dir)) return new List<string>();
                return Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly)
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch { return new List<string>(); }
        }

        /// <summary>跨屏注视九视角预览帧：实验室有效视角用 gaze_cross，其余回退 gaze_think；正面用托腮主画面。</summary>
        private List<string> ResolveCrossGazePreviewFrames(string staticPath)
        {
            var frames = new List<string>();
            string[] keys = { "a11", "a13", "a15", "a09", "", "a01", "a07", "a05", "a03" };
            var validCross = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a07", "a09", "a11", "a13" };
            foreach (string key in keys)
            {
                if (key.Length == 0)
                {
                    if (staticPath.Length > 0 && File.Exists(staticPath)) frames.Add(staticPath);
                    continue;
                }
                string found = "";
                if (validCross.Contains(key))
                    found = SortedFiles(Path.Combine(_actionsMediaDir, "gaze_cross"), "gaze_" + key + "_x*.png").FirstOrDefault() ?? "";
                if (found.Length == 0)
                    found = SortedFiles(Path.Combine(_actionsMediaDir, "gaze_think"), "gaze_" + key + "_x*.png").FirstOrDefault() ?? "";
                if (found.Length > 0 && File.Exists(found)) frames.Add(found);
            }
            return frames;
        }

        private void AddInteractionActionEdits(string staticPath)
        {
            if (_actionsManifest == null || !_actionsManifest.Exists) return;
            string frownDir = Path.Combine(_actionsMediaDir, "frown");
            var frownExpr = new List<string>();
            foreach (string name in new[] { "frown_02.png", "frown_mild.png", "mouth_press.png" })
            {
                string p = Path.Combine(frownDir, name);
                if (File.Exists(p)) frownExpr.Add(p);
            }
            var defs = new (string Key, string Name, List<string> Frames)[]
            {
                (ActionManifest.InteractionCrossGaze, "跨屏注视", ResolveCrossGazePreviewFrames(staticPath)),
                (ActionManifest.InteractionDragGaze, "拖拽图标注视", SortedFiles(Path.Combine(_actionsMediaDir, "gaze_drag"), "drag_*.png")),
                (ActionManifest.InteractionDragFrown, "拖拽皱眉", SortedFiles(Path.Combine(_actionsMediaDir, "frown_drag"), "frown_drag_*.png")),
                (ActionManifest.InteractionFrownExpressions, "皱眉/抿嘴表情", frownExpr)
            };
            foreach (var d in defs)
            {
                var flags = _actionsManifest.Interactions != null ? _actionsManifest.Interactions.Get(d.Key) : new InteractionActionFlags();
                if (flags.Deleted) continue;
                if (d.Frames.Count == 0) continue;
                var holds = Enumerable.Repeat(ActionTimeline.MinHoldFrames, d.Frames.Count).ToList();
                _actionEdits.Add(new ActionEditState
                {
                    Kind = "interaction",
                    InteractionKey = d.Key,
                    Name = d.Name,
                    Disabled = flags.Disabled,
                    StaticPath = staticPath,
                    FrameMs = 1,
                    Frames = new List<string>(d.Frames),
                    HoldFrames = holds,
                    DurationFrames = holds.Sum()
                });
            }
        }

        private ListBoxItem BuildActionListRow(ActionEditState st)
        {
            var text = new TextBlock
            {
                Text = FormatActionListItem(st),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = st.Disabled ? MutedBrush : LabelBrush,
                FontWeight = st.Disabled ? FontWeights.Normal : FontWeights.SemiBold
            };
            var toggle = MakeButton(st.Disabled ? "启用" : "停用");
            toggle.Height = 24;
            toggle.MinWidth = 42;
            toggle.Padding = new Thickness(6, 0, 6, 0);
            toggle.FontSize = 11;
            toggle.Margin = new Thickness(0, 0, 4, 0);
            toggle.Click += (s, e) =>
            {
                st.Disabled = !st.Disabled;
                UpdateSelectedActionListItem(st);
                if (ReferenceEquals(st, CurrentAction())) UpdateActionSummary(st);
            };
            var del = MakeButton("删除");
            del.Height = 24;
            del.MinWidth = 42;
            del.Padding = new Thickness(6, 0, 6, 0);
            del.FontSize = 11;
            del.Click += (s, e) => DeleteAction(st);

            var row = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = st.Name };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(text);
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            Grid.SetColumn(del, 2);
            row.Children.Add(del);

            st.ListText = text;
            st.ListToggleButton = toggle;
            var item = new ListBoxItem
            {
                Content = row,
                Padding = new Thickness(4, 2, 4, 2),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            return item;
        }

        private void DeleteAction(ActionEditState st)
        {
            StopActionPreview(false);
            _removedActionEdits.Add(st);
            int idx = _actionEdits.IndexOf(st);
            if (idx >= 0) _actionEdits.RemoveAt(idx);
            RefreshActionList(idx >= 0 ? Math.Min(idx, _actionEdits.Count - 1) : 0);
            Log.Info("动作列表已删除（点保存/应用后写入）：" + st.Name);
        }

        private void RefreshActionList(int selectIndex = 0)
        {
            _suppressActionSelection = true;
            _actionListBox.Items.Clear();
            foreach (var st in _actionEdits)
            {
                _actionListBox.Items.Add(BuildActionListRow(st));
            }
            _suppressActionSelection = false;
            if (_actionListBox.Items.Count > 0)
            {
                int idx = Math.Max(0, Math.Min(selectIndex, _actionListBox.Items.Count - 1));
                _actionListBox.SelectedIndex = idx;
                OnActionSelectionChanged();
            }
            else
            {
                _actionTitleText.Text = "动作";
                _actionSummaryText.Text = "当前素材目录没有可编辑的动作（缺少 actions.json 或动作组为空）。";
                _actionDurationBox.Text = "";
                _timelineCanvas.Children.Clear();
                _frameBlocks.Clear();
                _frameHoldTexts.Clear();
                if (_timelineSlider != null) { _suppressSlider = true; _timelineSlider.Maximum = 0; _timelineSlider.Value = 0; _timelineSlider.IsEnabled = false; _suppressSlider = false; }
                UpdateFrameDetail();
            }
            FillScreenCombo(_actionScreenBox);
        }

        private static string FormatActionListItem(ActionEditState st)
        {
            string disabledTag = st.Disabled ? " [已停用]" : "";
            if (st.IsInteraction)
                return st.Name + "（" + st.Frames.Count + "帧）" + disabledTag;
            double seconds = st.DurationFrames / (double)ActionTimeline.Fps;
            return st.Name + "（" + st.Frames.Count + "帧 / " + seconds.ToString("0.##", CultureInfo.InvariantCulture) + "s）" + disabledTag;
        }

        private static string FormatSeconds(int frames)
            => (frames / (double)ActionTimeline.Fps).ToString("0.##", CultureInfo.InvariantCulture);

        private void UpdateSelectedActionListItem(ActionEditState st)
        {
            if (st.ListText != null)
            {
                st.ListText.Text = FormatActionListItem(st);
                st.ListText.Foreground = st.Disabled ? MutedBrush : LabelBrush;
                st.ListText.FontWeight = st.Disabled ? FontWeights.Normal : FontWeights.SemiBold;
            }
            if (st.ListToggleButton != null) st.ListToggleButton.Content = st.Disabled ? "启用" : "停用";
        }

        private ActionEditState? CurrentAction()
        {
            int idx = _actionListBox.SelectedIndex;
            return idx >= 0 && idx < _actionEdits.Count ? _actionEdits[idx] : null;
        }

        private void OnActionSelectionChanged()
        {
            StopActionPreview(false);
            var st = CurrentAction();
            if (st == null) return;
            _dragBoundaryIndex = -1;
            _selectedFrameIndex = st.HoldFrames.Count > 0 ? 0 : -1;
            _actionTitleText.Text = st.Name;
            _actionDurationBox.Text = st.IsInteraction ? "" : FormatSeconds(st.DurationFrames);
            _actionDurationBox.IsEnabled = !st.IsInteraction;
            _frameHoldBox.IsEnabled = !st.IsInteraction;
            _frameHoldApplyButton.IsEnabled = !st.IsInteraction;
            UpdateActionSummary(st);
            RenderCurrentTimeline();
            UpdateFrameDetail();
            SyncActionDebug();
        }

        private void UpdateActionSummary(ActionEditState st)
        {
            if (st.IsInteraction)
            {
                _actionSummaryText.Text = "交互动作（随跨屏/拖拽图标触发，不参与待机轮播）· 帧数 " + st.Frames.Count
                    + " · " + (st.Disabled ? "已停用（不生效）" : "启用中")
                    + " · 可用左侧按钮停用/删除；交互帧顺序由运行时视角/表情映射决定，不支持时间轴修改。";
                return;
            }
            string text = "帧数 " + st.Frames.Count + " · 总时长 " + FormatSeconds(st.DurationFrames) + " 秒（"
                + st.DurationFrames + " 帧）";
            if (st.Next.Length > 0)
                text += " · 结束后接续：" + st.Next;
            else if (st.StaticPath.Length > 0)
                text += " · 结束后静止显示 " + Path.GetFileName(st.StaticPath);
            if (st.Disabled) text += " · 已停用（运行时不播放）";
            _actionSummaryText.Text = text;
        }

        // ===== 时间轴渲染与几何更新 =====

        private void RenderCurrentTimeline()
        {
            var st = CurrentAction();
            _timelineCanvas.Children.Clear();
            _frameBlocks.Clear();
            _frameHoldTexts.Clear();
            _frameStartPx = new double[0];
            _frameEndPx = new double[0];
            if (st == null || st.Frames.Count == 0) return;

            double avail = _timelineScroll.ActualWidth > 0 ? _timelineScroll.ActualWidth - 6 : 620;
            _timelineWidth = Math.Max(460, Math.Max(avail, st.Frames.Count * 40));
            _timelineCanvas.Width = _timelineWidth;
            _timelineCanvas.Height = 116;
            if (_timelineSlider != null)
            {
                _timelineSlider.Width = _timelineWidth + 12;
            }

            int total = Math.Max(1, st.DurationFrames);
            int tick = PickTickInterval(total);
            for (int t = 0; t <= total; t += tick)
            {
                double x = (double)t / total * _timelineWidth;
                var line = new Rectangle
                {
                    Width = 1,
                    Height = 108,
                    Fill = RulerLineBrush,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(line, x);
                Canvas.SetTop(line, 8);
                _timelineCanvas.Children.Add(line);

                string label = (t / (double)ActionTimeline.Fps).ToString("0.##", CultureInfo.InvariantCulture) + "s";
                var tb = new TextBlock
                {
                    Text = label,
                    FontSize = 10,
                    Foreground = MutedBrush,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(tb, Math.Min(x + 3, Math.Max(0, _timelineWidth - 34)));
                Canvas.SetTop(tb, 0);
                _timelineCanvas.Children.Add(tb);
            }

            for (int i = 0; i < st.Frames.Count; i++)
            {
                var border = new Border
                {
                    Height = 64,
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = BlockBorderBrush,
                    Background = GetBlockBrush(i),
                    ClipToBounds = true,
                    IsHitTestVisible = false
                };
                var sp = new StackPanel { Margin = new Thickness(4, 3, 4, 3), IsHitTestVisible = false };
                var nameTb = new TextBlock
                {
                    Text = Path.GetFileNameWithoutExtension(st.Frames[i]),
                    FontSize = 10.5,
                    Foreground = LabelBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false
                };
                var holdTb = new TextBlock
                {
                    FontSize = 10,
                    Foreground = MutedBrush,
                    IsHitTestVisible = false
                };
                sp.Children.Add(nameTb);
                sp.Children.Add(holdTb);
                border.Child = sp;
                _frameBlocks.Add(border);
                _frameHoldTexts.Add(holdTb);
                _timelineCanvas.Children.Add(border);
            }

            // 竖向播放轴：贯穿帧块，随播放/滑块/选帧移动
            var playheadBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));
            _playheadLine = new Rectangle
            {
                Width = 2,
                Height = 88,
                Fill = playheadBrush,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Canvas.SetTop(_playheadLine, 26);
            _timelineCanvas.Children.Add(_playheadLine);
            _playheadCap = new Rectangle
            {
                Width = 8,
                Height = 8,
                RadiusX = 2,
                RadiusY = 2,
                Fill = playheadBrush,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Canvas.SetTop(_playheadCap, 20);
            _timelineCanvas.Children.Add(_playheadCap);
            ApplyTimelineGeometry();
        }

        private static int PickTickInterval(int totalFrames)
        {
            int[] candidates = { 1, 2, 5, 10, 25, 50, 100, 250, 500, 1000, 2500 };
            foreach (int c in candidates)
            {
                if (totalFrames / (double)c <= 12.0) return c;
            }
            return 2500;
        }

        private static Brush GetBlockBrush(int index)
        {
            return new SolidColorBrush(BlockColors[index % BlockColors.Length]);
        }

        private void ApplyTimelineGeometry()
        {
            var st = CurrentAction();
            if (st == null || _frameBlocks.Count != st.Frames.Count) return;
            int n = st.Frames.Count;
            _frameStartPx = new double[n];
            _frameEndPx = new double[n];
            double total = Math.Max(1, st.DurationFrames);
            double cum = 0;
            for (int i = 0; i < n; i++)
            {
                double start = cum;
                double end = cum + st.HoldFrames[i];
                cum = end;
                double x0 = start / total * _timelineWidth;
                double x1 = end / total * _timelineWidth;
                _frameStartPx[i] = x0;
                _frameEndPx[i] = x1;

                bool selected = i == _selectedFrameIndex;
                Border block = _frameBlocks[i];
                block.Width = Math.Max(2, x1 - x0 - 1.5);
                Canvas.SetLeft(block, x0 + 0.75);
                Canvas.SetTop(block, 34);
                block.BorderBrush = selected ? BlockSelectedBrush : BlockBorderBrush;
                block.BorderThickness = new Thickness(selected ? 2 : 1);
                block.Background = selected ? BlockSelectedBg : GetBlockBrush(i);
                _frameHoldTexts[i].Text = st.HoldFrames[i] + "帧";
            }
            if (_playheadLine != null && _playheadCap != null)
            {
                if (_selectedFrameIndex >= 0 && _selectedFrameIndex < n)
                {
                    double px = Math.Max(1, Math.Min(_timelineWidth - 1, _frameStartPx[_selectedFrameIndex]));
                    Canvas.SetLeft(_playheadLine, px - 1);
                    Canvas.SetLeft(_playheadCap, px - 4);
                    _playheadLine.Visibility = Visibility.Visible;
                    _playheadCap.Visibility = Visibility.Visible;
                }
                else
                {
                    _playheadLine.Visibility = Visibility.Collapsed;
                    _playheadCap.Visibility = Visibility.Collapsed;
                }
            }
            if (_timelineSlider != null)
            {
                _suppressSlider = true;
                double sliderMax = Math.Max(1, _timelineWidth);
                _timelineSlider.Minimum = 0;
                _timelineSlider.Maximum = sliderMax;
                _timelineSlider.SmallChange = Math.Max(1, _timelineWidth / Math.Max(1, n));
                _timelineSlider.LargeChange = Math.Max(1, _timelineWidth / Math.Max(1, n));
                _timelineSlider.IsEnabled = n > 0;
                int sliderIndex = _selectedFrameIndex;
                if (sliderIndex < 0) sliderIndex = 0;
                if (sliderIndex > n - 1) sliderIndex = n - 1;
                double px = _frameStartPx.Length > sliderIndex ? _frameStartPx[sliderIndex] : 0;
                _timelineSlider.Value = Math.Max(0, Math.Min(sliderMax, px));
                _suppressSlider = false;
            }
            UpdateFrameDetail();
        }

        private void TimelineSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressSlider) return;
            var st = CurrentAction();
            if (st == null || st.Frames.Count == 0) return;
            // 滑块值现在表示时间轴像素位置：吸附到最近的帧起点，与红色播放轴保持同一像素
            double px = e.NewValue;
            int idx = 0;
            double best = double.MaxValue;
            for (int i = 0; i < _frameStartPx.Length && i < st.Frames.Count; i++)
            {
                double d = Math.Abs(px - _frameStartPx[i]);
                if (d < best) { best = d; idx = i; }
            }
            if (idx != _selectedFrameIndex)
            {
                _selectedFrameIndex = idx;
                ApplyTimelineGeometry();
            }
            else if (_frameStartPx.Length > idx)
            {
                _suppressSlider = true;
                _timelineSlider.Value = _frameStartPx[idx];
                _suppressSlider = false;
            }
            SyncActionDebug();
            if (_previewPlaying) SchedulePreviewTick(st, idx);
        }

        // ===== 预览播放 =====

        private void ToggleActionPreview()
        {
            if (_previewPlaying)
            {
                StopActionPreview(true);
                return;
            }
            var st = CurrentAction();
            if (st == null || st.Frames.Count == 0) return;
            _previewPlaying = true;
            _previewReturnFrameIndex = _selectedFrameIndex;
            _previewButton.Content = "■ 停止";
            _selectedFrameIndex = 0;
            ApplyTimelineGeometry();
            UpdateFrameDetail();
            SyncActionDebug();
            SchedulePreviewTick(st, 0);
        }

        private void OnPreviewTick()
        {
            _previewTimer.Stop();
            if (!_previewPlaying) return;
            var st = CurrentAction();
            if (st == null) { StopActionPreview(false); return; }
            // 循环播放：末帧后回到第 0 帧继续，直到点击停止/切换动作/关闭窗口
            int next = _selectedFrameIndex + 1;
            if (next >= st.Frames.Count) next = 0;
            _selectedFrameIndex = next;
            ApplyTimelineGeometry();
            UpdateFrameDetail();
            SyncActionDebug();
            SchedulePreviewTick(st, next);
        }

        private void SchedulePreviewTick(ActionEditState st, int index)
        {
            _previewTimer.Stop();
            if (!_previewPlaying || index < 0 || index >= st.HoldFrames.Count) return;
            int holdFrames = Math.Max(ActionTimeline.MinHoldFrames, st.HoldFrames[index]);
            _previewTimer.Interval = TimeSpan.FromMilliseconds(ActionTimeline.FramesToMs(holdFrames));
            _previewTimer.Start();
        }

        private void StopActionPreview(bool restoreSelection)
        {
            _previewTimer.Stop();
            bool wasPlaying = _previewPlaying;
            _previewPlaying = false;
            if (_previewButton != null) _previewButton.Content = "▶ 播放";
            int returnIndex = _previewReturnFrameIndex;
            _previewReturnFrameIndex = -1;
            if (wasPlaying && restoreSelection && returnIndex >= 0)
            {
                var st = CurrentAction();
                if (st != null && returnIndex < st.Frames.Count)
                {
                    _selectedFrameIndex = returnIndex;
                    ApplyTimelineGeometry();
                    UpdateFrameDetail();
                    SyncActionDebug();
                }
            }
        }

        // ===== 选中帧详情 =====

        private void UpdateFrameDetail()
        {
            var st = CurrentAction();
            int i = _selectedFrameIndex;
            if (st == null || i < 0 || i >= st.Frames.Count || i >= st.HoldFrames.Count)
            {
                _framePreviewImage.Source = null;
                _frameNameDetail.Text = st == null ? "没有可编辑的动作" : "点击时间轴上的帧块查看详情";
                _frameTimeDetail.Text = "";
                _frameHoldBox.Text = "";
                _frameHoldBox.IsEnabled = false;
                _frameHoldApplyButton.IsEnabled = false;
                return;
            }
            string path = st.Frames[i];
            _framePreviewImage.Source = LoadThumb(path);
            _frameNameDetail.Text = Path.GetFileName(path);
            int start = 0;
            for (int k = 0; k < i; k++) start += st.HoldFrames[k];
            int end = start + st.HoldFrames[i];
            double holdSeconds = st.HoldFrames[i] / (double)ActionTimeline.Fps;
            _frameTimeDetail.Text = "起始帧 " + start + " · 结束帧 " + end + " · 停留 " + st.HoldFrames[i]
                + " 帧（" + holdSeconds.ToString("0.##", CultureInfo.InvariantCulture) + " 秒）";
            _frameHoldBox.IsEnabled = true;
            _frameHoldBox.Text = st.HoldFrames[i].ToString(CultureInfo.InvariantCulture);
            _frameHoldApplyButton.IsEnabled = true;
        }

        private BitmapImage? LoadThumb(string path)
        {
            if (_thumbCache.TryGetValue(path, out var cached)) return cached;
            BitmapImage? bmp = null;
            try
            {
                bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = 360;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
            }
            catch { bmp = null; }
            _thumbCache[path] = bmp;
            return bmp;
        }

        // ===== 编辑操作（内部以帧为单位） =====

        private void ApplyActionDuration()
        {
            StopActionPreview(false);
            var st = CurrentAction();
            if (st == null || st.IsInteraction) return;
            string raw = (_actionDurationBox.Text ?? "").Trim().Replace(',', '.');
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || double.IsNaN(seconds))
            {
                _actionDurationBox.Text = FormatSeconds(st.DurationFrames);
                return;
            }
            int newFrames = (int)Math.Round(seconds * ActionTimeline.Fps, MidpointRounding.AwayFromZero);
            int minFrames = Math.Max(1, st.Frames.Count) * ActionTimeline.MinHoldFrames;
            if (newFrames < minFrames) newFrames = minFrames;
            if (newFrames > 15000) newFrames = 15000;
            int oldFrames = Math.Max(1, st.DurationFrames);
            var scaled = new List<int>();
            foreach (int h in st.HoldFrames)
            {
                scaled.Add(Math.Max(ActionTimeline.MinHoldFrames, (int)Math.Round(h * (double)newFrames / oldFrames)));
            }
            AdjustSumFrames(scaled, newFrames);
            st.HoldFrames = scaled;
            st.DurationFrames = newFrames;
            _actionDurationBox.Text = FormatSeconds(newFrames);
            UpdateActionSummary(st);
            UpdateSelectedActionListItem(st);
            RenderCurrentTimeline();
        }

        private void ResetActionTimeline()
        {
            StopActionPreview(false);
            var st = CurrentAction();
            if (st == null || st.IsInteraction) return;
            var auto = ActionTimeline.Resolve(st.Frames, null, st.DurationMs, st.FrameMs, st.Weight, true);
            st.HoldFrames = auto.Select(x => ActionTimeline.MsToFrames(x.HoldMs)).ToList();
            AdjustSumFrames(st.HoldFrames, st.DurationFrames);
            _actionDurationBox.Text = FormatSeconds(st.DurationFrames);
            UpdateActionSummary(st);
            RenderCurrentTimeline();
        }

        private void ApplySelectedFrameHold()
        {
            StopActionPreview(false);
            var st = CurrentAction();
            int i = _selectedFrameIndex;
            if (st == null || st.IsInteraction || i < 0 || i >= st.HoldFrames.Count) return;
            if (!int.TryParse((_frameHoldBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                UpdateFrameDetail();
                return;
            }
            if (value < ActionTimeline.MinHoldFrames) value = ActionTimeline.MinHoldFrames;
            if (value > 15000) value = 15000;
            int old = st.HoldFrames[i];
            int delta = value - old;
            if (delta != 0)
            {
                if (i + 1 < st.HoldFrames.Count && st.HoldFrames[i + 1] - delta >= ActionTimeline.MinHoldFrames)
                {
                    st.HoldFrames[i] = value;
                    st.HoldFrames[i + 1] -= delta;
                }
                else if (i - 1 >= 0 && st.HoldFrames[i - 1] - delta >= ActionTimeline.MinHoldFrames)
                {
                    st.HoldFrames[i] = value;
                    st.HoldFrames[i - 1] -= delta;
                }
                else
                {
                    st.HoldFrames[i] = value;
                    st.DurationFrames = st.HoldFrames.Sum();
                    _actionDurationBox.Text = FormatSeconds(st.DurationFrames);
                    UpdateActionSummary(st);
                    UpdateSelectedActionListItem(st);
                }
            }
            RenderCurrentTimeline();
        }

        private static void AdjustSumFrames(List<int> holds, int targetFrames)
        {
            if (holds.Count == 0) return;
            int diff = targetFrames - holds.Sum();
            if (diff == 0) return;
            for (int i = holds.Count - 1; i >= 0 && diff != 0; i--)
            {
                if (diff > 0)
                {
                    holds[i] += diff;
                    diff = 0;
                }
                else
                {
                    int canTake = Math.Max(0, holds[i] - ActionTimeline.MinHoldFrames);
                    int take = Math.Min(-diff, canTake);
                    holds[i] -= take;
                    diff += take;
                }
            }
            if (diff > 0) holds[holds.Count - 1] += diff;
        }

        // ===== 时间轴鼠标交互 =====

        private void TimelineCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var st = CurrentAction();
            if (st == null || st.IsInteraction || st.HoldFrames.Count == 0) return;
            Point p = e.GetPosition(_timelineCanvas);
            int boundary = HitBoundary(p.X);
            if (boundary >= 0)
            {
                StopActionPreview(false);
                _dragBoundaryIndex = boundary;
                _dragStartPoint = p;
                _dragStartHolds = st.HoldFrames.ToArray();
                _timelineCanvas.CaptureMouse();
                _timelineCanvas.Cursor = Cursors.SizeWE;
                e.Handled = true;
                return;
            }
            int frame = HitFrame(p.X);
            if (frame >= 0)
            {
                _selectedFrameIndex = frame;
                ApplyTimelineGeometry();
                SyncActionDebug();
                if (_previewPlaying) SchedulePreviewTick(st, frame);
            }
        }

        private void TimelineCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            var st = CurrentAction();
            if (st == null || st.IsInteraction) return;
            Point p = e.GetPosition(_timelineCanvas);
            if (_dragBoundaryIndex >= 0 && e.LeftButton == MouseButtonState.Pressed)
            {
                int i = _dragBoundaryIndex;
                if (i < 0 || i + 1 >= st.HoldFrames.Count || _dragStartHolds.Length != st.HoldFrames.Count) return;
                double dx = p.X - _dragStartPoint.X;
                int totalFrames = Math.Max(1, st.DurationFrames);
                int deltaFrames = (int)Math.Round(dx / Math.Max(1, _timelineWidth) * totalFrames);
                int pairSum = _dragStartHolds[i] + _dragStartHolds[i + 1];
                int newLeft = _dragStartHolds[i] + deltaFrames;
                int minHold = ActionTimeline.MinHoldFrames;
                newLeft = Math.Max(minHold, Math.Min(pairSum - minHold, newLeft));
                st.HoldFrames[i] = newLeft;
                st.HoldFrames[i + 1] = pairSum - newLeft;
                ApplyTimelineGeometry();
                _timelineCanvas.ToolTip = "拖动调整「" + Path.GetFileNameWithoutExtension(st.Frames[i]) + "」与下一帧的停留帧数";
                _timelineCanvas.Cursor = Cursors.SizeWE;
                e.Handled = true;
                return;
            }
            UpdateTimelineHover(p.X);
        }

        private void TimelineCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragBoundaryIndex < 0) return;
            _dragBoundaryIndex = -1;
            if (_timelineCanvas.IsMouseCaptured) _timelineCanvas.ReleaseMouseCapture();
            _timelineCanvas.Cursor = Cursors.Arrow;
            e.Handled = true;
        }

        private void TimelineCanvas_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_dragBoundaryIndex >= 0) return;
            _timelineCanvas.Cursor = Cursors.Arrow;
            _timelineCanvas.ToolTip = null;
        }

        private int HitBoundary(double x)
        {
            var st = CurrentAction();
            if (st == null || st.HoldFrames.Count < 2 || _frameEndPx.Length != st.HoldFrames.Count) return -1;
            int best = -1;
            double bestDist = 8;
            for (int i = 0; i < st.HoldFrames.Count - 1; i++)
            {
                double d = Math.Abs(x - _frameEndPx[i]);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        private int HitFrame(double x)
        {
            var st = CurrentAction();
            if (st == null || _frameStartPx.Length != st.HoldFrames.Count) return -1;
            for (int i = 0; i < st.HoldFrames.Count; i++)
            {
                if (x >= _frameStartPx[i] - 1 && x <= _frameEndPx[i] + 1) return i;
            }
            return -1;
        }

        private void UpdateTimelineHover(double x)
        {
            var st = CurrentAction();
            if (st == null || st.HoldFrames.Count == 0) return;
            int boundary = HitBoundary(x);
            if (boundary >= 0)
            {
                _timelineCanvas.Cursor = Cursors.SizeWE;
                _timelineCanvas.ToolTip = "拖动调整「" + Path.GetFileNameWithoutExtension(st.Frames[boundary]) + "」与下一帧的停留帧数";
                return;
            }
            _timelineCanvas.Cursor = Cursors.Arrow;
            int frame = HitFrame(x);
            if (frame >= 0)
            {
                int start = 0;
                for (int k = 0; k < frame; k++) start += st.HoldFrames[k];
                int end = start + st.HoldFrames[frame];
                double frameSeconds = st.HoldFrames[frame] / (double)ActionTimeline.Fps;
                _timelineCanvas.ToolTip = Path.GetFileName(st.Frames[frame]) + "\n"
                    + "帧位置 " + start + "–" + end + "，停留 " + st.HoldFrames[frame] + " 帧（"
                    + frameSeconds.ToString("0.##", CultureInfo.InvariantCulture) + " 秒）";
                if (!_previewPlaying && _selectedFrameIndex != frame)
                {
                    _selectedFrameIndex = frame;
                    ApplyTimelineGeometry();
                    SyncActionDebug();
                }
            }
            else
            {
                _timelineCanvas.ToolTip = null;
            }
        }

        // ===== 保存回 actions.json =====

        private void SaveActionTimelineData()
        {
            if (string.IsNullOrEmpty(_actionsMediaDir)) return;
            string path = Path.Combine(_actionsMediaDir, "actions.json");
            if (!File.Exists(path)) return;

            object? rawRoot = ActionJson.DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
            var top = AsDict(rawRoot);
            if (top == null) throw new InvalidOperationException("actions.json 根节点不是 JSON 对象");
            var timings = AsDict(GetKeyValue(top, "timings"));
            if (timings == null)
            {
                timings = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                top["timings"] = timings;
            }
            System.Collections.IList? idleList = GetKeyValue(top, "idleActions") as System.Collections.IList;

            foreach (var st in _actionEdits)
            {
                if (st.IsInteraction) continue;
                int durationMs = ActionTimeline.FramesToMs(st.DurationFrames);
                var auto = ActionTimeline.Resolve(st.Frames, null, durationMs, st.FrameMs, st.Weight, true);
                var autoFrames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in auto) autoFrames[item.Path] = ActionTimeline.MsToFrames(item.HoldMs);

                var explicitMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < st.Frames.Count && i < st.HoldFrames.Count; i++)
                {
                    int autoHold = autoFrames.TryGetValue(st.Frames[i], out int a) ? a : st.HoldFrames[i];
                    if (st.HoldFrames[i] != autoHold)
                        explicitMap[ToRelativePath(_actionsMediaDir, st.Frames[i])] = ActionTimeline.FramesToMs(st.HoldFrames[i]);
                }

                if (st.Kind == "startup")
                {
                    timings["startupDurationMs"] = durationMs;
                    if (explicitMap.Count > 0) timings["startupFrameHolds"] = explicitMap;
                    else RemoveKeyIgnoreCase(timings, "startupFrameHolds");
                    if (st.Disabled) top["startupDisabled"] = true;
                    else RemoveKeyIgnoreCase(top, "startupDisabled");
                }
                else
                {
                    if (idleList == null || st.DefIndex < 0 || st.DefIndex >= idleList.Count) continue;
                    var defDict = AsDict(idleList[st.DefIndex]);
                    if (defDict == null) continue;
                    defDict["durationMs"] = durationMs;
                    if (explicitMap.Count > 0) defDict["frameHolds"] = explicitMap;
                    else RemoveKeyIgnoreCase(defDict, "frameHolds");
                    if (st.Disabled) defDict["disabled"] = true;
                    else RemoveKeyIgnoreCase(defDict, "disabled");
                    idleList[st.DefIndex] = defDict;
                }
            }

            // 已删除动作：真正从 actions.json 移除（启动摆手清空启动序列；待机动作按名称从 idleActions 移除）
            foreach (var rem in _removedActionEdits)
            {
                if (rem.Kind == "startup")
                {
                    top["startup"] = new List<object>();
                    RemoveKeyIgnoreCase(top, "startupDisabled");
                    RemoveKeyIgnoreCase(timings, "startupFrameHolds");
                }
                else if (rem.Kind == "idle" && idleList != null)
                {
                    for (int i = idleList.Count - 1; i >= 0; i--)
                    {
                        var d = AsDict(idleList[i]);
                        if (d == null) continue;
                        string nm = GetKeyValue(d, "name") as string ?? "";
                        if (string.Equals(nm, rem.Name, StringComparison.Ordinal))
                        {
                            idleList.RemoveAt(i);
                            break;
                        }
                    }
                }
            }

            // 内置交互动作的停用/删除状态写回 interactions
            string[] interactionKeys =
            {
                ActionManifest.InteractionCrossGaze, ActionManifest.InteractionDragGaze,
                ActionManifest.InteractionDragFrown, ActionManifest.InteractionFrownExpressions
            };
            var disabledMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var deletedMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in interactionKeys)
            {
                var flags = _actionsManifest.Interactions != null ? _actionsManifest.Interactions.Get(key) : new InteractionActionFlags();
                disabledMap[key] = flags.Disabled;
                deletedMap[key] = flags.Deleted;
            }
            foreach (var st in _actionEdits)
            {
                if (!st.IsInteraction || st.InteractionKey.Length == 0) continue;
                disabledMap[st.InteractionKey] = st.Disabled;
            }
            foreach (var rem in _removedActionEdits)
            {
                if (!rem.IsInteraction || rem.InteractionKey.Length == 0) continue;
                disabledMap[rem.InteractionKey] = true;
                deletedMap[rem.InteractionKey] = true;
            }
            bool anyInteractionState = false;
            foreach (string key in interactionKeys)
            {
                if (disabledMap[key] || deletedMap[key]) { anyInteractionState = true; break; }
            }
            if (anyInteractionState)
            {
                var interMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in interactionKeys)
                {
                    var f = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["disabled"] = disabledMap[key],
                        ["deleted"] = deletedMap[key]
                    };
                    interMap[key] = f;
                }
                top["interactions"] = interMap;
            }
            else
            {
                RemoveKeyIgnoreCase(top, "interactions");
            }

            string text = ActionJsonPretty.Serialize(top);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            _actionsManifest = ActionManifest.Load(_actionsMediaDir);
            _removedActionEdits.Clear();
            Log.Info("动作时间轴已保存 actions=" + _actionEdits.Count + " path=" + path);
        }

        private static string ToRelativePath(string baseDir, string fullPath)
        {
            try
            {
                string full = Path.GetFullPath(fullPath);
                string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(root.Length).Replace('\\', '/');
                return full.Replace('\\', '/');
            }
            catch { return fullPath.Replace('\\', '/'); }
        }

        private static Dictionary<string, object>? AsDict(object? value)
        {
            if (value is Dictionary<string, object> generic) return generic;
            if (value is System.Collections.IDictionary raw && !(value is string))
            {
                var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (System.Collections.DictionaryEntry entry in raw)
                {
                    if (entry.Key is string key) dict[key] = entry.Value!;
                }
                return dict;
            }
            return null;
        }

        private static object? GetKeyValue(Dictionary<string, object> dict, string key)
        {
            foreach (var pair in dict)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            }
            return null;
        }

        private static void RemoveKeyIgnoreCase(Dictionary<string, object> dict, string key)
        {
            string? found = null;
            foreach (string k in dict.Keys)
            {
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) { found = k; break; }
            }
            if (found != null) dict.Remove(found);
        }

    }
}
