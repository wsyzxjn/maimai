# SDEZ 1.70 Phase 1 最小接缝清单（Seam Registry）

> **审计基线**：`/path/to/Sinmai_Data/Managed/`（`Assembly-CSharp.dll` 2,502 文件 + `Assembly-CSharp-firstpass.dll`）与 `Sinmai_Data/Plugins/`。
> **目标**：实现 **零 Windows 原生插件**、**外置 68GB 数据目录读取**、**兼容 WebGL 单线程/无串口/无原始 Socket**，并在 macOS ARM64 实跑打通 **启动 → 标题 → 选曲 → 打歌 → 结算**，同时保持 Windows x64 构建通过。
> **架构铁律**：`Assets/Scripts/Assembly-CSharp/` 与 `Assets/Plugins/Assembly-CSharp-firstpass/` 内仅允许本清单登记的薄接缝；全部跨平台实现代码统一写在 `Assets/CrossPlatform/`。

---

## 1. 原生插件与 P/Invoke 零依赖清单（总计 6 个 DLL 全部剥离）

经 `System.Reflection.Metadata` 全量扫描，`Sinmai_Data/Plugins/` 中的 6 个 Windows 原生 DLL 及其在托管代码中的精确入口如下：

| 原生 DLL | 托管程序集 | P/Invoke 数量 | Phase 1 处置策略 |
| --- | --- | --- | --- |
| `amdaemon_api.dll` | `AMDaemon.NET.dll` | 全部 AMDaemon 原生接口 | 移除 `AMDaemon.NET.dll` + `amdaemon_api.dll`，由 `Assets/CrossPlatform/AMDaemon/` 纯 C# 兼容层替换（见 `docs/specs/amdaemon-surface.md`）。 |
| `PreLoad.dll` | `Assembly-CSharp` | 2 | 条件编译空实现（`#if UNITY_STANDALONE_WIN && MAIMAI_USE_NATIVE_PRELOAD`）。 |
| `user32.dll` | `Assembly-CSharp-firstpass` | 1 | 条件编译替换 `MAI2.Win32.getRawInputDeviceCount`（非 Win 端直接返回 `true` 与 `0,0,0`）。 |
| `QR_Image.dll` | `Assembly-CSharp` | 3 | 复用工程自带 `zxing.unity.dll` 实现纯 C# 编码，移除 `[DllImport("QR_Image")]`。 |
| `Cake.dll` | `Assembly-CSharp` | **8**（+1 处文件哈希硬编码校验） | 改用 `.NET System.Security.Cryptography.Aes` + 纯 C# API 混淆与可配置加密头，绕过 `Plugins\Cake.dll` SHA-256 校验。 |
| `cri_ware_unity.dll` + `cri_mana_vpx.dll` | `Assembly-CSharp` (3) + `firstpass` (503) | 506 | 在 5 个游戏封装类 + 2 个初始化入口切开接缝，剥离 `Assembly-CSharp-firstpass` 中的全部 CRI SDK 脚本与原生库。 |

### 1.1 `PreLoad.dll`

- **接缝 1**：`Main/GameMainObject.cs`（`Main.GameMainObject`，约 L51–L56）
  - 符号：`[DllImport("PreLoad")] private static extern void datasec_preload();`、`Awake()` 中调用 `datasec_preload();`
  - 改法：仅在 `#if UNITY_STANDALONE_WIN && MAIMAI_USE_NATIVE_PRELOAD` 下声明并调用；其余平台空实现。
- **接缝 2**：`DebugGameMainObject.cs`（`DebugGameMainObject`，约 L93–L98）
  - 符号：同上 `datasec_preload()`。
  - 改法：同上。

### 1.2 `MAI2.Win32`（`user32.dll`）

- **接缝 3**：`Assembly-CSharp-firstpass` 中 `MAI2/Win32.cs`（`MAI2.Win32`）
  - 符号：`public static bool getRawInputDeviceCount(out int mouse, out int keyboard, out int hid)` 与 `[DllImport("user32.dll")] GetRawInputDeviceList(...)`。
  - 唯一调用方：`Manager/GameManager.cs:350`（`Win32.getRawInputDeviceCount(out mouse, out keyboard, out hid)`）。
  - 改法：在 `Assets/CrossPlatform/Platform/Win32Stub.cs`（或就地薄接缝）保留 `MAI2.Win32.getRawInputDeviceCount` 签名；默认（或非 Windows）置 `mouse = 1; keyboard = 1; hid = 0; return true;`。由于 `firstpass` 除 `MAI2.Win32` 外其余全为 `Cri*`，将 `MAI2.Win32` 移入 `Assets/CrossPlatform/` 后即可整包淘汰 `Assembly-CSharp-firstpass` 的原生依赖。

### 1.3 `IO.QRImage`（`QR_Image.dll` → 复用 `zxing.unity.dll`）

- **接缝 4**：`IO/QRImage.cs`（`IO.QRImage`，约 L60–L135）
  - 原版 3 个 P/Invoke 符号：
    - `public static extern int QRGetSize(int version)`
    - `public static extern int QREncode(byte[] dst, int errorCorrectLevel, int version, int srcSize, byte[] src)`
    - `public static extern int QREncodeString(byte[] dst, int errorCorrectLevel, int version, string src)`
  - 实际调用方：
    - `Monitor.Entry.Parts.Screens/DisplayAccessCodeQR.cs:40`（`QRImage.encode("https://my-aime.net/...", 5, 4, 1, 4)`）
    - `Monitor.Entry.Parts.Screens/DisplayFelicaQR.cs:31`
    - `Monitor.Entry.Parts.Screens/DisplayFelicaSiteAndQR.cs:35`
    - `IO/QrCamera.cs:355,397`（仅调用纯 C# `QRImage.decrypt(_buffer)`，不涉及原生库）
  - 改法：
    - 保留 `ARCFOUR`、`Key`、`createBytes`、`encrypt`、`decrypt`、`getSize` 及所有公开 `encode(...)` 重载签名不变。
    - 删除 3 个 `[DllImport("QR_Image")]`，转发至 `Assets/CrossPlatform/QR/ZXingQrEncoder.cs`，直接复用工程自带 `zxing.unity.dll` 的 `ZXing.QrCode.Internal.Encoder.encode(...)` 生成 `ByteMatrix`，映射到原版约定的 `byte[size * size]`（`1` = 黑块、`0` = 白块）并返回矩阵边长 `size`（失败返回 `-1`）：
      - `errorCorrectLevel` 映射：`0 -> L`, `1 -> M`, `2 -> Q`, `3 -> H`（与原版 QR 纠错等级一致，默认 `1 = M`）。
      - `QREncode(byte[])` 走 ISO-8859-1 / Byte 模式；`QREncodeString(string)` 走 UTF-8 模式。
      - `QRGetSize(int version)` 返回 `21 + (version - 1) * 4`。

### 1.4 `Cake.dll`（8 个 P/Invoke + 1 处文件哈希硬编码校验）

> **SDEZ 1.70 审计重要发现**：`Cake.dll` 不仅提供 AES 加解密，还导出了 5 个与 HTTP 头、证书指纹校验、API 路由混淆相关的原生入口；并且 `NetHttpClient.Create()` 硬编码打开 `Application.dataPath + "\\Plugins\\Cake.dll"` 做 SHA-256 校验（对比 `ConstParameter.DllHash` / `DllHashDev`）。

- **接缝 5**：`Net/CipherAES.cs`（`Net.CipherAES`，L9–L36）
  - 原版 3 个 P/Invoke：`GetEncryptedSize(int)`、`Encrypt(byte[], byte[], int, ref int)`、`Decrypt(byte[], byte[], int, ref int)`。
  - 改法：转发至 `Assets/CrossPlatform/Net/ManagedCipherAes.cs`，使用 `.NET System.Security.Cryptography.Aes`（AES-128-CBC + PKCS7 填充，密钥/IV 由私服配置 `NetCryptoConfig` 注入；当配置为空/离线明文模式时可直通或返回 `false`），保持 `public static bool Encrypt(byte[], out byte[])` 与 `Decrypt(byte[], out byte[])` 签名不变。
