using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace YiKouTianYa.Saver
{
    internal sealed partial class SettingsWindow : Window
    {
        private readonly TextBox _dirBox = new TextBox();
        private readonly TextBox _secondsBox = new TextBox();
        private readonly TextBox _mouseSampleBox = new TextBox();
        private readonly TextBox _gazeIdleTimeoutBox = new TextBox();
        private readonly TextBox _gazeDebounceBox = new TextBox();
        private readonly TextBox _gazeFadeMinBox = new TextBox();
        private readonly TextBox _gazeFadeMaxBox = new TextBox();
        private readonly TextBox _idleFadeMinBox = new TextBox();
        private readonly TextBox _idleFadeMaxBox = new TextBox();
        private readonly ComboBox _orderBox = new ComboBox();
        private readonly CheckBox _flashEnabledBox = new CheckBox { Content = "显示白色气泡扩散（持续发射）" };
        private readonly TextBox _flashEmitRateBox = new TextBox();
        private readonly TextBox _flashEmitRandomBox = new TextBox();
        private readonly TextBox _flashEmitCountBox = new TextBox();
        private readonly TextBox _flashOpacityBox = new TextBox();
        private readonly TextBox _flashExpandBox = new TextBox();
        private readonly TextBox _flashFadeBox = new TextBox();
        private readonly TextBox _flashSpreadRadiusBox = new TextBox();
        private readonly TextBox _flashBubbleInitialBox = new TextBox();
        private readonly TextBox _flashBubbleInitialRandomBox = new TextBox();
        private readonly TextBox _flashBubbleFinalBox = new TextBox();
        private readonly TextBox _flashBlurBox = new TextBox();
        private readonly TextBox _flashMouseAvoidRadiusBox = new TextBox();
        private readonly CheckBox _restEnabledBox = new CheckBox { Content = "启用定时「休息」动作" };
        private readonly TextBox _restIntervalMinutesBox = new TextBox();
        private readonly TextBox _musicVolumeBox = new TextBox();
        private readonly CheckBox _interactBox = new CheckBox { Content = "鼠标互动（左右看 / 点击动作）" };
        private readonly CheckBox _mouseTrailBox = new CheckBox { Content = "记录鼠标轨迹（仅本机日志，默认开启）" };
        private readonly CheckBox _usageReportBox = new CheckBox { Content = "匿名使用统计（匿名 ID / 版本 / 使用秒数；服务端记录 IP 归属地，可关闭）" };
        private readonly CheckBox _autoStartBox = new CheckBox { Content = "开机自动启动动态桌面" };
        private readonly CheckBox _showGazeGridBox = new CheckBox { Content = "在桌面显示注视网格（576 格：16×9 每格 2×2）" };
        private readonly CheckBox _breathSoundBox = new CheckBox { Content = "播放呼吸声（背景音循环）" };
        private readonly CheckBox _watermarkBox = new CheckBox { Content = "显示桌面水印签名" };
        private readonly CheckBox _backgroundEnabledBox = new CheckBox { Content = "显示背景（关闭后透出系统桌面壁纸）" };
        private readonly TextBox _watermarkTextBox = new TextBox();
        private readonly ComboBox _watermarkPosBox = new ComboBox();
        private readonly TextBox _watermarkXBox = new TextBox();
        private readonly TextBox _watermarkYBox = new TextBox();
        private bool _suppressWatermarkPosSync;
        private readonly TextBox _backdropColorBox = new TextBox();
        private CharacterGenerationPanel? _generationPanel;
        private readonly Border _backdropSwatch = new Border();
        private readonly ComboBox _characterBox = new ComboBox();
        private readonly List<CharacterInfo> _characters = new List<CharacterInfo>();
        private readonly List<RadioButton> _planRadios = new List<RadioButton>();

        private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));
        private static readonly (string Label, double X, double Y)[] WatermarkPosPresets =
        {
            ("底部偏左（默认）", ConfigLimits.WatermarkXDefault, ConfigLimits.WatermarkYDefault),
            ("左上", 0, 0),
            ("上中", 50, 0),
            ("右上", 100, 0),
            ("左中", 0, 50),
            ("居中", 50, 50),
            ("右中", 100, 50),
            ("左下", 0, 100),
            ("下中", 50, 100),
            ("右下", 100, 100)
        };

        public SettingsWindow()
        {
            Title = "AI最不可替代的关系 · 动态桌面设置";
            Icon = AppIcon.WindowIcon;
            Width = 980;
            Height = Math.Min(760, Math.Max(520, SystemParameters.WorkArea.Height - 40));
            MinWidth = 900;
            MinHeight = 560;
            MaxHeight = Math.Max(480, SystemParameters.WorkArea.Height - 40);
            ResizeMode = ResizeMode.CanResize;
            // 多屏/不同 DPI 下默认居中到鼠标所在屏幕的工作区（SourceInitialized 时按物理像素统一计算）
            WindowStartupLocation = WindowStartupLocation.Manual;
            SourceInitialized += (s, e) => CenterOnCursorScreen();
            Background = new SolidColorBrush(Color.FromRgb(246, 248, 252));
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            BuildUi();
            LoadConfig();
            // 动作/注视等较重标签页改为首次选中时再构建与加载（见 BuildUi 内的懒加载标签）
            Closed += (s, e) => { StopAllDebug(); _generationPanel?.StopTimers(); };
        }

        private void BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(22, 16, 22, 18) };

            string versionText = "";
            try
            {
                var ver = typeof(SettingsWindow).Assembly.GetName().Version;
                if (ver != null) versionText = "v" + ver.ToString(3);
            }
            catch { }
            root.Children.Add(new TextBlock
            {
                Text = versionText,
                FontSize = 11,
                Foreground = MutedBrush,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 4)
            });

            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
            header.Children.Add(new Image
            {
                Source = AppIcon.HeaderLogo,
                Width = 52,
                Height = 52,
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            headerText.Children.Add(new TextBlock
            {
                Text = "AI最不可替代的关系 · 动态桌面设置",
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(23, 32, 51))
            });
            headerText.Children.Add(new TextBlock
            {
                Text = "角色显示在桌面壁纸层（桌面图标和任务栏正常可用），平时常驻系统托盘。",
                FontSize = 12,
                Foreground = MutedBrush,
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            header.Children.Add(headerText);
            root.Children.Add(header);

            root.Children.Add(MakeLabel("角色素材目录"));
            var dirRow = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _dirBox.Height = 32;
            _dirBox.Padding = new Thickness(8, 0, 8, 0);
            _dirBox.VerticalContentAlignment = VerticalAlignment.Center;
            dirRow.Children.Add(_dirBox);
            var browse = MakeButton("浏览…");
            browse.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(browse, 1);
            browse.Click += (s, e) => BrowseFolder();
            dirRow.Children.Add(browse);
            var open = MakeButton("打开目录");
            open.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(open, 2);
            open.Click += (s, e) => OpenMediaDir();
            dirRow.Children.Add(open);
            root.Children.Add(dirRow);

            root.Children.Add(MakeLabel("播放设置"));
            var optionsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            optionsRow.Children.Add(new TextBlock
            {
                Text = "播放顺序",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Foreground = LabelBrush
            });
            _orderBox.Width = 210;
            _orderBox.Height = 32;
            _orderBox.Items.Add("随机轮播（不连续重复）");
            _orderBox.Items.Add("顺序播放");
            optionsRow.Children.Add(_orderBox);
            optionsRow.Children.Add(new TextBlock
            {
                Text = "待机图片停留",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24, 0, 8, 0),
                Foreground = LabelBrush
            });
            _secondsBox.Width = 64;
            _secondsBox.Height = 32;
            _secondsBox.HorizontalContentAlignment = HorizontalAlignment.Center;
            _secondsBox.VerticalContentAlignment = VerticalAlignment.Center;
            optionsRow.Children.Add(_secondsBox);
            optionsRow.Children.Add(new TextBlock
            {
                Text = "秒",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Foreground = LabelBrush
            });
            root.Children.Add(optionsRow);

            root.Children.Add(MakeLabel("互动与显示开关"));
            var effectChecks = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 10) };
            foreach (var check in new[] { _interactBox, _mouseTrailBox, _usageReportBox, _autoStartBox, _showGazeGridBox, _breathSoundBox })
            {
                check.Margin = new Thickness(0, 0, 0, 8);
                check.VerticalContentAlignment = VerticalAlignment.Center;
                check.Foreground = LabelBrush;
                effectChecks.Children.Add(check);
            }
            root.Children.Add(effectChecks);

            var musicRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            AddInlineText(musicRow, "听歌音量");
            StyleNumberBox(_musicVolumeBox);
            _musicVolumeBox.Width = 64;
            _musicVolumeBox.Margin = new Thickness(0, 0, 6, 0);
            _musicVolumeBox.ToolTip = "休息后听歌时用户听到的音量百分比（0~100，默认 40）";
            musicRow.Children.Add(_musicVolumeBox);
            AddInlineText(musicRow, "%", 12);
            musicRow.Children.Add(new TextBlock
            {
                Text = "单人听歌戴双耳时仅轻微漏音（双声道为设定音量的 20%）；一起听歌递出右耳后仅右声道按该音量正常播放（左声道静音）",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            root.Children.Add(musicRow);

            var watermarkRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            _watermarkBox.Margin = new Thickness(0, 0, 12, 0);
            _watermarkBox.VerticalContentAlignment = VerticalAlignment.Center;
            _watermarkBox.Foreground = LabelBrush;
            watermarkRow.Children.Add(_watermarkBox);
            _watermarkTextBox.Width = 240;
            _watermarkTextBox.Height = 30;
            _watermarkTextBox.MaxLength = ConfigLimits.WatermarkTextMaxLength;
            _watermarkTextBox.VerticalContentAlignment = VerticalAlignment.Center;
            _watermarkTextBox.Padding = new Thickness(6, 0, 6, 0);
            _watermarkTextBox.ToolTip = "桌面角色下方显示的水印签名文字，可直接编辑（最多 " + ConfigLimits.WatermarkTextMaxLength + " 字）";
            watermarkRow.Children.Add(_watermarkTextBox);
            watermarkRow.Children.Add(new TextBlock
            {
                Text = "文字与屏幕位置可调；关闭开关或清空文字即隐藏",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush,
                Margin = new Thickness(10, 0, 0, 0)
            });
            root.Children.Add(watermarkRow);

            var watermarkPosRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            AddInlineText(watermarkPosRow, "水印位置");
            _watermarkPosBox.Width = 170;
            _watermarkPosBox.Height = 30;
            _watermarkPosBox.VerticalContentAlignment = VerticalAlignment.Center;
            _watermarkPosBox.Margin = new Thickness(0, 0, 12, 0);
            foreach (var preset in WatermarkPosPresets) _watermarkPosBox.Items.Add(preset.Label);
            _watermarkPosBox.Items.Add("自定义");
            _watermarkPosBox.SelectionChanged += (s, e) => OnWatermarkPresetChanged();
            watermarkPosRow.Children.Add(_watermarkPosBox);
            AddInlineText(watermarkPosRow, "X", 4);
            StyleNumberBox(_watermarkXBox);
            _watermarkXBox.Width = 64;
            _watermarkXBox.Margin = new Thickness(0, 0, 6, 0);
            _watermarkXBox.ToolTip = "水印中心点横向位置百分比（0~100，向右增大）";
            _watermarkXBox.TextChanged += (s, e) => OnWatermarkCoordEdited();
            watermarkPosRow.Children.Add(_watermarkXBox);
            AddInlineText(watermarkPosRow, "%", 12);
            AddInlineText(watermarkPosRow, "Y", 4);
            StyleNumberBox(_watermarkYBox);
            _watermarkYBox.Width = 64;
            _watermarkYBox.Margin = new Thickness(0, 0, 6, 0);
            _watermarkYBox.ToolTip = "水印中心点纵向位置百分比（0~100，向下增大）";
            _watermarkYBox.TextChanged += (s, e) => OnWatermarkCoordEdited();
            watermarkPosRow.Children.Add(_watermarkYBox);
            AddInlineText(watermarkPosRow, "%", 12);
            watermarkPosRow.Children.Add(new TextBlock
            {
                Text = "按屏幕宽高百分比定位；文字自动保持在屏幕内",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            root.Children.Add(watermarkPosRow);

            var backgroundRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            _backgroundEnabledBox.Margin = new Thickness(0, 0, 12, 0);
            _backgroundEnabledBox.VerticalContentAlignment = VerticalAlignment.Center;
            _backgroundEnabledBox.Foreground = LabelBrush;
            _backgroundEnabledBox.ToolTip = "开启：透明素材下方显示影棚渐变背景；关闭：不绘制影棚背景，按系统壁纸当前填充方式显示桌面壁纸";
            _backgroundEnabledBox.Checked += (s, e) => UpdateBackdropControlsEnabled();
            _backgroundEnabledBox.Unchecked += (s, e) => UpdateBackdropControlsEnabled();
            backgroundRow.Children.Add(_backgroundEnabledBox);
            root.Children.Add(backgroundRow);

            var backdropRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            AddInlineText(backdropRow, "透明素材底层背景色");
            _backdropSwatch.Width = 96;
            _backdropSwatch.Height = 30;
            _backdropSwatch.Margin = new Thickness(0, 0, 8, 0);
            _backdropSwatch.BorderThickness = new Thickness(1);
            _backdropSwatch.BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            _backdropSwatch.Cursor = System.Windows.Input.Cursors.Hand;
            _backdropSwatch.MouseLeftButtonDown += (s, e) => PickBackdropColor();
            backdropRow.Children.Add(_backdropSwatch);
            backdropRow.Children.Add(new TextBlock
            {
                Text = "点击色块选择颜色；透明 PNG 下方的空间感渐变按该色生成",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            root.Children.Add(backdropRow);
            UpdateBackdropSwatch();

            root.Children.Add(MakeLabel("注视与过渡参数"));
            var mouseRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            AddInlineText(mouseRow, "鼠标移动采样");
            StyleNumberBox(_mouseSampleBox);
            mouseRow.Children.Add(_mouseSampleBox);
            AddInlineText(mouseRow, "秒", 14);
            mouseRow.Children.Add(new TextBlock
            {
                Text = "数值越小注视越灵敏（0.01–0.5 秒，默认 0.03）",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            root.Children.Add(mouseRow);

            var idleTimeoutRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            AddInlineText(idleTimeoutRow, "鼠标静止后回待机");
            StyleNumberBox(_gazeIdleTimeoutBox);
            idleTimeoutRow.Children.Add(_gazeIdleTimeoutBox);
            AddInlineText(idleTimeoutRow, "秒", 14);
            idleTimeoutRow.Children.Add(new TextBlock
            {
                Text = "超过该时间无鼠标移动就恢复待机轮播（0.5–60 秒，默认 3）",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            root.Children.Add(idleTimeoutRow);

            var gazeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            AddInlineText(gazeRow, "注视切换延迟");
            StyleNumberBox(_gazeDebounceBox);
            gazeRow.Children.Add(_gazeDebounceBox);
            AddInlineText(gazeRow, "秒", 22);
            AddInlineText(gazeRow, "注视淡入");
            StyleNumberBox(_gazeFadeMinBox);
            gazeRow.Children.Add(_gazeFadeMinBox);
            AddInlineText(gazeRow, "～", 6);
            StyleNumberBox(_gazeFadeMaxBox);
            gazeRow.Children.Add(_gazeFadeMaxBox);
            AddInlineText(gazeRow, "秒", 0);
            root.Children.Add(gazeRow);

            var fadeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            AddInlineText(fadeRow, "待机淡入");
            StyleNumberBox(_idleFadeMinBox);
            fadeRow.Children.Add(_idleFadeMinBox);
            AddInlineText(fadeRow, "～", 6);
            StyleNumberBox(_idleFadeMaxBox);
            fadeRow.Children.Add(_idleFadeMaxBox);
            AddInlineText(fadeRow, "秒", 14);
            fadeRow.Children.Add(new TextBlock
            {
                Text = "数值越小切换越快（延迟 0.01–2 秒，淡入 0.03–5 秒）",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            root.Children.Add(fadeRow);

            var postRoot = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };
            postRoot.Children.Add(MakeLabel("气泡扩散效果（持续发射）"));
            var flashChecks = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            _flashEnabledBox.Foreground = LabelBrush;
            flashChecks.Children.Add(_flashEnabledBox);
            postRoot.Children.Add(flashChecks);
            var flashRow0 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            AddInlineText(flashRow0, "发射速度");
            StyleNumberBox(_flashEmitRateBox);
            flashRow0.Children.Add(_flashEmitRateBox);
            AddInlineText(flashRow0, "次/秒", 18);
            AddInlineText(flashRow0, "发射随机值");
            StyleNumberBox(_flashEmitRandomBox);
            flashRow0.Children.Add(_flashEmitRandomBox);
            AddInlineText(flashRow0, "%", 0);
            postRoot.Children.Add(flashRow0);
            var flashRow1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            AddInlineText(flashRow1, "气泡数量");
            StyleNumberBox(_flashEmitCountBox);
            flashRow1.Children.Add(_flashEmitCountBox);
            AddInlineText(flashRow1, "个/次", 18);
            AddInlineText(flashRow1, "扩散半径");
            StyleNumberBox(_flashSpreadRadiusBox);
            flashRow1.Children.Add(_flashSpreadRadiusBox);
            AddInlineText(flashRow1, "px", 18);
            AddInlineText(flashRow1, "初始气泡大小");
            StyleNumberBox(_flashBubbleInitialBox);
            flashRow1.Children.Add(_flashBubbleInitialBox);
            AddInlineText(flashRow1, "px", 0);
            postRoot.Children.Add(flashRow1);
            var flashRow2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            AddInlineText(flashRow2, "出生大小随机值");
            StyleNumberBox(_flashBubbleInitialRandomBox);
            flashRow2.Children.Add(_flashBubbleInitialRandomBox);
            AddInlineText(flashRow2, "%", 18);
            AddInlineText(flashRow2, "结束气泡大小");
            StyleNumberBox(_flashBubbleFinalBox);
            flashRow2.Children.Add(_flashBubbleFinalBox);
            AddInlineText(flashRow2, "px", 18);
            AddInlineText(flashRow2, "模糊半径");
            StyleNumberBox(_flashBlurBox);
            flashRow2.Children.Add(_flashBlurBox);
            AddInlineText(flashRow2, "px", 0);
            postRoot.Children.Add(flashRow2);
            var flashRow3 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            AddInlineText(flashRow3, "峰值透明度");
            StyleNumberBox(_flashOpacityBox);
            flashRow3.Children.Add(_flashOpacityBox);
            AddInlineText(flashRow3, "%", 18);
            AddInlineText(flashRow3, "扩散时长");
            StyleNumberBox(_flashExpandBox);
            flashRow3.Children.Add(_flashExpandBox);
            AddInlineText(flashRow3, "秒", 18);
            AddInlineText(flashRow3, "淡出时长");
            StyleNumberBox(_flashFadeBox);
            flashRow3.Children.Add(_flashFadeBox);
            AddInlineText(flashRow3, "秒", 0);
            postRoot.Children.Add(flashRow3);
            var flashRow4 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            AddInlineText(flashRow4, "鼠标避让距离");
            StyleNumberBox(_flashMouseAvoidRadiusBox);
            flashRow4.Children.Add(_flashMouseAvoidRadiusBox);
            AddInlineText(flashRow4, "px（0 为关闭避让）", 0);
            postRoot.Children.Add(flashRow4);
            var flashHint = new TextBlock
            {
                Text = "范围：发射速度 1–60 次/秒，发射随机值 0–100%（0 为每波气泡数量在同一时刻一起出生、波次间隔均匀；越大出生时刻越随机错开且成簇/停顿越明显，平均速度不变），气泡数量 1–20 个/次，扩散半径 20–800px，初始气泡 2–200px，出生大小随机值 0–100%（每个气泡出生直径在初始大小 ×(1−随机值%) ~ ×(1+随机值%) 之间随机，最小 1px），结束气泡 4–400px，模糊 0–60px（0 为清晰实心气泡），鼠标避让距离 0–500px，透明度 0–100，扩散 0.05–2 秒，淡出 0.05–3 秒",
                FontSize = 11,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            postRoot.Children.Add(flashHint);

            var generalScroll = new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var postScroll = new ScrollViewer
            {
                Content = postRoot,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var tabs = new TabControl { Margin = new Thickness(8, 6, 8, 0) };
            // 较重或非首屏必要的标签改为首次选中时再构建（动作时间轴、两个 576 格注视网格、角色生成面板等），降低设置页启动耗时
            var lazyTabs = new Dictionary<TabItem, (Func<FrameworkElement> Factory, Action? After)>();
            TabItem AddLazyTab(string header, Func<FrameworkElement> factory, Action? after = null)
            {
                var tab = new TabItem { Header = header };
                lazyTabs[tab] = (factory, after);
                tabs.Items.Add(tab);
                return tab;
            }
            tabs.SelectionChanged += (s, e) =>
            {
                if (!(tabs.SelectedItem is TabItem selected) || !lazyTabs.TryGetValue(selected, out var spec)) return;
                lazyTabs.Remove(selected);
                try
                {
                    selected.Content = spec.Factory();
                    spec.After?.Invoke();
                }
                catch (Exception ex)
                {
                    Log.Error("构建设置页标签失败 header=" + Convert.ToString(selected.Header), ex);
                }
            };
            tabs.Items.Add(new TabItem { Header = "常规", Content = generalScroll });
            tabs.Items.Add(new TabItem { Header = "后期效果", Content = postScroll });
            tabs.Items.Add(new TabItem { Header = "休息", Content = BuildRestTab() });
            tabs.Items.Add(new TabItem { Header = "角色管理", Content = BuildCharacterTab() });
            AddLazyTab("角色生成", BuildGenerationTab);
            tabs.Items.Add(new TabItem { Header = "套餐", Content = BuildPlanTab() });
            _actionsTabItem = AddLazyTab("动作", () =>
            {
                _actionsTabBuilt = true;
                return BuildActionsTab();
            }, LoadActionTimelineData);
            AddLazyTab("站立注视", () => BuildGazeTab("站立注视", "gaze", true), LoadGazeData);
            AddLazyTab("托腮注视", () => BuildGazeTab("托腮注视", "gaze_think", false), LoadGazeData);
            AddLazyTab("检查更新", BuildUpdateTab);
            AddLazyTab("导出日志", BuildLogTab);
            AddLazyTab("关于我们", BuildAboutUsTab);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 20, 16) };
            var cancel = MakeButton("取消");
            cancel.Margin = new Thickness(0, 0, 10, 0);
            cancel.Click += (s, e) => Close();
            var apply = MakeButton("应用");
            apply.Margin = new Thickness(0, 0, 10, 0);
            apply.Click += (s, e) => SaveSettings(false);
            var save = MakeButton("保存");
            save.IsDefault = true;
            save.Click += (s, e) => SaveSettings(true);
            buttons.Children.Add(cancel);
            buttons.Children.Add(apply);
            buttons.Children.Add(save);

            var outer = new Grid();
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.Children.Add(tabs);
            Grid.SetRow(buttons, 1);
            outer.Children.Add(buttons);
            Content = outer;
        }

        private static TextBlock MakeLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 0, 6)
            };
        }

        private static Button MakeButton(string text)
        {
            return new Button
            {
                Content = text,
                Height = 32,
                MinWidth = 76,
                Padding = new Thickness(12, 0, 12, 0)
            };
        }

        private static void AddInlineText(StackPanel panel, string text, double rightMargin = 8)
        {
            panel.Children.Add(new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, rightMargin, 0),
                Foreground = LabelBrush
            });
        }

        private static void StyleNumberBox(TextBox box)
        {
            box.Width = 56;
            box.Height = 30;
            box.HorizontalContentAlignment = HorizontalAlignment.Center;
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.Margin = new Thickness(0, 0, 4, 0);
        }

        private static int ClampInt(string? text, int min, int max, int fallback)
        {
            int value;
            if (!int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                value = fallback;
            if (value < min) value = min;
            if (value > max) value = max;
            return value;
        }

        private static string FormatSecondsFromMs(int ms)
            => (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

        private static int ParseSecondsToMs(string? text, int minMs, int maxMs, int fallbackMs)
        {
            string raw = (text ?? "").Trim().Replace(',', '.');
            int ms = fallbackMs;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && !double.IsNaN(seconds))
                ms = (int)Math.Round(seconds * 1000.0, MidpointRounding.AwayFromZero);
            if (ms < minMs) ms = minMs;
            if (ms > maxMs) ms = maxMs;
            return ms;
        }

        private static bool TryParsePercent(string? text, out double value)
        {
            value = 0;
            string raw = (text ?? "").Trim().Replace(',', '.');
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
            if (double.IsNaN(value) || double.IsInfinity(value)) return false;
            if (value < 0) value = 0;
            if (value > 100) value = 100;
            return true;
        }

        private void SetWatermarkPosControls(double x, double y)
        {
            _suppressWatermarkPosSync = true;
            try
            {
                _watermarkXBox.Text = x.ToString("0.##", CultureInfo.InvariantCulture);
                _watermarkYBox.Text = y.ToString("0.##", CultureInfo.InvariantCulture);
                SelectWatermarkPresetFor(x, y);
            }
            finally { _suppressWatermarkPosSync = false; }
        }

        private void SelectWatermarkPresetFor(double x, double y)
        {
            int match = WatermarkPosPresets.Length; // 自定义
            for (int i = 0; i < WatermarkPosPresets.Length; i++)
            {
                if (Math.Abs(WatermarkPosPresets[i].X - x) < 0.05 && Math.Abs(WatermarkPosPresets[i].Y - y) < 0.05)
                {
                    match = i;
                    break;
                }
            }
            _watermarkPosBox.SelectedIndex = match;
        }

        private void OnWatermarkPresetChanged()
        {
            if (_suppressWatermarkPosSync) return;
            int idx = _watermarkPosBox.SelectedIndex;
            if (idx < 0 || idx >= WatermarkPosPresets.Length) return;
            var preset = WatermarkPosPresets[idx];
            _suppressWatermarkPosSync = true;
            try
            {
                _watermarkXBox.Text = preset.X.ToString("0.##", CultureInfo.InvariantCulture);
                _watermarkYBox.Text = preset.Y.ToString("0.##", CultureInfo.InvariantCulture);
            }
            finally { _suppressWatermarkPosSync = false; }
        }

        private void OnWatermarkCoordEdited()
        {
            if (_suppressWatermarkPosSync) return;
            double x, y;
            _suppressWatermarkPosSync = true;
            try
            {
                if (TryParsePercent(_watermarkXBox.Text, out x) && TryParsePercent(_watermarkYBox.Text, out y))
                    SelectWatermarkPresetFor(x, y);
                else
                    _watermarkPosBox.SelectedIndex = WatermarkPosPresets.Length;
            }
            finally { _suppressWatermarkPosSync = false; }
        }

        private void LoadConfig()
        {
            var cfg = ConfigStore.Load();
            _dirBox.Text = cfg.ResolveMediaDir();
            _secondsBox.Text = cfg.ImageSeconds.ToString(CultureInfo.InvariantCulture);
            _mouseSampleBox.Text = FormatSecondsFromMs(cfg.MouseSampleMs);
            _gazeIdleTimeoutBox.Text = FormatSecondsFromMs(cfg.GazeIdleTimeoutMs);
            _gazeDebounceBox.Text = FormatSecondsFromMs(cfg.GazeDebounceMs);
            _gazeFadeMinBox.Text = FormatSecondsFromMs(cfg.GazeFadeMinMs);
            _gazeFadeMaxBox.Text = FormatSecondsFromMs(cfg.GazeFadeMaxMs);
            _idleFadeMinBox.Text = FormatSecondsFromMs(cfg.IdleFadeMinMs);
            _idleFadeMaxBox.Text = FormatSecondsFromMs(cfg.IdleFadeMaxMs);
            _orderBox.SelectedIndex = string.Equals(cfg.Order, "sequential", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _flashEnabledBox.IsChecked = cfg.FlashEnabled;
            _flashEmitRateBox.Text = cfg.FlashEmitRate.ToString(CultureInfo.InvariantCulture);
            _flashEmitRandomBox.Text = cfg.FlashEmitRandom.ToString(CultureInfo.InvariantCulture);
            _flashEmitCountBox.Text = cfg.FlashEmitCount.ToString(CultureInfo.InvariantCulture);
            _flashOpacityBox.Text = cfg.FlashOpacityPercent.ToString(CultureInfo.InvariantCulture);
            _flashExpandBox.Text = FormatSecondsFromMs(cfg.FlashExpandMs);
            _flashFadeBox.Text = FormatSecondsFromMs(cfg.FlashFadeMs);
            _flashSpreadRadiusBox.Text = cfg.FlashSpreadRadius.ToString(CultureInfo.InvariantCulture);
            _flashBubbleInitialBox.Text = cfg.FlashBubbleInitialSize.ToString(CultureInfo.InvariantCulture);
            _flashBubbleInitialRandomBox.Text = cfg.FlashBubbleInitialRandom.ToString(CultureInfo.InvariantCulture);
            _flashBubbleFinalBox.Text = cfg.FlashBubbleFinalSize.ToString(CultureInfo.InvariantCulture);
            _flashBlurBox.Text = cfg.FlashBlur.ToString(CultureInfo.InvariantCulture);
            _flashMouseAvoidRadiusBox.Text = cfg.FlashMouseAvoidRadius.ToString(CultureInfo.InvariantCulture);
            _restEnabledBox.IsChecked = cfg.RestEnabled;
            _restIntervalMinutesBox.Text = cfg.RestIntervalMinutes.ToString(CultureInfo.InvariantCulture);
            _musicVolumeBox.Text = cfg.MusicUserVolumePercent.ToString(CultureInfo.InvariantCulture);
            _interactBox.IsChecked = cfg.InteractEnabled;
            _mouseTrailBox.IsChecked = cfg.MouseTrailEnabled;
            _usageReportBox.IsChecked = cfg.UsageReportEnabled;
            _autoStartBox.IsChecked = IsAutoStartEnabled();
            _showGazeGridBox.IsChecked = cfg.ShowGazeGrid;
            _breathSoundBox.IsChecked = cfg.BreathSoundEnabled;
            _watermarkBox.IsChecked = cfg.WatermarkEnabled;
            _watermarkTextBox.Text = cfg.WatermarkText;
            SetWatermarkPosControls(cfg.WatermarkXPercent, cfg.WatermarkYPercent);
            _backgroundEnabledBox.IsChecked = cfg.BackgroundEnabled;
            _backdropColorBox.Text = cfg.BackdropColor;
            string currentPlan = PlanCatalog.Normalize(cfg.Plan);
            foreach (var radio in _planRadios)
                radio.IsChecked = string.Equals(Convert.ToString(radio.Tag), currentPlan, StringComparison.OrdinalIgnoreCase);
            UpdateBackdropSwatch();
            UpdateBackdropControlsEnabled();
            RefreshCharacters();
        }

        private void RefreshCharacters()
        {
            try
            {
                string current = ConfigStore.Load().ResolveMediaDir();
                _characters.Clear();
                _characterBox.Items.Clear();
                foreach (var c in CharacterLibrary.List(current))
                {
                    _characters.Add(c);
                    _characterBox.Items.Add(c.Display);
                    if (c.IsCurrent) _characterBox.SelectedIndex = _characters.Count - 1;
                }
                if (_characterBox.SelectedIndex < 0 && _characters.Count > 0) _characterBox.SelectedIndex = 0;
            }
            catch (Exception ex) { Log.Error("加载角色列表失败", ex); }
        }

        private CharacterInfo? SelectedCharacter()
        {
            int i = _characterBox.SelectedIndex;
            return i >= 0 && i < _characters.Count ? _characters[i] : null;
        }

        private void ApplySelectedCharacter()
        {
            var c = SelectedCharacter();
            if (c == null) return;
            try
            {
                var cfg = ConfigStore.Load();
                cfg.MediaDir = c.Dir;
                cfg.Normalize();
                ConfigStore.Save(cfg);
                Log.Info("切换角色 dir=" + c.Dir + " name=" + c.Name);
                _dirBox.Text = c.Dir;
                RefreshCharacters();
                // 标签页懒加载：未构建时无需刷新，等首次打开对应标签时再按最新角色加载
                if (_actionsTabBuilt) LoadActionTimelineData();
                if (_gazeTabs.Count > 0) LoadGazeData();
                SignalReload();
                MessageBox.Show(this, "已切换到角色：" + c.Name + "。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "切换角色失败：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ExportSelectedCharacter()
        {
            var c = SelectedCharacter();
            if (c == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "导出角色包",
                Filter = "角色包|*.zip",
                FileName = (string.IsNullOrEmpty(c.Name) ? "角色" : c.Name) + ".zip"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string path = CharacterLibrary.Export(c.Dir, dlg.FileName);
                MessageBox.Show(this, "已导出角色包：\n" + path, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出失败：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ImportCharacter()
        {
            var dlg = new OpenFileDialog { Title = "导入角色包", Filter = "角色包|*.zip" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string name = Path.GetFileNameWithoutExtension(dlg.FileName);
                var info = CharacterLibrary.Import(dlg.FileName, name);
                RefreshCharacters();
                MessageBox.Show(this, "已导入角色：" + info.Name + "\n点击「应用所选角色」切换。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导入失败：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenAnchorWindow()
        {
            var c = SelectedCharacter();
            string dir = c != null ? c.Dir : ConfigStore.Load().ResolveMediaDir();
            var win = new AnchorWindow(dir) { Owner = this };
            if (win.ShowDialog() == true)
            {
                RefreshCharacters();
                MessageBox.Show(this, "面部锚点已保存并重新加载。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void OpenAboutWindow()
        {
            new AboutWindow { Owner = this }.ShowDialog();
        }

        private void OpenWebsite()
        {
            try { Process.Start(new ProcessStartInfo(BackendApi.BaseUrl) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, "打开官网失败：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        /// <summary>设置页「套餐」标签：基础版 / 全屏幕版 / 实验室版互斥单选，决定动态桌面使用哪一套素材图片。</summary>
        private FrameworkElement BuildCharacterTab()
        {
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            root.Children.Add(MakeLabel("角色管理"));
            var charRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            _characterBox.Width = 360;
            _characterBox.Height = 30;
            charRow.Children.Add(_characterBox);
            var applyBtn = MakeButton("应用所选角色");
            applyBtn.Margin = new Thickness(8, 0, 0, 0);
            applyBtn.Click += (s, e) => ApplySelectedCharacter();
            charRow.Children.Add(applyBtn);
            root.Children.Add(charRow);

            var charOps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            var exportBtn = MakeButton("导出角色…");
            exportBtn.Click += (s, e) => ExportSelectedCharacter();
            charOps.Children.Add(exportBtn);
            var importBtn = MakeButton("导入角色…");
            importBtn.Margin = new Thickness(8, 0, 0, 0);
            importBtn.Click += (s, e) => ImportCharacter();
            charOps.Children.Add(importBtn);
            var anchorBtn = MakeButton("标定面部锚点…");
            anchorBtn.Margin = new Thickness(8, 0, 0, 0);
            anchorBtn.Click += (s, e) => OpenAnchorWindow();
            charOps.Children.Add(anchorBtn);
            var aboutBtn = MakeButton("关于与协议…");
            aboutBtn.Margin = new Thickness(8, 0, 0, 0);
            aboutBtn.Click += (s, e) => OpenAboutWindow();
            charOps.Children.Add(aboutBtn);
            root.Children.Add(charOps);

            root.Children.Add(new TextBlock
            {
                Text = "点击动作素材放 素材目录\\reactions\\；注视素材放 素材目录\\gaze\\ 与 gaze_think\\，文件名统一为 gaze_{角度键}_x{X}y{Y}.png（如 gaze_a09c_x0y7.png：角度键 a01=正右顺时针每 22.5° 一档、b/c/d 为 11.25°/5.625° 细分档；XY 为 16×9 网格规范坐标，左下角 0,0，x 向右、y 向上），缺图按角度邻近回退。点击桌面空白触发表情动作，鼠标移动到不同格子切换对应注视角度。保存或应用后自动重新加载。",
                FontSize = 12,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 22)
            });

            return new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        /// <summary>设置页「角色生成」标签：内嵌原「生成我的角色 / 充值点数」页面结构，账号、点数充值与生成均走科学装修网站接口；不含方舟 Key 与提示词。</summary>
        private FrameworkElement BuildGenerationTab()
        {
            _generationPanel = new CharacterGenerationPanel();
            _generationPanel.CharacterApplied += dir =>
            {
                _dirBox.Text = dir;
                RefreshCharacters();
                if (_actionsTabBuilt) LoadActionTimelineData();
                if (_gazeTabs.Count > 0) LoadGazeData();
                SignalReload();
            };
            return new ScrollViewer
            {
                Content = _generationPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        private FrameworkElement BuildPlanTab()
        {
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            root.Children.Add(new TextBlock
            {
                Text = "套餐",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "选择动态桌面使用的素材版本。切换后点击下方「保存」立即生效；只过滤动态桌面可用图片，不删除、不移动素材目录里的任何文件。",
                FontSize = 12,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });
            IReadOnlyList<PlanOption> planOptions;
            try { planOptions = PlanCatalog.GetOptions(ConfigStore.Load().ResolveMediaDir()); }
            catch { planOptions = PlanCatalog.GetOptions(AppPaths.DefaultMediaDir); }
            foreach (var option in planOptions)
            {
                var card = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(14, 12, 14, 12),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                var content = new StackPanel();
                var radio = new RadioButton
                {
                    GroupName = "PlanSelection",
                    Content = option.Name + " · " + option.CountText + " · " + option.PriceText,
                    Tag = option.Key,
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LabelBrush,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                _planRadios.Add(radio);
                content.Children.Add(radio);
                content.Children.Add(new TextBlock
                {
                    Text = option.Summary,
                    FontSize = 12,
                    Foreground = MutedBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(22, 6, 0, 0)
                });
                card.Child = content;
                root.Children.Add(card);
            }
            root.Children.Add(new TextBlock
            {
                Text = PlanCatalog.BuildUsageNote(),
                FontSize = 12,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
            return new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        private string SelectedPlanKey()
        {
            foreach (var radio in _planRadios)
            {
                if (radio.IsChecked == true)
                    return PlanCatalog.Normalize(Convert.ToString(radio.Tag));
            }
            return PlanCatalog.Lab;
        }

        /// <summary>设置页「休息」标签：配置定时播放完整「休息」动作（击掌→随机托腮/待机→伸懒腰→待机）的开关与间隔（默认 30 分钟一次）。</summary>
        private FrameworkElement BuildRestTab()
        {
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            root.Children.Add(new TextBlock
            {
                Text = "休息",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "完整「休息」动作：双手在胸前合十击掌 → 咳嗽两声 → 伸懒腰 → 待机（击掌、咳嗽画面时播放对应音效）。"
                    + "普通待机（托腮/待机动作）与跨屏注视（鼠标在其他屏幕）期间都会按时触发：跨屏注视中到时间会先转为击掌并走完整套休息动作。"
                    + "每次休息动作完成后，角色会直接进入「一起听歌」分支：摘下右耳耳机递向屏幕前的用户（仅右声道按设定正常音量播放），"
                    + "整首播完一遍后自动收起左耳耳机回待机；只戴左耳听歌时，角色会用 7 张听歌注视帧（左上/正左/左下/正上/右上/正右/右下）跟随角色所在屏幕的鼠标方向，并在正面与 3 张闭眼变体间轮换，移动或拖拽图标都不会打断音乐；"
                    + "「单人听歌」是随机待机动作，与托腮、待机动作一起随机轮播（戴双耳播放整首音乐，仅轻微漏音；听歌中同样有 3 张闭眼表情变体轮换，可在动作页调试预览）。"
                    + "听歌音量在「常规」中设置。"
                    + "保存或应用后重新计时；修改间隔后需点击保存/应用生效。",
                FontSize = 12,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });
            var restChecks = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            _restEnabledBox.Foreground = LabelBrush;
            restChecks.Children.Add(_restEnabledBox);
            root.Children.Add(restChecks);
            var intervalRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            AddInlineText(intervalRow, "触发间隔");
            StyleNumberBox(_restIntervalMinutesBox);
            intervalRow.Children.Add(_restIntervalMinutesBox);
            AddInlineText(intervalRow, "分钟", 14);
            intervalRow.Children.Add(new TextBlock
            {
                Text = "范围 1–720 分钟，默认 30 分钟",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Foreground = MutedBrush
            });
            root.Children.Add(intervalRow);
            return new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        /// <summary>设置页「关于我们」标签：产品信息、官网入口与用户协议入口。</summary>
        private FrameworkElement BuildAboutUsTab()
        {
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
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
                Text = "科学设计 AI最不可替代的关系（客户端）",
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush
            });
            headerText.Children.Add(new TextBlock
            {
                Text = "版本 v" + VersionComparer.DisplayVersion() + " · 源码公开（非商业禁分发许可） · 动态桌面",
                FontSize = 12,
                Foreground = MutedBrush,
                Margin = new Thickness(0, 6, 0, 0)
            });
            header.Children.Add(headerText);
            root.Children.Add(header);

            root.Children.Add(new TextBlock
            {
                Text = "「AI最不可替代的关系」是一款 Windows 动态桌面软件：角色显示在桌面壁纸层，桌面图标与任务栏保持可用；支持桌面图标悬停注视、点击互动、导入/导出角色素材；本客户端通过科学装修网站账号登录、AI 点数充值与平台代调生成角色（方舟 API Key 与提示词不在客户端）。",
                FontSize = 12,
                Foreground = LabelBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            root.Children.Add(new TextBlock
            {
                Text = "官网：" + BackendApi.BaseUrl,
                FontSize = 12,
                Foreground = MutedBrush,
                Margin = new Thickness(0, 0, 0, 14)
            });

            var ops = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var siteBtn = MakeButton("访问官网");
            siteBtn.Click += (s, e) => OpenWebsite();
            ops.Children.Add(siteBtn);
            var termsBtn = MakeButton("用户协议与隐私说明…");
            termsBtn.Margin = new Thickness(8, 0, 0, 0);
            termsBtn.Click += (s, e) => OpenAboutWindow();
            ops.Children.Add(termsBtn);
            root.Children.Add(ops);

            return new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        /// <summary>设置页「检查更新」独立标签：检查公开更新接口，发现新版本后打开更新窗口。</summary>
        private FrameworkElement BuildUpdateTab()
        {
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            root.Children.Add(new TextBlock
            {
                Text = "检查更新",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "当前版本：v" + VersionComparer.DisplayVersion() + "（源码公开客户端）。更新源为官网公开软件下载接口；发现新版本时可一键下载并静默安装。",
                FontSize = 12,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });
            var updateButton = MakeButton("检查更新");
            updateButton.HorizontalAlignment = HorizontalAlignment.Left;
            var statusText = new TextBlock
            {
                Text = "点击「检查更新」获取最新版本。",
                FontSize = 12,
                Foreground = LabelBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            };
            updateButton.Click += async (s, e) => await CheckUpdateFromTabAsync(updateButton, statusText);
            root.Children.Add(updateButton);
            root.Children.Add(statusText);
            return new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        private async Task CheckUpdateFromTabAsync(Button updateButton, TextBlock statusText)
        {
            updateButton.IsEnabled = false;
            statusText.Text = "正在检查更新…";
            try
            {
                var result = await UpdateService.CheckAsync();
                var info = result.Info;
                if (info == null)
                {
                    statusText.Text = "更新服务暂不可用。";
                    return;
                }
                if (!result.HasUpdate)
                {
                    statusText.Text = "当前已是最新版本（v" + VersionComparer.DisplayVersion() + "）。";
                    return;
                }
                statusText.Text = "发现新版本 v" + info.Version + "（当前 v" + VersionComparer.DisplayVersion() + "）。";
                Log.Info("手动检查发现新版本 " + info.Version);
                var win = new UpdateWindow(info) { Owner = this };
                win.ShowDialog();
            }
            catch (Exception ex)
            {
                statusText.Text = "检查更新失败：" + ex.Message;
                Log.Info("手动检查更新失败：" + ex.Message);
            }
            finally
            {
                updateButton.IsEnabled = true;
            }
        }

        /// <summary>设置页「导出日志」独立标签：导出本机排障日志文件。</summary>
        private FrameworkElement BuildLogTab()
        {
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            root.Children.Add(new TextBlock
            {
                Text = "导出日志",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "日志仅保存在本机，用于排障；导出的日志文件由你自行保存和发送。",
                FontSize = 12,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });
            var exportButton = MakeButton("导出日志…");
            exportButton.HorizontalAlignment = HorizontalAlignment.Left;
            exportButton.Click += (s, e) => ExportLogFromSettings();
            root.Children.Add(exportButton);
            root.Children.Add(new TextBlock
            {
                Text = "日志目录：" + AppPaths.LogDir,
                FontSize = 11,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            });
            return new ScrollViewer
            {
                Content = root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        private void ExportLogFromSettings()
        {
            var dlg = new SaveFileDialog
            {
                Title = "导出日志",
                Filter = "日志文件|*.log|文本文件|*.txt",
                FileName = "AI最不可替代的关系日志_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string text = "";
                if (File.Exists(AppPaths.LogFile)) text += File.ReadAllText(AppPaths.LogFile);
                string old = AppPaths.LogFile + ".old";
                if (File.Exists(old)) text = File.ReadAllText(old) + Environment.NewLine + text;
                File.WriteAllText(dlg.FileName, text, new System.Text.UTF8Encoding(false));
                MessageBox.Show(this, "日志已导出：" + dlg.FileName, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出日志失败：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static void SignalReload()
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting("Local\\YiKouTianYa.DesktopReload", out var handle))
                {
                    using (handle) handle.Set();
                }
            }
            catch { }
        }

        private static bool IsAutoStartEnabled() => AutoStart.IsEnabled();

        private static void SetAutoStart(bool enabled) => AutoStart.SetEnabled(enabled);

        /// <summary>色块预览：直接显示当前配置的背景色。</summary>
        private void UpdateBackdropSwatch()
        {
            Color color;
            try
            {
                color = (Color)ColorConverter.ConvertFromString(
                    ConfigLimits.NormalizeHexColor(_backdropColorBox.Text));
            }
            catch { color = Color.FromRgb(27, 33, 46); }
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            _backdropSwatch.Background = brush;
            _backdropSwatch.ToolTip = string.Format("#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);
        }

        /// <summary>关闭背景显示时置灰底层背景色相关控件（此时直接显示系统壁纸，不受背景色影响）。</summary>
        private void UpdateBackdropControlsEnabled()
        {
            bool enabled = _backgroundEnabledBox.IsChecked == true;
            _backdropSwatch.IsEnabled = enabled;
            _backdropSwatch.Opacity = enabled ? 1.0 : 0.45;
            _backdropColorBox.IsEnabled = enabled;
        }

        /// <summary>窗口按物理像素居中到鼠标所在屏幕的工作区（兼容多屏与不同 DPI），超出工作区时先收缩到工作区大小。</summary>
        private void CenterOnCursorScreen()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                var wa = WinForms.Screen.FromPoint(WinForms.Cursor.Position).WorkingArea;
                NativeMethods.RECT rect;
                if (!NativeMethods.GetWindowRect(hwnd, out rect)) return;
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                bool resize = false;
                if (w > wa.Width) { w = wa.Width; resize = true; }
                if (h > wa.Height) { h = wa.Height; resize = true; }
                int x = wa.Left + (wa.Width - w) / 2;
                int y = wa.Top + (wa.Height - h) / 2;
                uint flags = NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE
                    | (resize ? 0u : NativeMethods.SWP_NOSIZE);
                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, resize ? w : 0, resize ? h : 0, flags);
            }
            catch { }
        }

        /// <summary>点击色块打开系统取色对话框，选中后直接写回配置值。</summary>
        private void PickBackdropColor()
        {
            Color current;
            try
            {
                current = (Color)ColorConverter.ConvertFromString(
                    ConfigLimits.NormalizeHexColor(_backdropColorBox.Text));
            }
            catch { current = Color.FromRgb(27, 33, 46); }
            using (var dlg = new WinForms.ColorDialog())
            {
                dlg.FullOpen = true;
                dlg.Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B);
                if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
                _backdropColorBox.Text = string.Format("#{0:X2}{1:X2}{2:X2}",
                    dlg.Color.R, dlg.Color.G, dlg.Color.B);
                UpdateBackdropSwatch();
            }
        }

        private void BrowseFolder()
        {
            using (var dialog = new WinForms.FolderBrowserDialog())
            {
                dialog.Description = "选择角色素材目录";
                dialog.ShowNewFolderButton = true;
                string current = _dirBox.Text.Trim();
                if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
                    dialog.SelectedPath = current;
                if (dialog.ShowDialog() == WinForms.DialogResult.OK)
                    _dirBox.Text = dialog.SelectedPath;
            }
        }

        private void OpenMediaDir()
        {
            string dir = _dirBox.Text.Trim();
            if (string.IsNullOrEmpty(dir)) dir = AppPaths.DefaultMediaDir;
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error("打开素材目录失败", ex);
                MessageBox.Show(this, "无法打开目录：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void SaveSettings(bool showMessage)
        {
            try
            {
                // 动作标签未打开过时不回写 actions.json，避免未加载的空编辑状态覆盖原文件
                if (_actionsTabBuilt) SaveActionTimelineData();
            }
            catch (Exception ex)
            {
                Log.Error("保存动作时间轴失败", ex);
                MessageBox.Show(this, "保存动作时间轴失败：" + ex.Message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var cfg = ConfigStore.Load();
            cfg.MediaDir = _dirBox.Text.Trim();
            if (string.IsNullOrEmpty(cfg.MediaDir)) cfg.MediaDir = AppPaths.DefaultMediaDir;
            if (!int.TryParse(_secondsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds))
                seconds = ConfigLimits.ImageSecondsDefault;
            if (seconds < ConfigLimits.ImageSecondsMin) seconds = ConfigLimits.ImageSecondsMin;
            if (seconds > ConfigLimits.ImageSecondsMax) seconds = ConfigLimits.ImageSecondsMax;
            cfg.ImageSeconds = seconds;
            cfg.MouseSampleMs = ParseSecondsToMs(_mouseSampleBox.Text, ConfigLimits.MouseSampleMin, ConfigLimits.MouseSampleMax, ConfigLimits.MouseSampleDefault);
            cfg.GazeIdleTimeoutMs = ParseSecondsToMs(_gazeIdleTimeoutBox.Text, ConfigLimits.GazeIdleTimeoutMin, ConfigLimits.GazeIdleTimeoutMax, ConfigLimits.GazeIdleTimeoutDefault);
            cfg.GazeDebounceMs = ParseSecondsToMs(_gazeDebounceBox.Text, ConfigLimits.GazeDebounceMin, ConfigLimits.GazeDebounceMax, ConfigLimits.GazeDebounceDefault);
            cfg.GazeFadeMinMs = ParseSecondsToMs(_gazeFadeMinBox.Text, ConfigLimits.GazeFadeMin, ConfigLimits.GazeFadeMax, ConfigLimits.GazeFadeMinDefault);
            cfg.GazeFadeMaxMs = ParseSecondsToMs(_gazeFadeMaxBox.Text, ConfigLimits.GazeFadeMin, ConfigLimits.GazeFadeMax, ConfigLimits.GazeFadeMaxDefault);
            if (cfg.GazeFadeMaxMs < cfg.GazeFadeMinMs) cfg.GazeFadeMaxMs = cfg.GazeFadeMinMs;
            cfg.IdleFadeMinMs = ParseSecondsToMs(_idleFadeMinBox.Text, ConfigLimits.IdleFadeMin, ConfigLimits.IdleFadeMax, ConfigLimits.IdleFadeMinDefault);
            cfg.IdleFadeMaxMs = ParseSecondsToMs(_idleFadeMaxBox.Text, ConfigLimits.IdleFadeMin, ConfigLimits.IdleFadeMax, ConfigLimits.IdleFadeMaxDefault);
            if (cfg.IdleFadeMaxMs < cfg.IdleFadeMinMs) cfg.IdleFadeMaxMs = cfg.IdleFadeMinMs;
            cfg.FlashEnabled = _flashEnabledBox.IsChecked == true;
            cfg.FlashEmitRate = ClampInt(_flashEmitRateBox.Text, ConfigLimits.FlashEmitRateMin, ConfigLimits.FlashEmitRateMax, ConfigLimits.FlashEmitRateDefault);
            cfg.FlashEmitRandom = ClampInt(_flashEmitRandomBox.Text, ConfigLimits.FlashEmitRandomMin, ConfigLimits.FlashEmitRandomMax, ConfigLimits.FlashEmitRandomDefault);
            cfg.FlashEmitCount = ClampInt(_flashEmitCountBox.Text, ConfigLimits.FlashEmitCountMin, ConfigLimits.FlashEmitCountMax, ConfigLimits.FlashEmitCountDefault);
            cfg.FlashOpacityPercent = ClampInt(_flashOpacityBox.Text, ConfigLimits.FlashOpacityMin, ConfigLimits.FlashOpacityMax, ConfigLimits.FlashOpacityDefault);
            cfg.FlashExpandMs = ParseSecondsToMs(_flashExpandBox.Text, ConfigLimits.FlashExpandMin, ConfigLimits.FlashExpandMax, ConfigLimits.FlashExpandDefault);
            cfg.FlashFadeMs = ParseSecondsToMs(_flashFadeBox.Text, ConfigLimits.FlashFadeMin, ConfigLimits.FlashFadeMax, ConfigLimits.FlashFadeDefault);
            cfg.FlashSpreadRadius = ClampInt(_flashSpreadRadiusBox.Text, ConfigLimits.FlashSpreadRadiusMin, ConfigLimits.FlashSpreadRadiusMax, ConfigLimits.FlashSpreadRadiusDefault);
            cfg.FlashBubbleInitialSize = ClampInt(_flashBubbleInitialBox.Text, ConfigLimits.FlashBubbleInitialSizeMin, ConfigLimits.FlashBubbleInitialSizeMax, ConfigLimits.FlashBubbleInitialSizeDefault);
            cfg.FlashBubbleInitialRandom = ClampInt(_flashBubbleInitialRandomBox.Text, ConfigLimits.FlashBubbleInitialRandomMin, ConfigLimits.FlashBubbleInitialRandomMax, ConfigLimits.FlashBubbleInitialRandomDefault);
            cfg.FlashBubbleFinalSize = ClampInt(_flashBubbleFinalBox.Text, ConfigLimits.FlashBubbleFinalSizeMin, ConfigLimits.FlashBubbleFinalSizeMax, ConfigLimits.FlashBubbleFinalSizeDefault);
            cfg.FlashBlur = ClampInt(_flashBlurBox.Text, ConfigLimits.FlashBlurMin, ConfigLimits.FlashBlurMax, ConfigLimits.FlashBlurDefault);
            cfg.FlashMouseAvoidRadius = ClampInt(_flashMouseAvoidRadiusBox.Text, ConfigLimits.FlashMouseAvoidRadiusMin, ConfigLimits.FlashMouseAvoidRadiusMax, ConfigLimits.FlashMouseAvoidRadiusDefault);
            cfg.RestEnabled = _restEnabledBox.IsChecked == true;
            cfg.RestIntervalMinutes = ClampInt(_restIntervalMinutesBox.Text, ConfigLimits.RestIntervalMinutesMin, ConfigLimits.RestIntervalMinutesMax, ConfigLimits.RestIntervalMinutesDefault);
            cfg.MusicUserVolumePercent = ClampInt(_musicVolumeBox.Text, ConfigLimits.MusicUserVolumeMin, ConfigLimits.MusicUserVolumeMax, ConfigLimits.MusicUserVolumeDefault);
            cfg.Order = _orderBox.SelectedIndex == 1 ? "sequential" : "shuffle";
            cfg.InteractEnabled = _interactBox.IsChecked == true;
            cfg.MouseTrailEnabled = _mouseTrailBox.IsChecked == true;
            cfg.UsageReportEnabled = _usageReportBox.IsChecked == true;
            cfg.ShowGazeGrid = _showGazeGridBox.IsChecked == true;
            cfg.BreathSoundEnabled = _breathSoundBox.IsChecked == true;
            cfg.WatermarkEnabled = _watermarkBox.IsChecked == true;
            cfg.WatermarkText = (_watermarkTextBox.Text ?? "").Trim();
            double wmX, wmY;
            cfg.WatermarkXPercent = TryParsePercent(_watermarkXBox.Text, out wmX) ? wmX : ConfigLimits.WatermarkXDefault;
            cfg.WatermarkYPercent = TryParsePercent(_watermarkYBox.Text, out wmY) ? wmY : ConfigLimits.WatermarkYDefault;
            cfg.BackgroundEnabled = _backgroundEnabledBox.IsChecked == true;
            cfg.BackdropColor = ConfigLimits.NormalizeHexColor(_backdropColorBox.Text);
            cfg.Plan = SelectedPlanKey();
            cfg.Normalize();
            ConfigStore.Save(cfg);
            UsageReporter.SetEnabled(cfg.UsageReportEnabled);
            SetAutoStart(_autoStartBox.IsChecked == true);
            Log.Info("配置已保存 mediaDir=" + cfg.MediaDir + " order=" + cfg.Order + " imageSeconds=" + cfg.ImageSeconds
                + " usageReport=" + cfg.UsageReportEnabled
                + " mouseSampleMs=" + cfg.MouseSampleMs
                + " gazeIdleTimeoutMs=" + cfg.GazeIdleTimeoutMs
                + " gazeDebounceMs=" + cfg.GazeDebounceMs + " gazeFadeMs=" + cfg.GazeFadeMinMs + "-" + cfg.GazeFadeMaxMs
                + " idleFadeMs=" + cfg.IdleFadeMinMs + "-" + cfg.IdleFadeMaxMs + " interact=" + cfg.InteractEnabled
                + " mouseTrail=" + cfg.MouseTrailEnabled
                + " breathSound=" + cfg.BreathSoundEnabled + " plan=" + cfg.Plan + " background=" + cfg.BackgroundEnabled + " backdrop=" + cfg.BackdropColor
                + " watermark=" + cfg.WatermarkEnabled + "(" + cfg.WatermarkText + ")@" + cfg.WatermarkXPercent.ToString("0.##", CultureInfo.InvariantCulture) + "%," + cfg.WatermarkYPercent.ToString("0.##", CultureInfo.InvariantCulture) + "%"
                + " flash=" + cfg.FlashEnabled + "/" + cfg.FlashOpacityPercent + "/" + cfg.FlashExpandMs + "/" + cfg.FlashFadeMs
                + "/emit=" + cfg.FlashEmitRate + "," + cfg.FlashEmitRandom + "," + cfg.FlashEmitCount
                + "/bubble=" + cfg.FlashSpreadRadius + "," + cfg.FlashBubbleInitialSize + "(" + cfg.FlashBubbleInitialRandom + "%)->" + cfg.FlashBubbleFinalSize + "," + cfg.FlashBlur + ",avoid=" + cfg.FlashMouseAvoidRadius
                + " rest=" + cfg.RestEnabled + "/" + cfg.RestIntervalMinutes + "min"
                + " musicVol=" + cfg.MusicUserVolumePercent + "%");

            // 通知正在运行的动态桌面重新加载
            try
            {
                if (EventWaitHandle.TryOpenExisting("Local\\YiKouTianYa.DesktopReload", out var handle))
                {
                    using (handle) handle.Set();
                }
            }
            catch { }

            if (showMessage)
                MessageBox.Show(this, "设置已保存，动态桌面已重新加载。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                Log.Info("设置已应用，动态桌面已重新加载");
        }
    }
}
