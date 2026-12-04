using System;
using System.IO;
using System.Text;
namespace Maimai.CrossPlatform.Media
{
    internal static class WebmMux
    {
        private static byte[] Big(long number, int width = 1)
        {
            while (width < 8 && number >= (1L << (8 * width))) width++;
            var bytes = new byte[width];
            for (int i = width - 1; i >= 0; i--) { bytes[i] = (byte)number; number >>= 8; }
            return bytes;
        }
        private static void Element(BinaryWriter w, uint id, byte[] data)
        {
            w.Write(Big(id));
            int width = 1;
            while (data.LongLength >= (1L << (width * 7)) - 1) width++;
            w.Write(Big((1L << (width * 7)) | data.LongLength, width)); w.Write(data);
        }
        private static void Master(BinaryWriter w, uint id, Action<BinaryWriter> body)
        {
            using (var s = new MemoryStream()) { body(new BinaryWriter(s)); Element(w, id, s.ToArray()); }
        }
        internal static void Write(string source, string target)
        {
            using (var w = new BinaryWriter(File.Create(target)))
            {
                var video = new UsmVp9(); bool header = false;
                Master(w, 0x1a45dfa3, b => {
                    Element(b, 0x4286, Big(1)); Element(b, 0x42f7, Big(1)); Element(b, 0x42f2, Big(4));
                    Element(b, 0x42f3, Big(8)); Element(b, 0x4282, Encoding.ASCII.GetBytes("webm"));
                    Element(b, 0x4287, Big(4)); Element(b, 0x4285, Big(2)); });
                w.Write(Big(0x18538067)); w.Write((byte)0xff);
                video.Read(source, (packet, offset, length, pts, key) => {
                    if (!header)
                    {
                        var app = Encoding.ASCII.GetBytes("maimai");
                        Master(w, 0x1549a966, b => {Element(b, 0x2ad7b1, Big(1000000)); Element(b, 0x4d80, app); Element(b, 0x5741, app);
                            Element(b, 0x4489, Big(BitConverter.DoubleToInt64Bits(video.Frames * 1000d * video.Scale / video.Rate), 8)); });
                        Master(w, 0x1654ae6b, b => Master(b, 0xae, t => {Element(t, 0xd7, Big(1)); Element(t, 0x73c5, Big(1));
                            Element(t, 0x83, Big(1)); Element(t, 0x86, Encoding.ASCII.GetBytes("V_VP9")); Element(t, 0x23e383, Big(1000000000L * video.Scale / video.Rate));
                            Master(t, 0xe0, v => { Element(v, 0xb0, Big(video.Width)); Element(v, 0xba, Big(video.Height)); }); }));
                        header = true;
                    }
                    Master(w, 0x1f43b675, b => {Element(b, 0xe7, Big((long)Math.Round(pts * 1000d * video.Scale / video.Rate)));
                        Master(b, 0xa3, block => {block.Write((byte)0x81);block.Write((short)0);block.Write((byte)(key ? 0x80 : 0));block.Write(packet,offset,length);}); });
                });
            }
        }
    }
}
