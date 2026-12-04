# Phase 2 `IContentProvider` 抽象设计与 `maimai-web` 资源管线复用核查

> **审计基线**：
> - SDEZ 1.70 真实运行数据：`$MAIMAI_DATA_ROOT/`
> - 当时核查的外部资源管线：`maimai-web/tools/asset-pipeline/`（含 `sdez-runtime-worker.py`、`sdez-extractor.py`、`extract-static-ab.py`、`src/build-catalog.ts` 及 `apps/web/vite.config.ts` 运行时代理）
>
> **核心约束**：
> 1. 严禁把 68 GB `A000`/`A100`/`opt` 拷进 `Assets/StreamingAssets/` 或构建包体。
> 2. 桌面（macOS / Windows / Linux）支持直读外置 SDEZ 数据目录（更换目录即可热更新曲包/活动）。
> 3. WebGL2 / iOS / Android 不支持同步本地文件系统、不支持桌面 `BC7` 纹理、无法在启动时全量加载 13,440 个 `.ab` 或发 15,000 次 XML 请求，必须通过 `IContentProvider` 按需异步拉取 + 本地/IndexedDB 缓存。

---

## 1. SDEZ 1.70 运行数据实测盘点

直接探测 `$MAIMAI_DATA_ROOT/` 得到的精确数据：

| 资源类型 | 位置与体量 | 实测格式特征 | 客户端消费入口 |
| --- | --- | --- | --- |
| **核心配置 XML** | `RomConfig.xml`、`SupportConfig.xml`、`A000/DataConfig.xml`（及外置 `N???`/`A???` 增量包） | UTF-8 XML（`DataConfig.xml` 版本为 `1.70.0`） | `DataManager.SetupConfig()` |
| **业务数据表 XML** | `A000/` 下 **58 个**子目录（含 1.70 新增 `circleBonus`、`circlePointEvent`、`circlePointReward`、`festa`、`festaRankingReward`、`festaSide`、`passChara`、`passCharaGroup`、`passPack`、`passType`、`hiddenItem` 等） | 数以万计的 `*.xml`，通过 `XmlSerializer` 反序列化为 `Manager.MaiStudio.Serialize.*` | `DataManager.Load()`（16 组任务） |
| **滑条轨迹表** | `Table/slide/`（**42 个**文件：`*.svg` + `Slide.dat`） | SVG 贝塞尔路径 XML | `SlideManager.Initialize()` |
| **谱面文件** | `A000/music/musicXXXXXX/XXXXXX_YY.ma2`（含宴谱 Buddy 双边 `*_L.ma2` / `*_R.ma2`） | 纯文本 UTF-8 `.ma2` | `NotesManager`、`DLMusicScoreManager`、`DataManager` |
| **图片/UI AssetBundle** | `A000/AssetBundleImages/` 下 **23 个**子目录、**13,440 个 `.ab`** + `AssetBundleImages` Manifest | **Unity `2018.4.7f1` Win64 `UnityFS`（LZ4）**；图片类 `.ab` 内部全为 `Texture2D(..., TextureFormat = 25 = BC7)` + `Sprite`；另有 **3 类 Prefab 子目录**（`map/prefab/*`、`navichara/prefab/*`、`specialeffect/prefab/*`）含 `GameObject`/`Animator`/`Shader`/`MonoBehaviour` | `AssetBundleManager`、`AssetManager`（`LoadAsset<Texture2D/Sprite/GameObject>`） |
| **音频资源** | `A000/SoundData/`：**1 个 `.acf`**（`Mai2.acf`）+ **1,596 组 `.acb`/`.awb`**（曲目 `music*.acb/.awb` + 系统 `Mai2Cue` + 语音 `Voice_000001`、`Voice_Partner_*` + `KALEID_MV_MAS`/`KALEID_MV_REMAS`） | CRI ADX2（HCA / ADX 编码，含 Cue 表与预览循环元数据） | `OptionDataManager`、`SoundManager`、`SoundCtrl` |
| **视频资源（BGA）** | `A000/MovieData/`：**1,559 个 `.dat`**（含 `dummy.dat`、`XXXXXX.dat`、`KALEID_*.dat`） | CRI USM 容器（`CRID` 魔数 + `@SFV` **VP90** 视频流；常规曲目无 `@SFA` 音轨） | `OptionDataManager`、`MovieController` |

