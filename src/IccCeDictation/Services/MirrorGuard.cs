using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 免费虚拟主机（InfinityFree / iFastNet 系，例如 *.gt.tc、*.rf.gd）会给每个请求先返回一段
    /// 「浏览器验证」页，而不是真的文件：
    ///
    ///   &lt;script src="/aes.js"&gt;&lt;/script&gt;
    ///   var a=toNumbers("…32位十六进制…"), b=toNumbers("…"), c=toNumbers("…");
    ///   document.cookie="__test="+toHex(slowAES.decrypt(c,2,a,b));
    ///   location.href="https://站点/文件?i=1";
    ///
    /// 浏览器里由 JS 完成：以 a 为密钥、b 为 IV，AES-128-CBC 解 c，结果转十六进制就是 cookie。
    /// 插件没有 JS 引擎，这里用 BCL 的 AES 把同一个值算出来（不需要任何第三方库），
    /// 拿着 __test 再请求一次就能拿到真内容。cookie 有效期 6 小时，按站点缓存。
    /// </summary>
    public static class MirrorGuard
    {
        private static readonly Regex NumbersPattern =
            new Regex("toNumbers\\(\"([0-9a-fA-F]{32})\"\\)", RegexOptions.Compiled);

        /// <summary>这段文本是不是「浏览器验证」页（而不是词库 json）。</summary>
        public static bool LooksLikeChallenge(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 8192) return false;
            if (text.IndexOf("__test=", StringComparison.Ordinal) < 0) return false;
            if (text.IndexOf("toNumbers", StringComparison.Ordinal) < 0) return false;
            return text.IndexOf("slowAES", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 从验证页算出 __test 的值；不是验证页或算不出来时返回 null。
        /// 页面里 a / b / c 三个值按顺序出现，取前三组 32 位十六进制。
        /// </summary>
        public static string Solve(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;

            var matches = NumbersPattern.Matches(html);
            if (matches.Count < 3) return null;

            try
            {
                var key = HexToBytes(matches[0].Groups[1].Value);
                var iv = HexToBytes(matches[1].Groups[1].Value);
                var cipher = HexToBytes(matches[2].Groups[1].Value);
                if (key == null || iv == null || cipher == null) return null;
                if (cipher.Length == 0 || cipher.Length % 16 != 0) return null;

                using (var aes = Aes.Create())
                {
                    aes.KeySize = 128;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.None;
                    aes.Key = key;
                    aes.IV = iv;

                    using (var decryptor = aes.CreateDecryptor())
                    {
                        var plain = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
                        return ToHex(plain);
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 验证通过后浏览器会再请求同一个地址加 <c>?i=1</c>，这里照做。
        /// </summary>
        public static string WithProbe(string url)
        {
            var value = (url ?? "").Trim();
            if (value.Length == 0) return value;
            return value.IndexOf('?') >= 0 ? value + "&i=1" : value + "?i=1";
        }

        private static byte[] HexToBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0) return null;

            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                var high = HexValue(hex[i * 2]);
                var low = HexValue(hex[i * 2 + 1]);
                if (high < 0 || low < 0) return null;
                bytes[i] = (byte)((high << 4) | low);
            }
            return bytes;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private static string ToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) builder.Append(b.ToString("x2"));
            return builder.ToString();
        }
    }
}
