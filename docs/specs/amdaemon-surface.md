# SDEZ 1.70 `AMDaemon` 公开 API 审计与纯 C# 兼容层契约

> **审计基线**：`/path/to/Sinmai_Data/Managed/`
> - `AMDaemon.NET.dll`（178 KB，共 141 个类型）
> - `Assembly-CSharp.dll`（4.1 MB，75 个 `.cs` 源文件实际引用 `AMDaemon` / `AMDaemon.Allnet`）
> - `Assembly-CSharp-firstpass.dll`（186 KB，**0 处**引用 `AMDaemon.NET.dll`）
>
> 本文档通过 `System.Reflection.Metadata` 扫描 `TypeReference` 与 `MemberReference`（含重载签名解码），并结合反编译源码核查 `ToString()`、`Equals()`、`IEnumerable<T>` 等虚调用与接口调用，确保 **零遗漏、零猜测**。

## 1. 审计总览与分层放置

- **直接引用类型总数**：`75` 个（`AMDaemon` 命名空间 67 个 + `AMDaemon.Allnet` 命名空间 8 个），覆盖 8 大子系统。
- **代码放置位置**：纯 C# 兼容层必须放置在 `Assets/CrossPlatform/AMDaemon/`（通过独立 `.asmdef` 或默认编译进 `Assembly-CSharp`，同时彻底移除 `AMDaemon.NET.dll` 与 `amdaemon_api.dll`），**严禁**将实现混入 `Assets/Scripts/Assembly-CSharp/`。
- **运行模式**：兼容层通过配置对象（如 `AMDaemonRuntimeConfig`）支持两种模式：
  - **Offline 模式（Phase 1 默认）**：全离线放行，FreePlay 默认开启（或可投币），支持虚拟 Aime 卡 / 游客模式，无网络阻断，测试模式全部页面无 NRE。
  - **PrivateServer 模式（可选）**：允许配置自定义 `GameServerUri` / `GameServerHost`、`KeychipId`、`LocationId` 与 Aime 后端，让原版 `NetHttpClient` / `OperationManager` 对接私服。

---

## 2. 完整公开 API 清单（按子系统分组）

> 标记说明：列出 `Assembly-CSharp.dll` **实际引用的全部成员签名**（精确重载），同时保留少量编译/运行安全所需的隐式/基础成员（如 `ToString()`、`Count`、`Equals`/`GetHashCode`、运算符）并注明原因。