- **接缝 6**：`Net/NetHttpClient.cs`（`Net.NetHttpClient`，L103–L159、L505–L525）
  - 原版 3 个 P/Invoke：`GetHttpEncryptHeader()`、`GetHttpEncryptVersion()`、`CheckServerParameter(byte[], byte[])`。
  - 原版文件哈希校验（L143–L150）：
    ```csharp
    using FileStream inputStream = new FileStream(Application.dataPath + "\\Plugins\\Cake.dll", ...);
    ```
    一旦移除 `Cake.dll`（或在 macOS/WebGL 上），`Create()` 必抛异常并返回 `null`（连同 L103/L105 的字段初始化器 `HttpHeaderEncryption` / `DefaultHttpHeaderEncryption` 也会在 `new NetHttpClient()` 时立刻抛 `DllNotFoundException: Cake`）。
  - 改法：移除 3 个 `[DllImport("Cake")]` 与 `Cake.dll` 文件哈希读取；加密头名、版本号及 TLS 证书校验策略统一转发至 `Assets/CrossPlatform/Net/INetCryptoProvider`（默认使用标准系统/浏览器 TLS 验证，私服模式可自定义加密头名与版本，见第 4.3 节一并替换为 `UnityWebRequest`）。
- **接缝 7**：`Net.Packet/Packet.cs`（`Net.Packet.Packet`，L59–L64、L239–L244）
  - 原版 2 个 P/Invoke：`GetObfuscatorLength(byte[], int)`、`Obfuscator(string, byte[], int)`。
  - 唯一调用方：`Net.Packet.Packet.Obfuscator(string srcStr)`（供 `Packet.Create/Reset` 拼 URL 与 `NetPacketUtil.GetUserAgent` 拼 UA）。
  - 改法：移除 2 个 `[DllImport("Cake")]`，转发至 `Assets/CrossPlatform/Net/ManagedApiObfuscator.cs`：使用 `.NET MD5` 计算 `MD5(srcStr + salt)` 小写 32 位十六进制（salt 由私服配置提供；离线/未配置 salt 时返回 `srcStr` 原值或固定哈希）。

---

## 2. CRIWARE 全量调用面与剥离接缝

经元数据扫描，`Assembly-CSharp.dll` 对 `Assembly-CSharp-firstpass.dll` 中 `Cri*` 的全部引用**严格收敛在 5 个文件 + 2 处 Prefab 实例化**，SDEZ 1.70 **无新增**散落于业务代码的 CRI 调用：

### 2.1 `CriAtomUserExtension` 与 `WasapiExclusive`

- **接缝 8**：`Manager/CriAtomUserExtension.cs`（3 个 `[DllImport("cri_ware_unity")]`：`criAtom_SetAudioClientShareMode_WASAPI`、`criAtom_SetAudioClientFormat_WASAPI`、`criAtom_SetAudioClientBufferDuration_WASAPI`）
  - 改法：`#if UNITY_STANDALONE_WIN && MAIMAI_USE_CRIWARE` 包裹原生导入，非 CRIWARE 模式 3 个公开方法均为空实现。
- **接缝 9**：`Manager/WasapiExclusive.cs`（`WasapiExclusive.Intialize()`，注意原版拼写 `Intialize` 不可改名）
  - 改法：非 CRIWARE 模式下直接 `return;`。

### 2.2 CRIWARE Prefab 初始化入口

- **接缝 10**：`Main/GameMainObject.cs:294`（`InitializeCriGameObject()`）与 `DebugGameMainObject.cs:296`（`InitializeCriGameObject()`）
  - 原版调用 `WasapiExclusive.Intialize();` 与 `Object.Instantiate(_prefabCriWareLibraryInitializer, _criParent);`（该 Prefab 挂有 `CriWareLibraryInitializer` 脚本，会触发 `cri_ware_unity.dll` 加载）。
  - 改法：`#if MAIMAI_USE_CRIWARE` 包裹上述两行；跨平台模式下仅创建空宿主物体或挂载 `Assets/CrossPlatform/Audio/UnityAudioHost`（提供 `AudioSource` 池与时钟驱动）。

### 2.3 `Manager/SoundCtrl.cs`（核心音频与打歌时钟接缝）

- **接缝 11**：`Manager/SoundCtrl.cs`
  - 游戏引用的全部 CRI 类型：`CriAtomEx.RegisterAcf`、`CriAtomExAcb.LoadAcbFile`、`CriAtomExPlayer`（14 个成员 + `Status`）、`CriAtomExPlayback`、`CriAtomExOutputAnalyzer`（含 `Config`）、`CriDisposable`、`CriFsBinder`。
  - 必须保持不变的公开 API（供 `SoundManager`、`MusicSelectMonitor` 调用）：
    - `Initialize(InitParam)`、`Execute()`、`Terminate()`
    - `LoadCueSheet(int id, string filePath)`、`UnloadCueSheet(int id)`、`UnloadCueSheetAll()`
    - `Play(PlaySetting)`、`Stop(int playerID, bool forceStop = false)`、`StopAll()`、`Pause(int playerID, bool onOff)`、`Seek(int playerID, long seekMsec)`
    - `GetPlayTiming(int playerID)`、`IsPlaying(int playerID)`、`IsPlayEnd(int playerID)`
    - `SetVolume`、`SetMasterVolume`、`ResetMasterVolume`、`SetHeadPhoneVolume`、`SetAisac`、`SetAisacAll`、`ClearAisac`、`ClearAisacAll`
    - `InitalizeAnalyzer()`（注意原版拼写 `Initalize`）、`DisposeAnalyzer()`、`AttachAnalyzerToExPlayer()`、`DetachAnalyzerFromExPlayer()`、`AnalyzerAttached()`、`UpdateAnalyzer()`、`GetLevelData(int index)`
  - 改法：在 `SoundCtrl` 内通过 `#if !MAIMAI_USE_CRIWARE` 转发至 `Assets/CrossPlatform/Audio/ISoundBackend`：
    - **Phase 1 实现（`DspClockSilentSoundBackend`）**：
      - 为 76 路 `PlayerID` 维护独立状态机：`Stop` / `Playing`（含 `isPaused` 标记）/ `PlayEnd`，时钟源统一采用 **`AudioSettings.dspTime`**（单调高精度秒级浮点，转毫秒返回给 `GetPlayTiming`）。
      - **⚠️ 关键契约 1（Prepare 语义）**：`SoundManager.MusicPrepare()` 传 `Prepare = true`，随后 `GameProcess.cs:348` 轮询 `SoundManager.IsMusicPrepare()` -> `SoundCtrl.IsPlaying(2)`。因此 `Play(setting)` 在 `setting.Prepare == true` 时必须将状态置为 `Playing` 且 `isPaused = true`，此时 **`IsPlaying(2)` 必须返回 `true`**，时钟停在 `StartTime`；直到 `StartMusic()` 调用 `Pause(2, false)` 才解冻 `dspTime` 计时。
      - **⚠️ 关键契约 2（曲目结束判定）**：`GameProcess.cs:676` 依赖 `SoundManager.IsEndMusic()`（即 `!IsPlaying(2)`）和 `_monitors[i].IsPlayEnd()` 共同触发进入结算。Phase 1 静音后端需在 `LoadCueSheet(1, filePath)` 时获取乐曲时长（优先从对应谱面最大时间 + 余量或外部元数据获取，兜底如 `180000 ms` 或当 `NotesManager` 判定演奏结束 + 2s 后自动置 `PlayEnd`），确保曲终自动推进至 `ResultProcess` 而不永久卡在 `FinalWait`。
      - **频谱分析器**：`MusicSelectMonitor.cs:648,1966` 调用 `InitalizeAnalyzer()` / `GetLevelData(i)`；Phase 1 返回 `-60f`（静音 dB，避免 `Mathf.Log10(0f) == -Infinity` 引起 UI 条形图 NaN）。
    - **Phase 2 升级**：无痛替换为 `UnityAudioSoundBackend`（对接 `IContentProvider` + `AudioSource.PlayScheduled` + `AudioListener.GetSpectrumData`）。

### 2.4 `Manager/MovieMaterialMai2.cs` 与 `Manager/MovieController.cs`

- **接缝 12**：`Manager/MovieMaterialMai2.cs`（8 行）
  - 原版：`public class MovieMaterialMai2 : CriManaMovieMaterial`
  - 改法：`#if !MAIMAI_USE_CRIWARE` 时改为 `public class MovieMaterialMai2 : MonoBehaviour`，提供同名属性 `public Material material { get; set; }`、`public bool loop { get; set; }` 与 `public void ForceUpdate()`，彻底解除对 `CriManaMovieMaterial` 的继承依赖。
