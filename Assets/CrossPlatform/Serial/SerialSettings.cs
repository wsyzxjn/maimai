#if !MAIMAI_ENABLE_SERIAL
namespace Maimai.CrossPlatform.Serial
{
    public enum Parity { None }
    public enum StopBits { One = 1 }
    public enum Handshake { None }
}
#endif
