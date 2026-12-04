using System;

namespace AMDaemon
{
    public static class EMoney
    {
        public static bool IsAvailable => false;
        public static bool IsServiceAlive => false;
        public static bool IsAuthCompleted => false;
        public static bool IsReporting => false;
        public static string TerminalId => "";
        public static int AvailableBrandCount => AvailableBrands.Count;
        public static LazyCollection<EMoneyBrand> AvailableBrands { get; } = LazyCollection<EMoneyBrand>.Of();
        public static int DealResultCount => DealResults.Count;
        public static LazyCollection<EMoneyResult> DealResults { get; } = LazyCollection<EMoneyResult>.Of();
        public static EMoneyOperation Operation { get; } = new EMoneyOperation();
        public static Action<EMoneySound> SoundHook { get; set; }
        public static bool IsBrandAvailable(EMoneyBrandId brandId) => false;
    }
    public sealed class EMoneyOperation
    {
        public bool IsDealAvailable => false;
        public bool CanOperateDeal => false;
        public bool IsBusy => false;
        public bool IsCancellable => false;
        public bool IsHeldOver => false;
        public bool IsErrorOccurred => false;
        public bool HasResult => false;
        public EMoneyResult Result { get; } = new EMoneyResult();
        public bool Cancel() => false;
        public bool CheckDisplay() => false;
        public bool AuthTerminal() => false;
        public bool RemoveTerminal() => false;
        public bool RequestBalance(EMoneyBrandId brandId) => false;
        public bool PayToCoin(int playerIndex, EMoneyBrandId brandId, uint coin) => false;
    }
    public sealed class EMoneyBrand
    {
        public EMoneyBrandId Id => default;
        public string Name => "";
        public bool HasBalance => false;
    }
    public sealed class EMoneyResult
    {
        public EMoneyResultStatus Status => EMoneyResultStatus.Fail;
        public DateTime Time => DateTime.MinValue;
        public EMoneyBrand Brand { get; } = new EMoneyBrand();
        public string DealNumber => "";
        public string CardNumber => "";
        public int Amount => 0;
        public int BalanceBefore => 0;
        public int BalanceAfter => 0;
    }
    public sealed class EMoneyReport
    {
        public DateTime Time => DateTime.MinValue;
        public bool IsSucceeded => false;
        public int Count => 0;
        public int Amount => 0;
        public int AlarmCount => 0;
        public int AlarmAmount => 0;
    }
    public sealed class EMoneySound { public string Id => ""; }
}
