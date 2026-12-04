using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using UnityEngine.Networking;

namespace Maimai.CrossPlatform.Net
{
    // One request per instance, started and polled on the Unity main thread.
    // The caller owns protocol compression/encryption and passes the exact wire bytes.
    public sealed class UnityNetHttpTransport : IDisposable
    {
        private readonly UnityWebRequest request;
        private readonly Stopwatch elapsed = new Stopwatch();
        private int timeoutMs;
        private bool timedOut;
        private UnityNetHttpTransport(UnityWebRequest request) => this.request = request;
        public static UnityNetHttpTransport Send(string url, string method, byte[] body, IDictionary<string, string> headers = null, int timeoutMs = 60000)
        {
            var request = new UnityWebRequest(url, method);
            try
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                if (body != null) request.uploadHandler = new UploadHandlerRaw(body);
                if (headers != null)
                    foreach (var header in headers)
                    {
#if UNITY_WEBGL && !UNITY_EDITOR
                        if (string.Equals(header.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) continue;
#endif
                        request.SetRequestHeader(header.Key, header.Value);
                    }
                var transport = new UnityNetHttpTransport(request) { timeoutMs = timeoutMs };
                // The native timeout keeps running between polls. Use the millisecond deadline while polling.
                request.timeout = timeoutMs > 0 ? (int)Math.Ceiling(timeoutMs / 1000d) : 0;
                transport.elapsed.Start();
                request.SendWebRequest();
                return transport;
            }
            catch { request.Dispose(); throw; }
        }
        public bool IsDone
        {
            get
            {
                if (timedOut || request.isDone) return true;
                if (timeoutMs <= 0 || elapsed.ElapsedMilliseconds < timeoutMs) return false;
                timedOut = true;
                request.Abort();
                return true;
            }
        }
        public long HttpStatus => request.responseCode;
        public string Error => timedOut ? "Request timed out" : request.error ?? "";
        public byte[] Response => request.downloadHandler.data ?? Array.Empty<byte>();
        public string Bearer => request.GetResponseHeader("Bearer") ?? "";
        public WebExceptionStatus WebException
        {
            get
            {
                if (timedOut) return WebExceptionStatus.Timeout;
                switch (request.result)
                {
                    case UnityWebRequest.Result.Success: return WebExceptionStatus.Success;
                    case UnityWebRequest.Result.ProtocolError: return WebExceptionStatus.ProtocolError;
                    case UnityWebRequest.Result.ConnectionError:
                        return timeoutMs > 0 && elapsed.ElapsedMilliseconds >= timeoutMs &&
                            (Error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0 || Error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0)
                            ? WebExceptionStatus.Timeout : WebExceptionStatus.ConnectFailure;
                    case UnityWebRequest.Result.DataProcessingError: return WebExceptionStatus.ReceiveFailure;
                    default: return WebExceptionStatus.Pending;
                }
            }
        }
        public void Dispose() => request.Dispose();
    }
}
