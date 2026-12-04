using System;
using System.Security.Cryptography;

namespace Maimai.CrossPlatform.Net
{
    public static class ManagedCipherAes
    {
        private static byte[] key, iv;
        private static bool plaintext;
        public static void Configure(byte[] keyBytes, byte[] ivBytes)
        {
            if (keyBytes?.Length != 16 || ivBytes?.Length != 16)
                throw new ArgumentException("AES-128-CBC requires a 16-byte key and a 16-byte IV.");
            key = (byte[])keyBytes.Clone();
            iv = (byte[])ivBytes.Clone();
            plaintext = false;
        }
        public static void Clear(bool allowPlaintext = false)
        {
            key = iv = null;
            plaintext = allowPlaintext;
        }
        public static int GetEncryptedSize(int inSize) => inSize < 0 ? 0 : plaintext ? inSize : checked((inSize / 16 + 1) * 16);
        public static bool Encrypt(byte[] data, out byte[] encryptData) => Transform(data, data?.Length ?? 0, true, out encryptData);
        public static bool Decrypt(byte[] encryptData, out byte[] plainData) => Transform(encryptData, encryptData?.Length ?? 0, false, out plainData);
        public static bool Encrypt(byte[] inData, byte[] outData, int inSize, ref int outSize) => TransformInto(inData, outData, inSize, true, ref outSize);
        public static bool Decrypt(byte[] inData, byte[] outData, int inSize, ref int outSize) => TransformInto(inData, outData, inSize, false, ref outSize);
        private static bool TransformInto(byte[] input, byte[] output, int count, bool encrypt, ref int written)
        {
            written = 0;
            if (input == null || output == null || count < 0 || count > input.Length) return false;
            if (!Transform(input, count, encrypt, out byte[] result) || result.Length > output.Length) return false;
            Array.Copy(result, output, result.Length);
            written = result.Length;
            return true;
        }
        private static bool Transform(byte[] input, int count, bool encrypt, out byte[] output)
        {
            output = Array.Empty<byte>();
            if (input == null) return false;
            if (plaintext)
            {
                output = new byte[count];
                Array.Copy(input, output, count);
                return true;
            }
            if (key == null || (!encrypt && (count == 0 || count % 16 != 0))) return false;
            try
            {
                using var aes = Aes.Create();
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using var transform = encrypt ? aes.CreateEncryptor(key, iv) : aes.CreateDecryptor(key, iv);
                output = transform.TransformFinalBlock(input, 0, count);
                return true;
            }
            catch (CryptographicException) { return false; }
        }
    }
}