- **接缝 13**：`Manager/MovieController.cs`（240 行）
  - 游戏引用的全部 CRI 类型：`CriMana.Player`（12 成员 + `Status`/`AudioTrack`/`SetMode`）、`CriMana.FrameInfo`、`CriMana.MovieInfo`。
  - 改法：非 CRIWARE 模式下转发至 `Assets/CrossPlatform/Video/IMovieBackend`：
    - **Phase 1 实现（`NullClockMovieBackend`）**：
      - `SetMusicMovie` / `SetMovieFile` / `SetSpecialMovieFile` / `SetCommercialMovieFile` 立即将对应槽位状态置为 `ReadyForRendering`，确保 **`GameProcess.cs:348` 的 `_gameMovie.IsMoviePrepare(0)` 立即返回 `true`**，不阻塞打歌开始！
      - `GetMovieWidth` / `GetMovieHeight` 返回 `1080u` / `1080u`（防除零）；`Play`/`Pause`/`Stop`/`GetTime`/`SetSeekFrame`/`IsEnd` 维护基于 `Time.unscaledTime` 或 `AudioSettings.dspTime` 的虚拟视频时钟；`GetMaterial` 返回纯黑或占位 `Material`。
      - **顺手修复 L219**：`CreateMoviePath` 中的 `Application.streamingAssetsPath + "/A000/MovieData/dummy.dat"` 改为走 `CrossPlatformPaths.ResolveDataPath("A000/MovieData/dummy.dat")`（见第 3 节）。
    - **Phase 2 升级**：替换为 `UnityVideoPlayerBackend`（基于 `UnityEngine.Video.VideoPlayer` + `RenderTexture`，对接 `IContentProvider` 提供 `.mp4`/`.webm`）。

---

## 3. 外置数据路径、`mai2.ini` 与跨端路径接缝

### 3.1 高危发现：`MAI2System/Config.cs` 的 `iniFile.clear()`

- **接缝 14**：`MAI2System/Config.cs`（`Config.initialize()` L142–L180，`Config.initializeAfterAMDaemonReady()` L185）
  - **⚠️ CRITICAL**：SDEZ 1.70 正式版 `Config.initialize()` 在 `using IniFile iniFile = new IniFile("mai2.ini");` 之后的第 145 行调用了 **`iniFile.clear();`**！这会清空所有刚读取的 `mai2.ini` 配置，导致强行回退到街机硬编码默认值（`IsTarget = true`、`IsDummyTouchPanel = false`、`IsDummyLed = false`、`IsDummyQrCamera = false`、`IsDummyPhotoCamera = false`、`Is8Ch = true`、`IsUseNetwork = true`），进而在桌面端引发：
    - `AmManager.cs:159` 因 `IsTarget && renderingWidth < 2160f` 触发 **Error 912** 强制崩溃；
    - `MAI2System/Path.cs` 硬编码写入 `Y:/SDEZ/...`；
    - `StartupProcess` 卡死在串口触摸屏、LED 与三路摄像头硬件自检。
  - 改法：
    1. 注释/条件编译移除 `iniFile.clear();`，并将 `IniFile` 路径解析改为优先读取 `CrossPlatformPaths.ResolveConfigFile("mai2.ini")`（桌面优先读工程根目录或 `persistentDataPath/mai2.ini`，WebGL/移动无文件时走跨平台默认值）。
    2. 将跨平台默认值（`!IsArcadeTarget` 时）调整为：`IsTarget = false`、`IsDummyTouchPanel = true`、`IsDummyLed = true`、`IsDummyQrCamera = true`、`IsDummyPhotoCamera = true`、`IsIgnoreError = true`、`IsUseNetwork = false`（离线默认）、`Is8Ch = false`。
    3. L185 `Application.streamingAssetsPath` 改为 `CrossPlatformPaths.DataRoot`。

### 3.2 统一路径解析器与全部 10 处 `Application.streamingAssetsPath` 接缝

在 `Assets/CrossPlatform/Paths/CrossPlatformPaths.cs` 提供统一解析入口：
- `DataRoot`：优先级为 命令行参数 `--data-root=` → 环境变量 `MAIMAI_DATA_ROOT` → `mai2.ini` `[CrossPlatform] DataRoot` → 回退 `Application.streamingAssetsPath`。统一使用 `/` 分隔符并去除末尾多余 `/`。
- `OptionRoot`：对应 `AMDaemon.AppImage.OptionMountRootPath`（可配置外部 `opt` 根目录，默认 `""`）。
- `WritableRoot`：非街机模式下统一指向 `Application.persistentDataPath`（解决 macOS `.app` 只读与 iOS/Android/WebGL 无 `Application.dataPath + "/../"` 问题）。

全代码库 10 处 `Application.streamingAssetsPath` 与关联路径接缝精确清单：

| # | 文件与行号 | 原版代码 | 最小接缝改法 |
| --- | --- | --- | --- |
| 15 | `MAI2System/Config.cs:185` | `DataManager.Instance.SetDirs(Application.streamingAssetsPath, AppImage.OptionMountRootPath)` | 改为 `CrossPlatformPaths.DataRoot` |
| 16 | `Manager/OptionDataManager.cs:30` | `DataManager.Instance.GetDirs(Application.streamingAssetsPath, AppImage.OptionMountRootPath, ref _targetDirs)` | 改为 `CrossPlatformPaths.DataRoot`（且 `CheckData`/`CheckAssetBundleData` 中已含 `.Replace("\\", "/")`，保持不变） |
| 17 | `Manager/DataManager.cs:528,529,540,541` | `GameManager.StreamingAssetsPath = Application.streamingAssetsPath; GetDirs(Application.streamingAssetsPath, ...)` | 4 处均改为 `CrossPlatformPaths.DataRoot` |
| 18 | `Process/StartupProcess.cs:95` | `GameManager.StreamingAssetsPath = Application.streamingAssetsPath;` | 改为 `CrossPlatformPaths.DataRoot`（间接修复 `Manager/NotesManager.cs:409` 读取 `.ma2` 谱面路径） |
| 19 | `Process/PowerOnProcess.cs:107` | `SlideManager.Instance.Initialize(Application.streamingAssetsPath + "/Table/slide/");` | 改为 `CrossPlatformPaths.DataRoot + "/Table/slide/"` |
| 20 | `AssetManager.cs:74` | `Path.Combine(Application.streamingAssetsPath, "A000/AssetBundleImages/")` | 改为 `Path.Combine(CrossPlatformPaths.DataRoot, "A000/AssetBundleImages/")` |
| 21 | `Manager/MovieController.cs:219` | `Application.streamingAssetsPath + "/A000/MovieData/dummy.dat"` | 改为 `CrossPlatformPaths.DataRoot + "/A000/MovieData/dummy.dat"` |
| 22 | `AssetBundleManager.cs:34-41,89` | `AssetBundle.LoadFromFile(assetBundlePath)`、`LoadFromFileAsync(...)` | Phase 1 桌面直读外置路径（需处理 `manifest == null` 时友好日志而非硬抛异常）；预留 `IContentProvider` 接缝供 Phase 2 接管 WebGL/移动（绕过 BC7 与 13,440 个 `.ab` 全量预加载）。 |
| 23 | `MAI2System/Path.cs:36-130` | `BinPath`/`FirmPath`/`ErrorLogPath`/`PhotoPath`/`UploadPath` 硬编码 `Y:/SDEZ/...` 或 `Application.dataPath + "/../..."`；且 `CreateFolder()` 直接 `Directory.CreateDirectory` | 统一改为 `CrossPlatformPaths.WritableRoot + "/{sub}/"`；同时顺手修复 L54 原版笔误（`FirmPath` 原版误判 `_binPath` 应为 `_firmPath`）；WebGL 下 `CreateFolder()` 与删旧日志安全跳过。 |
| 24 | 散落日志路径 (`MAI2/Log.cs:67`, `Net/NetLog.cs:39`, `OutputProfiler.cs:27`, `Main/GameMainObject.cs:210,226`) | `Application.dataPath + "/../..."` | 非编辑器桌面或 WebGL 下重定向到 `CrossPlatformPaths.WritableRoot` 或安全跳过写盘。 |