### 2.1 Core、生命周期、错误与泛型集合

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.Core` | `public static class` | `public static bool IsReady { get; }`<br>`public static Action<DaemonException> ExceptionHook { get; set; }`<br>`public static void Execute()`<br>`public static void Kill(NextProcess nextProcess)`<br>`public static void Reboot()` | `IsReady` 在 `IStorage` 异步预加载完成后置 `true`（桌面/移动可首帧就绪；WebGL 等待 IndexedDB 预热完成后就绪）。`Execute()` 驱动内部定时器、Aime 虚拟状态机、Backup 异步刷盘回调与输入边沿更新。`Kill`/`Reboot` 触发安全退出回调或重载场景（WebGL 下不调用 `Application.Quit()` 而是回到标题/触发回调）。 |
| `AMDaemon.NextProcess` | `public enum` | `Auto`, `SegaBoot`, `SegaBootError`, `SystemTest` | 原值 `0, 1, 2, 3`。 |
| `AMDaemon.DaemonException` | `public sealed class : Exception` | 继承 `Exception`；建议提供 `public DaemonException(string message = "") : base(message)` | 被 `Core.ExceptionHook` 委托类型 `Action<DaemonException>` 引用。 |
| `AMDaemon.Error` | `public static class` | `public static ErrorInfo Info { get; }`<br>`public static bool IsOccurred { get; }`<br>`public static int Number { get; }`<br>`public static string Message { get; }`<br>`public static DateTime Time { get; }`<br>`public static bool Set(int number)` | 默认 `IsOccurred == false`、`Info` 永不为 `null`（`PowerOnProcess.SystemBaseCheck()` 读 `Error.Info`）。当 `Config.IsIgnoreError` 为 `true` 或离线宽容模式时，`Set(int)` 仅记录日志而不置位致命错误（避免启动流程因缺失硬件被错误码 912/3100/3300/6501 卡死）。 |
| `AMDaemon.ErrorInfo` | `public class` | `public bool IsOccurred { get; }`<br>`public int Number { get; }`<br>`public string Message { get; }`<br>`public DateTime Time { get; }`（供 `Error.Time` 转发） | **不可 `sealed`**，因为 `AimeErrorInfo : ErrorInfo` 继承自它。默认 `IsOccurred = false, Number = 0, Message = ""`。 |
| `AMDaemon.LazyCollection<T>` | `public class : IList<T>, ICollection<T>, IEnumerable<T>, IEnumerable` | `public T this[int index] { get; }`<br>`public int Count { get; }`<br>`public IEnumerator<T> GetEnumerator()`<br>`IEnumerator IEnumerable.GetEnumerator()`<br>`public LazyCollection(Func<int> countGenerator, Func<int, T> valueGenerater, bool cacheEnabled = false)` | 完整实现只读 `IList<T>` / `IEnumerable<T>`。游戏实际实例化了 11 种泛型实参：`AimeUnit`、`AccountingUnit`、`CreditUnit`、`EMoneyBrand`、`EMoneyResult`、`InputUnit`、`NetworkTestItem`、`OptionImageInfo`、`UsbIONode`、`string`、`uint`。 |

---

### 2.2 System、AppImage、版本与分发（Delivery / LanInstall）

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.System` | `public static class` | `public static SerialId BoardId { get; }`<br>`public static SerialId KeychipId { get; }`<br>`public static string GameId { get; }`<br>`public static bool IsDevelop { get; }` | `GameId = "SDEZ"`；`IsDevelop = false`（可配置）；`BoardId` 默认如 `"A63E-01A00000000"`；`KeychipId` 默认如 `"A63E-01A00000000"`（`ShortValue` 如 `"A63E01A0000"`，供 `Config.initializeAfterAMDaemonReady()` 写入 `NetConfig.ClientId`）。 |
| `AMDaemon.SerialId` | `public readonly struct : IEquatable<SerialId>` | `public string Value { get; }`<br>`public string ShortValue { get; }`<br>`public override string ToString()` | `Value` 返回完整串（含连字符），`ShortValue` 返回去连字符前 11 位或配置值；永不返回 `null`（空时返回 `""`）。 |
| `AMDaemon.AppImage` | `public static class` | `public static Version CurrentVersion { get; }`<br>`public static int OptionCount { get; }`<br>`public static LazyCollection<OptionImageInfo> OptionInfos { get; }`<br>`public static string OptionMountRootPath { get; }` | `CurrentVersion` 默认返回 `Version.Make(1, 70, 0)`（匹配 SDEZ 1.70 `DataConfig.xml`）。`OptionMountRootPath` 返回配置的外部 `opt` 目录（未配置时返回 `""`，切忌返回无效盘符）。`OptionInfos` 扫描 `OptionMountRootPath` 下有效 `N???`/`A???` 目录生成（无则空集合，`OptionCount == 0`）。 |
| `AMDaemon.OptionImageInfo` | `public sealed class` | `public string Name { get; }`<br>`public DateTime CreationTime { get; }` | 由 `Manager.Delivery.initialize()` 与 `TestModePageSystemInfo1` 读取。 |
| `AMDaemon.Version` | `public struct : IEquatable<Version>, IComparable<Version>` | `public uint Major { get; }`<br>`public uint Minor { get; }`<br>`public uint Patch { get; }`<br>`public override string ToString()` | 提供内部构造/工厂 `Make(uint major, uint minor, uint patch)`；`ToString()` 返回 `"{Major}.{Minor:00}.{Patch:00}"`。注意 `AmManager` 将 `Major/Minor/Patch` 转成 `VersionNo`。 |
| `AMDaemon.LanInstall` | `public static class` | `public static bool IsServer { get; }`<br>`public static bool IsExitNeeded { get; }` | 默认 `IsServer = true`（单机默认主机角色，见 `StartupProcess.cs:256`；且当 `Network.IsLanAvailable == false` 时 `StartupProcess` 在 `WaitLinkDelivery` 会直接放行！），`IsExitNeeded = false`。 |
| `AMDaemon.NetDelivery` | `public static class` | `public static bool IsExitNeeded { get; }`<br>`public static bool IsExistsApp { get; }`<br>`public static bool IsExistsOption { get; }`<br>`public static NetDeliveryAppImageInfo AppImageInfo { get; }`<br>`public static NetDeliveryOptionImageInfo OptionImageInfo { get; }`<br>`public static NetDeliveryTimeInfo AppTimeInfo { get; }`<br>`public static NetDeliveryTimeInfo OptionTimeInfo { get; }` | 全返回 `false` + 非 `null` 默认对象实例（避免 `TestModePageDownload` 空引用）。 |
| `AMDaemon.NetDeliveryAppImageInfo` | `public sealed class` | `public NetDeliveryProgress Progress { get; }`<br>`public Version Version { get; }` | 默认 `Progress = default`, `Version = AppImage.CurrentVersion`。 |
| `AMDaemon.NetDeliveryOptionImageInfo` | `public sealed class` | `public NetDeliveryProgress TotalProgress { get; }` | 默认 `default(NetDeliveryProgress)`。 |
| `AMDaemon.NetDeliveryProgress` | `public struct : IEquatable<NetDeliveryProgress>` | `public int Total { get; }`<br>`public int Current { get; }`<br>`public float Percentage { get; }` | 默认全 0。 |
| `AMDaemon.NetDeliveryTimeInfo` | `public sealed class` | `public DateTime Order { get; }`<br>`public DateTime Release { get; }` | 默认 `DateTime.MinValue`。 |

---

