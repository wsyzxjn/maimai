# Phase 5A 桌面本地媒体验收

SDEZ 1.70.0，Unity 6000.6.0f1，Apple M4 / Metal，2026-12-03。桌面默认通过 `LocalDirectoryContentProvider` 加载外置媒体。本轮新增 18 个托管程序集，平台导入范围为 Editor 和桌面。macOS VP9 注册使用操作系统自带的 VideoToolbox。

## 本地资源与启动器交接

- Phase 5B 的目录选择器应选择 **含 `A000` 的 `StreamingAssets` 目录**，把绝对路径作为单个 `--data-root` 参数交给 Player。可选的 `--option-root` 指向含 `N???` 子目录的目录。`CrossPlatformPaths` 也支持环境变量及 `mai2.ini` 的 `[CrossPlatform]` 设置。进程首次解析后会保存路径，切换数据根后需重启。
- 各 `A???` 按名称升序加载，随后加载 `N???`。ACB、AWB 和影片分别按文件名覆盖，改动其中一半的音库仍可和较低优先级包配对。以真实样本建立分包目录并执行已构建 Provider 的初始化后，ACB 选中 N001、配对 AWB 选中 A100、同名影片选中 N002，见 `Logs/phase5a/pack-order.log`。桌面加载真实 PCM 时，后台线程读取选中的波形、解密、解码及交错声道；Unity 主线程创建 `AudioClip` 并设置样本。播放器沿用既有 DSP 调度和内存缓存。
- 同一个 Cue 有多条波形时，与现有资源服务一样选一个可直接播放的子流。当前 A000 实测 1,596 个 ACB 中 6,449 个 Cue 全部能解析到音频条目。波形对照覆盖下表六项。CRI 的多轨混音、随机分支和 AISAC 合成未做逐项还原。
- 本地影片缓存位于 `ContentProviderConfig.CacheDirectory/vp09/`，默认 `Application.persistentDataPath/content-cache/vp09/`，沿用 `MAIMAI_CONTENT_CACHE`。键包含胜出的源文件绝对路径、长度和 UTC 修改时间。后台封装完成后才发布 `.mp4`。HTTP 模式沿用 `--remote-content` / `--content-server=...` 和原有服务。WebGL 与 iOS 使用 HTTP。
- 原版 Assembly-CSharp 和 `tools/content_server/` 本轮修改数均为零。对普通本地用户执行 `tools/launch_mac.sh --data-root /path/to/StreamingAssets` 就会直接运行 Player；现有 `--remote-content`、服务端口和服务缓存参数保留服务启动路径。

## 音频取证

探针和运行时共用 `CriAudioBank`。HCA 的 `ciph` 类型、ADX revision 取自音频头；SDEZ 1.70 播放键取自发行包 `globalgamemanagers` 中 `CriWareInitializer.decrypterConfig`。`music000125` 的 `Preview` 事件在 `TrackEventTable` 给出 **46,058–58,558 ms**，即每声道从样本 2,210,784 开始，取 600,000 帧。

参考端按 ACB 的 Cue 名使用 `vgmstream-cli -i` 解出无循环的完整 WAV，并独立按 @UTF 毫秒区间取样。两端采样率全部为 48,000 Hz、双声道。统计覆盖左右声道的全部样本，没有对齐平移、增益补偿或重采样。RMSE 和最大误差单位均为 16 位 PCM 整数。

| Bank / Cue | 编码 | 每声道样本数 | 秒 | Pearson r | RMSE | 最大绝对误差 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| music000125 / 0 | HCA | 5,430,734 | 113.1403 | 0.999999999226 | 0.4661 | 1 |
| music000125 / 1 | HCA | 600,000 | 12.5000 | 0.999999999208 | 0.4813 | 1 |
| Mai2Cue / 62 | ADX type 9 | 37,564 | 0.7826 | 0.999980471759 | 26.5270 | 1,832 |
| Mai2Cue / 129 | ADX type 9 | 16,810 | 0.3502 | 0.999999997168 | 0.5683 | 11 |
| Voice_000001 / 0 | HCA | 53,631 | 1.1173 | 0.999999999227 | 0.3130 | 1 |
| KALEID_MV_MAS / 0 | HCA | 2,400,998 | 50.0208 | 0.999999999042 | 0.3976 | 1 |