> **反斜杠路径审计结论**：全 2,502 个反编译文件中，除 `Net/NetHttpClient.cs:143`（`Application.dataPath + "\\Plugins\\Cake.dll"`，随接缝 6 移除）外，**无其他硬编码 Windows 反斜杠路径**；`DataManager` 与 `OptionDataManager` 内部均已做 `.Replace("\\", "/")`。但需特别注意：**macOS / Linux / Web 文件系统大小写敏感**，而 `OptionDataManager` 扫描磁盘真实文件名后按目录键索引，`AssetBundleManager` 全部转小写，Phase 1 在 macOS 实跑时需验证 `A000/AssetBundleImages`、`RomConfig.xml`、`DataConfig.xml`、`Table/slide/*.svg` 大小写是否 100% 匹配（已核实 SDEZ 1.70 原包中 `RomConfig.xml`、`DataConfig.xml`、`Table/slide/*.svg` 与代码拼写一致）。

---

## 4. 线程、串口、HTTP 与 Socket 接缝（WebGL 单线程与零原生网络合规）

### 4.1 全部 `Thread` / `ThreadPool` / `Mutex` 调用点（精确 5 个类、21 处）

全程序集**没有任何** `Task.Run` / `BackgroundWorker` / `System.Timers.Timer`，全部后台线程仅存在于以下 5 个文件：

| # | 文件与行号 | 原版机制 | WebGL / 跨平台接缝改法 |
| --- | --- | --- | --- |
| 25 | `Manager/DataManager.cs:32,222-266,513-566` | `Load()` 创建 **16 个 `new Thread(...)`**（含 1.70 新增的 `LoadCircle`、`LoadFesta`），`Interlocked.Increment(ref _threaEndCount)`，`Terminate()` 调 `thread.Abort()`（.NET Core/Unity 6 已废弃！） | 改为 **分帧协程调度器**（`Assets/CrossPlatform/Threading/FrameBudgetRunner.cs`）：将 16 个无参数 `Action` 任务（`LoadMusic`, `LoadMusicBase`, ..., `LoadCircle`, `LoadFesta`）依次在协程中按帧预算执行（或桌面端可选保持后台任务、WebGL 强制协程分帧），每完成一个子任务递增 `_threaEndCount`；`IsLoaded()` 与 `GetLoadedTaskPer()` 契约完全不变；移除 `thread.Abort()` 改为协作取消标志 `_cancelRequested`。注意 `StartupProcess.cs:96` 调用 `DataManager.Instance.Load()` 时可借 `GameMainObject`（或 `CoroutineRunner` 单例）启动协程。 |
| 26 | `Manager/SlideManager.cs:2202-2275` | `Initialize(string dir)` 启动 1 个 `new Thread(ThreadRun)` 解析 `Table/slide/` 下 42 个 `.svg` 并按 `segments=32768` 采样生成贝塞尔滑条路径；`PowerOnProcess.cs:192` 轮询 `IsActiveThread()` | 将 `ThreadRun` 拆分为 `IEnumerator LoadSlidesCoroutine(string dir)`，每处理完 1~2 条 `DataParam`（或超过每帧 8ms 预算）`yield return null`，维护 `private bool _isLoading;` 使 `IsActiveThread()` 返回 `_isLoading`（彻底消除 `_thread.IsAlive` 空引用与跨线程风险）。 |
| 27 | `IO/NewTouchPanel.cs:143,321-389,509` | `Initialize(uint)` -> `Start()` 调 `SerialPort.GetPortNames()` + `new Thread(UpdateThread)` + `new Mutex()` + `Thread.Sleep(1000)` | **⚠️ 注意**：原版 `NewTouchPanel.Initialize()` **未检查 `IsDummyTouchPanel`** 就会直接调 `SerialPort` 与 `Thread`！接缝：在 `Start()` 入口先判断 `if (Singleton<SystemConfig>.Instance.config.IsDummyTouchPanel)` 直接置 `Status = StatusEnum.Drive; return;`；并用 `#if MAIMAI_ENABLE_SERIAL` 隔离全部 `SerialPort`/`Thread`/`Mutex` 代码（见 4.2 节）。 |
| 28 | `Comio/Host.cs:64,157,237` | `new SerialPort(...)` + `new Thread(_execSync)` | 当 `IsDummyLed == true` 时 `Bd15070_4IF` 原版已跳过创建 `Bd15070_4Control`；但在无 `System.IO.Ports` 目标（WebGL/移动/Unity 6 默认 profile）仍会导致**编译失败**，必须用 `#if MAIMAI_ENABLE_SERIAL` 隔离（见 4.2 节）。 |
| 29 | `Net/NetHttpClient.cs:222` | `ThreadPool.RegisterWaitForSingleObject(_waitHandle, TimeoutCallback, ...)` | 随 4.3 节整体切换至 `UnityWebRequest` 后自动消除。 |

### 4.2 全部 `System.IO.Ports` / `Comio` 调用点（精确 5 个文件）

Unity 6 的 WebGL / iOS / Android 以及默认 `.NET Standard 2.1` Profile 不包含 `System.IO.Ports.dll`。以下 5 个文件为全工程全部引用点：

| # | 文件与行号 | 引用符号 | 最小接缝改法 |
| --- | --- | --- | --- |
| 30 | `Process/PowerOnProcess.cs:3,141` | `using System.IO.Ports;`、`SerialPort.GetPortNames()` | 当 `Config.IsDummyLed == true` 或 `#if !MAIMAI_ENABLE_SERIAL` 时跳过 `SerialPort.GetPortNames()`，直接赋空端口名数组。 |
| 31 | `IO/NewTouchPanel.cs:4,107,364,486` | `SerialPort` 字段与打开/读写逻辑 | `#if MAIMAI_ENABLE_SERIAL` 包裹串口与后台线程；否则 `Initialize()` 直接进入 `Status = StatusEnum.Drive`，触控数据由 `InputManager` 的鼠标/多点触控桥接注入。 |
| 32 | `Comio/ComParam.cs:1,19-23` | `Parity`, `StopBits`, `Handshake` | `#if !MAIMAI_ENABLE_SERIAL` 时在 `Assets/CrossPlatform/Serial/SerialPortEnumsShim.cs`（或 `Comio` 局部条件编译）提供轻量枚举占位（仅保留被引用成员：`Parity.None`, `StopBits.One`, `Handshake.None`）。 |
| 33 | `Comio/Host.cs:4,64,157` | `SerialPort _port`、读写与线程 | `#if !MAIMAI_ENABLE_SERIAL` 时 `_initialize()` 返回 `false`，`_execute()`/`_terminate()` 安全空实现。 |
| 34 | `Mecha/Bd15070_4Control.cs:2,50,74-76` | `using System.IO.Ports;`、`Parity`/`StopBits`、以及未实际启动的 `System.Diagnostics.Process _firmProsess` | 依赖接缝 32 枚举占位；`#if !MAIMAI_ENABLE_SERIAL` 下屏蔽 `_firmProsess` 固件外部进程调用。 |

### 4.3 全部 `HttpWebRequest` 调用点（唯一文件：`Net/NetHttpClient.cs`）

- **接缝 35**：`Net/NetHttpClient.cs`（全局唯一使用 `HttpWebRequest` / `HttpWebResponse` / `ServicePointManager` / `ThreadPool.RegisterWaitForSingleObject` 的文件）
  - 保留全部外部契约：`Create(string url)`、`Dispose()`、`Request(byte[] bytes, string userAgent, string bearer, string method = "POST")`、`Request()`、`State`（`0=Init, 1=Ready, 2=Request, 3=Process, 4=Done, 5=Error`）、`HttpStatus`、`WebException`、`Error`、`TimeOutInMSec`、`GetResponse()`、`GetBearer()`。
  - 改法：非原生模式将内部传输委托给 `Assets/CrossPlatform/Net/UnityNetHttpTransport.cs`（基于 `UnityWebRequest` + 主线程轮询/协程推进）：
    - 请求体复用原版 zlib 封装（`0x78 0x9C` + `DeflateStream` + `Adler32`）+ `CipherAES.Encrypt`（或私服明文开关）；
    - 响应体在 `UnityWebRequest.isDone` 后执行 `CipherAES.Decrypt` + `Decompress` 写入 `_memoryStream`，读取响应头 `Bearer`，置 `State = 4`（成功）或 `State = 5`（失败，映射 `UnityWebRequest.Result` 到对应 `WebExceptionStatus`）；
    - 通过 `UnityWebRequest.timeout` 替代 `ThreadPool.RegisterWaitForSingleObject`；
    - 完全兼容 WebGL2（底层自动走浏览器 `fetch`/`XMLHttpRequest`，零线程、零 `ServicePointManager`）。