---

## 2. `IContentProvider` C# 抽象契约设计

代码放置于 `Assets/CrossPlatform/Content/`，作为 `AssetBundleManager`、`OptionDataManager`、`DataManager`、`SlideManager`、`NotesManager`、`SoundCtrl`、`MovieController` 的统一数据底座。

### 2.1 核心数据结构与接口

```csharp
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CrossPlatform.Content
{
    public enum ContentBackendMode
    {
        LocalSdezDirectory,   // 桌面外置直读 SDEZ StreamingAssets + opt
        HttpAssetService      // WebGL / 移动（或无本机数据包桌面）按需 HTTP 拉取
    }

    /// 统一逻辑资源键（屏蔽大小写、扩展名、A000/A100/N001 多包覆盖）
    public readonly struct ContentManifestEntry
    {
        public readonly string LogicalPath;   // 如 "jacket/ui_jacket_002041" 或 "music/music002041/002041_03.ma2"
        public readonly string PackId;        // 如 "A000", "A100", "N001"（后覆盖前）
        public readonly string ContentHash;   // 可选 ETag/SHA256 前缀，用于增量缓存失效
        public readonly long SizeBytes;
    }

    public sealed class ContentResult<T>
    {
        public bool IsDone { get; internal set; }
        public bool IsSuccess { get; internal set; }
        public string Error { get; internal set; }
        public T Value { get; internal set; }

        public static ContentResult<T> Completed(T value) =>
            new ContentResult<T> { IsDone = true, IsSuccess = true, Value = value };

        public static ContentResult<T> Failed(string error) =>
            new ContentResult<T> { IsDone = true, IsSuccess = false, Error = error };
    }

    /// 视频源描述符：兼容桌面本地路径与 WebGL/移动端 HTTP URL
    public readonly struct VideoSourceDescriptor
    {
        public readonly string UrlOrPath;     // file://... 或 https://.../movie/002041.mp4
        public readonly bool HasAudioTrack;
        public readonly bool IsFallbackDummy;
    }

    /// 音频段描述符：支持整曲 AudioClip 或 CueID 映射表
    public readonly struct AudioCueInfo
    {
        public readonly int CueId;
        public readonly string CueName;
        public readonly int PreviewStartMs;
        public readonly int PreviewEndMs;
        public readonly int DurationMs;
    }

    /// 跨平台按需内容提供者（兼容 WebGL 单线程协程，零阻塞主线程）
    public interface IContentProvider
    {
        ContentBackendMode Mode { get; }
        bool IsInitialized { get; }
        float InitProgress { get; }

        /// 1. 启动初始化：
        /// - Local 模式：扫描 DataRoot (A???) + OptionRoot (N???) 建立虚拟目录索引
        /// - HTTP 模式：拉取 manifest.json + 打包的 tables-xml.zip / slide-table.zip 到内存/缓存
        IEnumerator InitializeAsync();

        /// 2. 元数据与文本读取（供 DataManager / SlideManager / NotesManager 使用）
        /// 列出指定逻辑子目录下匹配后缀的文件（已按 A000 -> A100 -> N001 合并覆盖）
        IReadOnlyList<string> EnumerateLogicalFiles(string logicalSubDir, string fileNamePattern);
        bool TryReadTextImmediate(string logicalPath, out string text);
        ContentResult<string> LoadTextAsync(string logicalPath);
        ContentResult<byte[]> LoadBytesAsync(string logicalPath);

        /// 3. 图像/贴图与 Sprite（替代直接从 Win64 BC7 .ab 同步全量加载）
        /// logicalAssetPath 形如 "Jacket/UI_Jacket_002041.png"（与 AssetManager 原参数一致）
        bool TryGetCachedTexture(string logicalAssetPath, out Texture2D texture);
        ContentResult<Texture2D> LoadTextureAsync(string logicalAssetPath);
        ContentResult<Sprite> LoadSpriteAsync(string logicalAssetPath);

        /// 4. 预制体资源（专用于 map/prefab、navichara/prefab、specialeffect/prefab）
        /// 桌面若为兼容目标可直接加载或走 Unity 6 重建包；WebGL/移动从平台专用 AB 或回退组件提供
        ContentResult<GameObject> LoadPrefabAsync(string logicalAssetPath);

        /// 5. 音频资源（供 Phase 2 UnityAudioSoundBackend 使用）
        /// bankName 如 "music002041"、"Mai2Cue"、"Voice_000001"、"Voice_Partner_000001"
        bool TryGetAudioCueInfo(string bankName, int cueId, out AudioCueInfo info);
        ContentResult<AudioClip> LoadAudioClipAsync(string bankName, int cueId);

        /// 6. 视频资源（供 Phase 2 UnityVideoPlayerBackend 使用）
        /// movieKey 如 "002041"、"KALEID_BG_240412"、"dummy"
        ContentResult<VideoSourceDescriptor> ResolveVideoAsync(string movieKey);

        /// 7. 内存回收（切歌/切场景时按 LRU 释放非热贴图与音频，控制 WebGL WASM 内存上限）
        void ReleaseUnused(int targetTextureCacheBudgetMb = 256, int targetAudioCacheBudgetMb = 128);
        void Dispose();
    }
}
```

