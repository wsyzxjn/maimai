namespace Maimai.CrossPlatform.Core
{
    public interface IStorage
    {
        bool IsReady { get; }
        bool IsBusy { get; }
        void Initialize();
        bool TryRead(string key, out byte[] data);
        void Write(string key, byte[] data);
        void Delete(string key);
    }
}