### 2.3 Backup 持久化子系统

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.Backup` | `public static class` | `public static bool IsAsync { get; set; }`<br>`public static bool IsBusy { get; }`<br>`public static bool SetupRecords(IEnumerable<BackupRecord> records)`<br>`public static BackupRecordStatus GetRecordStatus(int recordIndex)`<br>`public static bool SaveRecord(int recordIndex)` | 详见 [第 3 节 `IStorage` 持久化设计](#3-istorage-持久化与-backuprecord-序列化设计)。注意 `Manager.Backup.Enter_SetupRecords()` 固定注册 5 条记录（`Bookkeep`, `GameSetting`, `SystemSetting`, `ClosingTime`, `LocalParameter`），随后轮询 `IsBusy == false`，按 `GetRecordStatus(i)` 决定 `verify()` 或 `clear() + SaveRecord(i)`。 |
| `AMDaemon.BackupRecord` | `public sealed class` | `public object Data { get; }`<br>`public BackupDevice Device { get; }`<br>`public BackupRecord(object data, BackupDevice device)` | 保存引用对象 `Data` 与目标介质 `Device`。 |
| `AMDaemon.BackupDevice` | `public enum` | `Eeprom`, `Sram`, `File` | 原值 `0, 1, 2`。游戏中全部 5 条记录均传 `BackupDevice.File`。 |
| `AMDaemon.BackupRecordStatus` | `public enum` | `InvalidCall = -1`, `Valid = 0`, `DiffApp = 1`, `BrokenData = 2` | **必须保持显式枚举值**（含 `-1`）。首次启动无存档时返回 `BrokenData`（触发游戏调用各 Record 的 `clear()` 初始化默认值并 `SaveRecord`），读取成功返回 `Valid`。 |

---

### 2.4 Input / Output / UsbIO（含关键 Active-Low 陷阱）

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.Input` | `public static class` | `public static InputUnit System { get; }`<br>`public static LazyCollection<InputUnit> Players { get; }` | `Players` 至少提供 2 个元素（`Players[0]` = 1P，`Players[1]` = 2P），对应 `JvsButtonIDEnum` 的 `JvsPlayer` `0`/`1`。 |
| `AMDaemon.InputId` | `public sealed class : IEquatable<InputId>` | `public string Value { get; }`<br>`public InputId(string value)`<br>`public static bool operator ==(InputId l, InputId r)`<br>`public static bool operator !=(InputId l, InputId r)`<br>`public bool Equals(InputId other)` / `Equals(object)` / `GetHashCode()` | 游戏使用 `!=`（`op_Inequality`）判空。系统与玩家输入 ID 全集见下方重要说明。 |
| `AMDaemon.InputUnit` | `public sealed class` | `public SwitchInput GetSwitch(InputId id)` | 按 `id.Value` 返回绑定到对应虚拟开关状态的 `SwitchInput`。 |
| `AMDaemon.SwitchInput` | `public struct` | `public bool IsOn { get; }`<br>`public bool HasOnNow { get; }`<br>`public bool HasOffNow { get; }` | **高危陷阱（必须遵守）**：见下方 Active-Low 逻辑说明！ |
| `AMDaemon.Output` | `public static class` | `public static OutputUnit System { get; }` | 对应 `JvsOutputIDEnum` 的 5 路输出：`coin_block`、`left_reader_led`、`right_reader_led`、`camera_led_circle`、`camera_led_red`。 |
| `AMDaemon.OutputId` | `public sealed class : IEquatable<OutputId>` | `public string Value { get; }`<br>`public OutputId(string value)` | 同 `InputId`。 |
| `AMDaemon.OutputUnit` | `public sealed class` | `public SwitchOutput GetSwitch(OutputId id)` | 返回虚拟输出句柄，记录最后一次设置状态供调试面板查看。 |
| `AMDaemon.SwitchOutput` | `public struct` | `public void Set(int bitIndex, bool on)` | 无硬件时安全空实现（记录状态）。 |
| `AMDaemon.UsbIO` | `public static class` | `public static int NodeCount { get; }`<br>`public static LazyCollection<UsbIONode> Nodes { get; }` | 默认 `NodeCount = 0`（`IO.Jvs.JvsOutputPwm` 在 `NodeCount == 0` 时安全跳过 `_outputId`），或返回 1 个虚拟节点接受 `Set(65, byte[8])` 作为机身灯光状态缓存。 |
| `AMDaemon.UsbIONode` | `public sealed class` | `public UsbIOUniqueOutput UniqueOutput { get; }` | 返回虚拟 `UsbIOUniqueOutput`。 |
| `AMDaemon.UsbIOUniqueOutput` | `public sealed class` | `public bool Set(byte command, byte[] data)` | 安全返回 `true`（可选缓存机身 RGB PWM 数据供模拟框体灯效）。 |

> **⚠️ CRITICAL：SDEZ `JvsSwitch` Active-Low (`Invert = 1`) 陷阱**
>
> 在 `DB/JvsButtonIDEnum.cs` 与 `IO/Jvs.cs:64` 中：
> ```csharp
> flag |= (!_invert) ? (_switchInput.IsOn || _switchInput.HasOnNow)
>                    : (!_switchInput.IsOn || _switchInput.HasOffNow);
> ```
> - **16 个外环按钮**（`Players[0]` 与 `Players[1]` 的 `button_01` ~ `button_08`）的 `Invert == 1`（**低电平有效**）！
>   - 未按下（松开）时：`SwitchInput.IsOn` **必须返回 `true`**，`HasOffNow` 必须返回 `false`！
>   - 按下瞬间：`IsOn = false`，`HasOffNow = true`；持续按住：`IsOn = false`，`HasOffNow = false`。
>   - **如果 `SwitchInput.IsOn` 错写成默认返回 `false`，16 个按钮将在每一帧被判定为永久按死！**
> - **4 个非反相按键**（`System` 的 `test`、`service` 以及 `Players[0/1]` 的 `select`）的 `Invert == 0`（高电平有效）：
>   - 未按下时：`IsOn = false`，`HasOnNow = false`。
>   - 按下瞬间：`IsOn = true`，`HasOnNow = true`。
> - 推荐在 `CrossPlatformInputBridge` 中统一以“逻辑按下 `bool pressed`”驱动 `AMDaemon.Input`，由 `SwitchInput` 根据 `id.Value.StartsWith("button_")` 自动输出正确的物理电平与 `HasOnNow`/`HasOffNow` 边沿，彻底避免上层误用。

