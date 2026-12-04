using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Maimai.CrossPlatform.Net
{
    public static class ManagedApiObfuscator
    {
        public static string Salt { get; set; } = "";
        public static string HeaderName { get; set; } = "";
        public static string HeaderVersion { get; set; } = "";
        public static Func<string, string> RouteEncoder { get; set; }
        public static string GetHttpEncryptHeader() => HeaderName ?? "";
        public static string GetHttpEncryptVersion() => HeaderVersion ?? "";
        // The transport relies on platform TLS. This optional comparison only compares two explicit pins.
        public static bool CheckServerParameter(byte[] expected, byte[] actual) => expected != null && expected.Length != 0 && actual != null && expected.SequenceEqual(actual);
        public static string Obfuscator(string api)
        {
            if (api == null) return "";
            if (RouteEncoder != null) return RouteEncoder(api);
            if (string.IsNullOrEmpty(Salt)) return api;
            using var md5 = MD5.Create();
            return BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(api + Salt))).Replace("-", "").ToLowerInvariant();
        }
        public static int GetObfuscatorLength(byte[] inData, int length)
        {
            if (inData == null || length < 0 || length > inData.Length) return 0;
            return Encoding.ASCII.GetByteCount(Obfuscator(Encoding.ASCII.GetString(inData, 0, length)));
        }
        public static bool Obfuscator(string api, byte[] outData, int length)
        {
            if (api == null || outData == null || length < 0 || length > api.Length) return false;
            string route = Obfuscator(api.Substring(0, length));
            if (outData.Length < Encoding.ASCII.GetByteCount(route)) return false;
            Encoding.ASCII.GetBytes(route, 0, route.Length, outData, 0);
            return true;
        }
    }
}
