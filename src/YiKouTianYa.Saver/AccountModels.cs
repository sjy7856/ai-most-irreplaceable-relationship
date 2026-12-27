using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    internal sealed class AccountSession
    {
        public string Token { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Nickname { get; set; } = "";
        public long UserId { get; set; }
    }

    internal sealed class WechatQrInfo
    {
        public string Ticket { get; set; } = "";
        public string QrImageDataUrl { get; set; } = "";
    }

    internal sealed class WechatQrPollResult
    {
        public string State { get; set; } = "";
        public AccountSession? Session { get; set; }
    }

    /// <summary>登录令牌用 Windows DPAPI（当前用户）加密保存在本机 account.dat，不写明文、不上传到其他位置。</summary>
    internal static class AccountStore
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static string FilePath => Path.Combine(AppPaths.Root, "account.dat");

        public static AccountSession? Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                byte[] enc = File.ReadAllBytes(FilePath);
                byte[] raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
                string json = Encoding.UTF8.GetString(raw);
                var s = Json.Deserialize<AccountSession>(json);
                return s != null && !string.IsNullOrEmpty(s.Token) ? s : null;
            }
            catch { return null; }
        }

        public static void Save(AccountSession session)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Root);
                string json = Json.Serialize(session);
                byte[] raw = Encoding.UTF8.GetBytes(json);
                byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(FilePath, enc);
            }
            catch (Exception ex) { Log.Error("保存账号信息失败", ex); }
        }

        public static void Clear()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }
    }

    internal sealed class AiUsageInfo
    {
        public int BalancePoints { get; set; }
        public int MonthPoints { get; set; }
        public int MonthImages { get; set; }
        public double PointYuan { get; set; }
        public string Model { get; set; } = "";
        public int PointsPerImage { get; set; }
        public bool RechargeEnabled { get; set; }
    }

    internal sealed class RechargePackage
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public int AmountFen { get; set; }
        public double AmountYuan { get; set; }
        public int Points { get; set; }
        public string Display => Name + " = " + Points + " 点";
    }

    internal sealed class AiRechargeInfo
    {
        public bool Enabled { get; set; }
        public int BalancePoints { get; set; }
        public double PointYuan { get; set; }
        public bool WechatEnabled { get; set; }
        public bool AlipayEnabled { get; set; }
        public List<RechargePackage> Packages { get; set; } = new List<RechargePackage>();
    }

    internal sealed class RechargeOrderInfo
    {
        public string OrderNo { get; set; } = "";
        public string PackageId { get; set; } = "";
        public string Channel { get; set; } = "";
        public int AmountFen { get; set; }
        public double AmountYuan { get; set; }
        public int Points { get; set; }
        public string QrCodeImage { get; set; } = "";
        public string ExpireAt { get; set; } = "";
        public string Status { get; set; } = "";
        public int BalancePoints { get; set; }
    }

    internal sealed class AiGenerationResult
    {
        public string Url { get; set; } = "";
        public int Points { get; set; }
        public int Balance { get; set; }
    }

    internal sealed class GenTask
    {
        public string Key { get; set; } = "";
        public string SubDir { get; set; } = "";
        public string FileName { get; set; } = "";
        public string Label { get; set; } = "";
    }

    /// <summary>服务端下发的角色生成计划（任务标识、目录、文件名、显示名；提示词不进入客户端）。</summary>
    internal sealed class CharacterPlanInfo
    {
        public string DefaultStyle { get; set; } = "";
        public int Total { get; set; }
        public List<GenTask> Tasks { get; set; } = new List<GenTask>();
    }

    /// <summary>P0 标准套 29 张 / 完整套 64 张；任务列表与提示词由服务端下发，这里只保留 UI 兜底总数。</summary>
    internal static class CharacterPlan
    {
        public const int StandardTotal = 29;
        public const int CompleteTotal = 64;
    }
}