---

### 2.5 Sequence 与 Credit

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.Sequence` | `public static class` | `public static SequenceBookkeeping Bookkeeping { get; }`<br>`public static bool IsTest { get; }`<br>`public static bool BeginPlay(int playerIndex)`<br>`public static bool EndPlay(int playerIndex)`<br>`public static bool IsPlaying(int playerIndex)`<br>`public static bool BeginTest()`<br>`public static bool EndTest()`<br>`public static bool ClearBackup()` | 维护 `bool[2] _isPlaying` 与 `bool _isTest` 状态；`Bookkeeping.TotalTime` 累计自启动起的运行 `TimeSpan`（并持久化或可清零）。 |
| `AMDaemon.SequenceBookkeeping` | `public sealed class` | `public TimeSpan TotalTime { get; }` | 返回累计运行时间（供 `BackupBookkeep.updateRunningTime()` 与 TestMode 显示）。 |
| `AMDaemon.Credit` | `public static class` | `public static CreditBookkeeping Bookkeeping { get; }`<br>`public static CreditConfig Config { get; }`<br>`public static LazyCollection<CreditUnit> Players { get; }`<br>`public static Func<CreditSound, bool> CoinInHook { get; set; }`<br>`public static bool ClearBackup()` | `Players` 提供 2 个共享/独立 `CreditUnit`（`Manager.Credit` 统一读取 `Players[0]`）。提供调试投币方法（如快捷键触发 `InsertCoin()`）调用 `CoinInHook?.Invoke(CreditSound.Credit)` 并递增计数。 |
| `AMDaemon.CreditUnit` | `public sealed class` | `public uint Credit { get; }`<br>`public uint Remain { get; }`<br>`public bool IsZero { get; }`<br>`public uint AddableCoin { get; }`<br>`public uint CoinToCredit { get; }`<br>`public bool IsFreePlay { get; }`<br>`public LazyCollection<uint> GameCosts { get; }`<br>`public bool IsGameCostEnough(int gameCostIndex)`<br>`public bool PayGameCost(int gameCostIndex)`<br>`public bool PayGameCost(int gameCostIndex, int count)` | **注意**：<br>1. `GameCosts` 至少包含 **3 项**（`[0]=1` 单人、`[1]=2` 双人/特殊、`[2]=2` Freedom，因 `Manager.Credit.GameCostEnoughFreedom()` 固定访问 `GameCosts[2]`）。<br>2. **1.70 新增调用点**：`Manager.Credit.PayMagicalPassCost(int, int)` 与 `PayTicketCost(int, int)` 均调用两参重载 `PayGameCost(0, cost)`。<br>3. 默认开启 `IsFreePlay = true`（可切换投币模式）：FreePlay 下 `IsGameCostEnough` 恒 `true`、`PayGameCost` 恒 `true`；投币模式下正常扣减 `Credit` 并维护 `IsZero`。 |
| `AMDaemon.CreditBookkeeping` | `public sealed class` | `public LazyCollection<uint> Coins { get; }`<br>`public uint TotalCoin { get; }`<br>`public uint CoinCredit { get; }`<br>`public uint ServiceCredit { get; }`<br>`public uint EMoneyCoin { get; }`<br>`public uint EMoneyCredit { get; }` | `Coins` 至少返回 2 个槽位 `[0, 0]`，随投币累加，`ClearBackup()` 清零。 |
| `AMDaemon.CreditConfig` | `public sealed class` | `public uint CoinAmount { get; }` | 默认 `100`（日元/币值展示用）。 |
| `AMDaemon.CreditSound` | `public enum` | `None`, `Coin`, `Credit` | 原值 `0, 1, 2`。 |

---

### 2.6 Aime 读卡器与卡号类型

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.Aime` | `public static class` | `public static bool IsFirmUpdating { get; }`<br>`public static float FirmUpdateProgress { get; }`<br>`public static bool IsDBAlive { get; }`<br>`public static int UnitCount { get; }`<br>`public static LazyCollection<AimeUnit> Units { get; }`<br>`public static bool SendLog(AimeId aimeId, AimeLogStatus status)`<br>`public static bool SendLog(AimeId aimeId, AimeLogStatus status, int gameCostIndex)` | `IsFirmUpdating = false`，`FirmUpdateProgress = 100f`（让 `PowerOnProcess` 秒过 `WaitAime`）。`UnitCount = 1`（提供 1 个虚拟 `AimeUnit`）。`IsDBAlive`：Offline 模式默认 `false`（走游客入口，除非启用虚拟本地账号登录模式可设为 `true`），PrivateServer 模式按连接状态返回。两个 `SendLog` 重载均安全返回 `true`。 |
| `AMDaemon.AimeUnit` | `public sealed class` | `public bool IsBusy { get; }`<br>`public bool HasConfirm { get; }`<br>`public AimeConfirm Confirm { get; }`<br>`public bool HasResult { get; }`<br>`public AimeResult Result { get; }`<br>`public bool HasError { get; }`<br>`public AimeErrorInfo ErrorInfo { get; }`<br>`public bool Start(AimeCommand command)`<br>`public bool Cancel()`<br>`public bool AcceptConfirm()`<br>`public bool SetLedStatus(AimeLedStatus status)`<br>`public bool SetLed(bool onR, bool onG, bool onB)` | 驱动 `Manager.AimeReaderManager` 状态机：`Start(Scan)` 进入 `IsBusy = true` 等待触发；未刷卡时保持等待（不阻塞游客按钮）；若外部触发虚拟刷卡（如键盘/UI 触发 `SimulateCardTap(accessCode, aimeId)`），置 `IsBusy = false, HasResult = true, Result.IsValid = true`；`Cancel()` 复位状态。 |
| `AMDaemon.AimeResult` | `public sealed class` | `public bool IsValid { get; }`<br>`public string HardVersion { get; }`<br>`public string FirmVersion { get; }`<br>`public AimeOfflineId OfflineId { get; }`<br>`public AccessCode AccessCode { get; }`<br>`public AimeId AimeId { get; }`<br>`public string SegaIdAuthKey { get; }` | 返回虚拟/私服卡片信息；字符串默认 `""` 非 `null`（`HardVersion = "837-15396"`, `FirmVersion = "94"` 可供 TestMode 显示）。 |
| `AMDaemon.AimeId` | `public struct : IEquatable<AimeId>, IComparable<AimeId>` | `public static readonly AimeId Zero`<br>`public static readonly AimeId Invalid`<br>`public uint Value { get; }`<br>`public bool IsValid { get; }`<br>`public AimeId(uint value)`<br>`public override string ToString()` | `Zero = new AimeId(0u)`；`Invalid = new AimeId(0u)`（或 `uint.MaxValue`，满足 `Invalid.IsValid == false`、`Zero.IsValid == false`、`Value > 0 && Value != uint.MaxValue` 为 `IsValid == true`）。`ToString()` 返回 `Value.ToString()`。 |
| `AMDaemon.AccessCode` | `public struct : IEquatable<AccessCode>, IComparable<AccessCode>` | `public static readonly AccessCode Zero`<br>`public static readonly AccessCode Invalid`<br>`public bool IsValid { get; }`<br>`public override string ToString()` | 20 位十进制卡号（10 字节 BCD）。`Zero` 与 `Invalid` 的 `IsValid == false`。`ToString()` 返回 20 位数字字符串（`AimeReaderManager.GetAccessCode()` 直接调用，并拼接进 QR URL `registq.html?ac=`）。 |
| `AMDaemon.FeliCaId` | `public struct : IEquatable<FeliCaId>, IComparable<FeliCaId>` | `public static readonly FeliCaId Zero`<br>`public override string ToString()` | 8 字节（16 位大写十六进制字符串，`AimeReaderManager.GetOfflineIdString()` 调用 `ToString()`）。 |
| `AMDaemon.AimeOfflineId` | `public struct : IEquatable<AimeOfflineId>, IComparable<AimeOfflineId>` | `public static readonly AimeOfflineId Zero`<br>`public bool IsValid { get; }`<br>`public AimeOfflineIdType Type { get; }`<br>`public AccessCode GetAccessCodeData()`<br>`public FeliCaId GetFeliCaIdData()` | 根据 `Type` 返回对应的 `AccessCode` 或 `FeliCaId`。 |
| `AMDaemon.AimeOfflineIdType` | `public enum` | `None`, `AccessCode`, `FeliCaId` | 原值 `0, 1, 2`。 |
| `AMDaemon.AimeCommand` | `public enum` | `ScanOffline`, `Scan` | 原值 `0, 1`。 |
| `AMDaemon.AimeConfirm` | `public enum` | `None`, `FeliCaDB`, `AimeDB` | 原值 `0, 1, 2`。 |
| `AMDaemon.AimeLedStatus` | `public enum` | `None`, `Scanning`, `Success`, `Warning`, `Error` | 原值 `0..4`。 |
| `AMDaemon.AimeLogStatus` | `public enum` | `Enter`, `Continue`, `Leave`, `Cancel` | 原值 `0..3`。 |
| `AMDaemon.AimeErrorInfo` | `public sealed class : ErrorInfo` | `public AimeErrorId Id { get; }`<br>`public AimeErrorCategory Category { get; }` | 继承 `ErrorInfo`，默认 `Id = AimeErrorId.None`, `Category = AimeErrorCategory.None`。 |
| `AMDaemon.AimeErrorCategory` | `public enum` | `None`, `Warning`, `Network`, `Fatal`, `Unknown` | 原值 `0..4`。 |
| `AMDaemon.AimeErrorId` | `public enum` | 共 34 项（`None` = 0 到 `FeliCaComFail` = 33，详见原版 `AimeErrorId.cs` 完整枚举值） | 必须保留全部 34 项枚举成员以保证编译兼容（`TestModePageAimeRead` / 诊断日志引用）。 |