### 4.4 全部 `PartyLink` Socket 与 `NetworkInterface` 调用点

- **接缝 36**：`Manager/Network.cs:62-97`（`getIPAddressInformtion()`）
  - **隐蔽坑**：当 `Config.IsUseNetwork == false` 时，`Manager.Network.execute()` 会调用 `NetworkInterface.GetAllNetworkInterfaces()`，在 **WebGL 上会抛 `PlatformNotSupportedException`**！
  - 改法：`#if UNITY_WEBGL && !UNITY_EDITOR`（或 `try/catch` 回退）直接赋 `_address = IPAddress.Loopback`、`255.255.255.0`、`_broadcastAdress = 127.0.0.255`，置 `_state = State.Ready`。
- **接缝 37**：`PartyLink/` Socket 层（`NFSocket.cs`、`SocketBase.cs`、`BroadcastSocket.cs`、`ConnectSocket.cs`、`ListenSocket.cs`、`UdpRecvSocket.cs`）与 4 个局域网联机管理器（`DeliveryChecker`、`Setting`、`Advertise`、`Manager.Party.Party.Party`）
  - **全量调用面核实**：
    - `GameMainObject.Awake()` 固定调用 4 个 `createManager` + `initialize()`；
    - `StartupProcess` 依次检查 `DeliveryChecker.get()` -> `Setting.get()` -> `Party.Get()` -> `Advertise.get()`；
    - `GameProcess`、`MusicSelectProcess` 等多处直接调用 `Party.Get().IsNormal()` / `IsPlay()` / `IsNews()` / `IsResult()`，因此 **不能简单让 `Party.Get()` 返回 `null`**，否则必发 `NullReferenceException`！
  - 最小接缝方案：
    1. 在 `PartyLink/NFSocket.cs`（全部 5 个 Socket 子类共享的唯一底层封装！）增加开关 `CrossPlatformConfig.EnableLanPartySockets`（WebGL 强制 `false`，桌面 Phase 1 默认 `false`）：关闭时构造不创建 `new System.Net.Sockets.Socket(...)`，所有 `Bind`/`Listen`/`Send`/`SendTo`/`Receive`/`Poll`/`ConnectAsync` 安全空实现（返回 `0`/`false`）。
    2. 在 `StartupProcess.cs:236`（`WaitLinkDelivery`）：当 `!CrossPlatformConfig.EnableLanPartySockets` 时，直接跳过 `WaitLinkDelivery` / `WaitLinkSetting` / `WaitLinkParty` / `WaitLinkAdvertise`，将 `_statusSubMsg[10..11]` 设为 `N/A` 并进入 `StartUpState.Ready`（原版 `if (manager4 == null)` 分支本来就写了完全一致的跳转逻辑！）。
    3. 保持 `BackupGameSettingRecord.machineGroupID = 0`（`MachineGroupID.OFF`），让 `Party.Get()` / `Setting.get()` / `Advertise.get()` 以离线单机态安全运行，零 NRE、零原始 Socket 调用。

---

## 5. 额外发现的 Unity 6 / 启动阻断小接缝（Phase 1 顺手排雷）

| # | 文件与行号 | 问题现象 | 最小处置 |
| --- | --- | --- | --- |
| 38 | `Main/GameMainObject.cs:62-63` & `DebugGameMainObject.cs:104-105` | `UnityEngine.Analytics.Analytics.enabled = false;`（Unity 6 中已移除旧 `Unity.Analytics` 模块，可能触发编译报错） | 若未安装对应包，条件编译包裹或移除该两行。 |
| 39 | `Manager/CameraManager.cs:166-235` | 桌面带内置摄像头（如 MacBook FaceTime 镜头）时，`StartupProcess.WaitCam` 会尝试枚举并打开物理摄像头，可能弹出 macOS 隐私权限弹窗或卡等待超时 5 秒 | 在 `CameraInitialize()` 开头检查 `if (Config.IsDummyQrCamera && Config.IsDummyPhotoCamera)` 直接置 `IsReady = true; yield break;`。 |
| 40 | `Main/GameMainObject.cs:57` | `UnityEngine.Debug.unityLogger.logEnabled = false;`（正式版主动关闭全部 Unity 日志，极大增加 Phase 1 排错成本） | `#if !UNITY_EDITOR && !DEVELOPMENT_BUILD` 下才关闭日志。 |

---

## 6. Phase 1 接缝登记与重放纪律

- 每项接缝在修改原版脚本时统一使用条件宏（建议 `#if MAIMAI_CROSS_PLATFORM` 或 `#if !MAIMAI_USE_CRIWARE` / `#if MAIMAI_ENABLE_SERIAL`），并保留原版代码块在 `#else` 分支或清晰注释边界，以便未来 SDEZ 1.75 / 1.80 升级时通过 `tools/import_sdez.py` 自动重放补丁。
- 任何新发现的必须侵入 `Assets/Scripts/Assembly-CSharp/` 的改动，**必须**同步追加到本清单并分配新编号（`#41+`）。

### Phase 1C 实装与新增接缝

- #41 `Process/GameProcess.cs` 在音乐启动时取双侧谱面的最大结束帧，按 60 fps 换算毫秒并留 2 秒尾音，登记音乐 cue `(1, 0)` 的时长。双侧演奏都结束后调用 `CompleteTrack(2)`，保留原版结算等待与联机条件。
- #42 `Manager/ProcessManager.cs` 在真正调用 `OnStart` 前记录进程类型，`Main/GameMain.cs` 将引擎捕获的业务异常同步写入 Player 日志。发布构建使用 `--smoke-seconds N` 开启日志和限时退出，可用 `--smoke-texture`、`--smoke-prefab` 指定外置数据的资源名进行类型化加载。
- #43 `Resources/cri/{CriWareLibraryInitializer,CriWareErrorHandler}.prefab` 和 `Resources/process/musicselect/MusicSelectProcess.prefab` 去掉序列化的 CRI 初始化或错误处理组件，保留对象与 Prefab GUID。`Resources/process/coderead/` 下 13 个 Prefab 的 17 个空组件已逐一按层级与组件序号回查发行包 `resources.assets`，原始 `m_Script` 均为 `(0, 0)`，对象长 32 字节。仅移除空组件及所属对象的组件表条目。
- #22 桌面通过 `OptionDataManager` 解析实际包和覆盖顺序，`DesktopAssetBundles` 根据清单先加载依赖，再按需打开并缓存目标 `.ab`。缺清单时记录根目录并允许直读独立包。Windows 先归一化目录分隔符，再提取 `AssetBundleImages/` 下的相对键。
- #25、#26 复用已有 `CoroutineHandler`。数据任务逐帧执行，`Terminate` 后下一次调度停止。滑条逐个 `DataParam` 分帧，保留原始采样精度。
- 双端 `PlayerBuild` 同时遍历工程全部 Prefab 校验组件。移除编辑器包 `com.unity.collab-proxy`，该包的 TextMate Onigwrap 插件导入设置启用了 Windows Player，会把 `libonigwrap.dll` 混入 `Plugins/x86_64`。

### Phase 1D 输入与视口接缝

