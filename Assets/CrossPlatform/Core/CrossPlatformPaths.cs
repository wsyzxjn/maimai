using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Maimai.CrossPlatform.Core
{
    public static class CrossPlatformPaths
    {
        private static readonly Lazy<Dictionary<string, string>> Settings = new Lazy<Dictionary<string, string>>(ReadSettings);
        private static readonly Lazy<string> ResolvedRoot = new Lazy<string>(FindDataRoot);
        private static readonly Lazy<string> ResolvedOptions = new Lazy<string>(() => ConfiguredPath("option-root", "MAIMAI_OPTION_ROOT", "OptionRoot"));
        internal static string SelectedDataRoot, SelectedOptionRoot;
        public static string DataRoot => SelectedDataRoot ?? ResolvedRoot.Value;
        public static string OptionRoot => Content.GameContent.Remote ? "" : (SelectedOptionRoot ?? ResolvedOptions.Value);
        public static string WritableRoot => Normalize(Application.persistentDataPath);
        public static string ResolveOptionRoot() => OptionRoot;
        public static string ResolveDataPath(string relativePath) => Normalize(Path.Combine(DataRoot, relativePath));

        public static string ResolveConfigPath(string fileName)
        {
#if UNITY_EDITOR || UNITY_STANDALONE
            string local = Path.Combine(Environment.CurrentDirectory, fileName);
            if (File.Exists(local)) return Normalize(local);
#endif
            return Normalize(Path.Combine(WritableRoot, fileName));
        }

        private static string FindDataRoot()
        {
            string path = ConfiguredPath("data-root", "MAIMAI_DATA_ROOT", "DataRoot");
            if (path.Length != 0) return path;
            return Normalize(Application.streamingAssetsPath);
        }

        internal static string LaunchArgument(string option, string variable)
        {
            string[] args = Environment.GetCommandLineArgs();
            string prefix = "--" + option;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith(prefix + "=", StringComparison.Ordinal)) return Normalize(args[i].Substring(prefix.Length + 1));
                if (args[i] == prefix && i + 1 < args.Length) return Normalize(args[i + 1]);
            }
#if !UNITY_WEBGL || UNITY_EDITOR
            string value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value)) return Normalize(value);
#endif
            return "";
        }
        private static string ConfiguredPath(string option, string variable, string iniKey)
        {
            var explicitValue = LaunchArgument(option, variable);
            if (explicitValue.Length != 0) return explicitValue;
            return Settings.Value.TryGetValue(iniKey, out string configured) ? Normalize(configured) : "";
        }

        private static Dictionary<string, string> ReadSettings()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
#if !UNITY_WEBGL || UNITY_EDITOR
            string file = ResolveConfigPath("mai2.ini");
            if (!File.Exists(file)) return result;
            bool inSection = false;
            foreach (string raw in File.ReadLines(file))
            {
                string line = raw.Trim();
                if (line.StartsWith("[")) inSection = line.Equals("[CrossPlatform]", StringComparison.OrdinalIgnoreCase);
                else if (inSection && !line.StartsWith(";") && !line.StartsWith("#"))
                {
                    int pos = line.IndexOf('=');
                    if (pos > 0) result[line.Substring(0, pos).Trim()] = line.Substring(pos + 1).Trim().Trim('"');
                }
            }
#endif
            return result;
        }

        private static string Normalize(string path)
        {
            string value = path.Replace('\\', '/');
            while (value.Length > 1 && value.EndsWith("/", StringComparison.Ordinal) && value[value.Length - 2] != ':')
                value = value.Substring(0, value.Length - 1);
            return value;
        }
    }
}