### 2.2 两种后端实现契约

| 维度 | `LocalDirectoryContentProvider`（桌面外置直读） | `HttpContentProvider`（WebGL2 / iOS / Android） |
| --- | --- | --- |
| **数据来源** | 直读本机 `DataRoot`（如 `.../Sinmai_Data/StreamingAssets`）+ `OptionRoot`（`A???` / `N???`） | 对接可配置 `BaseUrl`（复用扩展后的 `maimai-web` 资源服务或静态 CDN） |
| **XML & 滑条表** | `InitializeAsync()` 扫描目录建立索引；`TryReadTextImmediate` 直接 `File.ReadAllText` | **单包预取**：`InitializeAsync()` 用 1~2 个 `UnityWebRequest` 下载 `tables-xml.pack`（gzip/zip，原始 XML 原样打包，压缩后约数 MB）和 `slide-table.pack`（42 个文件）并解压到内存字典，`TryReadTextImmediate` 零网络延迟直出，**`DataManager` 零修改 XML 反序列化逻辑**！ |
| **`.ma2` 谱面** | 直接按路径读取（含 `_L.ma2`/`_R.ma2`） | 按需 GET `/v1/chart/{musicId:06d}/{diff:02d}{side}.ma2`，写入二级缓存（iOS/Android `persistentDataPath/cache`；WebGL 浏览器 Cache API / IndexedDB） |
| **贴图（`.ab` BC7）** | **两条路径**：<br>① 桌面（Win/macOS Metal，硬件支持 BC7）在 Phase 1/2 可通过 Unity `AssetBundle.LoadFromFileAsync` 按需加载兼容 `.ab`，或<br>② 若 Unity 6 与 2018.4.7f1 `.ab` 存在材质/版本不兼容，自动回退读取本机轻服务/本地缓存解码出的 PNG/WebP/KTX2 | **永不下发 Win64 `.ab`**：按需 GET `/v1/image/{category}/{stem}.{webp|png|ktx2}`（通过 `UnityWebRequestTexture` 或 `Texture2D.LoadImage` / KTX2 插件），严格按需加载 + LRU 淘汰（不再像原版 `AssetBundleManager.LoadAllAssetBundle()` 那样启动全量加载 13,440 个包！） |
| **Prefab `.ab`**（`map/prefab`, `navichara/prefab`, `specialeffect/prefab`） | 桌面加载 Unity 6 重打包的目标平台 Prefab AB，或降级为静态 Sprite 占位 | 拉取按平台构建的 Unity 6 WebGL/iOS/Android 轻量 Prefab AB（或通过 `LoadSpriteAsync` 静态降级，不阻塞流程） |
| **音频（`.acb`/`.awb`）** | 可对接本地转码缓存目录或随需调用 `vgmstream-cli` 缓存为 `.ogg`/`.wav` 再 `UnityWebRequestMultimedia.GetAudioClip` | 按需 GET `/v1/audio/{bank}/{cueId}.{ogg|m4a}`（WebGL Safari/iOS 选 M4A/AAC，其余 OGG/Opus/MP3，通过 `AudioType` 协商） |
| **视频（`.dat` USM）** | 指向本地转码缓存 `.mp4`/`.webm` 路径交 `VideoPlayer.url` | 返回流式 URL `/v1/movie/{movieKey}.{mp4|webm}`（支持 HTTP `Range: bytes=...`），直接交 `VideoPlayer.url` 边下边播，不整包读进 WASM 堆内存！ |

