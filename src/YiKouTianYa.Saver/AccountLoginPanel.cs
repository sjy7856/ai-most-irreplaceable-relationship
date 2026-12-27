using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    /// <summary>「角色生成」标签内嵌登录区：微信扫码登录 + 手机验证码登录。
    /// 复用网站桌面端接口（desktop-wechat-ticket / phone/send-code / desktop-login），登录态与网站账号同源，
    /// 令牌沿用 AccountStore 的 DPAPI 加密保存。</summary>
    internal sealed class AccountLoginPanel : UserControl
    {
        private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));
        private static readonly Brush CardBorder = new SolidColorBrush(Color.FromRgb(226, 232, 240));

        private readonly TextBlock _accountText = new TextBlock
        {
            Text = "未登录",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = LabelBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        private readonly Button _logoutButton = new Button
        {
            Content = "退出登录",
            Height = 30,
            MinWidth = 84,
            Padding = new Thickness(10, 0, 10, 0),
            Visibility = Visibility.Collapsed
        };
        private readonly Grid _loginHost = new Grid();
        private readonly Image _qrImage = new Image { Width = 200, Height = 200, Stretch = Stretch.Uniform };
        private readonly TextBlock _qrStatusText = new TextBlock
        {
            Text = "正在获取二维码…",
            FontSize = 12,
            Foreground = MutedBrush,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 6)
        };
        private readonly Button _qrRefreshButton = new Button
        {
            Content = "刷新二维码",
            Height = 30,
            MinWidth = 96,
            Padding = new Thickness(10, 0, 10, 0),
            Visibility = Visibility.Collapsed
        };
        private readonly TextBox _phoneBox = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0) };
        private readonly TextBox _codeBox = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0) };
        private readonly Button _sendCodeButton = new Button { Content = "发送验证码", Height = 30, MinWidth = 96, Padding = new Thickness(10, 0, 10, 0) };
        private readonly Button _loginButton = new Button { Content = "登录", Height = 30, MinWidth = 76, Padding = new Thickness(10, 0, 10, 0) };
        private readonly TextBlock _phoneStatusText = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Foreground = MutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };

        private readonly DispatcherTimer _codeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private int _codeCooldown;
        private AccountSession? _session;
        private CancellationTokenSource? _qrCts;
        private int _qrGeneration;

        /// <summary>登录状态变化（登录成功或退出登录）后触发，供外部刷新账号显示与点数权益。</summary>
        public event Action? AccountChanged;

        public AccountLoginPanel()
        {
            BuildUi();
            _codeTimer.Tick += (s, e) => OnCodeTimerTick();
            Loaded += async (s, e) =>
            {
                LoadSession();
                if (_session == null) await StartWechatQrAsync();
            };
            Unloaded += (s, e) =>
            {
                StopWechatQr();
                _codeTimer.Stop();
                _codeCooldown = 0;
                _sendCodeButton.IsEnabled = true;
                _sendCodeButton.Content = "发送验证码";
            };
        }

        private void BuildUi()
        {
            var root = new StackPanel();

            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            statusRow.Children.Add(new TextBlock { Text = "当前账号：", FontSize = 13, Foreground = LabelBrush, VerticalAlignment = VerticalAlignment.Center });
            statusRow.Children.Add(_accountText);
            _logoutButton.Margin = new Thickness(12, 0, 0, 0);
            _logoutButton.Click += async (s, e) => await LogoutAsync();
            statusRow.Children.Add(_logoutButton);
            root.Children.Add(statusRow);

            _loginHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(284) });
            _loginHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            _loginHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // 左：微信扫码登录
            var qrStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            qrStack.Children.Add(new TextBlock
            {
                Text = "微信扫码登录",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            _qrImage.Margin = new Thickness(0, 12, 0, 0);
            qrStack.Children.Add(_qrImage);
            qrStack.Children.Add(_qrStatusText);
            _qrRefreshButton.HorizontalAlignment = HorizontalAlignment.Center;
            _qrRefreshButton.Click += async (s, e) => await StartWechatQrAsync();
            qrStack.Children.Add(_qrRefreshButton);
            var qrCard = new Border
            {
                Background = Brushes.White,
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Child = qrStack
            };
            Grid.SetColumn(qrCard, 0);
            _loginHost.Children.Add(qrCard);

            // 右：手机验证码登录
            var phoneStack = new StackPanel();
            phoneStack.Children.Add(new TextBlock
            {
                Text = "手机验证码登录",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = LabelBrush
            });
            var phoneRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            phoneRow.Children.Add(new TextBlock { Text = "手机号", Width = 54, VerticalAlignment = VerticalAlignment.Center, Foreground = LabelBrush });
            _phoneBox.Width = 190;
            phoneRow.Children.Add(_phoneBox);
            phoneStack.Children.Add(phoneRow);
            var codeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            codeRow.Children.Add(new TextBlock { Text = "验证码", Width = 54, VerticalAlignment = VerticalAlignment.Center, Foreground = LabelBrush });
            _codeBox.Width = 120;
            codeRow.Children.Add(_codeBox);
            _sendCodeButton.Margin = new Thickness(8, 0, 0, 0);
            _sendCodeButton.Click += async (s, e) => await SendCodeAsync();
            codeRow.Children.Add(_sendCodeButton);
            phoneStack.Children.Add(codeRow);
            var loginRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            _loginButton.Click += async (s, e) => await LoginAsync();
            loginRow.Children.Add(_loginButton);
            phoneStack.Children.Add(loginRow);
            phoneStack.Children.Add(new TextBlock
            {
                Text = "账号与科学装修网站共用；未注册手机号验证后自动创建，登录后可充值 AI 点数并生成角色。",
                FontSize = 11,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
            phoneStack.Children.Add(_phoneStatusText);
            var phoneCard = new Border
            {
                Background = Brushes.White,
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Child = phoneStack
            };
            Grid.SetColumn(phoneCard, 2);
            _loginHost.Children.Add(phoneCard);

            root.Children.Add(_loginHost);
            Content = root;
        }

        private void LoadSession()
        {
            _session = AccountStore.Load();
            UpdateAccountUi();
        }

        private void UpdateAccountUi()
        {
            bool logged = _session != null && !string.IsNullOrEmpty(_session.Token);
            _accountText.Text = logged ? DescribeAccount(_session!) : "未登录";
            _logoutButton.Visibility = logged ? Visibility.Visible : Visibility.Collapsed;
            _loginHost.Visibility = logged ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string DescribeAccount(AccountSession s)
        {
            string name = string.IsNullOrEmpty(s.Phone) ? "微信用户" : MaskPhone(s.Phone);
            string nick = string.IsNullOrEmpty(s.Nickname) ? "" : "（" + s.Nickname + "）";
            return name + nick;
        }

        private static string MaskPhone(string phone)
        {
            if (string.IsNullOrEmpty(phone)) return "账号";
            return phone.Length >= 7 ? phone.Substring(0, 3) + "****" + phone.Substring(phone.Length - 4) : phone;
        }

        private void ShowWarning(string message)
        {
            var owner = Window.GetWindow(this);
            if (owner != null) MessageBox.Show(owner, message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(message, "AI最不可替代的关系", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>外部清除登录态（如主面板退出登录/令牌失效）后同步面板：显示登录区并重新获取微信二维码。</summary>
        public async Task ResetAfterExternalLogoutAsync()
        {
            LoadSession();
            UpdateAccountUi();
            if (_session == null) await StartWechatQrAsync();
        }

        // ===== 微信扫码登录 =====

        private async Task StartWechatQrAsync()
        {
            StopWechatQr();
            int gen = ++_qrGeneration;
            var cts = new CancellationTokenSource();
            _qrCts = cts;
            _qrRefreshButton.Visibility = Visibility.Collapsed;
            _qrImage.Source = null;
            _qrStatusText.Text = "正在获取二维码…";
            WechatQrInfo info;
            try
            {
                info = await BackendApi.CreateWechatQrAsync();
            }
            catch (Exception ex)
            {
                if (gen != _qrGeneration || cts.IsCancellationRequested) return;
                _qrStatusText.Text = "获取二维码失败：" + ex.Message;
                _qrRefreshButton.Visibility = Visibility.Visible;
                Log.Info("微信扫码取码失败：" + ex.Message);
                return;
            }
            if (gen != _qrGeneration || cts.IsCancellationRequested) return;
            _qrImage.Source = LoadDataUrlImage(info.QrImageDataUrl);
            _qrStatusText.Text = "请使用微信扫一扫登录（二维码 2 分钟内有效）";
            Log.Info("微信扫码取码成功 ticket=" + (info.Ticket.Length > 8 ? info.Ticket.Substring(0, 8) : info.Ticket));
            await PollWechatQrAsync(info.Ticket, gen, cts.Token);
        }

        private async Task PollWechatQrAsync(string ticket, int gen, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && gen == _qrGeneration)
                {
                    await Task.Delay(2000, ct);
                    if (ct.IsCancellationRequested || gen != _qrGeneration) return;
                    WechatQrPollResult result;
                    try { result = await BackendApi.PollWechatQrAsync(ticket); }
                    catch (BackendException ex) when (ex.StatusCode == 404)
                    {
                        ShowQrExpired(gen);
                        return;
                    }
                    catch (Exception)
                    {
                        continue; // 网络抖动：继续轮询直到过期或取消
                    }
                    if (ct.IsCancellationRequested || gen != _qrGeneration) return;
                    if (result.State == "waiting")
                    {
                        _qrStatusText.Text = "请使用微信扫一扫登录（二维码 2 分钟内有效）";
                    }
                    else if (result.State == "scanned")
                    {
                        _qrStatusText.Text = "已扫码，请在手机上确认登录";
                    }
                    else if (result.State == "confirmed")
                    {
                        var session = result.Session;
                        if (session != null)
                        {
                            AccountStore.Save(session);
                            _session = session;
                            StopWechatQr();
                            _qrImage.Source = null;
                            UpdateAccountUi();
                            Log.Info("微信扫码登录成功 userId=" + session.UserId);
                            AccountChanged?.Invoke();
                        }
                        else
                        {
                            ShowQrExpired(gen);
                        }
                        return;
                    }
                    else if (result.State == "failed")
                    {
                        _qrStatusText.Text = "微信登录失败，请点击「刷新二维码」重试。";
                        _qrRefreshButton.Visibility = Visibility.Visible;
                        Log.Info("微信扫码登录失败 state=failed");
                        return;
                    }
                    else if (result.State == "expired" || result.State == "cancelled")
                    {
                        ShowQrExpired(gen);
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        private void ShowQrExpired(int gen)
        {
            if (gen != _qrGeneration) return;
            _qrStatusText.Text = "二维码已过期，请点击「刷新二维码」。";
            _qrRefreshButton.Visibility = Visibility.Visible;
            Log.Info("微信扫码二维码过期或失效");
        }

        private void StopWechatQr()
        {
            _qrGeneration++;
            try { _qrCts?.Cancel(); } catch { }
            try { _qrCts?.Dispose(); } catch { }
            _qrCts = null;
        }

        private static BitmapImage? LoadDataUrlImage(string dataUrl)
        {
            try
            {
                int comma = dataUrl.IndexOf(',');
                if (comma < 0) return null;
                byte[] bytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        // ===== 手机验证码登录 =====

        private async Task SendCodeAsync()
        {
            string phone = _phoneBox.Text.Trim();
            if (phone.Length != 11 || phone[0] != '1')
            {
                ShowWarning("请输入 11 位手机号。");
                return;
            }
            _sendCodeButton.IsEnabled = false;
            try
            {
                string devCode = await BackendApi.SendCodeAsync(phone);
                if (!string.IsNullOrEmpty(devCode))
                {
                    _codeBox.Text = devCode;
                    _phoneStatusText.Text = "验证码已发送（开发模式验证码已自动填入）。";
                }
                else _phoneStatusText.Text = "验证码已发送，请查收短信。";
                StartCodeCooldown();
            }
            catch (Exception ex)
            {
                _sendCodeButton.IsEnabled = true;
                _phoneStatusText.Text = "发送验证码失败：" + ex.Message;
            }
        }

        private void StartCodeCooldown()
        {
            _codeCooldown = 60;
            _sendCodeButton.IsEnabled = false;
            _sendCodeButton.Content = "重新发送(" + _codeCooldown + "s)";
            _codeTimer.Start();
        }

        private void OnCodeTimerTick()
        {
            _codeCooldown--;
            if (_codeCooldown <= 0)
            {
                _codeTimer.Stop();
                _sendCodeButton.IsEnabled = true;
                _sendCodeButton.Content = "发送验证码";
                return;
            }
            _sendCodeButton.Content = "重新发送(" + _codeCooldown + "s)";
        }

        private async Task LoginAsync()
        {
            string phone = _phoneBox.Text.Trim();
            string code = _codeBox.Text.Trim();
            if (phone.Length != 11 || code.Length != 6)
            {
                ShowWarning("请输入手机号和 6 位验证码。");
                return;
            }
            _loginButton.IsEnabled = false;
            try
            {
                _session = await BackendApi.LoginAsync(phone, code);
                _codeBox.Text = "";
                _phoneStatusText.Text = "登录成功。";
                StopWechatQr();
                _qrImage.Source = null;
                UpdateAccountUi();
                Log.Info("手机验证码登录成功 userId=" + _session.UserId);
                AccountChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _phoneStatusText.Text = "登录失败：" + ex.Message;
            }
            finally
            {
                _loginButton.IsEnabled = true;
            }
        }

        private async Task LogoutAsync()
        {
            AccountStore.Clear();
            _session = null;
            _phoneStatusText.Text = "";
            UpdateAccountUi();
            Log.Info("已退出登录");
            AccountChanged?.Invoke();
            _qrRefreshButton.Visibility = Visibility.Collapsed;
            await StartWechatQrAsync();
        }
    }
}