---

### 2.7 Network 与 `AMDaemon.Allnet`（Auth / Accounting）

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.Network` | `public static class` | `public static bool IsLanAvailable { get; }`<br>`public static NetworkProperty Property { get; }`<br>`public static NetworkTestInfo PowerOnTestInfo { get; }`<br>`public static NetworkTestInfo TestInfo { get; }`<br>`public static bool StartTest()` | **Offline 模式**：`IsLanAvailable = false`（让 `StartupProcess.WaitLinkDelivery` 在 `LanInstall.IsServer == true` 时立即放行！），`PowerOnTestInfo.IsCompleted = true`（所有测试项 `IsDone = true, IsBusy = false`，结果 `NA` 或 `Good`，让 `PowerOnProcess.WaitNetWork` 0 延迟通过）。`StartTest()` 返回 `true` 并立即可完成。 |
| `AMDaemon.NetworkProperty` | `public sealed class` | `public string Address { get; }`<br>`public string SubnetMask { get; }` | **重要**：无论是否联网，**必须返回合法 IPv4 字符串**（默认 `"127.0.0.1"` / `"255.255.255.0"`），因为 `Manager.Network.initialize()` 直接执行 `IPAddress.Parse(property.Address)`，返回空串或 `null` 会抛 `FormatException`/`ArgumentNullException`！ |
| `AMDaemon.NetworkTestInfo` | `public sealed class` | `public bool IsCompleted { get; }`<br>`public LazyCollection<NetworkTestItem> AvailableItems { get; }`<br>`public int Hops { get; }`<br>`public bool IsBusy(NetworkTestItem item)`<br>`public bool IsDone(NetworkTestItem item)`<br>`public TestResult GetResult(NetworkTestItem item)` | Offline 模式下 `AvailableItems` 返回 6~9 项常规检测项，全部 `IsBusy = false, IsDone = true, GetResult = TestResult.Good`（或 Offline 时 Allnet/Aime 返回 `NA`），`IsCompleted = true, Hops = 1`。 |
| `AMDaemon.NetworkTestItem` | `public enum` | `IpAddress`, `Gateway`, `LanDns`, `Hops`, `LineType`, `AllnetAuth`, `Aime`, `EMoney`, `AimePay` | 原值 `0..8`（含 `AimePay`）。 |
| `AMDaemon.NetworkTestItemExtension` | `public static class` | `public static string ToText(this NetworkTestItem item)` | 返回固定显示标签（如 `"IP ADDRESS"`, `"GATEWAY"`, `"DNS(LAN)"`, `"HOPS"`, `"LINE TYPE"`, `"ALL.Net AUTH"`, `"Aime"`, `"E-MONEY"`, `"AimePay"`）。 |
| `AMDaemon.TestResult` | `public enum` | `None`, `NA`, `Good`, `Bad` | 原值 `0..3`。 |
| `AMDaemon.Allnet.Auth` | `public static class` | `public static bool IsGood { get; }`<br>`public static DateTime AuthTime { get; }`<br>`public static string AuthData { get; }`<br>`public static string GameServerUri { get; }`<br>`public static string GameServerHost { get; }`<br>`public static uint LocationId { get; }`<br>`public static string LocationName { get; }`<br>`public static LazyCollection<string> LocationNicknames { get; }`<br>`public static int RegionCode { get; }`<br>`public static LazyCollection<string> RegionNames { get; }`<br>`public static string CountryCode { get; }` | **Offline 模式**：`IsGood = false`（使 `PowerOnProcess.WaitTitleServer` 立刻显示 `N/A` 并放行，不触发 30 秒网络超时重试！）。<br>**PrivateServer 模式**：`IsGood = true`，从配置读取 `GameServerUri` / `GameServerHost`。<br>`LocationNicknames` 与 `RegionNames` 至少保证安全索引（默认 2~4 个 `""` 元素，`RegionCode = 1`, `CountryCode = "JPN"`, `LocationName = "LOCAL"`, `AuthData = ""`）。 |
| `AMDaemon.Allnet.Accounting` | `public static class` | `public static bool IsAvailable { get; }`<br>`public static AccountingMode Mode { get; }`<br>`public static bool IsReporting { get; }`<br>`public static DateTime ReportTime { get; }`<br>`public static DateTime BackgroundReportTime { get; }`<br>`public static bool IsLogFull { get; }`<br>`public static bool IsNearFullEnabled { get; }`<br>`public static int PlayerCount { get; }`<br>`public static LazyCollection<AccountingUnit> Players { get; }`<br>`public static AccountingPlayCountItem GetPlayCountItem(AccountingPlayCountMonth month)`<br>`public static bool SetNearFullEnabled(bool enabled)` | Offline 模式 `IsAvailable = false, Mode = AccountingMode.None, IsReporting = false, IsLogFull = false`；`Players` 固定提供 2 个 `AccountingUnit`（`PlayerCount = 2`）；`GetPlayCountItem` 返回非 `null` 的有效空对象。 |
| `AMDaemon.Allnet.AccountingUnit` | `public sealed class` | `public AccountingHandle BeginPlay(int kindCode, int statusCode)`<br>`public bool EndPlay(AccountingHandle handle, int kindCode, int statusCode, int itemCount)`<br>`public bool AccountItem(int kindCode, int statusCode, int itemCount)`<br>`public bool PutGeneralId(int kindCode, string generalId)` | 分配递增非零 `AccountingHandle` 并返回 `true`，无副作用。 |
| `AMDaemon.Allnet.AccountingHandle` | `public struct : IEquatable<AccountingHandle>, IComparable<AccountingHandle>` | `public static readonly AccountingHandle Zero`<br>`public bool IsValid { get; }` | `Zero = new AccountingHandle(0u)`，`IsValid => Value != 0u`。 |
| `AMDaemon.Allnet.AccountingMode` | `public enum` | `None`, `A`, `B1`, `B2` | 原值 `0..3`。 |
| `AMDaemon.Allnet.AccountingPlayCountItem` | `public sealed class` | `public bool IsValid { get; }`<br>`public DateTime Month { get; }`<br>`public int Count { get; }` | 默认 `IsValid = false, Month = DateTime.MinValue, Count = 0`。 |
| `AMDaemon.Allnet.AccountingPlayCountMonth` | `public enum` | `Current`, `Last`, `BeforeLast` | 原值 `0, 1, 2`。 |

---

### 2.8 EMoney（电子支付）

| 类型 | 类别 | 必需公开成员与精确签名 | 跨平台纯 C# 行为契约 |
| --- | --- | --- | --- |
| `AMDaemon.EMoney` | `public static class` | `public static bool IsAvailable { get; }`<br>`public static bool IsServiceAlive { get; }`<br>`public static bool IsAuthCompleted { get; }`<br>`public static bool IsReporting { get; }`<br>`public static string TerminalId { get; }`<br>`public static int AvailableBrandCount { get; }`<br>`public static LazyCollection<EMoneyBrand> AvailableBrands { get; }`<br>`public static int DealResultCount { get; }`<br>`public static LazyCollection<EMoneyResult> DealResults { get; }`<br>`public static EMoneyOperation Operation { get; }`<br>`public static Action<EMoneySound> SoundHook { get; set; }`<br>`public static bool IsBrandAvailable(EMoneyBrandId brandId)` | 全平台离线/自建环境默认 `IsAvailable = false, IsServiceAlive = false, IsAuthCompleted = false, IsReporting = false, TerminalId = ""`，`AvailableBrands` / `DealResults` 为空集合（`Count = 0`），`Operation` 永不为 `null`（`Manager.EMoney` 直接访问 `EMoney.Operation.*`）。 |
| `AMDaemon.EMoneyOperation` | `public sealed class` | `public bool IsDealAvailable { get; }`<br>`public bool CanOperateDeal { get; }`<br>`public bool IsBusy { get; }`<br>`public bool IsCancellable { get; }`<br>`public bool IsHeldOver { get; }`<br>`public bool IsErrorOccurred { get; }`<br>`public bool HasResult { get; }`<br>`public EMoneyResult Result { get; }`<br>`public bool Cancel()`<br>`public bool CheckDisplay()`<br>`public bool AuthTerminal()`<br>`public bool RemoveTerminal()`<br>`public bool RequestBalance(EMoneyBrandId brandId)`<br>`public bool PayToCoin(int playerIndex, EMoneyBrandId brandId, uint coin)` | 全部状态属性返回 `false`，`Result` 为非 `null` 默认对象，操作方法均安全返回 `false`。 |
| `AMDaemon.EMoneyBrand` | `public sealed class` | `public EMoneyBrandId Id { get; }`<br>`public string Name { get; }`<br>`public bool HasBalance { get; }` | 默认 `Name = ""`。 |
| `AMDaemon.EMoneyBrandId` | `public enum` | `Nanaco`, `Edy`, `Transport`, `Waon`, `Paseli`, `iD`, `Sapica` | 原值 `0..6`。 |
| `AMDaemon.EMoneyResult` | `public sealed class` | `public EMoneyResultStatus Status { get; }`<br>`public DateTime Time { get; }`<br>`public EMoneyBrand Brand { get; }`<br>`public string DealNumber { get; }`<br>`public string CardNumber { get; }`<br>`public int Amount { get; }`<br>`public int BalanceBefore { get; }`<br>`public int BalanceAfter { get; }` | 默认 `Status = Fail, Brand = new EMoneyBrand(), DealNumber = "", CardNumber = ""`。 |
| `AMDaemon.EMoneyResultStatus` | `public enum` | `Fail`, `Success`, `Unconfirm`, `Incomplete`, `Cancel` | 原值 `0..4`。 |
| `AMDaemon.EMoneyReport` | `public sealed class` | `public DateTime Time { get; }`<br>`public bool IsSucceeded { get; }`<br>`public int Count { get; }`<br>`public int Amount { get; }`<br>`public int AlarmCount { get; }`<br>`public int AlarmAmount { get; }` | 供 `TestModePageEMoneyReport.Set(EMoneyReport)` 使用。 |
| `AMDaemon.EMoneySound` | `public sealed class` | `public string Id { get; }` | 供 `EMoney.SoundHook` 委托使用。 |

---

## 3. `IStorage` 持久化与 `BackupRecord` 序列化设计

### 3.1 游戏实际持久化的 5 个 Record 结构

经审计 `Manager/Backup.cs`，`Assembly-CSharp` 固定通过 `AMDaemon.Backup.SetupRecords(BackupRecord[5])` 注册 5 个 `[StructLayout(LayoutKind.Sequential)]` 引用类型实例：

| Index | `RecordID` | 数据对象类型 | 关键字段特征 |
| --- | --- | --- | --- |
| `0` | `Bookkeep` | `Manager.BackupBookkeepRecord` | 含 3 个嵌套 `[StructLayout(LayoutKind.Sequential)]` 类 `DailyLog`（每个含 `TimeSpan`、`bool`、`long`、`uint` 及 `[MarshalAs(ByValArray, SizeConst = 53)] uint[] reserved`） |
| `1` | `GameSetting` | `Manager.BackupGameSettingRecord` | `bool/int` 平坦字段（含 `isEventMode`, `machineGroupID`, `advVol`, `backupVersion`, `guestPlayTrack`） |
| `2` | `SystemSetting` | `Manager.BackupSystemSettingRecord` | `touch1P`, `touch2P`, `backupVersion` |
| `3` | `ClosingTime` | `Manager.BackupClosingTime.BackupClosingTimeRecord` | 含 `bool everySame` + `ClosingTime[8]` 结构体数组 |
| `4` | `LocalParameter` | `Manager.BackupLocalParameterRecord` | `int playCount` + `uint[64] reserved` |

### 3.2 为什么不用 `Marshal.StructureToPtr`？

原版 `AMDaemon.NET` 使用 `Marshal.AllocCoTaskMem` + `Marshal.StructureToPtr` / `Marshal.PtrToStructure` 把整个对象树拷贝到非托管缓冲区交给 `amdaemon_api.dll`。该方案在跨平台下存在三大缺陷：
1. **WebGL / IL2CPP 风险**：对嵌套托管类（`BackupBookkeepRecord` 内的 `DailyLog` 实例）和 `TimeSpan` 做非托管封送在 IL2CPP + WASM 下极易因结构体布局对齐差异或 AOT 封送器缺失而崩溃。
2. **版本升级脆弱**：未来 SDEZ 1.75/1.80 若给 `BackupGameSettingRecord` 增删字段，原始二进制布局会失效。
3. **调试不透明**：二进制不可读，无法在桌面/浏览器快速检查和修改配置（如测试模式设定）。

因此纯 C# 兼容层采用 **纯托管字段级反射快照序列化（JSON 或自描述版本号 + 字段名二进制）**：
- 递归读写 `Instance | Public | NonPublic` 实例字段（跳过 `static` 字段，如 `BackupBookkeepRecord._dailyIncomes` 静态缓存数组！）。
- 原生支持基本类型、`bool`、`TimeSpan`（按 `Ticks`）、`DateTime`（按 `Ticks`）、定长数组及嵌套类/结构体，写入时就地回填到 `BackupRecord.Data` 的已有对象实例中（保持游戏侧持有的 `_bookkeep` / `_record` 引用不变！）。
- 附带魔数与 schema/type 名称校验；若存储中不存在该 key 或反序列化失败，`GetRecordStatus(i)` 返回 `BackupRecordStatus.BrokenData`，游戏会自动调用 `IBackup.clear()` 并写入一份干净初始值。

### 3.3 `IStorage` 抽象接口与多端实现

放置于 `Assets/CrossPlatform/Storage/`：

```csharp
namespace CrossPlatform.Storage
{
    public interface IStorage
    {
        /// 是否已完成初始预加载（WebGL IndexedDB 异步预热完成前为 false）
        bool IsReady { get; }