### 2.3 与原版同步 `AssetManager.Get*Texture2D` 的平滑桥接策略

原版 `AssetManager` 的 30+ 个 `GetJacketTexture2D` / `GetIconTexture2D` 等方法均为**同步返回 `Texture2D`**，原因是原版启动时已经把 13,440 个 `.ab` 全量塞进了 `cacheAssetBundleDic`。在 Phase 2 按需加载体系下，如何做到最小侵入？
1. **场景级预热（Prewarm）**：在进入 `MusicSelectProcess` / `GameProcess` / `ResultProcess` 的过渡帧（`OnStart`），提前向 `IContentProvider` 批量发起当前可见/选中曲目及玩家装扮（头像/名牌/边框/伙伴/搭档）的 `LoadTextureAsync` 预热。
2. **同步热回填（Placeholder-then-Patch）**：当 UI 同步调用 `AssetManager.LoadAsset<Texture2D>(path)` 时：
   - 若已在 `IContentProvider` 内存 LRU 缓存命中，立即返回真实 `Texture2D`；
   - 若未命中，返回一个预先准备好的可写占位 `Texture2D`（或 1x1 透明/dummy 贴图）**并立即触发后台 `LoadTextureAsync`**，加载完成后就地 `Reinitialize + LoadImage` 或通过 `TextureSlot` 刷新对应 `RawImage`/`Image`（对于 `Texture2D` 就地更新纹理内容，原版 UI 持有的 `Texture2D` 引用无需任何回调就能自动显示出真图！）。
3. **彻底消除启动全量加载**：`AssetBundleManager.LoadAllAssetBundle()` 在 `IContentProvider` 接管后只需等待 `IContentProvider.InitializeAsync()` 完成即置 `isDone = true`，启动时间从数十秒降至秒级，WebGL 内存占用从数 GB 降至 < 300 MB。

---

## 3. 原 `maimai-web` 资源管线复用核查报告

已逐文件核查 `maimai-web/tools/asset-pipeline/` 全部 6 个脚本及 `apps/web/vite.config.ts` 运行时代理，并在本机实测 `UnityPy` 对 SDEZ 1.70 真实 `.ab` 的解包能力。

### 3.1 可直接复用的成熟资产（严禁重复造轮子）

