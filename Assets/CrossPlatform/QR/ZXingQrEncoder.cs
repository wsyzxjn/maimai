using System;
using System.Collections.Generic;
using System.Text;
using ZXing;
using ZXing.QrCode.Internal;

namespace Maimai.CrossPlatform.QR
{
    public static class ZXingQrEncoder
    {
        private static readonly ErrorCorrectionLevel[] Levels = { ErrorCorrectionLevel.L, ErrorCorrectionLevel.M, ErrorCorrectionLevel.Q, ErrorCorrectionLevel.H };
        public static int QRGetSize(int version) => version >= 1 && version <= 40 ? 17 + version * 4 : -1;
        public static int QREncode(byte[] dst, int errorCorrectLevel, int version, int srcSize, byte[] src)
        {
            return CopyFixed(dst, version, BinaryMatrix(src, srcSize, errorCorrectLevel));
        }
        public static int QREncodeString(byte[] dst, int errorCorrectLevel, int version, string src)
        {
            return CopyFixed(dst, version, Encode(src, errorCorrectLevel, "UTF-8"));
        }

        // QRImage's texture overloads can allocate by the actual symbol size. The bundled encoder
        // selects its own version, which can exceed the arcade caller's initial buffer estimate.
        public static int QREncodeString(out byte[] dst, int errorCorrectLevel, string src) => CopyNew(Encode(src, errorCorrectLevel, "UTF-8"), out dst);
        public static int QREncode(out byte[] dst, int errorCorrectLevel, int srcSize, byte[] src) => CopyNew(BinaryMatrix(src, srcSize, errorCorrectLevel), out dst);

        private static ByteMatrix BinaryMatrix(byte[] src, int count, int level)
        {
            if (src == null || count <= 0 || count > src.Length) return null;
            const string charset = "ISO-8859-1";
            return Encode(Encoding.GetEncoding(charset).GetString(src, 0, count), level, charset);
        }
        private static ByteMatrix Encode(string text, int level, string charset)
        {
            if (string.IsNullOrEmpty(text) || (uint)level >= Levels.Length) return null;
            var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.CHARACTER_SET] = charset };
            try { return ZXing.QrCode.Internal.Encoder.encode(text, Levels[level], hints).Matrix; }
            catch (WriterException) { return null; }
        }
        private static int CopyFixed(byte[] dst, int version, ByteMatrix matrix)
        {
            if (matrix == null || matrix.Width > QRGetSize(version) || dst == null || dst.Length < matrix.Width * matrix.Height) return -1;
            return Copy(dst, matrix);
        }
        private static int CopyNew(ByteMatrix matrix, out byte[] dst)
        {
            dst = matrix == null ? Array.Empty<byte>() : new byte[matrix.Width * matrix.Height];
            return matrix == null ? -1 : Copy(dst, matrix);
        }
        private static int Copy(byte[] dst, ByteMatrix matrix)
        {
            int size = matrix.Width;
            for (int y = 0; y < size; y++) Array.Copy(matrix.Array[y], 0, dst, y * size, size);
            return size;
        }
    }
}
