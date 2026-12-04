using System;
using System.IO;
using System.Linq;
using Maimai.CrossPlatform.Core;

namespace AMDaemon
{
    public static class System
    {
        public static SerialId BoardId => new SerialId(CrossPlatformRuntimeConfig.Current.BoardId);
        public static SerialId KeychipId => new SerialId(CrossPlatformRuntimeConfig.Current.KeychipId);
        public static string GameId => "SDEZ";
        public static bool IsDevelop => false;
    }
    public readonly struct SerialId : IEquatable<SerialId>
    {
        private readonly string value;
        public SerialId(string value) => this.value = value;
        public string Value => value ?? "";
        public string ShortValue
        {
            get
            {
                string compact = Value.Replace("-", "");
                return compact.Substring(0, Math.Min(compact.Length, 11));
            }
        }
        public override string ToString() => Value;
        public bool Equals(SerialId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is SerialId id && Equals(id);
        public override int GetHashCode() => Value.GetHashCode();
    }
    public struct Version : IEquatable<Version>, IComparable<Version>
    {
        public uint Major { get; private set; }
        public uint Minor { get; private set; }
        public uint Patch { get; private set; }
        public static Version Make(uint major, uint minor, uint patch) => new Version { Major = major, Minor = minor, Patch = patch };
        public int CompareTo(Version other) => (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        public bool Equals(Version other) => CompareTo(other) == 0;
        public override bool Equals(object obj) => obj is Version v && Equals(v);
        public override int GetHashCode() => (Major, Minor, Patch).GetHashCode();
        public override string ToString() => $"{Major}.{Minor:00}.{Patch:00}";
    }
    public static class AppImage
    {
        private static readonly Lazy<LazyCollection<OptionImageInfo>> Options = new Lazy<LazyCollection<OptionImageInfo>>(Scan);
        public static Version CurrentVersion => Version.Make(1, 70, 0);
        public static int OptionCount => OptionInfos.Count;
        public static LazyCollection<OptionImageInfo> OptionInfos => Options.Value;
        public static string OptionMountRootPath => CrossPlatformPaths.ResolveOptionRoot();
        private static LazyCollection<OptionImageInfo> Scan()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (Directory.Exists(OptionMountRootPath))
            {
                var entries = new DirectoryInfo(OptionMountRootPath).EnumerateDirectories()
                    .Where(d => d.Name.Length == 4 && (d.Name[0] == 'A' || d.Name[0] == 'N') &&
                        d.Name.Skip(1).All(c => c >= '0' && c <= '9'))
                    .OrderBy(d => d.Name, StringComparer.Ordinal)
                    .Select(d => new OptionImageInfo(d.Name, d.CreationTime)).ToArray();
                return LazyCollection<OptionImageInfo>.Of(entries);
            }
#endif
            return LazyCollection<OptionImageInfo>.Of();
        }
    }
    public sealed class OptionImageInfo
    {
        internal OptionImageInfo(string name, DateTime created) { Name = name; CreationTime = created; }
        public string Name { get; }
        public DateTime CreationTime { get; }
    }
    public static class LanInstall
    {
        public static bool IsServer => true;
        public static bool IsExitNeeded => false;
    }
    public static class NetDelivery
    {
        public static bool IsExitNeeded => false;
        public static bool IsExistsApp => false;
        public static bool IsExistsOption => false;
        public static NetDeliveryAppImageInfo AppImageInfo { get; } = new NetDeliveryAppImageInfo();
        public static NetDeliveryOptionImageInfo OptionImageInfo { get; } = new NetDeliveryOptionImageInfo();
        public static NetDeliveryTimeInfo AppTimeInfo { get; } = new NetDeliveryTimeInfo();
        public static NetDeliveryTimeInfo OptionTimeInfo { get; } = new NetDeliveryTimeInfo();
    }
    public sealed class NetDeliveryAppImageInfo
    {
        public NetDeliveryProgress Progress => default;
        public Version Version => AppImage.CurrentVersion;
    }
    public sealed class NetDeliveryOptionImageInfo { public NetDeliveryProgress TotalProgress => default; }
    public struct NetDeliveryProgress : IEquatable<NetDeliveryProgress>
    {
        public int Total { get; }
        public int Current { get; }
        public float Percentage => Total == 0 ? 0 : 100f * Current / Total;
        public bool Equals(NetDeliveryProgress other) => Total == other.Total && Current == other.Current;
        public override bool Equals(object obj) => obj is NetDeliveryProgress p && Equals(p);
        public override int GetHashCode() => (Total, Current).GetHashCode();
    }
    public sealed class NetDeliveryTimeInfo
    {
        public DateTime Order => DateTime.MinValue;
        public DateTime Release => DateTime.MinValue;
    }
}