结果文件为 `Logs/phase5a/waveforms.jsonl` 和 `cue-coverage.log`。VGAudio 包含 ADX type 8 处理；这批实测样本验证的是 type 9。

```sh
dotnet build tools/media_probe/Probe.csproj -c Release
uv run --no-project --with-requirements tools/content_server/requirements.txt \
  python -B tools/media_probe/compare.py "$MAIMAI_DATA_ROOT/A000/SoundData" \
  tools/asset_pipeline/sdez-extractor.py Logs/phase5a/crosscheck
```

## 视频与游戏实测

`MovieData/*.dat` 中的 `CRID` / `@SFV` 通道存有 IVF/VP90。先按 USM 包还原掩码，再按 IVF 时间基、长度和时间戳复制原帧。WebM 探针只用于容器对照。运行时使用 SharpMP4 的 `VP9Track` 输出 `vp09`；当前实现接受单视频通道、profile 0 和连续的恒定帧率时间戳。

| 实际 ARM64 Player 路径 | 000125 | dummy |
| --- | --- | --- |
| VP9 WebM | `Unsupported video codec 'VP9'`，frame −1 | 相同 |
| vp09 MP4，默认 AVFoundation | `AVFoundationErrorDomain -11833`，找不到解码器 | 相同 |
| vp09 MP4，先注册系统 VP9 解码器 | 第 4 帧纹理回读成功，1080×608 | 第 4 帧纹理回读成功，1080×1080 |

独立 CLI 封装 `000125` 实测 WebM 141 ms、MP4 336 ms；小文件 dummy 两者在整毫秒计时下均为 0 ms。Unity 探针日志为 `Logs/phase5a/webm-player.log`、`mp4-batch-player.log`、`mp4-vt.log`。探针 CLI 支持 `webm <source.dat> <out.webm>` 和 `mp4 <source.dat> <out.mp4>`。原始 PV 在开场第 4 帧仍为暗场，游戏内 12 秒的截图可见圆盘内金色树景。

实机直接运行 `Builds/macOS/Sinmai.app/Contents/MacOS/Sinmai`，仅指定数据路径、窗口尺寸和现有 E2E 诊断参数。启动前检查 4178 无监听，客户端独立从外置目录读取 1,670 首曲目。冷缓存实跑《千本桜》DX BASIC，试听与完整曲从后台任务开始到 AudioClip 可用分别为 470、492 ms。试听的非零时段输出 RMS 为 0.011538–0.037840，频谱峰为 −50.82 至 −36.49 dB。实际播放了 26 个不同的 Mai2Cue 音效和 10 个 Voice_000001 语音。

第一次冷缓存实跑与其他目标构建重叠。PV 本地封装、发布及返回耗时 965 ms；从 `GameProcess` 进入到 `VideoPlayer.prepareCompleted` 为 1.444 s。重启 Player 后同一缓存命中耗时小于 1 ms，从 `GameProcess` 到影片就绪为 0.397 s。另一次在全部构建结束后，将本次生成的单个缓存移入证据目录保留，再以同一数据根和缓存路径启动。`mac-idle-cold.log` 实测曲目封装 716 ms，GameProcess 到 PV 就绪 **0.986 s**，试听和全曲 AudioClip 各为 401、409 ms。三次均自然结算并以 0 退出。影片就绪指解码器可供渲染的时刻，实际播放按原版开场排期启动。

