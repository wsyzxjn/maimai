# maimai 跨平台 Unity 工程架构设计

## 目标与定位

- **引擎基线**：Unity `6000.6.0f1`
- **源版本基线**：SDEZ `1.70.0`（本机源包路径：`/path/to/Sinmai_Data`）
- **目标平台**：桌面（macOS ARM64 / Windows x64 / Linux）、移动（iOS / Android）、Web（WebGL2）
- **升级模式**：
  - **数据热更新（真启动器）**：新曲包/谱面/活动数据（`A000`/`A100`/`opt`）外置加载，更换数据目录或更新资源服务即可直接生效，无需重编客户端。
  - **引擎大版本升级（Overlay + 自动化管线）**：通过 `tools/import_sdez.py` 从任意新版 `Sinmai_Data` 自动恢复 Unity 6 工程并重放薄接缝补丁，跨平台底座（`Assets/CrossPlatform/`）保持独立复用。

## 分层架构

1. **原版恢复层（可由 `tools/import_sdez.py` 重建）**
   - `Assets/Scripts/Assembly-CSharp/`、`Assets/Resources/`、`Assets/Scenes/Startup.unity`、`Assets/MonoBehaviour/`、`Assets/Material/`、`Assets/Shader/`、`Assets/Sprite/`、`Assets/Texture2D/`、`Assets/AnimationClip/`、`Assets/AnimatorController/`、`Assets/Font/`
   - 仅保留登记在案的最小接缝改动。

2. **跨平台底座层（独立维护：`Assets/CrossPlatform/`）**
   - **轻量平台替换**：`PreLoad` / `Win32` 条件编译空实现；`QR_Image` 复用 `zxing.unity.dll`；`Cake` 改用 `.NET Aes`；`HttpWebRequest` 统一换 `UnityWebRequest`；串口外设复用原版 `mai2.ini` Dummy 开关并隔离 `System.IO.Ports`。
   - **纯 C# `AMDaemon` 兼容层**：提供与 `AMDaemon.NET.dll` 相同的 `AMDaemon` 命名空间及公开签名，底层抽象 `IStorage`（桌面/移动写 `persistentDataPath`，WebGL 写 IndexedDB/远端），支持离线放行与可配置私服。
   - **单线程与网络兼容**：`DataManager` / `SlideManager` 后台线程改为协程/分帧初始化，满足 WebGL 单线程约束；`PartyLink` 局域网 Socket 默认可关闭。
   - **统一音视频层**：在 `SoundCtrl` / `MovieController` 接缝下对接 Unity `AudioSource`（`AudioSettings.dspTime` 高精度音频时钟）与 `VideoPlayer`，逐步剥离闭源 `cri_ware_unity` / `cri_mana_vpx`。
   - **统一按需资源层（`IContentProvider`）**：收口于 `AssetBundleManager` / `OptionDataManager`。桌面支持直读外置 SDEZ 数据目录；Web/移动对接复用 `tools/asset_pipeline/`，按需提供通用格式图片（PNG/WebP/KTX2，绕过移动端/WebGL 不支持 BC7 的问题）、音频（OGG/M4A）、视频（MP4/WebM）、`.ma2` 谱面与元数据。
   - **跨端输入与视口**：在 `InputManager` 接入键盘/鼠标/多点触控统一映射（34 触控区 + 8 外环键），支持单屏/双屏自适应布局。

## 分阶段路线图

- **Phase 0（当前）**：建立 `tools/import_sdez.py` 自动化导入管线，将工程干净切换至 SDEZ 1.70，去掉 68GB 冗余拷贝，初始化本地 Git 基线；并行完成 1.70 跨平台接口审计与契约文档。
- **Phase 1**：落地纯 C# `AMDaemon`、去原生插件接缝、外置数据路径、协程化初始化与静音高精度时钟版 `SoundCtrl`，在 macOS 实跑打通 **启动 → 标题 → 选曲 → 打歌 → 结算**，并保持 Windows x64 构建通过。
- **Phase 2**：落地 `IContentProvider`（对接复用 `maimai-web` 资源管线）与 Unity 原生音视频真播放。
- **Phase 3**：验证 WebGL2 与 iOS/Android 构建、Shader 兼容、单屏布局与多点触控延迟调优。
