using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using AMDaemon;
using Maimai.CrossPlatform.Core;
using Maimai.CrossPlatform.Launcher;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Maimai.CrossPlatform.Net
{
    internal static class TitleServerClient
    {
        private static string activeBaseUrl = "";
        private static string cachedAccessCode = "";
        private static uint cachedAimeId;
        private static bool resolving;
        private static double nextResolveRetryAt;

        internal static string NormalizeUrl(string raw)
        {
            string trimmed = (raw ?? "").Trim();
            if (trimmed.Length == 0)
                return "";
            if (!trimmed.Contains("://"))
                trimmed = "https://" + trimmed;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("私服地址须以 http:// 或 https:// 开头");
            string text = uri.AbsoluteUri;
            if (!text.EndsWith("/", StringComparison.Ordinal))
                text += "/";
            return text;
        }

        private static byte[] ParseKeyOrIv(string raw)
        {
            string trimmed = (raw ?? "").Trim();
            if (trimmed.Length == 0)
                return null;
            if (trimmed.Length == 32)
            {
                var hex = new byte[16];
                for (int i = 0; i < 16; i++)
                    hex[i] = Convert.ToByte(trimmed.Substring(i * 2, 2), 16);
                return hex;
            }
            byte[] utf8 = Encoding.UTF8.GetBytes(trimmed);
            if (utf8.Length == 16)
                return utf8;
            throw new InvalidOperationException("AES Key / IV 须为 16 字节或 32 位十六进制");
        }

        internal static void Apply(LauncherSettings settings)
        {
            cachedAccessCode = "";
            cachedAimeId = 0;
            resolving = false;
            nextResolveRetryAt = 0;

            var cfg = CrossPlatformRuntimeConfig.Current;
            if (settings == null || !settings.OnlineServerEnabled || string.IsNullOrWhiteSpace(settings.TitleServerUrl))
            {
                activeBaseUrl = "";
                cfg.GameServerUri = null;
                cfg.GameServerHost = "";
                cfg.VirtualAimeEnabled = false;
                cfg.AimeBackendAvailable = null;
                ManagedCipherAes.Clear(false);
                ManagedApiObfuscator.Salt = "";
                return;
            }

            activeBaseUrl = NormalizeUrl(settings.TitleServerUrl);
            var uri = new Uri(activeBaseUrl);
            cfg.GameServerUri = uri;
            cfg.GameServerHost = uri.Host;
            cfg.VirtualAimeEnabled = true;
            cfg.AimeBackendAvailable = () => true;

            byte[] key = ParseKeyOrIv(settings.TitleAesKey);
            byte[] iv = ParseKeyOrIv(settings.TitleAesIv);
            if (key != null && iv != null)
                ManagedCipherAes.Configure(key, iv);
            else
                ManagedCipherAes.Clear(allowPlaintext: true);

            ManagedApiObfuscator.Salt = (settings.TitleSalt ?? "").Trim();
            _ = ResolveCardAsync(settings.AimeAccessCode, settings.PlayerUuid, settings.Nickname, settings.ApiToken, tapWhenReady: false);
        }

        internal static string ShareableSaveUrl()
        {
            string uuid = (LauncherSettings.Active?.PlayerUuid ?? "").Trim();
#if UNITY_WEBGL && !UNITY_EDITOR
            if (!string.IsNullOrEmpty(uuid) && !string.IsNullOrEmpty(Application.absoluteURL))
            {
                if (Uri.TryCreate(Application.absoluteURL, UriKind.Absolute, out var uri))
                    return $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}?id={Uri.EscapeDataString(uuid)}";
            }
#endif
            return !string.IsNullOrEmpty(uuid) ? uuid : (cachedAccessCode.Length == 20 ? cachedAccessCode : LauncherSettings.Active?.AimeAccessCode ?? "");
        }

        internal static async Task<string> Inspect(LauncherSettings settings)
        {
            string baseUrl = NormalizeUrl(settings?.TitleServerUrl);
            if (baseUrl.Length == 0)
                throw new InvalidOperationException("请先填写私服地址");
            var timer = Stopwatch.StartNew();
            using var req = UnityWebRequest.Get(baseUrl + "health");
            req.timeout = 8;
            await SendAsync(req);
            if (req.result != UnityWebRequest.Result.Success)
                throw new InvalidOperationException($"私服连接失败：{req.error} ({req.responseCode})");
            var json = JObject.Parse(req.downloadHandler.text);
            if (json["ok"]?.Value<bool>() != true)
                throw new InvalidOperationException("私服健康检查返回异常");
            string runtime = json["runtime"]?.Value<string>() ?? "serverless";
            string storage = json["storage"]?.Value<string>() ?? "kv";
            string version = json["gameVersion"]?.Value<string>() ?? "1.70.00";
            bool encrypted = json["encrypted"]?.Value<bool>() ?? false;
            return $"已连接 {runtime} ({storage}) · SDEZ {version} · {(encrypted ? "AES" : "明文")} · {timer.ElapsedMilliseconds} ms";
        }

        internal static void TryTapOnlineCard()
        {
            if (string.IsNullOrEmpty(activeBaseUrl) || !Aime.Units[0].IsBusy)
                return;
            if (cachedAimeId > 0 && cachedAccessCode.Length == 20)
            {
                Aime.Units[0].SimulateCardTap(cachedAccessCode, cachedAimeId);
                return;
            }
            if (resolving || Time.realtimeSinceStartupAsDouble < nextResolveRetryAt)
                return;
            var active = LauncherSettings.Active;
            _ = ResolveCardAsync(active.AimeAccessCode, active.PlayerUuid, active.Nickname, active.ApiToken, tapWhenReady: true);
        }

        private static async Task ResolveCardAsync(string accessCode, string playerUuid, string nickname, string token, bool tapWhenReady)
        {
            if (resolving || string.IsNullOrEmpty(activeBaseUrl))
                return;
            resolving = true;
            try
            {
                var payload = new JObject
                {
                    ["accessCode"] = (accessCode ?? "").Trim(),
                    ["playerUuid"] = (playerUuid ?? "").Trim(),
                    ["nickname"] = string.IsNullOrWhiteSpace(nickname) ? "SINMAI" : nickname.Trim()
                };
                byte[] bytes = Encoding.UTF8.GetBytes(payload.ToString());
                using var req = new UnityWebRequest(activeBaseUrl + "aime/resolve", UnityWebRequest.kHttpVerbPOST);
                req.uploadHandler = new UploadHandlerRaw(bytes);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                if (!string.IsNullOrWhiteSpace(token))
                    req.SetRequestHeader("Authorization", "Bearer " + token.Trim());
                req.timeout = 10;
                await SendAsync(req);
                if (req.result != UnityWebRequest.Result.Success)
                {
                    UnityEngine.Debug.LogWarning($"TitleServer /aime/resolve failed: {req.error} ({req.responseCode})");
                    nextResolveRetryAt = Time.realtimeSinceStartupAsDouble + 2d;
                    return;
                }
                var json = JObject.Parse(req.downloadHandler.text);
                uint uid = json["userId"]?.Value<uint>() ?? 0;
                string code = json["accessCode"]?.Value<string>() ?? "";
                if (uid == 0 || code.Length != 20)
                {
                    nextResolveRetryAt = Time.realtimeSinceStartupAsDouble + 2d;
                    return;
                }
                cachedAimeId = uid;
                cachedAccessCode = code;
                if (string.IsNullOrWhiteSpace(LauncherSettings.Active.AimeAccessCode))
                {
                    LauncherSettings.Active.AimeAccessCode = code;
                    LauncherSettings.Active.Save();
                }
                if (AMDaemon.Core.IsReady)
                    Aime.SetVirtualCard(code, uid);
                if (tapWhenReady && Aime.Units[0].IsBusy)
                    Aime.Units[0].SimulateCardTap(code, uid);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("TitleServer /aime/resolve error: " + ex.Message);
                nextResolveRetryAt = Time.realtimeSinceStartupAsDouble + 2d;
            }
            finally
            {
                resolving = false;
            }
        }

        private static Task SendAsync(UnityWebRequest req)
        {
            var tcs = new TaskCompletionSource<bool>();
            var op = req.SendWebRequest();
            op.completed += _ => tcs.TrySetResult(true);
            return tcs.Task;
        }
    }
}