冷缓存共同播放的 109 个约一秒间隔采样覆盖谱面 985.3–109,543.4 ms。取同帧两个时钟之差再求中位数，音频样本时间减谱面为 **+7.3 ms**，视频减音频为 **+4.0 ms**，视频减谱面为 **+13.7 ms**。无并行构建的冷启动重复取得 109 组样本，同三项中位差依次为 **−4.0、+6.3、+4.6 ms**。热缓存 109 组的结果为 **+7.4、+2.3、+11.9 ms**。曲长 113.140 s，PV 末帧时间 110.333 s。共同播放统计排除了开场预备帧和视频停留末帧的音频尾段。测量的是引擎时钟；显示扫描与声卡输出延迟需要外部仪器。

`mac-player.log` 中完整曲 `source=True`，`FinalWait` 记录 `musicEnd=True monitorEnd=True/True skip=False retry=False`，自然进入 `ResultProcess`。两张 960×768 原帧为 `Logs/screenshots/phase5a_standalone_gameplay.png` 和 `Logs/screenshots/phase5a_standalone_result.png`。结算中央与新纪录同时显示 60.2126%，评级 B。用 AVFoundation 抽取此前独立参考 H.264 影片第 12 秒，按单屏布局裁出实机圆盘内 PV 的固定环形区域对照，正向、上下翻转、左右翻转的灰度相关系数分别为 0.770、0.015、0.073，见 `orientation.log`。`mac-warm-player.log` 留存第二次缓存命中和曲终。

## 构建矩阵及设备覆盖

| 构建 | Unity 退出码 | 本次额外覆盖 |
| --- | ---: | --- |
| macOS ARM64 | 0 | Apple M4 全流程，Metal 纹理抓帧 |
| Windows x64 | 0 | PE32+ x86-64 产物，含桌面媒体库。Windows 原生 Media Foundation 的 VP9 设备播放仍待验收 |
| WebGL2 | 0 | WASM 构建，`.data` 的程序集清单中无桌面媒体依赖 |
| iOS ARM64 | 0 | 设备 SDK 无签名 `xcodebuild` Release 退出 0，主程序和 UnityFramework 均为 arm64 |

四端 Startup 与 601 个 Prefab 均为 0 Missing Script，67 个 Timeline 的 1,313 个 clip 和 12 个结算绑定通过。`Assets/CrossPlatform` 编译警告为 0，产物中六个原 SDEZ 原生库和 `A000`/`A100` 目录均为 0。逐端结果见 `Logs/phase5a/build-audit.log` 及同目录的构建日志。Windows 设备复测可直接指定该机外置目录运行 `Sinmai.exe --data-root <StreamingAssets>`，设置 `MAIMAI_E2E_SCREENSHOTS` 后核查 `Movie ready`、`Media sync` 及实际打歌原帧。

## 第三方来源

- VGAudio 2.2.1 的 `netstandard1.1/VGAudio.dll` 来自 NuGet，同目录保留上游 MIT 许可证。NuGet 包 SHA-256 为 `5ba8acb67eb546f4700fcc2e9ac205673284598c1e47e8dbeefb2a656bf9e2f0`。
- CriWareLibrary 取自 `MarshmallowAndroid/CriWareLibrary` 提交 `e6e9189fe7ce2fcf81bc562507edfe9fc9ea03d0`，通过 `csc -optimize+ -deterministic -target:library` 编译上游 `CriWareLibrary/*.cs` 和 `Common/*.cs`。复用其 UTF、ACB 引用图和 AFS2 目录；上层补充试听的轨道命令和独立流文件配对。
- SharpMP4 0.4.0 及其 15 个传递程序集来自 NuGet `netstandard2.0`，仓库为 `jimm98y/SharpMP4`，包元数据提交 `e707ce548755df86de0ecf6734763b37c156554d`。这是容器写入器，实际播放使用 Unity 和平台解码器。
- USM 掩码算法依据 WannaCRI 0.3.3 的 MIT 实现移植，保留 `WannaCRI-LICENSE.txt`。播放器只执行托管的解包和封装。