        /// 启动预加载（桌面/移动可同步完成；WebGL 启动 JS IndexedDB 全量读入内存缓存）
        void Initialize();

        /// 同步读取内存镜像（要求 IsReady == true）
        bool TryRead(string key, out byte[] data);

        /// 同步更新内存镜像，并触发异步/同步落盘
        void Write(string key, byte[] data);

        /// 删除指定键
        void Delete(string key);

        /// 是否有挂起的异步落盘任务（供 AMDaemon.Backup.IsBusy 查询）
        bool IsBusy { get; }
    }
}
```

| 平台 | 实现类 | 底层介质 | 并发与启动时序 |
| --- | --- | --- | --- |
| macOS / Windows / Linux / iOS / Android | `FileSystemStorage` | `Path.Combine(Application.persistentDataPath, "amdaemon", "{key}.json")` | `Initialize()` 同步扫盘读入内存，`IsReady = true`；`Write()` 使用 `.tmp` + 原子替换避免损坏；`IsBusy` 恒 `false`（或短异步队列）。 |
| WebGL2 | `WebGlIndexedDbStorage` | `.jslib` 桥接浏览器 `IndexedDB`（库名 `maimai_amdaemon_v1`，表 `kv`） | **单线程无阻塞**：`Initialize()` 调 JS 异步打开 IndexedDB 并把全部 key 加载到 C# 内存字典，完成后经 `SendMessage`/静态回调置 `IsReady = true`；在此之前 `AMDaemon.Core.IsReady` 保持 `false`，完美契合游戏既有的 `WaitAmDaemonReady` 状态机！`Write()` 立即更新内存字典并异步通知 JS `put()`（不依赖 `PlayerPrefs` 5MB `localStorage` 上限）。 |
| 单元测试 / 无盘环境 | `MemoryStorage` | `Dictionary<string, byte[]>` | 零 IO，供自动化 EditMode/PlayMode 测试使用。 |

### 3.4 键命名规范

- `backup_record_0` .. `backup_record_4`（对应 5 个 `BackupRecord`）
- `credit_bookkeeping`、`sequence_bookkeeping`（供 `Credit.ClearBackup()` / `Sequence.ClearBackup()` 独立清除）
- `aime_profile`（Offline 虚拟卡配置 / 本地模拟玩家卡号）

---

## 4. 验收清单（Phase 1）

1. 移除 `AMDaemon.NET.dll` 与 `amdaemon_api.dll` 后，整个工程零编译错误。
2. 启动 `Startup.unity` -> `PowerOnProcess` -> `StartupProcess` 全链路中，`Core.IsReady`、`AppImage.CurrentVersion (1.70.0)`、`Backup.SetupRecords`、`Aime`、`Network.PowerOnTestInfo`、`Allnet.Auth` 均无卡死、无 `NullReferenceException`、无 `FormatException`。
3. 16 个外环按键在空闲状态下 `Jvs.GetRawState(...)` 全为 `false`（确认 Active-Low 处理正确）。
4. 修改测试模式设置（如 `BackupGameSettingRecord`）后重启客户端，通过 `IStorage` 正确恢复且 `Backup.GetRecordStatus(i) == Valid`。
