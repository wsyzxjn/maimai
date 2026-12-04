# maimai Unity 工程协作规范

本仓库是基于 SDEZ 发行包恢复并持续演进的跨平台 Unity 工程，当前目标基线为 **SDEZ 1.70.0** + **Unity 6000.6.0f1**，目标平台覆盖 **桌面（macOS ARM64 / Windows x64 / Linux）**、**移动端（iOS / Android）** 与 **Web（WebGL2）**。

## 架构铁律（为大版本升级保留可复现路径）

1. **Overlay 分层隔离**：所有新增的跨平台实现（纯 C# `AMDaemon` 兼容层、`IContentProvider`、Unity 音视频后端、跨端输入/布局、构建与测试代码）必须放入独立目录（如 `Assets/CrossPlatform/`、`tools/`、`docs/`），禁止混写进 `Assets/Scripts/Assembly-CSharp/`。
2. **原版代码最小侵入**：`Assets/Scripts/Assembly-CSharp/` 与 `Assets/Plugins/Assembly-CSharp-firstpass/` 中仅允许极少数薄接缝改动（条件编译、接口转发、外置路径读取、WebGL 协程化），所有改动必须登记在 `docs/specs/phase1-seams.md` 或后续接缝清单中，确保未来 SDEZ 1.75/1.80 升级时可通过 `tools/import_sdez.py` 重建并重放补丁。
3. **严禁复制 68GB 运行数据进工程或构建产物**：不要把 `A000`/`A100` 等数十 GB 数据拷贝进 `Assets/StreamingAssets/` 或 `Builds/`。桌面开发直接外置读取本机数据目录（通过 `MAIMAI_DATA_ROOT` 指定），移动端与 WebGL 通过 `IContentProvider` 按需拉取。
4. **保持多端与 Windows 兼容**：默认保持 macOS ARM64 与 Windows x64 双端可构建，新增代码必须同时兼容 WebGL 单线程、无同步本地文件系统、无原生 `.dll`、无原始 Socket 的约束。
5. **克制重复造轮子**：优先复用现有成熟能力（工程自带 `zxing.unity.dll`、.NET `Aes`、Unity `AudioSource`/`VideoPlayer`/`UnityWebRequest`，以及 `tools/asset_pipeline/`）。

## 多会话并发约束

- 同一时刻只允许**一个会话**运行 Unity Editor/batchmode 或修改 `Assets/`、`Packages/`、`ProjectSettings/`。
- 运行 Unity 6 batchmode 需要访问本机登录态的 `Unity.Licensing.Client` 通道，请直接提权在沙盒外执行，避免在沙盒内拉起残缺授权进程阻塞后续构建。
- 并行分析或文档会话只允许读写各自指定的非 Unity 目录（如 `docs/specs/`），不得干扰正在运行的 Unity 导入或构建。
- 任何涉及远程 Git 仓库的操作（如 `git push`）必须先获得用户明确确认。
