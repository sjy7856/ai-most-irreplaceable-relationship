using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 账号登录、AI 点数充值与角色生成接口（与科学装修网站共用账号与点数钱包）。
    /// 客户端只调用官网公开接口，不包含方舟 API Key，也不包含提示词；提示词拼装、模型白名单与扣点在私有服务端完成。
    /// </summary>
    internal static partial class BackendApi
    {
        private static readonly HttpClient AccountHttp = CreateAccountClient();

        private static HttpClient CreateAccountClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(220) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "YiKouTianYa/1.0");
            return c;
        }

        private static double Dbl(Dictionary<string, object?> d, string key)
        {
            if (!d.TryGetValue(key, out var v) || v == null) return 0;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        private static bool Bool(Dictionary<string, object?> d, string key)
        {
            if (!d.TryGetValue(key, out var v) || v == null) return false;
            try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch { return false; }
        }

        private static async Task<string> SendJsonAsync(HttpMethod method, string path, object? body, string? token)
        {
            var req = new HttpRequestMessage(method, BaseUrl + path);
            if (!string.IsNullOrEmpty(token))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body != null)
                req.Content = new StringContent(Json.Serialize(body), Encoding.UTF8, "application/json");
            HttpResponseMessage resp;
            try { resp = await AccountHttp.SendAsync(req).ConfigureAwait(false); }
            catch (Exception ex) { throw new BackendException("网络连接失败：" + ex.Message, 0, ex); }
            using (resp)
            {
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    string msg = "";
                    try { msg = Str(ParseObj(text), "message"); } catch { }
                    if (string.IsNullOrEmpty(msg)) msg = "请求失败（HTTP " + (int)resp.StatusCode + "）";
                    throw new BackendException(msg, (int)resp.StatusCode);
                }
                return text;
            }
        }

        public static async Task<string> SendCodeAsync(string phone)
        {
            var d = ParseObj(await SendJsonAsync(HttpMethod.Post, "/api/auth/phone/send-code", new { phone }, null).ConfigureAwait(false));
            return Str(d, "devCode");
        }

        public static async Task<AccountSession> LoginAsync(string phone, string code)
        {
            var d = ParseObj(await SendJsonAsync(HttpMethod.Post, "/api/public/auth/desktop-login", new { phone, code }, null).ConfigureAwait(false));
            string token = Str(d, "token");
            if (string.IsNullOrEmpty(token)) throw new BackendException("登录失败：服务端未返回令牌");
            var s = new AccountSession { Token = token, Phone = phone };
            if (d.TryGetValue("user", out var uo) && uo is Dictionary<string, object?> user)
            {
                s.Nickname = Str(user, "nickname");
                s.UserId = Int(user, "id");
                string phoneResp = Str(user, "phone");
                if (!string.IsNullOrEmpty(phoneResp)) s.Phone = phoneResp;
            }
            AccountStore.Save(s);
            return s;
        }

        /// <summary>微信扫码登录：向网站申请桌面端扫码票据与二维码图（二维码 dataURL，120 秒有效）。</summary>
        public static async Task<WechatQrInfo> CreateWechatQrAsync()
        {
            var d = ParseObj(await SendJsonAsync(HttpMethod.Post, "/api/public/auth/desktop-wechat-ticket", new { }, null).ConfigureAwait(false));
            string ticket = Str(d, "ticket");
            string qr = Str(d, "qr");
            if (string.IsNullOrEmpty(ticket) || string.IsNullOrEmpty(qr))
                throw new BackendException("获取微信登录二维码失败");
            return new WechatQrInfo { Ticket = ticket, QrImageDataUrl = qr };
        }

        /// <summary>轮询微信扫码状态：waiting / scanned / confirmed（带 180 天令牌）/ expired / failed。</summary>
        public static async Task<WechatQrPollResult> PollWechatQrAsync(string ticket)
        {
            var d = ParseObj(await SendJsonAsync(HttpMethod.Get, "/api/public/auth/desktop-wechat-ticket/" + Uri.EscapeDataString(ticket), null, null).ConfigureAwait(false));
            string state = Str(d, "state");
            var res = new WechatQrPollResult { State = state };
            if (state == "confirmed")
            {
                string token = Str(d, "token");
                if (!string.IsNullOrEmpty(token))
                {
                    var s = new AccountSession { Token = token };
                    if (d.TryGetValue("user", out var uo) && uo is Dictionary<string, object?> user)
                    {
                        s.Nickname = Str(user, "nickname");
                        s.UserId = Int(user, "id");
                        s.Phone = Str(user, "phone");
                    }
                    res.Session = s;
                }
            }
            return res;
        }

        public static async Task<AiUsageInfo> GetUsageAsync(string token)
        {
            var d = ParseObj(await SendJsonAsync(HttpMethod.Get, "/api/ai/usage", null, token).ConfigureAwait(false));
            string model = Str(d, "model");
            return new AiUsageInfo
            {
                BalancePoints = Int(d, "balance_points"),
                MonthPoints = Int(d, "month_points"),
                MonthImages = Int(d, "month_images"),
                PointYuan = Dbl(d, "point_yuan"),
                Model = model,
                PointsPerImage = Int(d, "points_per_image"),
                RechargeEnabled = Bool(d, "recharge_enabled")
            };
        }

        public static async Task<CharacterPlanInfo> GetCharacterPlanAsync(string token, string plan)
        {
            string path = "/api/ai/v2/catalog?p=" + Uri.EscapeDataString(plan);
            var d = ParseObj(await SendJsonAsync(HttpMethod.Get, path, null, token).ConfigureAwait(false));
            var info = new CharacterPlanInfo { DefaultStyle = Str(d, "defaultStyle"), Total = Int(d, "total") };
            if (d.TryGetValue("tasks", out var to) && to is object?[] arr)
            {
                foreach (var item in arr)
                {
                    if (item is Dictionary<string, object?> t)
                    {
                        info.Tasks.Add(new GenTask
                        {
                            Key = Str(t, "key"),
                            SubDir = Str(t, "subDir"),
                            FileName = Str(t, "fileName"),
                            Label = Str(t, "label")
                        });
                    }
                }
            }
            if (info.Tasks.Count == 0) throw new BackendException("服务端未返回生成任务列表");
            if (info.Total < info.Tasks.Count + 1) info.Total = info.Tasks.Count + 1;
            return info;
        }

        public static async Task<AiGenerationResult> GenerateTaskAsync(string token, string taskKey, string style, string model, IList<string> imageDataUrls, string size = "2560x1440")
        {
            var body = new Dictionary<string, object?>
            {
                ["tk"] = taskKey,
                ["model"] = model,
                ["size"] = size,
                ["n"] = 1,
                ["background"] = "transparent",
                ["output_format"] = "png",
                ["image"] = imageDataUrls.Count == 1 ? (object)imageDataUrls[0] : imageDataUrls
            };
            if (!string.IsNullOrEmpty(style)) body["st"] = style;
            var d = ParseObj(await SendJsonAsync(HttpMethod.Post, "/api/ai/images/generations", body, token).ConfigureAwait(false));
            var res = new AiGenerationResult { Balance = Int(d, "balance") };
            if (d.TryGetValue("usage", out var uo) && uo is Dictionary<string, object?> usage)
                res.Points = Int(usage, "points");
            if (d.TryGetValue("data", out var dataObj) && dataObj is object?[] list && list.Length > 0 && list[0] is Dictionary<string, object?> first)
                res.Url = Str(first, "url");
            if (string.IsNullOrEmpty(res.Url)) throw new BackendException("生成结果未返回图片地址");
            return res;
        }

        public static async Task<byte[]> DownloadAsync(string url)
        {
            string full = url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url : BaseUrl + url;
            try
            {
                using (var resp = await AccountHttp.GetAsync(full).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new BackendException("下载生成图片失败（HTTP " + (int)resp.StatusCode + "）", (int)resp.StatusCode);
                    return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
            catch (BackendException) { throw; }
            catch (Exception ex) { throw new BackendException("下载生成图片失败：" + ex.Message, 0, ex); }
        }

        public static async Task<AiRechargeInfo> GetRechargeAsync(string token)
        {
            var d = ParseObj(await SendJsonAsync(HttpMethod.Get, "/api/public/ai/recharge", null, token).ConfigureAwait(false));
            var info = new AiRechargeInfo
            {
                Enabled = Bool(d, "enabled"),
                BalancePoints = Int(d, "balance_points"),
                PointYuan = Dbl(d, "point_yuan"),
                WechatEnabled = Bool(d, "wechatEnabled"),
                AlipayEnabled = Bool(d, "alipayEnabled")
            };
            if (d.TryGetValue("packages", out var po) && po is object?[] arr)
            {
                foreach (var item in arr)
                {
                    if (item is Dictionary<string, object?> p)
                    {
                        info.Packages.Add(new RechargePackage
                        {
                            Id = Str(p, "id"),
                            Name = Str(p, "name"),
                            AmountFen = Int(p, "amountFen"),
                            AmountYuan = Dbl(p, "amountYuan"),
                            Points = Int(p, "points")
                        });
                    }
                }
            }
            return info;
        }

        public static async Task<RechargeOrderInfo> CreateRechargeOrderAsync(string token, string packageId, string channel)
        {
            var body = new Dictionary<string, object?> { ["packageId"] = packageId, ["channel"] = channel };
            var d = ParseObj(await SendJsonAsync(HttpMethod.Post, "/api/public/ai/recharge/orders", body, token).ConfigureAwait(false));
            return new RechargeOrderInfo
            {
                OrderNo = Str(d, "orderNo"),
                PackageId = Str(d, "packageId"),
                Channel = Str(d, "channel"),
                AmountFen = Int(d, "amountFen"),
                AmountYuan = Dbl(d, "amountYuan"),
                Points = Int(d, "points"),
                QrCodeImage = Str(d, "qrCodeImage"),
                ExpireAt = Str(d, "expireAt"),
                Status = Str(d, "status")
            };
        }

        public static async Task<RechargeOrderInfo> QueryRechargeOrderAsync(string token, string orderNo)
        {
            var d = ParseObj(await SendJsonAsync(HttpMethod.Get, "/api/public/ai/recharge/orders/" + Uri.EscapeDataString(orderNo), null, token).ConfigureAwait(false));
            return new RechargeOrderInfo
            {
                OrderNo = orderNo,
                AmountYuan = Dbl(d, "amountYuan"),
                Points = Int(d, "points"),
                Status = Str(d, "status"),
                BalancePoints = Int(d, "balance_points")
            };
        }
    }
}