| 现有模块 | 已有能力 | SDEZ 1.70 实测结论 | 复用方式 |
| --- | --- | --- | --- |
| `sdez-runtime-worker.py` | 常驻 Python/UnityPy stdin/stdout JSON 管道工作器（单次解包 ~20 ms，免重复冷启动），支持 `jacket` 的 `% 10000` 宴谱/DX 复用规范化、`partner` 前缀回退、`map` 子目录递归搜索 | **已实测通过**：本机 Python + `UnityPy` 成功打开 SDEZ 1.70（Unity 2018.4.7f1）的 `BC7 (TextureFormat=25)` `.ab` 文件并读取 `Texture2D`/`Sprite` | **直接复用**常驻 worker 架构，仅扩展分类白名单与多包目录列表（见 3.2 缺口 #1、#2）。 |
| `extract-static-ab.py` | 多进程批量离线导出非曲目 `.ab` 为 `.webp`（带原子 `.tmp` 写入与跳过已存在文件） | 架构完全适用于构建 CDN 静态图片包 | 复用批处理与原子落盘逻辑，补齐 10 个缺失分类并支持 PNG/KTX2 可选输出。 |
| `sdez-extractor.py` 音频段（L1817–L1920, L2137–L2253） | 封装本机 `vgmstream-cli` + `ffmpeg` 批量/按 Cue 索引解包 `.acb`/`.awb`；并内置纯 Python CRI `@UTF` 表解析器 `_parse_cri_utf()` 与 `extract_acb_preview_ms()` | 本机 `/opt/homebrew/bin/vgmstream-cli` 与 `/opt/homebrew/bin/ffmpeg` 均已就绪；1.70 `SoundData` 仍为标准 CRI `.acb`/`.awb` | **直接复用** `parse_vgmstream_list()`、`_parse_cri_utf()`、`extract_acb_preview_ms()` 与转码封装。 |
| `apps/web/vite.config.ts` 运行时代理模式 | `SdezAbWorkerClient` + `inflightAudioTranscodes` 并发去重 + `sendFileWithRange`（HTTP Range 断点续传，支持视频/音频拖动） | 架构完全匹配 Unity `HttpContentProvider` 的按需拉取与去重需求 | 将该 HTTP 服务逻辑抽离为独立轻服务（Node/Python）供 Unity WebGL/移动连接，无需绑死 Vite。 |
| `sdez-extractor.py` 1.70 XML 解析函数 | 已含 1.70 `parse_festa()`、`parse_festa_sides()`、`parse_circle_point_events()`、`build_dx_pass_catalog()`、`build_kaleidx_scope_catalog()` | 与 SDEZ 1.70 `A000` 新目录结构一致 | 仅在构建 Web/索引 `catalog.json` 时复用；Unity 端 `DataManager` 仍需原始 XML 打包（见缺口 #5）。 |

### 3.2 最小适配缺口清单（按优先级排序）