- #44 `Main/GameMainObject.cs` 在主游戏每帧 `Core.Execute()` 前轮询 `CabinetInput`，原有 JVS 负责 Active-Low 解码和按键边沿。
- #45 `Manager/InputManager.cs` 的 Dummy 触控分支合并鼠标与每个活动触点命中的原版区域，再由 `TpLog` / `TpSlide` 更新。
- #46 `MeshButton.cs` 保存 `CustomGraphic` 的局部顶点，使用当前相机将屏幕坐标逆变换到同一局部空间，复用原版多边形包含测试，适配窗口缩放及扇区旋转。
- #47 `Manager/OperationManager.cs` 的营业及服务器维护倒计时只在机台或联网模式更新。离线桌面使用开放状态，保留游客、信用、确认及游玩流程。`Manager/Operation/MaintenanceTimer.cs` 用 64 位中间值做秒到分钟的向上取整，修复尚无服务端时刻时 `int.MaxValue + 59` 溢出后误判已关闭。
- #48 `Process/MusicSelectProcess.cs` 对选项、排序 Sprite 名称使用 `TryAdd`。恢复工程的两个资源目录分别有 180、21 组同名 YAML Sprite 和 PNG 导入器 Sprite，逐组核实纹理 GUID 相同；原版 `Add` 在选曲 `OnStart` 抛重复键异常。
- #41 验收日志增加游戏准备门通过与 `FinalWait` 退出原因（音乐结束、双侧结束、跳曲、重试及等待毫秒）。`ProjectSettings/AudioManager.asset` 开启原工程因 CRI 而禁用的 Unity Audio，使 `AudioSettings.dspTime` 实际推进；`tools/import_sdez.py` 重放该设置和可调整窗口设置。
- #49 `tools/import_sdez.py` 将恢复的 `PlayableDirector.m_ExposedReferences.m_References` 按 Unity 6 编辑器写出的键值对列表格式重建，并按数字名称字符串的有符号 CRC32（PropertyName 哈希）排序。保留 212 对原始键和对象引用。原来的 YAML 映射在 Unity 6 中读成多项 `fileID → null`，导致结算主达成率停在零。涉及 Continue、GameOver、GhostResult、PlInformation、Result、TrackStart、Tutorial 与 TutorialSelect 八个 Prefab。双端构建额外解析两侧 Result Timeline 的 `TimeControlAsset` 实际目标，以覆盖只数 clip 不能发现的引用丢失。

### Phase 2C 媒体接缝

| 原版入口 | 重放的改动 |
| --- | --- |
| `Main/GameMainObject.Update`、`DebugGameMainObject.Update` | `Core.IsReady` 与 `ContentBootstrap.Ready` 同时满足后才调用 `LateInitialize`。Overlay 在 `BeforeSceneLoad` 安装内容、音频和视频 Registry，初始化有 30 秒上限，桌面媒体服务不可用时继续启动原静音和黑屏后端。 |
| `Manager/OptionDataManager.GetSoundDataPath`、`SoundManager.MusicPrepareForFileName`、`SoundManager.IsMusicPrepare` | 内容模式传原始 bank 键，跳过本地 ACB/AWB 存在性检查，并查询真实后端的限时准备状态。`SoundCtrl.LoadCueSheet` 复用 Phase 1 的转发。 |
| `Manager/MovieController.CreateMoviePath` | 内容模式传原始影片键。`GameMonitor` → `GameCtrl` 将材质交给原圆形遮罩内的 `SpriteRenderer`。Overlay 材质单独采样视频纹理，保留原版 Sprite UV 和排序。`MovieMaterialMai2` 未进入实际打歌绑定链。 |
| `Process/GameProcess` 的 `StartWait`、`UpdateNotes` | 保留开场等待，在调用 `StartMusic` 的同一帧按 DSP 排期启动谱面时钟，PV 从第 0 帧开始。桌面 E2E 模式在更新谱面后采样三方时钟。`CompleteTrack` 只提前结束占位，已播放的真曲等待 `AudioSource` 结束。 |

### Phase 3A 远程内容、虚拟卡与桌面启动

| 原版接缝 | Overlay 与保留的原版行为 |
| --- | --- |
| `Manager/DataManager.cs`、`Manager/SlideManager.cs` | `GameContent` 提供表目录枚举、存在性判断和 XML 读取。HTTP 归档按逻辑路径覆盖，原反序列化、排序和滑条采样继续使用原版实现。归档每 64 项让帧，DataManager 每个加载任务、SlideManager 每组轨迹让帧。 |
| `AssetManager.cs`、`AssetBundleManager.cs`、`Manager/OptionDataManager.cs` | HTTP 模式跳过数据包扫描与桌面 AB 实例化，图片请求由 `IContentProvider.RequestTexture` 返回稳定引用。服务端从包元数据索引原图尺寸，占位贴图从首次返回起即保留 Sprite 的完整像素矩形。PNG 加载后就地更新，最多四个图片传输并发。已有 `Resources` 资源仍由 Unity 加载。 |
| `Process/MusicSelectProcess.cs`、`Process/GameProcess.cs`、`Process/ResultProcess.cs` | 在进场时按选曲与玩家装扮预热图片。 |
| `NavigationCharacter.cs`、`BlackoutFadeProcess.cs` | 远程导航角色使用内置 Derakkuma 及原版动画绑定。岛屿和特殊效果使用空节点，黑场过渡直接推进原流程。 |
| `Manager/NotesRecord.cs`、`Manager/DLMusicScoreManager.cs`、`Process/GameProcess.cs`、`Process/TutorialProcess.cs`、`Process/AdvDemoProcess.cs` | `ChartPreparation` 等待所选难度和侧别的 HTTP 请求，再执行原同步初始化。选曲可用性读取 manifest，原版谱面解析器消费缓存的文本。 |
| `Manager/UserData.cs`、`Process/Entry/State/ConfirmEntry.cs`、`Process/PlInformationProcess.cs` | 离线进场时 F4 把虚拟卡绑定到 1P 的 `Local` 用户类型，初始化沿用原版默认角色与地图。`Profiles/LocalAime.cs` 负责读写玩家设置、成绩和 Rating。 |
| `Process/UserDataDLProcess.cs`、`UserDataULProcess.cs`、`UserNewItemDLProcess.cs`、`UserNewItemListDLProcess.cs` | 本地账号跳过联网拉取和上传。 |
| `Process/ResultProcess.cs`、`Process/DataSaveProcess.cs` | 在原版完成个人最佳与 Rating 更新后保存，最终 DataSave 再保存一次。游客继续使用原进场和结算路径。 |

### Phase 3B 显示、输入与恢复资产（SDEZ 1.70.0）

