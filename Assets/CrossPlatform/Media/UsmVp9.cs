#if UNITY_STANDALONE || UNITY_EDITOR
using System;
using System.IO;
using System.Text;

namespace Maimai.CrossPlatform.Media
{
    internal sealed class UsmVp9
    {
        internal int Width, Height, Rate, Scale, Frames;
        internal void Read(string source, Action<byte[], int, int, long, bool> frame)
        {
            var key = VideoKey(CriAudioBank.PlaybackKey);
            using (var reader = new BinaryReader(File.OpenRead(source)))
            {
                var file = reader.BaseStream;
                int count = 0;
                while (file.Position < file.Length)
                {
                    byte[] h = reader.ReadBytes(32);
                    if (h.Length != 32) throw new EndOfStreamException();
                    var id = Encoding.ASCII.GetString(h, 0, 4);
                    int size = h[4] << 24 | h[5] << 16 | h[6] << 8 | h[7];
                    int header = h[9], padding = h[10] << 8 | h[11];
                    long next = file.Position - 24 + size;
                    if (next > file.Length || header < 24 || size < header + padding || (file.Position == 32 && id != "CRID"))
                        throw new InvalidDataException("Invalid USM chunk");
                    if (id == "@SFA" || id == "@ALP") throw new NotSupportedException("Expected a video-only USM");
                    if (id == "@SFV" && h[15] == 0)
                    {
                        if (h[12] != 0) throw new NotSupportedException("Multiple USM video channels");
                        file.Position += header - 24;
                        var packet = reader.ReadBytes(size - header - padding);
                        Unmask(packet, key);
                        int pos = 0;
                        if (count == 0)
                        {
                            if (Encoding.ASCII.GetString(packet, 0, 4) != "DKIF" || Encoding.ASCII.GetString(packet, 8, 4) != "VP90")
                                throw new InvalidDataException("Expected VP9 IVF");
                            Width = BitConverter.ToUInt16(packet, 12); Height = BitConverter.ToUInt16(packet, 14);
                            Rate = BitConverter.ToInt32(packet, 16); Scale = BitConverter.ToInt32(packet, 20);
                            Frames = BitConverter.ToInt32(packet, 24); pos = BitConverter.ToUInt16(packet, 6);
                            if (Rate <= 0 || Scale <= 0) throw new InvalidDataException("Invalid IVF time base");
                        }
                        while (pos < packet.Length)
                        {
                            int length = BitConverter.ToInt32(packet, pos);
                            long pts = BitConverter.ToInt64(packet, pos + 4);
                            pos += 12;
                            if (length <= 0 || length > packet.Length - pos) throw new InvalidDataException("Invalid IVF frame size");
                            byte marker = packet[pos];
                            if ((marker & 0xf0) != 0x80) throw new NotSupportedException("Expected VP9 profile 0");
                            frame(packet, pos, length, pts, (marker & 0x0c) == 0);
                            pos += length; count++;
                        }
                    }
                    file.Position = next;
                }
                if (count == 0 || count != Frames) throw new InvalidDataException("Incomplete IVF stream");
            }
        }
        // CRI packet mask, adapted from WannaCRI 0.3.3 (MIT).
        private static void Unmask(byte[] packet, byte[] key)
        {
            if (packet.Length < 0x240) return;
            var rolling = (byte[])key.Clone();
            for (int i = 0x140; i < packet.Length; i++)
            {
                int lane = 32 + (i & 31);
                packet[i] ^= rolling[lane];
                rolling[lane] = (byte)(packet[i] ^ key[lane]);
            }
            for (int i = 0x40; i < 0x140; i++)
            {
                int lane = i & 31;
                rolling[lane] ^= packet[i + 0x100];
                packet[i] ^= rolling[lane];
            }
        }
        private static byte[] VideoKey(ulong number)
        {
            var raw = BitConverter.GetBytes(number);
            var key = new byte[64];
            key[0x00] = (byte)(raw[0]);
            key[0x01] = (byte)(raw[1]);
            key[0x02] = (byte)(raw[2]);
            key[0x03] = (byte)((raw[3] - 0x34));
            key[0x04] = (byte)((raw[4] + 0xF9));
            key[0x05] = (byte)(raw[5] ^ 0x13);
            key[0x06] = (byte)((raw[6] + 0x61));
            key[0x07] = (byte)(key[0x00] ^ 0xFF);
            key[0x08] = (byte)((key[0x01] + key[0x02]));
            key[0x09] = (byte)((key[0x01] - key[0x07]));
            key[0x0A] = (byte)(key[0x02] ^ 0xFF);
            key[0x0B] = (byte)(key[0x01] ^ 0xFF);
            key[0x0C] = (byte)((key[0x0B] + key[0x09]));
            key[0x0D] = (byte)((key[0x08] - key[0x03]));
            key[0x0E] = (byte)(key[0x0D] ^ 0xFF);
            key[0x0F] = (byte)((key[0x0A] - key[0x0B]));
            key[0x10] = (byte)((key[0x08] - key[0x0F]));
            key[0x11] = (byte)(key[0x10] ^ key[0x07]);
            key[0x12] = (byte)(key[0x0F] ^ 0xFF);
            key[0x13] = (byte)(key[0x03] ^ 0x10);
            key[0x14] = (byte)((key[0x04] - 0x32));
            key[0x15] = (byte)((key[0x05] + 0xED));
            key[0x16] = (byte)(key[0x06] ^ 0xF3);
            key[0x17] = (byte)((key[0x13] - key[0x0F]));
            key[0x18] = (byte)((key[0x15] + key[0x07]));
            key[0x19] = (byte)((0x21 - key[0x13]));
            key[0x1A] = (byte)(key[0x14] ^ key[0x17]);
            key[0x1B] = (byte)((key[0x16] + key[0x16]));
            key[0x1C] = (byte)((key[0x17] + 0x44));
            key[0x1D] = (byte)((key[0x03] + key[0x04]));
            key[0x1E] = (byte)((key[0x05] - key[0x16]));
            key[0x1F] = (byte)(key[0x1D] ^ key[0x13]);
            for (int i = 0; i < 32; i++) key[i + 32] = (byte)~key[i];
            return key;
        }
    }
}
#endif
