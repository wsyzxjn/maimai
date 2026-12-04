using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;

namespace Maimai.CrossPlatform.Net
{
	public class GameHttpClient : IDisposable
	{
		public const int DefaultTimeout = 60000;

		public const int BufferSize = 1024;

		public const string Get = "GET";

		public const string Post = "POST";

		public const string ContentTypeJson = "application/json";

		public const string ContentEncodingDeflate = "deflate";

		public const int StateInit = 0;

		public const int StateReady = 1;

		public const int StateRequest = 2;

		public const int StateProcess = 3;

		public const int StateDone = 4;

		public const int StateError = 5;

		private readonly string url;
		private readonly MemoryStream response = new MemoryStream();
		private UnityNetHttpTransport transport;
		private int state;
		private string bearer;

		protected GameHttpClient(string url)
		{
			this.url = url;
			state = StateReady;
		}

		public int TimeOutInMSec { get; set; } = DefaultTimeout;
		public WebExceptionStatus WebException { get; protected set; }
		public string Error { get; protected set; } = "";
		public int HttpStatus { get; protected set; } = -1;
		public MemoryStream GetResponse() => response;
		public string GetBearer() => bearer ?? "";
		public int State
		{
			get
			{
				if (state == StateRequest) state = StateProcess;
				if (state == StateProcess && transport.IsDone) Finish();
				return state;
			}
			set => state = value;
		}

		public bool Request() => Request(null, null, null, Get);

		public bool Request(byte[] bytes, string userAgent, string bearer, string method = Post)
		{
			try
			{
				transport?.Dispose();
				transport = null;
				response.SetLength(0);
				HttpStatus = -1;
				Error = "";
				WebException = WebExceptionStatus.Success;
				this.bearer = null;
				var headers = new Dictionary<string, string> { ["Content-Type"] = ContentTypeJson, ["charset"] = "UTF-8" };
				if (!string.IsNullOrEmpty(userAgent)) headers["User-Agent"] = userAgent;
				if (bearer != null) headers["Bearer"] = bearer;
				string header = ManagedApiObfuscator.GetHttpEncryptHeader();
				if (header.Length != 0) headers[header] = ManagedApiObfuscator.GetHttpEncryptVersion();
				byte[] body = null;
				if (bytes?.Length > 0)
				{
					headers["Content-Encoding"] = ContentEncodingDeflate;
					using var stream = new MemoryStream();
					stream.WriteByte(0x78);
					stream.WriteByte(0x9c);
					using (var deflate = new DeflateStream(stream, CompressionMode.Compress, true))
						deflate.Write(bytes, 0, bytes.Length);
					uint checksum = Adler32(bytes);
					for (int shift = 24; shift >= 0; shift -= 8) stream.WriteByte((byte)(checksum >> shift));
					if (!ManagedCipherAes.Encrypt(stream.ToArray(), out body))
						return Fail(WebExceptionStatus.RequestCanceled, "Request encryption failed");
				}
				transport = UnityNetHttpTransport.Send(url, method, body, headers, TimeOutInMSec);
				state = body == null ? StateProcess : StateRequest;
				return true;
			}
			catch (Exception e) { return Fail(WebExceptionStatus.UnknownError, e.Message); }
		}

		private void Finish()
		{
			try
			{
				HttpStatus = (int)transport.HttpStatus;
				bearer = transport.Bearer;
				if (transport.WebException != WebExceptionStatus.Success)
				{
					Fail(transport.WebException, transport.Error);
					return;
				}
				if (!ManagedCipherAes.Decrypt(transport.Response, out byte[] data) || data.Length < 6)
					throw new InvalidDataException("Invalid encrypted or deflated response");
				using var input = new MemoryStream(data, 2, data.Length - 6);
				using var deflate = new DeflateStream(input, CompressionMode.Decompress);
				deflate.CopyTo(response);
				response.Position = 0;
				state = StateDone;
			}
			catch (Exception e) { Fail(WebExceptionStatus.ReceiveFailure, e.Message); }
		}

		private bool Fail(WebExceptionStatus status, string message)
		{
			WebException = status;
			Error = message;
			state = StateError;
			return false;
		}

		public void Dispose()
		{
			transport?.Dispose();
			response.Dispose();
		}

		private static uint Adler32(byte[] data)
		{
			uint num = 1u;
			uint num2 = 0u;
			int num3 = data.Length;
			for (int i = 0; i < num3; i++)
			{
				num = (num + data[i]) % 65521;
				num2 = (num2 + num) % 65521;
			}
			return (num2 << 16) + num;
		}
	}
}
