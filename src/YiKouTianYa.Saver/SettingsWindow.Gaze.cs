#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace YiKouTianYa.Saver
{
    // 设置窗口注视标签页：站立注视（gaze）与托腮注视（gaze_think，非图标区域运行时也可触发），每页 576 格网格（16×9 基准每格 2×2）+ 预览 + 调试同步
    internal sealed partial class SettingsWindow
    {
        private sealed class GazeTabState
        {
            public string Title = "";
            public string FolderName = "gaze";
            public bool IsStanding = true;
            public string FolderDir = "";
            public ComboBox ScreenBox = new ComboBox();
            public Button DebugButton = new Button();
            public Grid Grid = new Grid();
            public Border?[,] Cells = new Border?[GazeMap.FineCols + 1, GazeMap.FineRows + 1];
            public string[,] Keys = new string[GazeMap.FineCols + 1, GazeMap.FineRows + 1];
            public bool[,] KeyIsFallback = new bool[GazeMap.FineCols + 1, GazeMap.FineRows + 1];
            public bool[,] KeyIsDuplicate = new bool[GazeMap.FineCols + 1, GazeMap.FineRows + 1];
            public int SelectedCol = 1;
            public int SelectedRow = 1;
            public Image PreviewImage = new Image();
            public TextBlock FileNameText = new TextBlock();
            public TextBlock CellInfoText = new TextBlock();
            public TextBlock HoverCellText = new TextBlock();
            public Dictionary<string, string> StandingClips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public GazeClipResolver? StandingResolver;
            public DebugPipeClient Pipe = new DebugPipeClient();
            public bool DebugActive;
            public DebugScreen? DebugScreen;
            public string FrontPath = "";
            public string[,] RedReason = new string[GazeMap.FineCols + 1, GazeMap.FineRows + 1];
            public Dictionary<string, BitmapImage?> PreviewCache = new Dictionary<string, BitmapImage?>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly List<GazeTabState> _gazeTabs = new List<GazeTabState>();
        private CharacterManifest _gazeManifest = new CharacterManifest();
        private double _gazeAnchorX = GazeMap.AnchorX;
        private static readonly Brush GazeLineBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225));
        private static readonly Brush GazeSelectedBg = new SolidColorBrush(Color.FromRgb(219, 234, 254));
        private static readonly Brush GazeRedBg = new SolidColorBrush(Color.FromRgb(254, 226, 226));
        private static readonly Brush GazeRedBorder = new SolidColorBrush(Color.FromRgb(220, 38, 38));

        private FrameworkElement BuildGazeTab(string title, string folderName, bool isStanding)
        {
            var state = new GazeTabState { Title = title, FolderName = folderName, IsStanding = isStanding };
            _gazeTabs.Add(state);

            var root = new Grid { Margin = new Thickness(20, 14, 20, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var bar = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(new TextBlock
            {
                Text = title + "网格（576 格：16×9 每格 2×2）",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            });
            bar.Children.Add(new TextBlock
            {
                Text = "屏幕",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 4, 0)
            });
            state.ScreenBox.Width = 165;
            state.ScreenBox.Height = 30;
            state.ScreenBox.VerticalContentAlignment = VerticalAlignment.Center;
            state.ScreenBox.DisplayMemberPath = "Label";
            state.ScreenBox.Margin = new Thickness(0, 0, 8, 0);
            bar.Children.Add(state.ScreenBox);
            state.DebugButton = MakeButton("调试");
            state.DebugButton.Height = 30;
            state.DebugButton.MinWidth = 62;
            state.DebugButton.Click += (s, e) => ToggleGazeDebug(state);
            bar.Children.Add(state.DebugButton);
            Grid.SetRow(bar, 0);
            root.Children.Add(bar);

            string hintText = isStanding
                ? "网格 576 格（16×9 基准每格 2×2，素材目录 videos\\gaze）；设置页与运行时共用同一张 576 格映射表。格子不显示缩略图：仅显示格子本身，红色 = 重复（不同方向键共用同一素材或内容相同）或缺图（该方向独立素材缺失，运行时回退其他方向）；点选格子后在右侧预览对应素材与 XY 坐标（x 向右 0~31、y 向上 0~17，左下角为原点）。"
                : "托腮注视网格 576 格（16×9 基准每格 2×2，素材目录 videos\\gaze_think）；设置页与运行时共用同一张 576 格映射表。格子不显示缩略图：红色 = 重复（不同方向键共用同一素材或内容相同）或缺图；点选格子后在右侧预览对应素材与 XY 坐标（x 向右 0~31、y 向上 0~17，左下角为原点）。";
            var hint = new TextBlock
            {
                Text = hintText,
                FontSize = 11,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 10)
            };
            Grid.SetRow(hint, 1);
            root.Children.Add(hint);

            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310) });
            Grid.SetRow(content, 2);
            root.Children.Add(content);

            var gridBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = GazeLineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4)
            };
            state.Grid = new Grid { Background = Brushes.White };
            for (int c = 0; c < GazeMap.FineCols; c++)
                state.Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < GazeMap.FineRows; r++)
                state.Grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            gridBorder.Child = state.Grid;
            Grid.SetColumn(gridBorder, 0);
            content.Children.Add(gridBorder);

            var previewBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = GazeLineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var previewStack = new StackPanel();
            previewStack.Children.Add(new TextBlock
            {
                Text = title + "素材预览",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });
            state.PreviewImage = new Image
            {
                Height = 190,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            previewStack.Children.Add(state.PreviewImage);
            state.FileNameText = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            previewStack.Children.Add(state.FileNameText);
            state.CellInfoText = new TextBlock
            {
                FontSize = 11,
                Foreground = MutedBrush,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            previewStack.Children.Add(state.CellInfoText);
            state.HoverCellText.Text = "鼠标所在格：移动鼠标到左侧网格查看（格底标注 XY 坐标与方向键）";
            state.HoverCellText.FontSize = 11;
            state.HoverCellText.Foreground = MutedBrush;
            state.HoverCellText.Margin = new Thickness(0, 8, 0, 0);
            state.HoverCellText.TextWrapping = TextWrapping.Wrap;
            previewStack.Children.Add(state.HoverCellText);
            previewStack.Children.Add(new TextBlock
            {
                Text = "每格图片按完整画幅缩放显示，底部标 XY 坐标（左下角 0,0，x 向右、y 向上）与方向键（a01~a16/b/c/d）；正面格显示站立正面 / 托腮主画面。",
                FontSize = 11,
                Foreground = MutedBrush,
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            state.Grid.MouseMove += (s, e) =>
            {
                if (state.Grid.ActualWidth <= 0 || state.Grid.ActualHeight <= 0) return;
                var p = e.GetPosition(state.Grid);
                int hc = Math.Max(1, Math.Min(GazeMap.FineCols, (int)(p.X / state.Grid.ActualWidth * GazeMap.FineCols) + 1));
                int hr = Math.Max(1, Math.Min(GazeMap.FineRows, (int)(p.Y / state.Grid.ActualHeight * GazeMap.FineRows) + 1));
                string hk = state.Keys[hc, hr] ?? "";
                state.HoverCellText.Text = "鼠标所在格：r" + hr + "c" + hc + "（XY 坐标 x=" + (hc - 1) + " y=" + (GazeMap.FineRows - hr) + "）· "
                    + "16×9 基准格 r" + ((hr - 1) / GazeMap.SubRows + 1) + "c" + ((hc - 1) / GazeMap.SubCols + 1)
                    + (hk.Length > 0 ? " · 方向键 " + hk : " · 正面");
            };
            state.Grid.MouseLeave += (s, e) =>
            {
                state.HoverCellText.Text = "鼠标所在格：移动鼠标到左侧网格查看（格底标注 XY 坐标与方向键）";
            };
            previewBorder.Child = previewStack;
            Grid.SetColumn(previewBorder, 2);
            content.Children.Add(previewBorder);

            FillScreenCombo(state.ScreenBox);
            state.ScreenBox.SelectionChanged += (s, e) => OnGazeDebugScreenChanged(state);
            return root;
        }

        // ===== 加载角色锚点、构建格子与预览 =====

        private void LoadGazeData()
        {
            try { _actionsMediaDir = ConfigStore.Load().ResolveMediaDir(); } catch { }
            if (_actionsMediaDir.Length == 0) return;
            try { _gazeManifest = CharacterManifest.Load(_actionsMediaDir); } catch { _gazeManifest = new CharacterManifest(); }
            GazeMap.TryLoadCatalog(_actionsMediaDir, out _);
            var actions = ActionManifest.Load(_actionsMediaDir);
            _gazeAnchorX = Math.Max(0.02, Math.Min(0.98, _gazeManifest.AnchorX + actions.CharacterOffsetX));
            string staticPath = actions.Resolve(actions.IdleStatic);
            if (staticPath.Length > 0 && !File.Exists(staticPath)) staticPath = "";
            string standingFront = GazeAssetResolver.FindStandingFront(_actionsMediaDir);

            foreach (var state in _gazeTabs)
            {
                state.PreviewCache.Clear();
                state.FolderDir = Path.Combine(_actionsMediaDir, state.FolderName);
                try { Directory.CreateDirectory(state.FolderDir); } catch { }
                state.FrontPath = state.IsStanding ? standingFront : staticPath;
                if (state.IsStanding)
                {
                    state.StandingClips = GazeAssetResolver.BuildStandingClipMap(state.FolderDir);
                    state.StandingResolver = new GazeClipResolver(state.StandingClips, Array.Empty<string>(),
                        _actionsMediaDir, (a, b) => a, PlanCatalog.Lab);
                }
                RebuildGazeGrid(state);
                int faceCol = Math.Min(GazeMap.FineCols, (int)(_gazeAnchorX * GazeMap.FineCols)) + 1;
                int faceRow = Math.Min(GazeMap.FineRows, (int)(_gazeManifest.AnchorY * GazeMap.FineRows)) + 1;
                SelectGazeCell(state, faceCol, faceRow);
                FillScreenCombo(state.ScreenBox);
            }
        }

        private void RebuildGazeGrid(GazeTabState state)
        {
            state.Grid.Children.Clear();
            for (int r = 0; r <= GazeMap.FineRows; r++)
            {
                for (int c = 0; c <= GazeMap.FineCols; c++)
                {
                    state.Cells[c, r] = null;
                    state.Keys[c, r] = "";
                    state.KeyIsFallback[c, r] = false;
                    state.KeyIsDuplicate[c, r] = false;
                    state.RedReason[c, r] = "";
                }
            }
            // 单一映射：直接调用 GazeMap.ComputeCellKey（与运行时 ComputeGridKey 同一函数、同一 576 格表）
            string[,] resolvedPaths = new string[GazeMap.FineCols + 1, GazeMap.FineRows + 1];
            var pathToKeys = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            for (int r = 1; r <= GazeMap.FineRows; r++)
            {
                for (int c = 1; c <= GazeMap.FineCols; c++)
                {
                    string key = GazeMap.ComputeCellKey(c, r, _gazeAnchorX, _gazeManifest.AnchorY, _gazeManifest.NearDistance);
                    state.Keys[c, r] = key;
                    string resolvedPath = ResolveGazePath(state, key);
                    resolvedPaths[c, r] = resolvedPath;
                    if (resolvedPath.Length > 0 && key.Length > 0)
                    {
                        if (!pathToKeys.TryGetValue(resolvedPath, out var keySet))
                        {
                            keySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            pathToKeys[resolvedPath] = keySet;
                        }
                        keySet.Add(key);
                    }
                }
            }
            var duplicateKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 重复①：不同方向键解析到同一个文件
            foreach (var pair in pathToKeys)
            {
                if (pair.Value.Count > 1)
                    foreach (var k in pair.Value) duplicateKeys.Add(k);
            }
            // 重复②：不同方向键的素材内容完全相同（如 a15 与 a15b）
            // 只对字节长度相同的文件做哈希：长度不同不可能内容相同，避免每次打开设置页读取全部大图
            var pathsByLength = new Dictionary<long, List<string>>();
            foreach (var p in pathToKeys.Keys)
            {
                long len;
                try { len = new FileInfo(p).Length; }
                catch { continue; }
                if (!pathsByLength.TryGetValue(len, out var list))
                {
                    list = new List<string>();
                    pathsByLength[len] = list;
                }
                list.Add(p);
            }
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                foreach (var group in pathsByLength)
                {
                    if (group.Value.Count < 2) continue;
                    var hashToPaths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in group.Value)
                    {
                        string fileHash;
                        try
                        {
                            using (var fs = File.OpenRead(p))
                                fileHash = BitConverter.ToString(md5.ComputeHash(fs)).Replace("-", "");
                        }
                        catch { continue; }
                        if (!hashToPaths.TryGetValue(fileHash, out var plist))
                        {
                            plist = new List<string>();
                            hashToPaths[fileHash] = plist;
                        }
                        plist.Add(p);
                    }
                    foreach (var hp in hashToPaths)
                    {
                        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var p in hp.Value)
                            foreach (var k in pathToKeys[p]) keys.Add(k);
                        if (keys.Count > 1)
                            foreach (var k in keys) duplicateKeys.Add(k);
                    }
                }
            }
            var lineBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
            for (int r = 1; r <= GazeMap.FineRows; r++)
            {
                for (int c = 1; c <= GazeMap.FineCols; c++)
                {
                    string key = state.Keys[c, r] ?? "";
                    string resolved = resolvedPaths[c, r] ?? "";
                    string expectedName = key.Length > 0 ? GazeMap.FileNameForKey(key) : "";
                    string resolvedName = resolved.Length > 0 ? Path.GetFileName(resolved) : "";
                    // 缺图：该格应有的独立素材不存在（含回退到其他方向或完全无图）
                    bool missing = key.Length > 0
                        ? resolvedName.Length == 0 || !string.Equals(resolvedName, expectedName, StringComparison.OrdinalIgnoreCase)
                        : resolved.Length == 0;
                    // 重复：不同方向键解析到同一文件，或不同方向键的素材内容完全相同
                    bool duplicate = key.Length > 0 && duplicateKeys.Contains(key);
                    state.KeyIsFallback[c, r] = missing;
                    state.KeyIsDuplicate[c, r] = duplicate;
                    string reason = missing && duplicate ? "缺图+重复" : (missing ? "缺图" : (duplicate ? "重复" : ""));
                    state.RedReason[c, r] = reason;
                    bool isRed = missing || duplicate;
                    int col = c, row = r;
                    int baseRow = (r - 1) / GazeMap.SubRows + 1;
                    int baseCol = (c - 1) / GazeMap.SubCols + 1;
                    int subRow = (r - 1) % GazeMap.SubRows + 1;
                    int subCol = (c - 1) % GazeMap.SubCols + 1;
                    var border = new Border
                    {
                        Background = isRed ? GazeRedBg : Brushes.White,
                        BorderBrush = isRed ? GazeRedBorder : lineBrush,
                        BorderThickness = new Thickness(isRed ? 1.2 : 0.5),
                        ToolTip = "576 格 r" + row + "c" + col + " · XY 坐标 (x=" + (c - 1) + ", y=" + (GazeMap.FineRows - r) + ")"
                            + " · 16×9 基准格 r" + baseRow + "c" + baseCol + "（第 " + subRow + "×" + subCol + " 象限）"
                            + " · 方向键 " + (key.Length > 0 ? key : "正面")
                            + (reason.Length > 0 ? " · 标记：" + reason : "") + "\n"
                            + (resolved.Length > 0
                                ? state.FolderName + "/" + resolvedName
                                : state.FolderName + "/" + GazeMap.FileNameForKey(key) + "（缺图）"),
                        Cursor = Cursors.Hand
                    };
                    border.MouseLeftButtonDown += (s, e) =>
                    {
                        SelectGazeCell(state, col, row);
                        if (state.DebugActive) SyncGazeDebug(state);
                        e.Handled = true;
                    };
                    Grid.SetColumn(border, c - 1);
                    Grid.SetRow(border, r - 1);
                    state.Cells[c, r] = border;
                    state.Grid.Children.Add(border);
                }
            }
        }

        private void SelectGazeCell(GazeTabState state, int col, int row)
        {
            col = Math.Max(1, Math.Min(GazeMap.FineCols, col));
            row = Math.Max(1, Math.Min(GazeMap.FineRows, row));
            state.SelectedCol = col;
            state.SelectedRow = row;
            for (int r = 1; r <= GazeMap.FineRows; r++)
            {
                for (int c = 1; c <= GazeMap.FineCols; c++)
                {
                    var border = state.Cells[c, r];
                    if (border == null) continue;
                    bool selected = c == col && r == row;
                    bool isRed = state.KeyIsFallback[c, r] || state.KeyIsDuplicate[c, r];
                    border.Background = isRed ? GazeRedBg : (selected ? GazeSelectedBg : Brushes.White);
                    border.BorderBrush = selected ? BlockSelectedBrush : (isRed ? GazeRedBorder : GazeLineBrush);
                    border.BorderThickness = new Thickness(selected ? 2 : (isRed ? 1.2 : 0.5));
                }
            }
            string key = state.Keys[col, row] ?? "";
            string path = ResolveGazePath(state, key);
            // 格子预览切换加短淡入，避免待机正面与左右侧向之间瞬间硬切
            state.PreviewImage.BeginAnimation(UIElement.OpacityProperty, null);
            if (path.Length > 0)
            {
                state.PreviewImage.Source = LoadGazePreview(state, path);
                state.PreviewImage.Opacity = 0;
                var previewFade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                state.PreviewImage.BeginAnimation(UIElement.OpacityProperty, previewFade);
            }
            else
            {
                state.PreviewImage.Source = null;
                state.PreviewImage.Opacity = 1;
            }
            if (path.Length > 0)
            {
                state.FileNameText.Text = Path.GetFileName(path);
            }
            else if (key.Length == 0)
            {
                string frontName = state.IsStanding ? "01_待机_定妆.png" : "托腮_12_托腮主画面.png";
                state.FileNameText.Text = "缺图：" + frontName;
            }
            else
            {
                state.FileNameText.Text = "缺图：" + state.FolderName + "/" + GazeMap.FileNameForKey(key);
            }
            string redReason = state.RedReason[col, row] ?? "";
            int baseRow = (row - 1) / GazeMap.SubRows + 1;
            int baseCol = (col - 1) / GazeMap.SubCols + 1;
            int subRow = (row - 1) % GazeMap.SubRows + 1;
            int subCol = (col - 1) % GazeMap.SubCols + 1;
            state.CellInfoText.Text = "576 格 r" + row + "c" + col + " · XY 坐标 (x=" + (col - 1) + ", y=" + (GazeMap.FineRows - row) + ")"
                + " · 16×9 基准格 r" + baseRow + "c" + baseCol + "（第 " + subRow + "×" + subCol + " 象限）"
                + " · 方向键 " + (key.Length > 0 ? key : "(正面)")
                + (redReason.Length > 0 ? " · 标记：" + redReason : "")
                + " · 目录 videos\\" + state.FolderName;
        }

        private string ResolveGazePath(GazeTabState state, string key)
        {
            if (string.IsNullOrEmpty(key)) return state.FrontPath;
            if (state.IsStanding)
            {
                // 与运行时站立注视走同一个 GazeClipResolver（键表构建规则相同），保证同格同图
                if (state.StandingResolver != null) return state.StandingResolver.FindGazeClip(key) ?? "";
                return GazeAssetResolver.FindFile(state.FolderDir, key);
            }
            return GazeAssetResolver.FindFile(state.FolderDir, key);
        }

        private BitmapImage? LoadGazePreview(GazeTabState state, string path)
        {
            if (state.PreviewCache.TryGetValue(path, out var cached)) return cached;
            BitmapImage? bmp = null;
            try
            {
                bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = 520;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
            }
            catch { bmp = null; }
            state.PreviewCache[path] = bmp;
            return bmp;
        }

        // ===== 注视调试同步 =====

        private void OnGazeDebugScreenChanged(GazeTabState state)
        {
            if (!state.DebugActive) return;
            var old = state.DebugScreen;
            var cur = SelectedDebugScreen(state.ScreenBox);
            if (old != null && (cur == null || old.BoundsToken != cur.BoundsToken))
                state.Pipe.SendStop(old);
            state.DebugScreen = cur;
            if (cur != null) SyncGazeDebug(state);
        }

        private void ToggleGazeDebug(GazeTabState state)
        {
            if (state.DebugActive)
            {
                StopGazeDebug(state);
                return;
            }
            var screen = SelectedDebugScreen(state.ScreenBox);
            if (screen == null)
            {
                MessageBox.Show(this, "没有可用的显示器。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string key = state.SelectedCol >= 1 && state.SelectedRow >= 1 ? (state.Keys[state.SelectedCol, state.SelectedRow] ?? "") : "";
            string path = ResolveGazePath(state, key);
            if (path.Length == 0)
            {
                MessageBox.Show(this, state.Title + "缺少素材：" + state.FolderName + "/" + GazeMap.FileNameForKey(key)
                    + "，补图后再调试。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            state.DebugActive = true;
            state.DebugScreen = screen;
            if (state.DebugButton != null) state.DebugButton.Content = "停止调试";
            SyncGazeDebug(state);
            Log.Info(state.Title + "调试开始 screen=" + screen.BoundsToken + " cell=" + state.SelectedCol + "," + state.SelectedRow);
        }

        private void SyncGazeDebug(GazeTabState state)
        {
            if (!state.DebugActive || state.DebugScreen == null) return;
            string key = state.SelectedCol >= 1 && state.SelectedRow >= 1 ? (state.Keys[state.SelectedCol, state.SelectedRow] ?? "") : "";
            string path = ResolveGazePath(state, key);
            if (path.Length == 0)
            {
                Log.Info(state.Title + "调试跳过缺图 folder=" + state.FolderName + " key=" + key);
                return;
            }
            state.Pipe.SendShow(state.DebugScreen, path);
        }

        private void StopGazeDebug(GazeTabState state)
        {
            if (!state.DebugActive) return;
            state.DebugActive = false;
            var screen = state.DebugScreen;
            state.DebugScreen = null;
            if (state.DebugButton != null) state.DebugButton.Content = "调试";
            if (screen != null) state.Pipe.SendStop(screen);
            Log.Info(state.Title + "调试停止");
        }

        private void StopAllGazeDebug()
        {
            foreach (var state in _gazeTabs)
            {
                StopGazeDebug(state);
                try { state.Pipe.Dispose(); } catch { }
            }
        }
    }
}
