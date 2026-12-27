using System;
using System.Text;

namespace YiKouTianYa.Saver
{
    /// <summary>接口路径与字段名的轻量混淆（Base64 + 异或），避免反编译工具直接搜到明文接口。</summary>
    internal static class Obfs
    {
        private static readonly byte[] Key = Encoding.ASCII.GetBytes("ykt#9Qa2Lm");

        public static string S(string encoded)
        {
            byte[] raw = Convert.FromBase64String(encoded);
            for (int i = 0; i < raw.Length; i++) raw[i] = (byte)(raw[i] ^ Key[i % Key.Length]);
            return Encoding.UTF8.GetString(raw);
        }
    }
}
