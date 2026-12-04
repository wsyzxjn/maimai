using System;
using Maimai.CrossPlatform.Core;

namespace AMDaemon
{
    public static class Network
    {
        public static bool IsLanAvailable => CrossPlatformRuntimeConfig.Current.IsUseNetwork;
        public static NetworkProperty Property { get; } = new NetworkProperty();
        public static NetworkTestInfo PowerOnTestInfo { get; } = new NetworkTestInfo();
        public static NetworkTestInfo TestInfo { get; } = new NetworkTestInfo();
        public static bool StartTest() => true;
    }
    public sealed class NetworkProperty
    {
        public string Address => "127.0.0.1";
        public string SubnetMask => "255.255.255.0";
    }
    public sealed class NetworkTestInfo
    {
        public bool IsCompleted => true;
        public int Hops => 1;
        // The ninth row in the game UI belongs to the separate title-server test.
        public LazyCollection<NetworkTestItem> AvailableItems { get; } = LazyCollection<NetworkTestItem>.Of(
            NetworkTestItem.IpAddress, NetworkTestItem.Gateway, NetworkTestItem.LanDns, NetworkTestItem.Hops,
            NetworkTestItem.LineType, NetworkTestItem.AllnetAuth, NetworkTestItem.Aime, NetworkTestItem.EMoney);
        public bool IsBusy(NetworkTestItem item) => false;
        public bool IsDone(NetworkTestItem item) => true;
        public TestResult GetResult(NetworkTestItem item) => item == NetworkTestItem.IpAddress ? TestResult.Good : TestResult.NA;
    }
    public static class NetworkTestItemExtension
    {
        private static readonly string[] Labels = { "IP ADDRESS", "GATEWAY", "DNS(LAN)", "HOPS", "LINE TYPE", "ALL.Net AUTH", "Aime", "E-MONEY", "AimePay" };
        public static string ToText(this NetworkTestItem item) => (uint)item < Labels.Length ? Labels[(int)item] : "";
    }
}

namespace AMDaemon.Allnet
{
    public static class Auth
    {
        private static CrossPlatformRuntimeConfig Config => CrossPlatformRuntimeConfig.Current;
        public static bool IsGood => Config.IsUseNetwork;
        public static DateTime AuthTime { get; } = DateTime.Now;
        public static string AuthData => "";
        // OperationManager prepends https:// itself. Preserve the service path and its trailing slash.
        public static string GameServerUri => IsGood ? Config.GameServerUri.AbsoluteUri : "";
        public static string GameServerHost => string.IsNullOrEmpty(Config.GameServerHost) ? (IsGood ? Config.GameServerUri.Host : "") : Config.GameServerHost;
        public static uint LocationId => Config.LocationId;
        public static string LocationName => "LOCAL";
        public static LazyCollection<string> LocationNicknames { get; } = LazyCollection<string>.Of("", "", "", "");
        public static int RegionCode => 1;
        public static LazyCollection<string> RegionNames { get; } = LazyCollection<string>.Of("", "", "", "");
        public static string CountryCode => "JPN";
    }
    public static class Accounting
    {
        public static bool IsAvailable => false;
        public static AccountingMode Mode => AccountingMode.None;
        public static bool IsReporting => false;
        public static DateTime ReportTime => DateTime.MinValue;
        public static DateTime BackgroundReportTime => DateTime.MinValue;
        public static bool IsLogFull => false;
        public static bool IsNearFullEnabled { get; private set; }
        public static int PlayerCount => Players.Count;
        public static LazyCollection<AccountingUnit> Players { get; } = LazyCollection<AccountingUnit>.Of(new AccountingUnit(), new AccountingUnit());
        public static AccountingPlayCountItem GetPlayCountItem(AccountingPlayCountMonth month) => new AccountingPlayCountItem();
        public static bool SetNearFullEnabled(bool enabled) { IsNearFullEnabled = enabled; return true; }
    }
    public sealed class AccountingUnit
    {
        private static uint nextHandle;
        public AccountingHandle BeginPlay(int kindCode, int statusCode) => new AccountingHandle(++nextHandle);
        public bool EndPlay(AccountingHandle handle, int kindCode, int statusCode, int itemCount) => handle.IsValid;
        public bool AccountItem(int kindCode, int statusCode, int itemCount) => true;
        public bool PutGeneralId(int kindCode, string generalId) => true;
    }
    public struct AccountingHandle : IEquatable<AccountingHandle>, IComparable<AccountingHandle>
    {
        public static readonly AccountingHandle Zero = default;
        public uint Value { get; }
        public bool IsValid => Value != 0;
        internal AccountingHandle(uint value) => Value = value;
        public int CompareTo(AccountingHandle other) => Value.CompareTo(other.Value);
        public bool Equals(AccountingHandle other) => Value == other.Value;
        public override bool Equals(object obj) => obj is AccountingHandle h && Equals(h);
        public override int GetHashCode() => Value.GetHashCode();
    }
    public sealed class AccountingPlayCountItem
    {
        public bool IsValid => false;
        public DateTime Month => DateTime.MinValue;
        public int Count => 0;
    }
}