| 缺口编号 | 类别 | 具体现状与缺口 | 最小补齐方案 | 工作量 |
| --- | --- | --- | --- | --- |
| **Gap 1** | `.ab` 分类覆盖不全（**1.70 必补**） | `sdez-runtime-worker.py` 的 `ALLOWED_CATEGORIES` 仅含 13 类，缺少 SDEZ 1.70 实际存在的 **10 个目录**：`framemask` (15)、`framepattern` (15)、`fst_image` (5, **1.70 Festa**)、`fst_rights` (5, **1.70 Festa**)、`passbg` (2, **1.70 MagicalPass**)、`passchara` (21, **1.70 MagicalPass**)、`passverlogo` (2, **1.70 MagicalPass**)、`rights` (330)、`silhouette` (11)、`specialeffect` (54)。且 `vite.config.ts` 仅放行了 `jacket`/`jacket_s`。 | 扩展 `ALLOWED_CATEGORIES` 至全部 23 类，支持按原始 `AssetManager` 相对路径（如 `fst_image/ui_fst_image_000002`）直接查找 `.ab`；为 `specialeffect/sprite/*`、`map/sprite/*` 支持子路径解析。 | 极小（< 50 行） |
| **Gap 2** | 多数据包覆盖（`A000` + `A100` + `opt/N???`） | 现有 `sdez-runtime-worker.py` 与 `vite.config.ts` 仅读取单一 `SDEZ_ROOT`（`A000`），不支持按 `DataManager.GetDirs()` 顺序合并 `A000` < `A100` < `N001` 增量覆盖包。 | 将单目录 `SDEZ_ROOT` 升级为有序目录列表 `SDEZ_PACK_DIRS`（同原版字典序，高优先级覆盖低优先级），按倒序查找命中即返。 | 小（~60 行） |
| **Gap 3** | **USM `.dat` 视频解封装缺失（关键缺口）** | 实测 `maimai-web` **完全没有** CRI USM `.dat` 转码逻辑（`vite.config.ts:401-436` 只查找用户预先放好的 `.webm`/`.mp4`）。而 SDEZ 1.70 `A000/MovieData/` 有 1,559 个 `.dat`（CRI `CRID` 容器内嵌 `@SFV` **VP90** 流，无 `@SFA` 音轨）。 | 新增 `usm-transcoder.py`（复用现成 Python USM 解封装库如 `WannaCRI` / `PyCriCodecs`，或轻量 `@SFV` IVF/VP9 拆包器）：<br>- 桌面/Android/WebGL2：拆出 VP90 流后 `ffmpeg -c:v copy` 无损零重编码封装为 `.webm`（毫秒级完成！）；<br>- iOS/通用兼容：`ffmpeg -c:v libx264 -pix_fmt yuv420p -movflags +faststart` 按需转码并落盘缓存 `.mp4`。 | 中（~150 行） |
| **Gap 4** | **Prefab `.ab` 无法扁平化为图片（架构级缺口）** | `AssetManager` 对 `map/prefab/*`（岛屿动画）、`navichara/prefab/*`（导览角色）、`specialeffect/prefab/*`（含 KaleidxScope/事件弹窗）调用 `LoadAsset<GameObject>`，这些 `.ab` 含 Unity 2018.4 Win64 的 `GameObject`/`Animator`/`Shader`/`MonoBehaviour`，无法仅靠 PNG 替换，且不能跨平台在 WebGL/iOS 直接加载 Win64 旧版 AB。 | **分层解决**：<br>- Phase 2A（先跑通）：提取对应子目录 `sprite/` 静态贴图作为轻降级占位，保证零崩；<br>- Phase 2B（完整还原）：利用 `UnityPy` / Unity 6 Editor 批处理脚本将这 3 个极小子集（总量仅数十 MB）重新导出为 Unity 6 目标平台（macOS/Win/WebGL/iOS/Android）AssetBundle，通过 `IContentProvider.LoadPrefabAsync` 分发。 | 中（分 2A/2B） |
| **Gap 5** | Unity `DataManager` 原始 XML + `Table/slide` 打包缺失 | `maimai-web` 输出的是 Web 专用 `catalog.json`，而 Unity 客户端的 `DataManager` 和 `SlideManager` 直接反序列化原始 XML 与 `Table/slide/*.svg`（共 15,000+ 文件），WebGL 不能逐个发 HTTP 请求。 | 新增 `pack-unity-tables.py`：遍历合并后的 `A???`/`N???` 与 `Table/slide/`，产出 2 个压缩归档（`tables-xml.zip` + `slide-table.zip`）及 `manifest.json`（含曲目/音频/视频/图片哈希索引），客户端启动仅需 2 次 HTTP GET 即可完成全部数据初始化。 | 小（~100 行） |
| **Gap 6** | 非曲目音频（`Mai2Cue`/`Voice_*`/`KALEID_MV_*`）按 CueID 按需端点 | `vite.config.ts` 目前只暴露了 `/sdez-api/audio/music/:musicId.mp3`（单曲全长），未把 `Mai2Cue.acb`、`Voice_000001.acb`、`Voice_Partner_*.acb`、`KALEID_MV_*.acb` 按 `(bankName, cueId)` 映射为 HTTP 端点，也未区分 `music` 的 Cue `0`（完整曲）与 Cue `1`（选曲预览，见 `SoundManager.PreviewPlay`）。 | 复用 `sdez-extractor.py` 的 `_parse_cri_utf()` 生成 `audio-cue-index.json`（记录 `bank -> cueId -> streamIndex / previewStartMs / previewEndMs / durationMs`），提供统一端点 `/v1/audio/{bank}/{cueId}.{ogg|m4a}`（对 `music*` Cue 1 可复用同一文件 + 预览起止时间裁剪或 `AudioSource.time` 定位）。 | 小（~120 行） |
| **Gap 7** | 宴谱双边谱面 `_L.ma2` / `_R.ma2` 端点支持 | `vite.config.ts:359` 的 `/sdez-api/chart/:musicId/:diff.ma2` 正则仅匹配 `XXXXXX_YY.ma2`，未覆盖 SDEZ 宴谱 Buddy 模式的 `XXXXXX_YY_L.ma2` 与 `XXXXXX_YY_R.ma2`（见 `NotesManager.cs:413` 与 `DLMusicScoreManager.cs:56`）。 | 扩展路由正则为 `/v1/chart/:musicId/:diff(_L|_R)?.ma2`。 | 极小（< 10 行） |
| **Gap 8** | 图像格式协商（PNG/WebP vs KTX2） | Unity `Texture2D.LoadImage()` 原生仅解码 PNG / JPG，**不原生解码 WebP**（除非引入 `libwebp` 或在 WebGL 借浏览器 `createImageBitmap`）；而 KTX2（Basis Universal）可在全端直接上传 GPU 显存压缩纹理（ETC2/ASTC/BC7），大幅降低移动/WebGL 内存占用。 | Phase 2 首版默认服务端按 `Accept` / `?fmt=png` 输出 PNG（Unity 全端开箱即用，零第三方插件）；后续移动端/WebGL 显存优化时再增加 `?fmt=ktx2`（配合 Unity 官方 `com.unity.cloud.ktx`）。 | 极小（参数化即可） |

