// Numeric values from the SDEZ 1.70 managed assembly.
namespace AMDaemon
{
    public enum AimeCommand
    {
        ScanOffline = 0,
        Scan = 1
    }

    public enum AimeConfirm
    {
        None = 0,
        FeliCaDB = 1,
        AimeDB = 2
    }

    public enum AimeErrorCategory
    {
        None = 0,
        Warning = 1,
        Network = 2,
        Fatal = 3,
        Unknown = 4
    }

    public enum AimeErrorId
    {
        None = 0,
        ReaderSetupFail = 1,
        ReaderFirmFileInvalid = 2,
        ReaderFirmUpToDate = 3,
        ReaderAccessFail = 4,
        ReaderTimeout = 5,
        ReaderIncompatible = 6,
        ReaderTwoOrMore = 7,
        DBResolveFail = 8,
        DBAccessTimeout = 9,
        DBAccessFail = 10,
        FeliCaInvalid = 11,
        FeliCaNotFound = 12,
        FeliCaRegisterFail = 13,
        AimeIdInvalid = 14,
        AimeIdNotFound = 15,
        AimeIdRegisterFail = 16,
        FeliCaRequired = 17,
        CardRequired = 18,
        NoBoardInfo = 19,
        LogRegisterFail = 20,
        FeliCaRegistered = 21,
        AimeIdRegistered = 22,
        LockBanSystemUser = 23,
        LockBanSystem = 24,
        LockBanUser = 25,
        LockBan = 26,
        LockSystemUser = 27,
        LockSystem = 28,
        LockUser = 29,
        ReaderFirmUpdateFail = 30,
        CampaignInfoFail = 31,
        ReaderDetectFail = 32,
        FeliCaComFail = 33
    }

    public enum AimeLedStatus
    {
        None = 0,
        Scanning = 1,
        Success = 2,
        Warning = 3,
        Error = 4
    }

    public enum AimeLogStatus
    {
        Enter = 0,
        Continue = 1,
        Leave = 2,
        Cancel = 3
    }

    public enum AimeOfflineIdType
    {
        None = 0,
        AccessCode = 1,
        FeliCaId = 2
    }

    public enum BackupDevice
    {
        Eeprom = 0,
        Sram = 1,
        File = 2
    }

    public enum BackupRecordStatus
    {
        Valid = 0,
        DiffApp = 1,
        BrokenData = 2,
        InvalidCall = -1
    }

    public enum CreditSound
    {
        None = 0,
        Coin = 1,
        Credit = 2
    }

    public enum EMoneyBrandId
    {
        Nanaco = 0,
        Edy = 1,
        Transport = 2,
        Waon = 3,
        Paseli = 4,
        iD = 5,
        Sapica = 6
    }

    public enum EMoneyResultStatus
    {
        Fail = 0,
        Success = 1,
        Unconfirm = 2,
        Incomplete = 3,
        Cancel = 4
    }

    public enum NetworkTestItem
    {
        IpAddress = 0,
        Gateway = 1,
        LanDns = 2,
        Hops = 3,
        LineType = 4,
        AllnetAuth = 5,
        Aime = 6,
        EMoney = 7,
        AimePay = 8
    }

    public enum NextProcess
    {
        Auto = 0,
        SegaBoot = 1,
        SegaBootError = 2,
        SystemTest = 3
    }

    public enum TestResult
    {
        None = 0,
        NA = 1,
        Good = 2,
        Bad = 3
    }
}

namespace AMDaemon.Allnet
{
    public enum AccountingMode
    {
        None = 0,
        A = 1,
        B1 = 2,
        B2 = 3
    }

    public enum AccountingPlayCountMonth
    {
        Current = 0,
        Last = 1,
        BeforeLast = 2
    }
}
