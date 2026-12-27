using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace YiKouTianYa.Saver
{
    /// <summary>用户协议与隐私说明窗口：只展示协议正文；检查更新与导出日志已移至设置页独立标签。</summary>
    internal sealed class AboutWindow : Window
    {
        public AboutWindow()
        {
            Title = "AI最不可替代的关系 · 用户协议与隐私说明";
            Icon = AppIcon.WindowIcon;
            Width = 680;
            Height = 700;
            MinWidth = 600;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(246, 248, 252));
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            BuildUi();
        }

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
                Text = "科学设计 AI最不可替代的关系（客户端）",
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(23, 32, 51))
            });
            headerText.Children.Add(new TextBlock
            {
                Text = "版本 v" + VersionComparer.DisplayVersion() + " · 源码公开（非商业禁分发许可） · 动态桌面",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                Margin = new Thickness(0, 6, 0, 0)
            });
            header.Children.Add(headerText);
            root.Children.Add(header);
            root.Children.Add(new Border { Height = 12 });

            root.Children.Add(new TextBlock
            {
                Text = "用户协议与隐私说明（要点）",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            var box = new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 440,
                Padding = new Thickness(10),
                FontSize = 12,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                Text = TermsText
            };
            root.Children.Add(box);

            var close = new Button { Content = "关闭", Height = 32, MinWidth = 82, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            close.Click += (s, e) => Close();
            root.Children.Add(close);
            Content = root;
        }

        private const string TermsText =
            "1. 本软件为桌面动态壁纸工具：角色素材显示在桌面壁纸层，桌面图标与任务栏保持可用。客户端源代码采用《非商业禁分发源码使用许可 v1.0》（非开源协议）：允许个人使用、修改，并在修改版中接入自己的生图 API；允许使用本软件或修改版为他人提供生图、素材打包等服务并收取服务费；禁止以出售、出租、收费分发等方式商业分发或销售本软件本身，禁止向第三方再分发本软件或修改版，修改版同样受该许可约束。\n"
            + "2. 角色生成与 AI 点数充值通过科学装修网站账号使用（设置页「角色生成」标签内支持微信扫码或手机验证码登录，未注册手机号验证后自动创建账号）；客户端仅调用官网公开接口，方舟 API Key 与提示词不包含在客户端，模型调用、提示词拼装与扣点校验在私有服务端完成。\n"
            + "3. 用户自行导入、制作或使用的角色素材，请确保拥有相应合法授权，不得用于伪造他人身份、冒充他人或任何违法用途。\n"
            + "4. 日志与默认开启的鼠标轨迹（保存在本机 logs\\mouse_trail_*.csv，保留 7 天，可在设置中关闭）仅保存在本机，用于排障，不上传；用户可在设置页「导出日志」自行导出并发送给客服。\n"
            + "5. 匿名使用统计：客户端默认向官方公开遥测接口上报随机匿名 ID、软件版本与当日使用秒数，用于统计使用规模；客户端上报内容不包含账号、手机号、系统用户名、文件路径、截图或设备定位。请求到达官网遥测接口时，服务端会自动记录请求来源 IP 地址，并解析为省/市级归属地用于地区分布统计；原始 IP 与归属地记录最长保留 90 天，到期自动脱敏清理（归属地缓存同步过期）。可在设置中关闭匿名使用统计，关闭后不再发送上报。账号登录、充值与生成时，客户端会向科学装修网站发送手机号/登录令牌、充值订单与生成请求，仅用于登录、支付到账与点数扣减；登录令牌用 Windows DPAPI 加密保存在本机 account.dat，可在「角色生成」标签退出登录。\n"
            + "6. AI 点数套餐价格、扣点标准、角色生成服务与退款/发票规则以科学装修网站页面或作者客服说明为准。\n"
            + "7. 请勿将本软件用于传播违法、侵权、色情、暴力或侵犯他人隐私的内容。\n"
            + "8. 本软件按现状提供，因系统更新、显卡驱动或第三方服务变化导致的问题，作者会尽力修复但不做绝对保证。\n"
            + "9. 本客户端源代码采用《非商业禁分发源码使用许可 v1.0》（见仓库 LICENSE）：允许个人使用、修改及接入自己的生图 API，也允许使用本软件或修改版为他人提供生图、素材打包等服务获取报酬；禁止商业分发或销售本软件本身（卖软件、卖安装包等）及向第三方再分发本软件或修改版。人物素材、品牌名称、提示词及网页/服务端代码不随本许可授权，保留所有权利（详见仓库 README 与 LICENSE）。";
    }
}