---

## 4. 推荐统一资源服务 HTTP API（Phase 2 契约）

所有路径均为只读 GET，支持 `ETag`、`Cache-Control: public, max-age=31536000, immutable`（带包版本前缀）及 `Range` 请求：

| 端点 | 返回类型 | 说明 |
| --- | --- | --- |
| `GET /v1/manifest.json` | `application/json` | 数据包版本（如 `1.70.0`）、`tables-xml.zip` / `slide-table.zip` / `audio-cue-index.json` 的哈希与大小、可用音视频与图片索引 |
| `GET /v1/packs/tables-xml.zip` | `application/zip` | `RomConfig.xml`、`SupportConfig.xml`、`DataConfig.xml` 与合并覆盖后的 58 类业务 XML |
| `GET /v1/packs/slide-table.zip` | `application/zip` | `Table/slide/` 全部 42 个滑条轨迹文件 |
| `GET /v1/packs/audio-cue-index.json` | `application/json` | 各 `.acb` 的 `cueId -> cueName / durationMs / previewStartMs / previewEndMs` |
| `GET /v1/image/{category}/{*relPath}?fmt=png\|ktx2` | `image/png` 等 | 按需从 23 类 `.ab`（含 BC7 解码）返回跨端通用贴图，自动兼容 `jacket % 10000` 与 `partner` 命名规范 |
| `GET /v1/prefab/{platform}/{category}/{*relPath}.ab` | `application/octet-stream` | Unity 6 目标平台重导出的 Prefab AssetBundle（`map/prefab`、`navichara/prefab`、`specialeffect/prefab`） |
| `GET /v1/chart/{musicId:06d}/{diff:02d}{side}.ma2` | `text/plain; charset=utf-8` | 原始 `.ma2` 谱面（`side` 为空、`_L` 或 `_R`） |
| `GET /v1/audio/{bank}/{cueId}.{ogg\|m4a}` | `audio/ogg` / `audio/mp4` | `vgmstream-cli` + `ffmpeg` 按需转码并持久化缓存（支持 `Range`） |
| `GET /v1/movie/{movieKey}.{webm\|mp4}` | `video/webm` / `video/mp4` | USM `.dat` 按需拆包/转码并缓存（必须支持 HTTP `Range` 以供 `VideoPlayer` 流式播放） |

---

## 5. Phase 1 → Phase 2 平滑演进路径

1. **Phase 1（桌面先跑通）**：仅通过 `CrossPlatformPaths.DataRoot` 外置直读 SDEZ 1.70 目录，保留 `AssetBundleManager` 桌面加载（或验证 Unity 6 对 2018.4 `.ab` 兼容性），`SoundCtrl` / `MovieController` 走静音高精度时钟后端，快速打通完整主循环。
2. **Phase 2A（`IContentProvider` + 真音频/视频）**：落地 `IContentProvider` 接口与 `LocalDirectoryContentProvider` / `HttpContentProvider`，补齐上述 Gap 1、2、3、5、6、7，将 `SoundCtrl` 切换为 `UnityAudioSoundBackend`、`MovieController` 切换为 `UnityVideoPlayerBackend`。
3. **Phase 2B（全端图像 & Prefab 完善）**：落地 Gap 4（3 类 Prefab AB 的 Unity 6 跨平台导出或降级）与 Gap 8（移动端/WebGL KTX2 压缩纹理），为 Phase 3 WebGL2 / iOS / Android 构建做好准备。
