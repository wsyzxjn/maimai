#if !UNITY_WEBGL || UNITY_EDITOR
using System.IO;

namespace Maimai.CrossPlatform.Core
{
    public sealed class FileSystemStorage : IStorage
    {
        private readonly string directory;
        private readonly MemoryStorage cache = new MemoryStorage();
        public FileSystemStorage(string directory) => this.directory = directory;
        public bool IsReady => cache.IsReady;
        public bool IsBusy => false;
        public void Initialize()
        {
            Directory.CreateDirectory(directory);
            foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
                cache.Write(Path.GetFileNameWithoutExtension(file), File.ReadAllBytes(file));
            cache.Initialize();
        }
        public bool TryRead(string key, out byte[] data) => cache.TryRead(key, out data);
        public void Write(string key, byte[] data)
        {
            string file = Path.Combine(directory, key + ".json");
            string temp = file + ".tmp";
            File.WriteAllBytes(temp, data);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
            cache.Write(key, data);
        }
        public void Delete(string key)
        {
            File.Delete(Path.Combine(directory, key + ".json"));
            cache.Delete(key);
        }
    }
}
#endif
