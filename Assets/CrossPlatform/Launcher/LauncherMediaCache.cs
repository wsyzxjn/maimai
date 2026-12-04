using System;
using System.IO;
using System.Linq;
using Maimai.CrossPlatform.Content;

namespace Maimai.CrossPlatform.Launcher
{
    internal static class LauncherMediaCache
    {
        internal static long DiskBytes(bool clear)
        {
            long total = 0;
#if UNITY_STANDALONE || UNITY_EDITOR
            string root = ContentProviderConfig.CacheRoot;
            if (!Directory.Exists(root))
                return 0;
            // MAIMAI_CONTENT_CACHE can be a shared folder. Only touch completed provider-generated files.
            foreach (string folder in new[] { root, Path.Combine(root, "vp09") })
            {
                if (!Directory.Exists(folder))
                    continue;
                foreach (string file in Directory.EnumerateFiles(folder))
                {
                    string key = Path.GetFileNameWithoutExtension(file);
                    if (key.Length != 64 || !key.All(Uri.IsHexDigit))
                        continue;
                    if (clear)
                        File.Delete(file);
                    else
                        total += new FileInfo(file).Length;
                }
            }
#endif
            return total;
        }
    }
}
