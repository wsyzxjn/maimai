using System.Collections.Generic;

namespace Maimai.CrossPlatform.Core
{
    public sealed class MemoryStorage : IStorage
    {
        private readonly Dictionary<string, byte[]> records = new Dictionary<string, byte[]>();
        public bool IsBusy => false;
        public bool IsReady { get; private set; }
        public void Initialize() => IsReady = true;
        public bool TryRead(string key, out byte[] data)
        {
            if (!records.TryGetValue(key, out data)) return false;
            data = (byte[])data.Clone();
            return true;
        }
        public void Write(string key, byte[] data) => records[key] = (byte[])data.Clone();
        public void Delete(string key) => records.Remove(key);
    }
}
