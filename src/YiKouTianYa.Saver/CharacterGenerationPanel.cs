using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 设置页「角色生成」标签：保留原「生成我的角色 / 充值点数」页面结构并直接内嵌在标签页内。
    /// 账号登录（微信扫码 / 手机验证码）、AI 点数余额、微信/支付宝充值付款二维码与角色生成全部走科学装修网站接口；
    /// 客户端不包含方舟 API Key 与提示词，提示词与扣点校验都在私有服务端。
    /// </summary>
    internal sealed class CharacterGenerationPanel : UserControl
    {
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        private readonly TextBlock _accountLabel = new TextBlock { Text = "未登录", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)) };
        private readonly Button _rechargeButton = new Button { Content = "充值点数…" };
        private readonly Button _refreshButton = new Button { Content = "刷新余额" };
        private readonly Button _logoutButton = new Button { Content = "退出登录" };
        private readonly AccountLoginPanel _loginPanel = new AccountLoginPanel();

        // 内嵌充值区（原充值点数窗口内容直接显示在标签页内）
        private readonly StackPanel _rechargeSection = new StackPanel();
        private readonly ComboBox _rechargePackageBox = new ComboBox { Height = 30, Width = 260 };
        private readonly RadioButton _wechatRadio = new RadioButton { Content = "微信支付" };
        private readonly RadioButton _alipayRadio = new RadioButton { Content = "支付宝" };
        private readonly TextBlock _rechargeBalanceText = new TextBlock { Text = "", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        private readonly Image _rechargeQrImage = new Image { Width = 210, Height = 210, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        private readonly TextBlock _rechargeQrPlaceholder = new TextBlock
        {
            Text = "选择套餐和支付方式后\r\n点击「生成支付二维码」\r\n这里会显示微信/支付宝付款码",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(10)
        };
        private readonly TextBlock _rechargeStatusText = new TextBlock { Text = "", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly Button _createOrderButton = new Button { Content = "生成支付二维码" };
        private readonly DispatcherTimer _rechargeTimer = new DispatcherTimer();
        private readonly List<RechargePackage> _rechargePackages = new List<RechargePackage>();
        private bool _rechargePolling;
        private bool _rechargeEnabled;
        private bool _wechatPayEnabled;
        private bool _alipayPayEnabled;
        private string _rechargeOrderNo = "";

        // 角色生成区控件（与原生成窗口结构一致）
        private readonly TextBox _photoBox = new TextBox { IsReadOnly = true };
        private readonly Button _browseButton = new Button { Content = "选择参考照…" };
        private readonly ComboBox _planBox = new ComboBox();
        private readonly TextBox _styleBox = new TextBox();
        private readonly TextBlock _costLabel = new TextBlock { Text = "", Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        private readonly Border _previewHost = new Border();
        private readonly Image _previewImage = new Image { Stretch = Stretch.Uniform };
        private readonly Button _baseButton = new Button { Content = "生成定妆样张（1 张）" };
        private readonly Button _confirmButton = new Button { Content = "确认定妆，生成整套（剩余 28 张）" };
        private readonly Button _cancelButton = new Button { Content = "取消生成" };
        private readonly TextBlock _anchorLabel = new TextBlock { Text = "", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), TextWrapping = TextWrapping.Wrap };
        private readonly ProgressBar _progress = new ProgressBar { Height = 18, Minimum = 0, Maximum = CharacterPlan.StandardTotal };
        private readonly TextBlock _statusText = new TextBlock { Text = "", TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)) };

        private AccountSession? _session;
        private AiUsageInfo? _usage;
        private CharacterPlanInfo? _planStandard;
        private CharacterPlanInfo? _planComplete;
        private string _photoPath = "";
        private string _photoDataUrl = "";
        private byte[]? _baseBytes;
        private string _baseDataUrl = "";
        private bool _busy;
        private double _anchorX = GazeMap.AnchorX;
        private double _anchorY = GazeMap.AnchorY;
        private CancellationTokenSource? _batchCts;

        /// <summary>整套生成完成并切换素材目录后触发，供设置窗口刷新角色列表与当前目录。</summary>
        public event Action<string>? CharacterApplied;

        public CharacterGenerationPanel()
        {
            BuildUi();
            _rechargeTimer.Interval = TimeSpan.FromSeconds(2);
            _rechargeTimer.Tick += async (s, e) => await PollRechargeOrderAsync();
            _loginPanel.AccountChanged += async () => await OnAccountChangedAsync();
            Loaded += async (s, e) =>
            {
                await InitializeAsync();
                if (!string.IsNullOrEmpty(_rechargeOrderNo) && !_rechargeTimer.IsEnabled) _rechargeTimer.Start();
            };
            Unloaded += (s, e) => _rechargeTimer.Stop();
        }

        private Window? OwnerWindow => Window.GetWindow(this);

        private MessageBoxResult ShowMessage(string text, string title, MessageBoxButton buttons, MessageBoxImage image)
        {
            var owner = OwnerWindow;
            return owner != null
                ? MessageBox.Show(owner, text, title, buttons, image)
                : MessageBox.Show(text, title, buttons, image);
        }

        private void ShowWarning(string text) => ShowMessage(text, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);

        /// <summary>设置窗口关闭时停止充值轮询计时器。</summary>
        public void StopTimers()
        {
            _rechargeTimer.Stop();
        }

        private static Brush Muted => new SolidColorBrush(Color.FromRgb(100, 116, 139));
        private static Brush LabelBrush => new SolidColorBrush(Color.FromRgb(51, 65, 85));

        private void BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(28, 22, 28, 22) };

            // 头部（与原「生成我的角色」页面一致）
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new Image
            {
                Source = AppIcon.HeaderLogo,
                Width = 48,
                Height = 48,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Top
            });
            var headerText = new StackPanel();
            headerText.Children.Add(new TextBlock
            {
                Text = "生成我的角色",
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(23, 32, 51))
            });
            headerText.Children.Add(new TextBlock
            {
                Text = "使用科学装修网站账号登录并充值 AI 点数后，由平台统一点数调用生成角色素材（透明背景）：标准套 29 张（5 待机 + 8 点击动作 + 16 基线注视），可选完整套 64 张（再加 16 中间注视 + 12 细分注视 + 4 左侧近距 + 3 左侧近距中间档）。",
                FontSize = 12,
                Foreground = Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
            header.Children.Add(headerText);
            root.Children.Add(header);
            root.Children.Add(new Border { Height = 14 });

            // 账号栏
            var accountRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            _accountLabel.Margin = new Thickness(0, 0, 14, 0);
            _accountLabel.FontSize = 13;
            _accountLabel.FontWeight = FontWeights.SemiBold;
            accountRow.Children.Add(_accountLabel);
            StyleSmallButton(_rechargeButton, 110);
            _rechargeButton.Click += (s, e) => ScrollRechargeIntoView();
            accountRow.Children.Add(_rechargeButton);
            StyleSmallButton(_refreshButton, 90);
            _refreshButton.Margin = new Thickness(8, 0, 0, 0);
            _refreshButton.Click += async (s, e) => await RefreshAllAsync(true);
            accountRow.Children.Add(_refreshButton);
            StyleSmallButton(_logoutButton, 90);
            _logoutButton.Margin = new Thickness(8, 0, 0, 0);
            _logoutButton.Click += async (s, e) => await LogoutAsync();
            accountRow.Children.Add(_logoutButton);
            root.Children.Add(accountRow);

            // 网站账号登录区（未登录时显示：微信扫码 + 手机验证码，未注册手机号验证后自动创建）
            _loginPanel.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(_loginPanel);

            // 内嵌充值区（登录后显示：套餐、支付方式、微信/支付宝付款二维码、到账轮询）
            BuildRechargeSection();
            root.Children.Add(_rechargeSection);

            // 1. 参考照与风格
            root.Children.Add(MakeSectionLabel("1. 参考照与风格"));
            var photoRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            photoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            photoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _photoBox.Height = 30;
            _photoBox.Padding = new Thickness(6, 0, 6, 0);
            photoRow.Children.Add(_photoBox);
            StyleSmallButton(_browseButton, 112);
            _browseButton.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(_browseButton, 1);
            _browseButton.Click += (s, e) => BrowsePhoto();
            photoRow.Children.Add(_browseButton);
            root.Children.Add(photoRow);

            root.Children.Add(new TextBlock { Text = "角色风格描述（用于生成定妆图，人物会按标准构图放在画面偏右）", FontSize = 12, Foreground = LabelBrush, Margin = new Thickness(0, 0, 0, 4) });
            _styleBox.AcceptsReturn = true;
            _styleBox.TextWrapping = TextWrapping.Wrap;
            _styleBox.Height = 56;
            _styleBox.Padding = new Thickness(6, 4, 6, 4);
            _styleBox.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(_styleBox);

            var planRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            planRow.Children.Add(new TextBlock { Text = "生成套别", VerticalAlignment = VerticalAlignment.Center, Foreground = LabelBrush, Margin = new Thickness(0, 0, 8, 0) });
            _planBox.Width = 420;
            _planBox.Height = 30;
            _planBox.Items.Add("标准套 29 张（5 待机 + 8 点击 + 16 基线注视）");
            _planBox.Items.Add("完整套 64 张（+16 中间注视 + 12 细分注视 + 4 左侧近距 + 3 左侧近距中间档）");
            _planBox.SelectedIndex = 0;
            _planBox.SelectionChanged += async (s, e) => { UpdatePlanUi(); await EnsurePlanAsync(false); };
            planRow.Children.Add(_planBox);
            root.Children.Add(planRow);

            _costLabel.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(_costLabel);

            // 2. 定妆样张
            root.Children.Add(MakeSectionLabel("2. 定妆样张（先确认）"));
            var genRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            StyleSmallButton(_baseButton, 170);
            _baseButton.Click += async (s, e) => await GenerateBaseAsync();
            genRow.Children.Add(_baseButton);
            StyleSmallButton(_confirmButton, 250);
            _confirmButton.Margin = new Thickness(10, 0, 0, 0);
            _confirmButton.IsEnabled = false;
            _confirmButton.Click += async (s, e) => await GenerateBatchAsync();
            genRow.Children.Add(_confirmButton);
            StyleSmallButton(_cancelButton, 100);
            _cancelButton.Margin = new Thickness(10, 0, 0, 0);
            _cancelButton.IsEnabled = false;
            _cancelButton.Click += (s, e) => { try { _batchCts?.Cancel(); } catch { } };
            genRow.Children.Add(_cancelButton);
            root.Children.Add(genRow);

            _previewHost.Width = 400;
            _previewHost.Height = 225;
            _previewHost.HorizontalAlignment = HorizontalAlignment.Left;
            _previewHost.Background = new SolidColorBrush(Color.FromRgb(235, 238, 244));
            _previewHost.BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
            _previewHost.BorderThickness = new Thickness(1);
            _previewHost.Margin = new Thickness(0, 0, 0, 6);
            _previewHost.Cursor = Cursors.Cross;
            _previewHost.Child = _previewImage;
            _previewHost.MouseLeftButtonDown += OnPreviewClick;
            root.Children.Add(_previewHost);
            _anchorLabel.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(_anchorLabel);
            UpdateAnchorLabel();

            // 3. 生成整套
            root.Children.Add(MakeSectionLabel("3. 生成整套"));
            _progress.Margin = new Thickness(0, 0, 0, 8);
            _progress.Value = 0;
            root.Children.Add(_progress);
            _statusText.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(_statusText);

            root.Children.Add(new TextBlock
            {
                Text = "生成完成后会自动把素材目录切换到新角色并重新加载动态桌面；若中途失败，可再次点击「确认定妆，生成整套」续跑（已存在的文件会跳过）。",
                FontSize = 11,
                Foreground = Muted,
                TextWrapping = TextWrapping.Wrap
            });

            Content = root;
            UpdateAccountUi();
            UpdatePlanUi();
        }

        private void BuildRechargeSection()
        {
            _rechargeSection.Margin = new Thickness(0, 0, 0, 14);
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "充值 AI 点数", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = LabelBrush });
            panel.Children.Add(new TextBlock
            {
                Text = "点数与科学装修网站账号共用；选择套餐和支付方式后生成支付二维码，使用微信或支付宝扫码付款，到账后自动刷新余额。点数用于生成角色图片，价格与扣点以网站服务端为准。",
                FontSize = 12,
                Foreground = Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 10)
            });
            panel.Children.Add(_rechargeBalanceText);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
            left.Children.Add(new TextBlock { Text = "选择充值套餐", FontSize = 12, Foreground = LabelBrush, Margin = new Thickness(0, 0, 0, 4) });
            left.Children.Add(_rechargePackageBox);
            var channelRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 10) };
            channelRow.Children.Add(new TextBlock { Text = "支付方式：", VerticalAlignment = VerticalAlignment.Center, Foreground = LabelBrush, FontSize = 12 });
            _wechatRadio.Margin = new Thickness(0, 0, 18, 0);
            channelRow.Children.Add(_wechatRadio);
            channelRow.Children.Add(_alipayRadio);
            left.Children.Add(channelRow);
            StyleSmallButton(_createOrderButton, 150);
            _createOrderButton.HorizontalAlignment = HorizontalAlignment.Left;
            _createOrderButton.Click += async (s, e) => await CreateRechargeOrderAsync();
            left.Children.Add(_createOrderButton);
            left.Children.Add(_rechargeStatusText);
            Grid.SetColumn(left, 0);
            body.Children.Add(left);

            var qrGrid = new Grid();
            qrGrid.Children.Add(_rechargeQrPlaceholder);
            qrGrid.Children.Add(_rechargeQrImage);
            var qrHost = new Border
            {
                Width = 230,
                Height = 230,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Child = qrGrid
            };
            Grid.SetColumn(qrHost, 1);
            body.Children.Add(qrHost);
            panel.Children.Add(body);

            var card = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 14, 16, 14),
                Child = panel
            };
            _rechargeSection.Children.Add(card);
        }

        private static TextBlock MakeSectionLabel(string text) => new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = LabelBrush,
            Margin = new Thickness(0, 6, 0, 6)
        };

        private static void StyleSmallButton(Button b, double width)
        {
            b.Height = 30;
            b.MinWidth = width;
            b.Padding = new Thickness(10, 0, 10, 0);
            b.VerticalAlignment = VerticalAlignment.Center;
        }

        private string SelectedPlanKey => _planBox.SelectedIndex == 1 ? "complete" : "standard";

        private CharacterPlanInfo? CurrentPlan => SelectedPlanKey == "complete" ? _planComplete : _planStandard;

        private async Task InitializeAsync()
        {
            _session = AccountStore.Load();
            UpdateAccountUi();
            if (_session == null) return;
            await LoadRechargeAsync();
            await RefreshUsageAsync(false);
            await EnsurePlanAsync(false);
        }

        private async Task OnAccountChangedAsync()
        {
            _session = AccountStore.Load();
            _usage = null;
            if (_session == null)
            {
                _rechargeTimer.Stop();
                _rechargeOrderNo = "";
            }
            UpdateAccountUi();
            if (_session != null)
            {
                await LoadRechargeAsync();
                await RefreshUsageAsync(false);
                await EnsurePlanAsync(false);
                SetStatus("登录成功。");
            }
        }

        private async Task RefreshAllAsync(bool showError)
        {
            if (_session == null) return;
            await RefreshUsageAsync(showError);
            await EnsurePlanAsync(false);
            await LoadRechargeAsync();
        }

        private void ScrollRechargeIntoView()
        {
            if (_session == null) return;
            _rechargeSection.BringIntoView();
        }

        private async Task LoadRechargeAsync()
        {
            if (_session == null) return;
            try
            {
                var info = await BackendApi.GetRechargeAsync(_session.Token);
                _rechargeEnabled = info.Enabled;
                _wechatPayEnabled = info.WechatEnabled;
                _alipayPayEnabled = info.AlipayEnabled;
                _rechargePackages.Clear();
                _rechargePackageBox.Items.Clear();
                foreach (var p in info.Packages)
                {
                    _rechargePackages.Add(p);
                    _rechargePackageBox.Items.Add(p.Display);
                }
                if (_rechargePackageBox.Items.Count > 0 && _rechargePackageBox.SelectedIndex < 0)
                    _rechargePackageBox.SelectedIndex = 0;
                _wechatRadio.IsEnabled = info.WechatEnabled;
                _alipayRadio.IsEnabled = info.AlipayEnabled;
                if (_wechatRadio.IsChecked != true && _alipayRadio.IsChecked != true)
                {
                    if (info.WechatEnabled) _wechatRadio.IsChecked = true;
                    else if (info.AlipayEnabled) _alipayRadio.IsChecked = true;
                }
                if (string.IsNullOrEmpty(_rechargeOrderNo))
                {
                    _rechargeBalanceText.Text = "当前余额：" + info.BalancePoints + " 点"
                        + (info.PointYuan > 0 ? "（1 点 ≈ " + info.PointYuan.ToString("0.###", CultureInfo.InvariantCulture) + " 元）" : "");
                    _rechargeStatusText.Text = !info.Enabled
                        ? "平台暂未开放点数充值，请联系管理员。"
                        : (!info.WechatEnabled && !info.AlipayEnabled
                            ? "当前未开通在线支付，请联系管理员。"
                            : "选择套餐后点击「生成支付二维码」。");
                }
            }
            catch (BackendException ex)
            {
                if (ex.StatusCode == 401) { HandleSessionExpired(); return; }
                _rechargeStatusText.Text = ex.Message;
            }
            catch (Exception ex)
            {
                _rechargeStatusText.Text = "加载充值信息失败：" + ex.Message;
            }
            UpdateAccountUi();
        }

        private async Task CreateRechargeOrderAsync()
        {
            if (_session == null) return;
            if (_rechargePackageBox.SelectedIndex < 0 || _rechargePackageBox.SelectedIndex >= _rechargePackages.Count)
            {
                _rechargeStatusText.Text = "请先选择充值套餐。";
                return;
            }
            string channel = _alipayRadio.IsChecked == true ? "alipay" : "wechat";
            _createOrderButton.IsEnabled = false;
            _rechargeTimer.Stop();
            _rechargeOrderNo = "";
            _rechargeStatusText.Text = "正在创建支付订单…";
            try
            {
                var order = await BackendApi.CreateRechargeOrderAsync(_session.Token, _rechargePackages[_rechargePackageBox.SelectedIndex].Id, channel);
                _rechargeOrderNo = order.OrderNo;
                var bmp = DecodeDataUrl(order.QrCodeImage);
                _rechargeQrImage.Source = bmp;
                _rechargeQrImage.Visibility = bmp != null ? Visibility.Visible : Visibility.Collapsed;
                _rechargeQrPlaceholder.Visibility = bmp != null ? Visibility.Collapsed : Visibility.Visible;
                if (bmp == null) _rechargeQrPlaceholder.Text = "支付二维码解析失败，请重试";
                _rechargeStatusText.Text = "请使用" + (channel == "wechat" ? "微信" : "支付宝") + "扫码支付 ¥"
                    + order.AmountYuan.ToString("0.##", CultureInfo.InvariantCulture) + "（" + order.Points + " 点），付款后自动到账。";
                _rechargeTimer.Start();
            }
            catch (BackendException ex)
            {
                if (ex.StatusCode == 401) { HandleSessionExpired(); return; }
                _rechargeStatusText.Text = "创建支付订单失败：" + ex.Message;
            }
            catch (Exception ex)
            {
                _rechargeStatusText.Text = "创建支付订单失败：" + ex.Message;
            }
            finally
            {
                UpdateAccountUi();
            }
        }

        private async Task PollRechargeOrderAsync()
        {
            if (_rechargePolling || string.IsNullOrEmpty(_rechargeOrderNo) || _session == null) return;
            _rechargePolling = true;
            try
            {
                string orderNo = _rechargeOrderNo;
                var st = await BackendApi.QueryRechargeOrderAsync(_session.Token, orderNo);
                if (orderNo != _rechargeOrderNo) return;
                if (st.Status == "paid")
                {
                    _rechargeTimer.Stop();
                    _rechargeOrderNo = "";
                    _rechargeQrImage.Source = null;
                    _rechargeQrImage.Visibility = Visibility.Collapsed;
                    _rechargeQrPlaceholder.Text = "支付成功\r\n已到账 " + st.Points + " 点";
                    _rechargeQrPlaceholder.Visibility = Visibility.Visible;
                    _rechargeStatusText.Text = "充值成功，已到账 " + st.Points + " 点。";
                    await RefreshUsageAsync(false);
                    SetStatus("充值成功，到账 " + st.Points + " 点。");
                    ShowMessage("充值成功，已到账 " + st.Points + " 点。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else if (st.Status == "closed" || st.Status == "expired")
                {
                    _rechargeTimer.Stop();
                    _rechargeOrderNo = "";
                    _rechargeStatusText.Text = "订单已过期，请重新生成二维码。";
                }
            }
            catch (BackendException ex)
            {
                if (ex.StatusCode == 401) HandleSessionExpired();
            }
            catch { }
            finally { _rechargePolling = false; }
        }

        private async Task LogoutAsync()
        {
            _rechargeTimer.Stop();
            _rechargeOrderNo = "";
            _rechargeQrImage.Source = null;
            _rechargeQrImage.Visibility = Visibility.Collapsed;
            _rechargeQrPlaceholder.Text = "选择套餐和支付方式后\r\n点击「生成支付二维码」\r\n这里会显示微信/支付宝付款码";
            _rechargeQrPlaceholder.Visibility = Visibility.Visible;
            _rechargeStatusText.Text = "";
            _rechargeBalanceText.Text = "";
            _rechargePackages.Clear();
            _rechargePackageBox.Items.Clear();
            AccountStore.Clear();
            _session = null;
            _usage = null;
            UpdateAccountUi();
            SetStatus("已退出登录。");
            await _loginPanel.ResetAfterExternalLogoutAsync();
        }

        private void HandleSessionExpired()
        {
            _rechargeTimer.Stop();
            _rechargeOrderNo = "";
            AccountStore.Clear();
            _session = null;
            _usage = null;
            UpdateAccountUi();
            SetStatus("登录已失效，请重新登录。");
            _ = _loginPanel.ResetAfterExternalLogoutAsync();
        }

        private async Task<bool> EnsurePlanAsync(bool showError)
        {
            if (_session == null) return false;
            string planKey = SelectedPlanKey;
            var existing = planKey == "complete" ? _planComplete : _planStandard;
            if (existing != null && existing.Tasks.Count > 0) return true;
            try
            {
                var info = await BackendApi.GetCharacterPlanAsync(_session.Token, planKey);
                if (planKey == "complete") _planComplete = info; else _planStandard = info;
                if (string.IsNullOrWhiteSpace(_styleBox.Text) && !string.IsNullOrEmpty(info.DefaultStyle))
                    _styleBox.Text = info.DefaultStyle;
                UpdatePlanUi();
                return true;
            }
            catch (BackendException ex)
            {
                if (ex.StatusCode == 401)
                {
                    HandleSessionExpired();
                }
                else if (showError) ShowWarning(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                if (showError) ShowWarning("获取生成任务失败：" + ex.Message);
                return false;
            }
        }

        private int SelectedTotalImages()
        {
            var plan = CurrentPlan;
            if (plan != null && plan.Total > 0) return plan.Total;
            return SelectedPlanKey == "complete" ? CharacterPlan.CompleteTotal : CharacterPlan.StandardTotal;
        }

        private void UpdatePlanUi()
        {
            if (_confirmButton == null) return;
            int total = SelectedTotalImages();
            _confirmButton.Content = "确认定妆，生成整套（剩余 " + (total - 1) + " 张）";
            UpdateAccountUi();
        }

        private void SetStatus(string text) => _statusText.Text = text;

        private void UpdateAccountUi()
        {
            bool logged = _session != null && !string.IsNullOrEmpty(_session.Token);
            _loginPanel.Visibility = logged ? Visibility.Collapsed : Visibility.Visible;
            _rechargeSection.Visibility = logged ? Visibility.Visible : Visibility.Collapsed;
            _rechargeButton.IsEnabled = !_busy && logged;
            _logoutButton.IsEnabled = !_busy && logged;
            _refreshButton.IsEnabled = !_busy && logged;
            _rechargePackageBox.IsEnabled = !_busy && logged && _rechargePackages.Count > 0;
            _wechatRadio.IsEnabled = !_busy && logged && _wechatPayEnabled;
            _alipayRadio.IsEnabled = !_busy && logged && _alipayPayEnabled;
            _createOrderButton.IsEnabled = !_busy && logged && _rechargeEnabled
                && (_wechatPayEnabled || _alipayPayEnabled) && _rechargePackages.Count > 0;
            _baseButton.IsEnabled = !_busy;
            _confirmButton.IsEnabled = !_busy && _baseBytes != null;
            if (!logged)
            {
                _accountLabel.Text = "未登录";
                _costLabel.Text = "请先登录科学装修网站账号（未注册手机号验证后自动创建），再充值点数并生成角色。";
                return;
            }
            string phone = MaskPhone(_session!.Phone);
            string nick = string.IsNullOrEmpty(_session.Nickname) ? "" : "（" + _session.Nickname + "）";
            _accountLabel.Text = phone + nick + " · 剩余 " + (_usage?.BalancePoints ?? 0) + " 点";
            if (_usage != null)
            {
                int per = _usage.PointsPerImage;
                if (per > 0)
                    _costLabel.Text = "单张定妆约 " + per + " 点，整套 " + SelectedTotalImages() + " 张约 " + (per * SelectedTotalImages()) + " 点；当前余额 " + _usage.BalancePoints + " 点"
                        + (_usage.PointYuan > 0 ? "（1 点 ≈ " + _usage.PointYuan.ToString("0.###", CultureInfo.InvariantCulture) + " 元）" : "");
                else
                    _costLabel.Text = "单张扣点以服务端实际结算为准；当前余额 " + _usage.BalancePoints + " 点";
            }
        }

        private static string MaskPhone(string phone)
        {
            if (string.IsNullOrEmpty(phone)) return "账号";
            return phone.Length >= 7 ? phone.Substring(0, 3) + "****" + phone.Substring(phone.Length - 4) : phone;
        }

        private async Task RefreshUsageAsync(bool showError)
        {
            if (_session == null) return;
            try
            {
                _usage = await BackendApi.GetUsageAsync(_session.Token);
                UpdateAccountUi();
            }
            catch (BackendException ex)
            {
                if (ex.StatusCode == 401) { HandleSessionExpired(); }
                else if (showError) ShowWarning(ex.Message);
            }
            catch (Exception ex)
            {
                if (showError) ShowWarning("刷新余额失败：" + ex.Message);
            }
        }

        private void BrowsePhoto()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择人物参考照",
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp"
            };
            var owner = OwnerWindow;
            bool? picked = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            if (picked == true)
            {
                _photoPath = dlg.FileName;
                _photoBox.Text = _photoPath;
                _baseBytes = null;
                _baseDataUrl = "";
                _anchorX = GazeMap.AnchorX;
                _anchorY = GazeMap.AnchorY;
                _previewImage.Source = null;
                UpdateAnchorLabel();
                UpdateAccountUi();
            }
        }

        private async Task GenerateBaseAsync()
        {
            if (_busy) return;
            if (_session == null) { ShowMessage("请先登录。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            if (string.IsNullOrEmpty(_photoPath) || !File.Exists(_photoPath)) { ShowWarning("请先选择参考照。"); return; }
            if (_usage == null) await RefreshUsageAsync(true);
            if (_usage == null) return;
            if (string.IsNullOrEmpty(_usage.Model)) { ShowWarning("服务端未配置可用的生图模型。"); return; }
            int per = Math.Max(1, _usage.PointsPerImage);
            if (_usage.PointsPerImage > 0 && _usage.BalancePoints < _usage.PointsPerImage)
            {
                var r = ShowMessage("当前余额 " + _usage.BalancePoints + " 点，生成 1 张定妆约需 " + per + " 点。是否前往充值？", "点数不足", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r == MessageBoxResult.Yes) ScrollRechargeIntoView();
                return;
            }
            string baseCostNote = _usage.PointsPerImage > 0 ? "预计消耗约 " + per + " 点" : "扣点以服务端实际结算为准";
            var confirm = ShowMessage("将先生成 1 张定妆样张，" + baseCostNote + "（当前余额 " + _usage.BalancePoints + " 点）。继续？", "生成定妆", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK) return;

            SetBusy(true);
            try
            {
                SetStatus("正在压缩参考照并生成定妆样张，请稍候（约 20–60 秒）…");
                _photoDataUrl = PhotoFileToJpegDataUrl(_photoPath);
                var res = await BackendApi.GenerateTaskAsync(_session.Token, "base", _styleBox.Text.Trim(), _usage.Model, new List<string> { _photoDataUrl });
                byte[] bytes = await BackendApi.DownloadAsync(res.Url);
                _baseBytes = bytes;
                _baseDataUrl = "data:image/png;base64," + Convert.ToBase64String(bytes);
                _previewImage.Source = LoadBitmap(bytes);
                if (res.Balance >= 0) _usage.BalancePoints = res.Balance;
                _progress.Value = 1;
                UpdateAccountUi();
                SetStatus("定妆样张已生成（本次扣 " + res.Points + " 点）。确认方向和构图后，点击「确认定妆，生成整套」。");
            }
            catch (Exception ex) { ShowError(ex, "生成定妆失败"); }
            finally { SetBusy(false); }
        }

        private async Task GenerateBatchAsync()
        {
            if (_busy || _session == null || _baseBytes == null || string.IsNullOrEmpty(_baseDataUrl)) return;
            if (_usage == null) await RefreshUsageAsync(true);
            if (_usage == null) return;
            if (!await EnsurePlanAsync(true)) return;
            var tasks = CurrentPlan?.Tasks ?? new List<GenTask>();
            if (tasks.Count == 0) { SetStatus("未获取到生成任务，请稍后重试。"); return; }
            int totalImages = tasks.Count + 1;
            int per = Math.Max(1, _usage.PointsPerImage);
            int estimated = per * tasks.Count;
            if (_usage.PointsPerImage > 0 && _usage.BalancePoints < estimated)
            {
                var r = ShowMessage("当前余额 " + _usage.BalancePoints + " 点，生成剩余 " + tasks.Count + " 张约需 " + estimated + " 点。是否前往充值？", "点数不足", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r == MessageBoxResult.Yes) ScrollRechargeIntoView();
                return;
            }
            string batchCostNote = _usage.PointsPerImage > 0 ? "预计消耗约 " + estimated + " 点" : "扣点以服务端实际结算为准";
            var confirm = ShowMessage("将生成剩余 " + tasks.Count + " 张，" + batchCostNote + "（当前余额 " + _usage.BalancePoints + " 点）。继续？", "生成整套", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK) return;

            string characterId = "char_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string rootDir = Path.Combine(AppPaths.Root, "characters");
            string dir = Path.Combine(rootDir, characterId);
            Directory.CreateDirectory(Path.Combine(dir, "reactions"));
            Directory.CreateDirectory(Path.Combine(dir, "gaze"));
            string baseFile = Path.Combine(dir, "01_待机_定妆.png");
            File.WriteAllBytes(baseFile, _baseBytes);
            var doneFiles = new List<string> { "01_待机_定妆.png" };

            _batchCts = new CancellationTokenSource();
            var token = _batchCts.Token;
            SetBusy(true);
            _progress.Maximum = totalImages;
            _progress.Value = 1;
            int okCount = 0;
            try
            {
                for (int i = 0; i < tasks.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var task = tasks[i];
                    string dest = Path.Combine(dir, string.IsNullOrEmpty(task.SubDir) ? task.FileName : Path.Combine(task.SubDir, task.FileName));
                    string rel = string.IsNullOrEmpty(task.SubDir) ? task.FileName : task.SubDir + "/" + task.FileName;
                    if (File.Exists(dest) && new FileInfo(dest).Length > 10000)
                    {
                        doneFiles.Add(rel);
                        okCount++;
                        _progress.Value = 1 + okCount;
                        continue;
                    }
                    SetStatus("正在生成 " + (i + 1) + "/" + tasks.Count + "：" + task.Label + "（" + task.FileName + "）…");
                    var res = await BackendApi.GenerateTaskAsync(_session.Token, task.Key, "", _usage.Model, new List<string> { _photoDataUrl, _baseDataUrl });
                    byte[] bytes = await BackendApi.DownloadAsync(res.Url);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllBytes(dest, bytes);
                    doneFiles.Add(rel);
                    okCount++;
                    _progress.Value = 1 + okCount;
                    if (res.Balance >= 0) _usage.BalancePoints = res.Balance;
                    UpdateAccountUi();
                }

                SaveManifest(dir, characterId, doneFiles, "completed");
                ApplyCharacter(dir);
                SetStatus("角色生成完成，共 " + (okCount + 1) + " 张，已自动应用并重新加载动态桌面。");
                ShowMessage("角色生成完成（共 " + (okCount + 1) + " 张）。\n素材目录：" + dir + "\n已自动切换为当前角色。", "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                SaveManifest(dir, characterId, doneFiles, "cancelled");
                SetStatus("已取消生成（已完成 " + (okCount + 1) + " 张）。可再次点击「确认定妆，生成整套」续跑，已存在的文件会跳过。");
            }
            catch (Exception ex)
            {
                SaveManifest(dir, characterId, doneFiles, "partial");
                SetStatus("生成中断（已完成 " + (okCount + 1) + " 张）。可再次点击「确认定妆，生成整套」续跑，已存在的文件会跳过。");
                ShowError(ex, "生成中断");
            }
            finally
            {
                try { _batchCts?.Dispose(); } catch { }
                _batchCts = null;
                SetBusy(false);
            }
        }

        private void ApplyCharacter(string dir)
        {
            var cfg = ConfigStore.Load();
            cfg.MediaDir = dir;
            cfg.Normalize();
            ConfigStore.Save(cfg);
            try
            {
                if (EventWaitHandle.TryOpenExisting("Local\\YiKouTianYa.DesktopReload", out var handle))
                {
                    using (handle) handle.Set();
                }
            }
            catch { }
            CharacterApplied?.Invoke(dir);
        }

        private void SaveManifest(string dir, string characterId, List<string> files, string status)
        {
            try
            {
                var manifest = new Dictionary<string, object?>
                {
                    ["version"] = 1,
                    ["id"] = characterId,
                    ["name"] = "我的角色 " + characterId,
                    ["createdAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    ["status"] = status,
                    ["plan"] = _planBox.SelectedIndex == 1 ? "P1-complete-64" : "P0-standard-29",
                    ["stylePrompt"] = _styleBox.Text.Trim(),
                    ["referencePhoto"] = _photoPath,
                    ["anchorX"] = Math.Round(_anchorX, 4),
                    ["anchorY"] = Math.Round(_anchorY, 4),
                    ["nearDistance"] = GazeMap.NearDistance,
                    ["files"] = files
                };
                File.WriteAllText(Path.Combine(dir, "manifest.json"), _json.Serialize(manifest), new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Error("写入角色清单失败", ex); }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _browseButton.IsEnabled = !busy;
            _planBox.IsEnabled = !busy;
            _styleBox.IsEnabled = !busy;
            SetLoginEnabled(!busy);
            _rechargeButton.IsEnabled = !busy && _session != null;
            _refreshButton.IsEnabled = !busy && _session != null;
            _logoutButton.IsEnabled = !busy && _session != null;
            _createOrderButton.IsEnabled = !busy && _session != null && _rechargeEnabled
                && (_wechatPayEnabled || _alipayPayEnabled) && _rechargePackages.Count > 0;
            _rechargePackageBox.IsEnabled = !busy && _session != null && _rechargePackages.Count > 0;
            _wechatRadio.IsEnabled = !busy && _session != null && _wechatPayEnabled;
            _alipayRadio.IsEnabled = !busy && _session != null && _alipayPayEnabled;
            _baseButton.IsEnabled = !busy;
            _confirmButton.IsEnabled = !busy && _baseBytes != null;
            _cancelButton.IsEnabled = busy && _batchCts != null;
            _progress.IsIndeterminate = false;
        }

        private void SetLoginEnabled(bool enabled)
        {
            _loginPanel.IsEnabled = enabled;
        }

        private void OnPreviewClick(object sender, MouseButtonEventArgs e)
        {
            if (_baseBytes == null || _previewHost.ActualWidth <= 0 || _previewHost.ActualHeight <= 0) return;
            var pos = e.GetPosition(_previewHost);
            double nx = pos.X / _previewHost.ActualWidth;
            double ny = pos.Y / _previewHost.ActualHeight;
            if (nx < 0.05) nx = 0.05;
            if (nx > 0.95) nx = 0.95;
            if (ny < 0.05) ny = 0.05;
            if (ny > 0.95) ny = 0.95;
            _anchorX = nx;
            _anchorY = ny;
            UpdateAnchorLabel();
        }

        private void UpdateAnchorLabel()
        {
            int row = Math.Min(9, (int)(_anchorY * 9)) + 1;
            int col = Math.Min(16, (int)(_anchorX * 16)) + 1;
            _anchorLabel.Text = "面部锚点：横向 " + Math.Round(_anchorX * 100) + "%，纵向 " + Math.Round(_anchorY * 100)
                + "%（面部格 r" + row + "c" + col + "）；生成定妆后点击上方预览图可重新标定。";
        }

        private void ShowError(Exception ex, string prefix)
        {
            if (ex is BackendException be)
            {
                if (be.StatusCode == 401)
                {
                    HandleSessionExpired();
                    return;
                }
                SetStatus(prefix + "：" + be.Message);
                ShowMessage(be.Message, prefix, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SetStatus(prefix + "：" + ex.Message);
            ShowWarning(prefix + "：" + ex.Message);
        }

        private static BitmapImage LoadBitmap(byte[] bytes)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        private static BitmapImage? DecodeDataUrl(string dataUrl)
        {
            try
            {
                int idx = dataUrl.IndexOf(",", StringComparison.Ordinal);
                if (idx < 0) return null;
                byte[] bytes = Convert.FromBase64String(dataUrl.Substring(idx + 1));
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        private static string PhotoFileToJpegDataUrl(string path)
        {
            using (var src = System.Drawing.Image.FromFile(path))
            {
                int w = src.Width, h = src.Height;
                int maxEdge = 1600;
                double scale = Math.Min(1.0, maxEdge / (double)Math.Max(w, h));
                int nw = Math.Max(1, (int)Math.Round(w * scale));
                int nh = Math.Max(1, (int)Math.Round(h * scale));
                using (var bmp = new System.Drawing.Bitmap(nw, nh))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, 0, 0, nw, nh);
                    }
                    var codec = Array.Find(System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders(),
                        c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
                    if (codec == null) throw new IOException("找不到 JPEG 编码器");
                    using (var ms = new MemoryStream())
                    {
                        var encParams = new System.Drawing.Imaging.EncoderParameters(1);
                        encParams.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                        bmp.Save(ms, codec, encParams);
                        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
                    }
                }
            }
        }
    }
}
