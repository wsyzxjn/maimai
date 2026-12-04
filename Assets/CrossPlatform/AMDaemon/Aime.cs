using System;
using Maimai.CrossPlatform.Core;

namespace AMDaemon
{
    public static class Aime
    {
        private const string ProfileKey = "aime_profile";
        internal sealed class VirtualCard
        {
            internal string AccessCode = "";
            internal uint AimeId;
        }
        public static bool SetVirtualCard(string accessCode, uint aimeId)
        {
            if (!new AccessCode(accessCode).IsValid || !new AimeId(aimeId).IsValid || !Core.IsReady) return false;
            var profile = new VirtualCard { AccessCode = accessCode, AimeId = aimeId };
            Core.Storage.Write(ProfileKey, FieldSnapshot.Capture(profile));
            return true;
        }
        internal static VirtualCard ReadVirtualCard()
        {
            if (!Core.IsReady || !Core.Storage.TryRead(ProfileKey, out var data)) return null;
            var profile = new VirtualCard();
            try { FieldSnapshot.Restore(profile, data); }
            catch (Exception e)
            {
                Core.ExceptionHook?.Invoke(new DaemonException(ProfileKey + ": " + e.Message));
                return null;
            }
            return profile;
        }
        public static bool IsFirmUpdating => false;
        public static float FirmUpdateProgress => 100f;
        public static bool IsDBAlive => CrossPlatformRuntimeConfig.Current.VirtualAimeEnabled ||
            (CrossPlatformRuntimeConfig.Current.AimeBackendAvailable?.Invoke() ?? false);
        public static int UnitCount => Units.Count;
        public static LazyCollection<AimeUnit> Units { get; } = LazyCollection<AimeUnit>.Of(new AimeUnit());
        public static bool SendLog(AimeId aimeId, AimeLogStatus status) => true;
        public static bool SendLog(AimeId aimeId, AimeLogStatus status, int gameCostIndex) => true;
    }
    public sealed class AimeUnit
    {
        public bool IsBusy { get; private set; }
        public bool HasConfirm => false;
        public AimeConfirm Confirm => AimeConfirm.None;
        public bool HasResult => Result.IsValid;
        public AimeResult Result { get; private set; } = new AimeResult();
        public bool HasError => false;
        public AimeErrorInfo ErrorInfo { get; } = new AimeErrorInfo();
        public bool Start(AimeCommand command)
        {
            if (IsBusy || (command != AimeCommand.Scan && command != AimeCommand.ScanOffline)) return false;
            Result = new AimeResult();
            IsBusy = true;
            return true;
        }
        public bool SimulateCardTap()
        {
            if (!IsBusy || !CrossPlatformRuntimeConfig.Current.VirtualAimeEnabled) return false;
            var profile = Aime.ReadVirtualCard();
            return profile != null && SimulateCardTap(profile.AccessCode, profile.AimeId);
        }
        public bool SimulateCardTap(string accessCode, uint aimeId)
        {
            var code = new AccessCode(accessCode);
            var id = new AimeId(aimeId);
            if (!IsBusy || !code.IsValid || !id.IsValid) return false;
            Result = new AimeResult(code, id);
            IsBusy = false;
            return true;
        }
        public bool Cancel()
        {
            IsBusy = false;
            Result = new AimeResult();
            return true;
        }
        public bool AcceptConfirm() => HasConfirm;
        public bool SetLedStatus(AimeLedStatus status) => true;
        public bool SetLed(bool onR, bool onG, bool onB) => true;
    }
    public sealed class AimeResult
    {
        internal AimeResult() { }
        internal AimeResult(AccessCode code, AimeId id) { AccessCode = code; AimeId = id; OfflineId = new AimeOfflineId(code); }
        public bool IsValid => AimeId.IsValid && OfflineId.IsValid;
        public string HardVersion => "837-15396";
        public string FirmVersion => "94";
        public AimeOfflineId OfflineId { get; }
        public AccessCode AccessCode { get; }
        public AimeId AimeId { get; }
        public string SegaIdAuthKey => "";
    }
    public struct AimeId : IEquatable<AimeId>, IComparable<AimeId>
    {
        public static readonly AimeId Zero = default;
        public static readonly AimeId Invalid = new AimeId(uint.MaxValue);
        public uint Value { get; }
        public bool IsValid => Value != 0 && Value != uint.MaxValue;
        public AimeId(uint value) => Value = value;
        public int CompareTo(AimeId other) => Value.CompareTo(other.Value);
        public bool Equals(AimeId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is AimeId id && Equals(id);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => Value.ToString();
    }
    public struct AccessCode : IEquatable<AccessCode>, IComparable<AccessCode>
    {
        private const string Zeros = "00000000000000000000";
        private readonly string digits;
        public static readonly AccessCode Zero = default;
        public static readonly AccessCode Invalid = default;
        internal AccessCode(string value)
        {
            digits = null;
            if (value == null || value.Length != 20 || value == Zeros) return;
            foreach (char c in value) if (c < '0' || c > '9') return;
            digits = value;
        }
        public bool IsValid => digits != null;
        public override string ToString() => digits ?? Zeros;
        public int CompareTo(AccessCode other) => string.CompareOrdinal(digits, other.digits);
        public bool Equals(AccessCode other) => digits == other.digits;
        public override bool Equals(object obj) => obj is AccessCode c && Equals(c);
        public override int GetHashCode() => digits?.GetHashCode() ?? 0;
    }
    public struct FeliCaId : IEquatable<FeliCaId>, IComparable<FeliCaId>
    {
        public static readonly FeliCaId Zero = default;
        private readonly ulong value;
        public FeliCaId(ulong value) => this.value = value;
        public override string ToString() => value.ToString("X16");
        public int CompareTo(FeliCaId other) => value.CompareTo(other.value);
        public bool Equals(FeliCaId other) => value == other.value;
        public override bool Equals(object obj) => obj is FeliCaId id && Equals(id);
        public override int GetHashCode() => value.GetHashCode();
    }
    public struct AimeOfflineId : IEquatable<AimeOfflineId>, IComparable<AimeOfflineId>
    {
        public static readonly AimeOfflineId Zero = default;
        private readonly AccessCode code;
        private readonly FeliCaId felica;
        public AimeOfflineIdType Type { get; }
        public bool IsValid => Type != AimeOfflineIdType.None;
        public AimeOfflineId(AccessCode code) : this() { this.code = code; Type = code.IsValid ? AimeOfflineIdType.AccessCode : AimeOfflineIdType.None; }
        public AimeOfflineId(FeliCaId id) : this() { felica = id; Type = id.Equals(FeliCaId.Zero) ? AimeOfflineIdType.None : AimeOfflineIdType.FeliCaId; }
        public AccessCode GetAccessCodeData() => code;
        public FeliCaId GetFeliCaIdData() => felica;
        public int CompareTo(AimeOfflineId other) => (Type, code, felica).CompareTo((other.Type, other.code, other.felica));
        public bool Equals(AimeOfflineId other) => CompareTo(other) == 0;
        public override bool Equals(object obj) => obj is AimeOfflineId id && Equals(id);
        public override int GetHashCode() => (Type, code, felica).GetHashCode();
    }
    public sealed class AimeErrorInfo : ErrorInfo
    {
        public AimeErrorId Id => AimeErrorId.None;
        public AimeErrorCategory Category => AimeErrorCategory.None;
    }
}
