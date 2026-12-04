# SDEZ 本地资源服务

在仓库根目录启动。主机需要 Python 3.11+、`vgmstream-cli`（支持 `-I`）、带 libx264、AAC、MP3 编码器的 `ffmpeg`。验收还需要 `ffprobe`。下例使用已安装的 `uv` 管理独立 Python 环境。

```sh
uv run --no-project --with-requirements tools/content_server/requirements.txt \
  python -B tools/content_server \
  --data-root "$MAIMAI_DATA_ROOT"
```

默认地址为 `http://127.0.0.1:4178`。局域网测试加 `--host 0.0.0.0`，客户端 BaseUrl 填服务器的局域网地址与端口。默认从仓内 `tools/asset_pipeline` 加载现有工作器与 ACB 解析器，其他位置用 `--asset-pipeline` 指定。

服务在启动时合并 `--data-root` 下的 `A???`、`N???` 以及 `opt/N???`，较大的包名覆盖同一逻辑路径。`--option-root` 可指定独立的增量包目录。更换数据后重启服务，客户端再次初始化即可获得新 manifest。直接启动服务和使用启动器的缓存优先级相同。`--cache-dir` 优先于 `MAIMAI_SERVER_CACHE`，其次为 `$XDG_CACHE_HOME/maimai/content-server`。均未设置时，使用 macOS `~/Library/Caches`、Windows `%LOCALAPPDATA%` 或 Linux `~/.cache` 下的 `maimai/content-server`。

## 客户端契约

- `/v1/manifest.json` 的 `version` 为 `DataConfig.xml` 的版本，`packs` 为有序包名。`archives` 提供下载 URL、内容 SHA-256、字节数和条目数。`charts`、`audio`、`movies`、`images`、`prefabs` 为逻辑键索引。资源 `revision` 来源于文件位置、大小和纳秒修改时间。`audio` 索引记录 ACB，整体 `revision` 同时覆盖配对 AWB。
- 两份 ZIP 保留大小写和 Unity 逻辑路径，如 `music/music010125/Music.xml` 和 `Table/slide/Slide.dat`。`audio-cue-index.json` 为 `bank → cueId → info`。`streamIndex` 从 1 起算，`source` 区分内嵌 ACB 与外部 AWB。`durationMs` 是实际返回的音频长度。试听 URL 返回已经裁好的片段，客户端从 0 播放。原版含多个候选子音轨的 Cue 返回 vgmstream 枚举的首个同名子音轨，服务不运行 CRI 的随机选择和序列混音引擎。
- 冷启动生成 manifest 时，服务用 UnityPy 从 AB 元数据读取原图宽高并缓存；`images` 的 `width` 和 `height` 供同步创建完整尺寸的 Sprite。`image` 默认输出 PNG，支持 `?fmt=png`，仅接受其他图片类型时返回 406。可直接按多级子目录请求，`jacket` 与 `partner` 使用原工作器的命名映射。动画控制器与 Prefab 独立于图片索引。`--prefab-root` 可提供已有的 `平台/分类/相对路径.ab` Unity 6 构建产物。
- 对音视频、归档、谱面和图片的 GET/HEAD 均可发送 `Range` 与校验头。普通 URL 要求重新校验。附加 `v=<manifest.revision>` 可使用一年 immutable 缓存，旧版本令牌返回 404。跨域客户端可读取 `ETag`、`Content-Length`、`Content-Range`。
- 影片处理支持单 `@SFV` 的 IVF/VP90 USM，使用 WannaCRI 按日文 CP932 元数据解封装。对于完整发行目录，服务通过 UnityPy 和原版 Managed 类型读取 `CriWareInitializer` 声明的 Mana 播放设置。只有单独 `StreamingAssets` 且影片启用加密时，服务主机可通过环境变量 `SDEZ_USM_KEY` 提供该发行包的播放密钥（十进制或 `0x` 前缀）。明文影片使用独立目录即可。WebM 复制 VP9 并校验解码，MP4 转 H.264 `yuv420p` 并前置 `moov`。多视频、带音轨或 alpha 的 USM 会报告处理失败。
- FFmpeg 提供 libvorbis 时负责 OGG 编码。本机 Homebrew 的 FFmpeg 缺少该编码器，服务会调用 libsndfile 输出保留原采样率与声道的 Ogg Vorbis。

## Phase 2C 实测 URL