| 对象 | 原因与处理 | 验证证据 |
| --- | --- | --- |
| `CabinetViewport`、`BGSky`、`TilingIsland`、`FiveLines` | `BGController` 和 `SubBGController` 给左右台分配投影 X 的 `[0,.5]` 与 `[.5,1]`。单屏相机却将整块 1P 投影到 `[0,1]`。三个 Shader 的七处裁剪比较现在将单屏投影 X 换算到机台坐标。完整单屏用两部正交相机分别显示上屏和下屏，主相机继续负责圆盘渲染与点击投影。 | `phase3b_music_select_1p_full.png`、`phase3b_music_select_circle.png`、`phase3b_music_select_dual.png`；Player 日志中的 `region centers` |
| `LakeSurface` | 原包 VS 传入 UV，PS 的两组 3×3 Voronoi 均使用有符号 `-1` 起始、最近与次近距离的半平方和。按原立即数恢复哈希乘数 `43758.546875`。`r1.w` 保存受扰动 UV.y 在 `.81` 至 `1.0` 之间的平滑过渡；末条 `mad` 按该值混向白色。通道取值与颜色公式无额外视角 Fresnel 或透明混合；原 Pass 为 One/Zero、ZWrite On、Cull Back。 | 原 `resources.assets` 中取出的 VS/PS 分别为 704/5184 字节。`Logs/phase3b-lake-{vs,ps}.asm` 为 D3DDisassemble 输出，哈希见 `Logs/phase3b-pixel-audit.log`。 |
| 选曲绿框与结算黄线 | 原 `UI_CMN_BG` 放置八组 `UI_CMN_BG_MoveHoldv170`。`StickAnimator` 随机升降和收缩，`HoldSprite/Top`、`MKiddle`、`Bottom` 使用同一张 `T_v170BG_Hold` 的三个 Sprite。原纹理是两端带点的金色空心条。在蓝色远景及半透明前景的不同位置会呈现淡绿轮廓或两条黄线。 | 纯圆屏原帧能看到完整顶部和两条边；`phase3b_music_select_dual.png` 的两台均有此效果。 |
| 导航角色 | `RemoteAssets` 使用工程已有 `UI_CMN_Derakkuma` 骨架、贴图与 Animator。原 `UI_Navichara_00.ab` 还有 `Null_UI_CMN_Derakkuma` 居中挂点，位置 `(-8,238)`、比例 `(.6,.6,1)`。表情挂点为 `(0,315)`、比例 `(1.1,1.1,1)`。两者尺寸为 `100×100`，Pivot 与锚点均为中心。恢复第 4 动画层和全部五个原片段（含 `Navi_Fun_End`）。原 `NavigationCharacter.cs` 只增加 `partial`，字段赋值在 `Assets/CrossPlatform/Content/NavigationCharacter.Remote.cs`，导入器重放声明。 | `phase3b_result_local.png` 与 `phase3b_result_remote.png`。通用岛屿和特殊效果在远程同步加载路径仍返回空模板，本次普通结算仅验证默认角色。 |
| 封面与默认名牌 | 原 `UI_Jacket_000125` 是 `400×400`，《千本桜》DX 谱面的图片映射到该包。左边中点 RGBA `(87,61,60,255)`，底边中点 `(82,86,94,255)`。选曲卡框 `UI_MSS_MBase_BSC` 的 `m_Rect` 从原 `284×464` 被缩成 `273.84778×413.84778`，并丢失 `textureRectOffset (5.07612,8.07612)`。恢复源 Sprite 的逻辑坐标后，卡框黑底与完整 UV 的 RawImage 对齐。原选曲 Prefab 仍含 `(1,-1)` 黑色 Outline。默认 `UI_Plate_000001` 是 `720×116` 浅蓝点纹。 | `phase3b_music_select_1p_full.png` 和 `phase3b_result_local.png`。名牌在未覆盖区域对齐源纹理后的 RGB 平均绝对误差见像素日志。 |
| 双屏等待提示 | 原 `PleaseWaitProcess` 把两行贴图中心放在 `y=±410`，逻辑尺寸 `832×60` 和 `832×56`。旧导出把含透明留白的 Sprite 拉满整个逻辑矩形。恢复原 `m_Rect`、Pivot 与留白后，验收帧中的日文和英文均可完整阅读。原机台圆形遮罩及 `pleasewait/loop.anim` 的缩放动画保留。 | `phase3b_music_select_dual.png` |
| 通用 Shader | 用原序列化 Pass 的 Shader 名与 `gpuProgramID` 匹配。18 个文件恢复绑定的 Blend、BlendOp、ZTest、ColorMask 和 Stencil 等状态。例：`MAI2/UI/MultiImage` 原先被写成 `Blend Zero Zero`、`ColorMask 0`、`ReadMask 0`，恢复 `_SrcBlend/_DstBlend`、`_ColorMask` 与模板属性。原 DXBC 的 `exp` 与 `log` 是以二为底，在生成 HLSL 的 66 处指令使用 `exp2`、`log2`。 | `tools/import_sdez.py`、`Logs/phase3b-import-replay.log`、`Logs/phase3b-gles3.log` |
| 打歌 Shader、材质与 PV | 按 Shader 名复用 `maimai-unity-player/unity/Assets/Recovery/Shaders` 的 AroundFill、UVShift、Screen、Add 1Tex、Rate 1Tex、Add 2Tex 和 Center Rainbow。UVShift 旧 Pass 恒输出零 Alpha，缺少材质启用的颜色变体。中心彩虹使用 SDEZ 原 `_Time.y`。相同 `GameMovie → Default → SlideNote → Note → TouchNote → TouchHold → NoteEffect → NoteJudge` 顺序及 ID 保留。`GameCtrl.SetMovieSize` 使用解码的宽高；`UpdateMovie` 使用玩家亮度选项。参考播放器默认 `game` 模式单独缩放 X/Y，等比对照应选 `contain`。 | `phase3b_gameplay_1p_full.png`、`phase3b_gameplay_slide.png` 与连续 `phase3b_gameplay_effects*.png`。参考为 WebGL 自动演奏，实机为输入驱动，两者的判定结果与输入反馈依各自演奏产生。 |

`tools/import_sdez.py` 使用源 Sprite 的 `m_RenderDataKey`（GUID 和 local ID）定位恢复对象，独立保留纹理采样矩形。1.70 的本轮修正涉及 4,318 个 Sprite。全量重新导入前可在 `/tmp` 的导出副本重放验收；`Logs/phase3b-import-replay.log` 记录从原 AssetRipper 输入恢复当前资源和导航接缝的比对。GLES3 记录覆盖 98 个 Shader、257 个默认 Pass 和 17 个材质变体，均有编译产物。Metal 记录覆盖实际游玩的场景。移动设备的多指与实际 GLES 驱动仍需真机覆盖。

本轮从原导出副本重放后比对了 6,084 个文件，逐字节差异为 0。参考播放器的 62 个 Prefab（含从 `GameGtrl` 与 Startup 场景拆出的子树）共有 249 个 Renderer，其排序 ID、Order、Mask Interaction 与遮罩范围匹配。225 个项目 Sprite 的逻辑矩形、Pivot、PPU 匹配；另一个 `Knob` 在工程中使用 Unity 内建资源。27 个按源材料 ID 对齐的磁盘材质，其参考使用的 Shader、关键字、纹理、UV 与保存参数匹配；两项为内建材质，影片使用独立视频后端。证据见 `Logs/phase3b-reference-audit.log`。

`Logs/screenshots/phase3b_reference_comparison.png` 上排为同一谱面与 PV 的参考 WebGL 原帧（等比 `contain`），下排为 Metal 完整单屏原帧裁出的圆盘。取样时刻为 12.000、35.051、72.150、72.171、72.193 秒，最后三个对应连续的 Unity 帧。封面框、结算角色、触控区和 PV 的验证均使用实际游戏素材与运行结果。实机采集期间未启用自动演奏。

### Phase 3C · Web 数据表与 iOS Metal

- `Process/GameProcess.cs` 在 Web Player 跳过机台在进出打歌和 `ForceGC` 时切换 `GarbageCollector.GCMode` 的代码。Chrome 实测显式切换会在释放 GameProcess 时抛异常。`Main/GameMain.cs` 的 Web 异常分支保留原始浏览器错误和停机标志，避免尝试写未建立的机台 `Errorlog` 目录造成第二个异常。

- `Manager/DataManager.cs` 的 `Deserialize<T>` 转发到 `GameContent.ReadTable<T>`。在 Web Player 的 `RunLoadTasks` 中，先等待 `GameContent.PrepareWebTables()` 跨帧读取 HTTP 归档内的业务 XML。按 XML 根元素查找 `Manager.MaiStudio.Serialize` 类型，复用 `XmlSerializer`，原加载流程按相同逻辑路径取出对象后继续执行 `AddPath`、禁用过滤、排序、类型转换。该接缝来自真实 Chrome 在 Startup 同帧反序列化期间的 `abort("OOM")`。重放时保留原有表任务次序与统计。`Assets/CrossPlatform/Content/link.xml` 保留反射读写的表 DTO 和标签索引。
- `tools/import_sdez.py` 的 `guard_probe_volume` 在恢复的 Shader 访问 `unity_ProbeVolume*` 的分支外加 Unity 自身的 `UNITY_LIGHT_PROBE_PROXY_VOLUME` 条件。iOS Metal 未启用代理体积的变体使用原 shader 已有的无遮挡分支。1.70 涉及 `GlitterShader3D` 与四个 `ToonShader_*` 的 10 处。重复重放不会叠加条件。

## Phase 4 实装接缝索引（SDEZ 1.70）

下表以当前恢复基线 `git diff --name-only -- Assets/Scripts/` 为准。路径相对于 `Assets/Scripts/Assembly-CSharp/`。前文保留各阶段设计、原始符号和取证记录。`tools/sdez-cross-platform.patch` 在导入器的 Unity 6 基础修正后应用，覆盖以下 54 个脚本和第 43 项的 16 个 Prefab。`git apply` 遇到新版不匹配的上下文会终止导入。firstpass 整包移除、Prefab、Shader 和构建设置单独计数。