```text
http://127.0.0.1:4178/v1/health
http://127.0.0.1:4178/v1/manifest.json
http://127.0.0.1:4178/v1/packs/tables-xml.zip
http://127.0.0.1:4178/v1/packs/slide-table.zip
http://127.0.0.1:4178/v1/packs/audio-cue-index.json
http://127.0.0.1:4178/v1/chart/010125/03.ma2
http://127.0.0.1:4178/v1/chart/111325/00_L.ma2
http://127.0.0.1:4178/v1/chart/111325/00_R.ma2
http://127.0.0.1:4178/v1/image/jacket/ui_jacket_010125?fmt=png
http://127.0.0.1:4178/v1/image/fst_image/ui_fst_image_000002?fmt=png
http://127.0.0.1:4178/v1/image/passchara/ui_passchara_700308?fmt=png
http://127.0.0.1:4178/v1/audio/music000125/0.ogg
http://127.0.0.1:4178/v1/audio/music000125/1.wav
http://127.0.0.1:4178/v1/audio/Mai2Cue/62.ogg
http://127.0.0.1:4178/v1/audio/Mai2Cue/129.wav
http://127.0.0.1:4178/v1/audio/Voice_000001/1.mp3
http://127.0.0.1:4178/v1/audio/KALEID_MV_MAS/0.m4a
http://127.0.0.1:4178/v1/movie/000125.mp4
http://127.0.0.1:4178/v1/movie/000125.webm
http://127.0.0.1:4178/v1/movie/dummy.mp4
http://127.0.0.1:4178/v1/movie/dummy.webm
```

服务运行期间可复验 SDEZ 1.70 的归档摘要、图片、宴谱、音视频解码、206 响应和试听 PCM。为测量冷转码，启动时指定新的临时缓存目录。

```sh
uv run --no-project --with-requirements tools/content_server/requirements.txt \
  python -B tools/content_server/verify.py
```

## 落雪查分器 LXNS

```sh
# 纯线上曲库，原格式媒体默认返回 302
tools/launch_api.sh --adapter lxns
# 原格式媒体经服务缓存，显式的 Ogg/WAV 请求在服务端转码
tools/launch_api.sh --adapter lxns --adapter-opt media_mode=proxy
# 线上曲库 + 原版游戏启动所需的数据表、音效和本地影片
tools/launch_api.sh --adapter lxns --adapter-opt "fallback_data_root=$MAIMAI_DATA_ROOT"
```

上面每行启动一个服务，默认端口 `4178`。同时运行时分别指定 `--port`。`--cache-dir` 和现有缓存环境变量的优先级与 `local-sdez` 一致。曲库在启动时读取，媒体和谱面在首次访问时下载。纯线上客户端可搜索、看图、下载 MA2 和播放音视频；原版 Unity 选曲与初始化仍需要混合模式的 XML、滑条表与 cue 索引。

| `--adapter-opt` / JSON 配置键 | 默认值及用途 |
| --- | --- |
| `api_base` | `https://maimai.lxns.net/api/v0`，服务追加 `/maimai/…` |
| `asset_base` | `https://assets.lxns.net`，曲绘 |
| `asset2_base` | `https://assets2.lxns.net`，收藏品 PNG、MP3 和 simai |
| `video_base` | `https://maimai-video.lxns.net`，前端设置中的独立数字编号 MP4 服务器 |
| `media_mode` | `redirect` 或 `proxy`。直链用于原始 PNG、MP3、线上 MP4。显式请求 `.ogg`、`.wav`、`.m4a` 时，两种模式均输出相应编码。浏览器跨域取曲绘可选 `proxy`，实测曲绘直链未返回 `Access-Control-Allow-Origin`。 |
| `fallback_data_root` | 可选，SDEZ `StreamingAssets`。沿用 `--option-root`、`--asset-pipeline`、`--prefab-root` 及本地解码依赖。 |
| `chart_module` | 可选的自备 simai 转换模块，通过 `--adapter-opt chart_module=/path/to/chart-input.mjs` 指定，或放在本地 `tools/asset_pipeline/chart-input.mjs`。原模块含发行包滑轨长度表，仓库不分发该文件。需要 Node.js。模块缺失时，health 的 `chartConverterAvailable` 为 `false`，索引仅提供可用的本地 MA2。 |
| `api_token` / `developer_token` | 公开列表可匿名访问。前者以 `Authorization: Bearer …` 访问 API，后者使用原值作为 `Authorization`。二选一，仅发送至曲库 API。CLI 的 `--api-token` 单独保护下游客户端。凭据可放在私有 `--adapter-config` 文件中。 |
| `media_revision` | 可选，镜像仅替换媒体而曲库数据未变化时，更改该值并重启即可刷新服务缓存。 |

复验时，先启动目标模式，再运行下面的命令。`--live-lxns` 会另取公开 `notes=true` 曲库作为参照，比较标准、DX 和双人谱，实际解码图片、识别音视频编码并验证 Range。混合模式额外校验底包的 ZIP 条目、校验和、音效、角色语音和 PV。可用 `--base-url` 选择其他端口。

```sh
uv run --no-project --with-requirements tools/content_server/requirements.txt python -B tools/content_server/verify.py --offline-lxns
uv run --no-project --with-requirements tools/content_server/requirements.txt python -B tools/content_server/verify.py --live-lxns
```

来源、资源索引范围和转换精度见[适配器指南](../../docs/ADAPTER_GUIDE.md#落雪线上资源覆盖)。