| 原版脚本 | 当前接缝 |
| --- | --- |
| `AssetBundleManager.cs` | 按模式将资源名查询和实际加载转发到桌面 Bundle 或远程资源层。 |
| `AssetManager.cs` | 构造时跳过本机 A000 目录拼接，修正 Festa 权利图回退目录。 |
| `BlackoutFadeProcess.cs` | 远程模式缺少桌面转场 Prefab 时仍执行进程切换及释放。 |
| `Comio/ComParam.cs` | 跨端构建使用串口配置枚举。 |
| `Comio/Host.cs` | 条件编译隔离真实串口，禁用时保留机台调用入口。 |
| `DebugGameMainObject.cs` | 限定 PreLoad、CRI、Analytics 初始化，等待内容就绪。 |
| `IO/NewTouchPanel.cs` | 隔离串口实现，Dummy 面板直接进入 Drive 状态。 |
| `IO/QRImage.cs` | 三个 QR 入口和编码缓冲区转发给 ZXing。 |
| `MAI2System/Config.cs` | 从外置路径读取 INI，使用运行配置的外设和联网默认值。 |
| `MAI2System/Path.cs` | 机台工作目录、日志、照片等路径映射到可写目录。 |
| `Mai2/Log.cs` | 日志输出使用平台可写目录。 |
| `Main/GameMain.cs` | WebGL 捕获业务异常时保留原异常并设置停机标志。 |
| `Main/GameMainObject.cs` | PreLoad、CRI、Analytics 门控，内容启动门、按帧输入、验收日志开关和截图目录。 |
| `Manager/CameraManager.cs` | 两类摄像头均为 Dummy 时直接就绪。 |
| `Manager/CriAtomUserExtension.cs` | 真实 WASAPI 原生入口条件编译。 |
| `Manager/DLMusicScoreManager.cs` | 从内容层查找并读取外置或预取的谱面。 |
| `Manager/DataManager.cs` | 配置数据根目录，以协程调度原有加载任务；XML 枚举、解析和存在性检查走 GameContent。 |
| `Manager/InputManager.cs` | 在 Dummy 分支中合并触点和鼠标区域位。 |
| `Manager/MovieController.cs` | 影片槽位和传输控制转发给 IMovieBackend。 |
| `Manager/MovieMaterialMai2.cs` | 保留可序列化 MonoBehaviour 类型，解除 CRI 继承。 |
| `Manager/Network.cs` | LAN 关闭时跳过接口探测并完成网络状态初始化。 |
| `Manager/NotesManager.cs` | 打歌期间直接锁相至 `UnityAudioSoundBackend.TryGetMusicClockMs` 并叠加 `AudioOffsetMs`，音乐结束后无缝回退到 `Stopwatch`。 |
| `Manager/NotesRecord.cs` | 远程 `.ma2` 使用内存谱面解析。 |
| `Manager/Operation/MaintenanceTimer.cs` | 用 64 位中间量避免维护时间倒计时换算溢出。 |
| `Manager/OperationManager.cs` | 保留 `Auth.GameServerUri` 已有 `http://`/`https://` 协议头（避免联调本地/自定义私服时强拼 `https://`），离线态维持营业开放。 |
| `Monitor/Game/GameCtrl.cs` | 非 CRI 音频路径下以 `UnityAudioSoundBackend.OutputLatencyMs` 提前送入 `SE_GAME_ANSWER`，使其与扬声器出声节拍和画面判定中心对齐。 |
| `Manager/OperationManager.cs` | 营业及维护倒计时受机台运行配置控制。 |
| `Manager/OptionDataManager.cs` | 外置或远程数据根、Cue ID 转发及 Bundle 路径分隔符。 |
| `Manager/ProcessManager.cs` | 显式验收时记录即将启动的真实 Process 类型。 |
| `Manager/SlideManager.cs` | 从内容层读取 XML，以协程分帧生成并复用滑条采样。 |
| `Manager/SoundCtrl.cs` | 保留游戏声音控制入口并转发给 ISoundBackend。 |
| `Manager/SoundManager.cs` | 使用 Provider 的音库与 Unity 音轨准备状态。 |
| `Manager/UserData.cs` | 为本地持久化用户增加独立类型。 |
| `Manager/WasapiExclusive.cs` | 条件编译排他音频设备初始化。 |
| `Mecha/Bd15070_4Control.cs` | Dummy 和非串口构建隔离 LED 板串口。 |
| `MeshButton.cs` | 将屏幕坐标还原到原版多边形局部空间。 |
| `NavigationCharacter.cs` | partial 声明连接远程角色回退实现。 |
| `Net/CipherAES.cs` | 调用托管加解密实现。 |
| `Net/NetHttpClient.cs` | 原版创建入口连接 GameHttpClient 与 UnityWebRequest 传输。 |
| `Net/NetLog.cs` | 网络日志目录改到平台可写目录。 |
| `Net/Packet/Packet.cs` | API 路由处理调用 ManagedApiObfuscator。 |
| `OutputProfiler.cs` | 采样输出和归档使用可写目录。 |
| `PartyLink/NFSocket.cs` | 禁用 LAN 时不创建原始 Socket，轮询接受空句柄。 |
| `Process/AdvDemoProcess.cs` | 演示流程等待谱面预取后开始播放。 |
| `Process/DataSaveProcess.cs` | 保存本地成绩并跳过对应在线提交。 |
| `Process/Entry/State/ConfirmEntry.cs` | 本地卡进入和原状态机确认。 |
| `Process/GameProcess.cs` | 谱面预取、媒体就绪与同步起算、曲终处理、显式验收采样及 Web GC 限制。 |
| `Process/MusicSelectProcess.cs` | 预取当前选曲资源，合并同名选项 Sprite。 |
| `Process/PlInformationProcess.cs` | 本地用户的玩家信息初始化与展示。 |
| `Process/PowerOnProcess.cs` | 使用外部滑条表目录，按平台及 Dummy 设置枚举串口。 |
| `Process/ResultProcess.cs` | 预取结算资源，显示旧最佳成绩后保存本地分数。 |
| `Process/StartupProcess.cs` | 使用外置根目录，LAN 禁用时跳过网络等待。 |
| `Process/TutorialProcess.cs` | 教程等待谱面就绪，退出时释放影片对象。 |
| `Process/UserDataDLProcess.cs` | 本地用户跳过服务器数据下载。 |
| `Process/UserDataULProcess.cs` | 本地用户跳过服务器数据上传。 |
| `Process/UserNewItemDLProcess.cs` | 本地用户走离线新道具分支。 |
| `Process/UserNewItemListDLProcess.cs` | 本地用户走离线新道具列表分支。 |

### 屏幕抓取与选曲底板

`blurshader.shader` 和 `fx_pfc.shader` 是工程内两个读取 `_GrabTexture` 的 Shader。后者的旧顶点运算乘 `_ProjectionParams.x`，片元又乘其负值，两次相乘最终固定翻转 Y。两者现在从同一裁剪坐标调用 `ComputeGrabScreenPos`；FX_PFC 的色散偏移也随纹理 Y 轴方向调整。Unity 6000.6.0f1 的 `HLSLSupport.cginc` 对 D3D11 和 Metal 定义 `UNITY_UV_STARTS_AT_TOP`，GLES3/WebGL2 走另一个分支。其余命中屏幕坐标的效果使用投影、遮罩或像素尺寸，无其他抓屏纹理采样。导入器识别原指令并在未知指令布局时报错；两次导入及发行包材质状态恢复的比对见 `Logs/phase4-shader-replay.log`。

选曲的 `MusicSelectProcess.prefab` → `_originalSelectorBackgroundObject` → `UI_CMN_SelectorBG.prefab` → `Null_Selector_Base/Rectangle_01` 绑定 `UI_CMN_Selector_Base_05`，尺寸 1080×318，默认 UI 材质。BASIC 底板序列化 RGBA 为 `(0.99783534, 1, 0.9607843, 1)`。Phase 3C WebGL 原帧左侧底板区域的主色实际为 `(254, 255, 245)`。`MusicSelectMonitor` 根据列表动画切换 Disabled、In、Loop 和 InSelect，Phase 3B 单张 Metal 帧只显示中央卡片。两个阶段的截帧时机不同。

## Phase 5B 图形启动器

新增一处原版脚本接缝。`Manager/NotesManager.cs` 的 `UpdateTimer()` 在播放时把启动器设置的毫秒偏移加到谱面时钟上，同帧的音符位置和判定共用这个时钟。正值提前谱面，零使用原排期。`tools/import_sdez.py` 通过 `tools/sdez-cross-platform.patch` 重放这一行。启动门控在 `BeforeSceneLoad` 暂停场景里的 GameMain 对象，资源就绪后激活，复用原来的 Awake / Start 顺序。

BYO 导入从用户包中读取 CRI 初始化参数，生成仅供本地编译的 `SdezPlaybackSettings.g.cs`。七个打歌 Shader 复用导出资源的名称和属性，由 `tools/gameplay_passes/` 提供跨平台渲染 Pass。

Prefab 接缝由导入器按本次导出的 CRI 脚本 GUID、空脚本和组件 fileID 重放。`EditorBuildSettings.asset` 和 `GraphicsSettings.asset` 同样随本次导出还原，以保留启动场景和渲染资源绑定。C# 接缝由 `tools/sdez-cross-platform.patch` 重放。
