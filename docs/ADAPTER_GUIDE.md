# 五分钟接入一个外部曲库

准备一个可访问的 v1 服务地址。只有直接读取 SDEZ 时才需要原始数据、`ffmpeg`、`vgmstream-cli` 和仓内 `tools/asset_pipeline` 资源管线。依赖由 `uv` 按已有配置管理。

1. **先验证数据源**。运行 `tools/launch_api.sh --list-adapters`。本机数据用 `tools/launch_api.sh --data-root /path/to/StreamingAssets` 启动。另一个终端用 `curl http://127.0.0.1:4178/v1/songs/010125` 核对 ID、曲名与资源路径。
2. **复制一个文件**。将 `tools/content_server/examples/custom_adapter_template.py` 复制到任意目录，例如 `~/my_library.py`。修改 `MyLibrary.name`。模板复用 `HttpUpstreamAdapter` 读取清单、曲目、谱面与归档。只需要代理标准服务时，可以直接指定 `--adapter http-upstream`。
3. **提供配置**。在自己的目录创建 `library.json`，填入上游根地址。`mode=proxy` 逐块转发资源和 Range；`mode=redirect` 将音视频和图片的下载交给客户端。重定向模式的上游或 CDN 地址须能从玩家设备访问。受保护的 v1 上游使用其媒体换票接口。`header` 可为上游附加单个自定义头。

   ```json
   {"base_url":"http://127.0.0.1:4178", "mode":"redirect"}
   ```

4. **启动并测试**。下列命令使用另一个端口。需要保护自己的 API 时，在启动命令追加 `--api-token "$CLIENT_TOKEN"`，并在 curl 命令加入 `-H "Authorization: Bearer $CLIENT_TOKEN"`。访问私有上游的凭据单独放在配置的 `token` 或 `header` 中。

   ```sh
   tools/launch_api.sh --port 4179 --adapter "$HOME/my_library.py:MyLibrary" --adapter-config ./library.json
   # 在另一个终端运行
   curl -fsS http://127.0.0.1:4179/v1/health
   curl -fsS 'http://127.0.0.1:4179/v1/songs?q=010125&limit=1'
   curl -sSI http://127.0.0.1:4179/v1/movie/000125.mp4
   curl -fsSL -r 0-31 http://127.0.0.1:4179/v1/movie/000125.mp4 | wc -c
   ```

   health 应显示 `my-library`，公开媒体重定向应有 `Location`，最后一条应输出 `32`。在启动器选择「远程资源服」，填写 `http://127.0.0.1:4179` 和面向客户端的 Token 后测试连接。

### 映射到自己的服务

- **CDN、R2、S3**。模板支持 `--adapter-opt cdn_url=https://cdn.example.org/release-1`，将音频、视频、图片逻辑键映射为对象路径。私有对象可在 `media_object()` 中调用供应商 SDK 生成短时 GET 签名并返回 `RedirectResult(url)`。配置目标端 Range 与 CORS。
- **第三方曲库**。继承 `adapter.ContentAdapter`，构造函数接收配置字典。以 `JsonResult` 返回 health、manifest、曲目列表和详情。将上游 ID 映射成稳定六位游戏 ID，将第三方标题、曲师、BPM、分类和难度映射到契约中的同名字段。对缺少的游戏资源，可将表包、谱面、滑条及 cue 索引委托给现有适配器。单有歌曲搜索接口时，需另行提供游戏启动所用的数据包。
- **返回资源**。文件使用 `FileResult(Path(...), mime)`，小块数据使用 `BytesResult(data, mime)`，JSON 使用 `JsonResult(data)`，直链使用 `RedirectResult(url)`。服务层负责请求校验、文件 Range 和前端鉴权。资源不存在时抛 `KeyError`。请求可并发执行，`close()` 释放适配器创建的连接等资源。
- **加载和优先级**。支持内置名、`/path/to/file.py`（文件中恰有一个具体适配器）、`/path/to/file.py:Class`、`pkg.mod:Class`（模块须在 Python 导入路径）。先读 `--adapter-config` 的 JSON 对象，再应用可重复的 `--adapter-opt key=value` 字符串覆盖。仅加载自己信任的 Python 文件。

服务缓存沿用 `--cache-dir`、`MAIMAI_SERVER_CACHE`、`XDG_CACHE_HOME`、系统缓存目录的优先级。`--option-root` 选择独立增量包，`--web-root` 可同源提供 WebGL 构建。完整字段定义见 [外部 API v1.0](specs/external-api-v1.md)。

### 对接返回下载地址的第三方接口

假设曲库提供 `GET /videos/{key}?format=mp4`，返回 `{"downloadUrl":"https://…"}`。保留模板对表包等资源的实现，把影片钩子换成下面的代码，在配置文件增加 `video_api`，并在构造函数中保存 `self.video_api = options['video_api'].rstrip('/')`。若供应商有 SDK，可用其下载地址方法替换 HTTP 调用。

```python
import requests
from urllib.parse import quote
from adapter import RedirectResult

# MyLibrary 内的方法
def get_movie(self, movie_key, fmt):
    endpoint = self.video_api + '/videos/' + quote(movie_key, safe='')
    response = requests.get(endpoint, params={'format': fmt}, timeout=10)
    if response.status_code == 404:
        raise KeyError(movie_key)
    response.raise_for_status()
    return RedirectResult(response.json()['downloadUrl'])
```

### 复验适配器

在已运行 `local-sdez` 的主机执行下面的命令。受保护服务从环境变量 `MAIMAI_API_TOKEN` 读取客户端测试凭据。脚本会临时启动一个流式上游和一个从工程外 `.py` 加载的重定向适配器，完成后关闭。`--work-dir` 可指定临时解码样本所在目录，服务的转码缓存继续使用自己的配置。

```sh
uv run --no-project --with-requirements tools/content_server/requirements.txt \
  python -B tools/content_server/verify.py --base-url http://127.0.0.1:4178 --exercise-adapters
```

### 落雪线上资源覆盖

`tools/launch_api.sh --adapter lxns` 使用舞萌公开资源。`--adapter-opt fallback_data_root=/path/to/StreamingAssets` 启用混合模式。曲目列表始终取自落雪。混合模式的归档与本地独有资源来自 `LocalSdezAdapter`，可按本地资源逻辑键访问。`health.mode` 区分 `online` 和 `hybrid`，`mediaMode` 区分直链和代理。参数与复验命令见[使用说明](../tools/content_server/USAGE.md#落雪查分器-lxns)。

| 资源 | 前端源码与公开接口 | 适配器行为 |
| --- | --- | --- |
| 曲库、难度、物量 | `.env.production`、`src/utils/api/song/fetchSongListData.ts`、`public/docs/api/maimai.md`。`GET /api/v0/maimai/song/list?notes=true` | 标准保留 ID，DX 加 `10000`。线上宴谱已经带完整编号，如 `111325`，保留该编号。基础资源编号使用 `% 10000`。`displayLevel` 保留 `12+?` 等展示值；无定数的宴谱 `levelDecimal` 为 `null`。 |
| 别名 | `src/utils/api/alias.ts` 使用 `/api/v0/maimai/alias/list` | 已核实公开列表。v1 搜索遵循 ID、曲名、曲师子串契约。 |
| 曲绘 | `src/components/Songs/SongCard.tsx` 使用 `assets.lxns.net/maimai/jacket/{id}.png` | `jacket`、`jacket_s` 共用原始 PNG。直链由 CDN 处理 Range 和 CORS。 |
| 收藏品 | `src/hooks/queries/queryKeys.ts`、`src/components/Collections/CollectionCard.tsx`。舞萌 `icon/plate/frame/trophy/list?required=false`；`assets2.lxns.net/maimai/{分类}/{id}.png` | 姓名框支持 `plate` 和原版 `nameplate`。前端跳过默认 frame 1，文本称号由 UI 绘制，仅图像称号进入 PNG 索引。 |
| 角色与原版图片 | `CollectionCard.tsx` 的跨游戏模板使用 `character/{id}.png`，舞萌公共文档只列四个收藏品列表 | 舞萌 `character/list` 实测 400，角色 1 与 3402 的 PNG 实测 404。按 `chara/ui_chara_XXXXXX` 请求时检查对象存在性。底包可提供 `chara`、`fst_image`、`passchara` 等。 |
| 音乐、试听、语音 | `SongCard.tsx` 和 `MaimaiPlayer.tsx` 使用 `assets2.lxns.net/maimai/music/{id % 10000}.mp3` | 完整曲使用 cue 0。前端试听复用 MP3；部分 maidata 含 `pvstart/pvend`，公共列表未提供独立的已裁切 cue。纯线上 `preview` 为 `null`。混合模式从底包取真实 cue 1、`Mai2Cue`、`Voice_*` 与 cue 索引。 |
| 谱面 | `MaimaiPlayer.tsx`、`SongDifficulty.tsx`；`assets2.lxns.net/maimai/chart/{完整十进制编号}.txt` | 文件为多难度 simai/maidata。标准难度 `00` 至 `04` 对应 `inote_2` 至 `inote_6`；实测双人宴谱左右为 `inote_2`、`inote_102`。复用播放器的 `ChartInput.prepare`，服务补入 Unity 读取的统计字段。每次转换独立统计 tap、hold、slide、touch、break 及总数，与上游该难度或该侧的 `notes` 完全匹配后才写缓存。 |
| PV | `src/pages/public/Chart/stores/useGameSettingsStore.ts` 和 `utils/videoUrl.ts` 提供可配置视频服务器，默认 `https://maimai-video.lxns.net/{id % 10000}.mp4` | 纯线上支持数字编号 MP4。混合优先使用已索引的本地 USM，可提供 MP4、WebM、`dummy` 等命名影片。 |
| 表包 | 舞萌公共 API 与前端均无原版 XML 表包或滑条归档 | 纯线上返回 404；混合提供底包 `tables-xml.zip`、`slide-table.zip` 和 `audio-cue-index.json`。 |

线上索引根据曲库和收藏品元数据生成。`songCount` 统计展开后的六位游戏 ID，`upstreamSongCount` 统计上游行数。未逐文件下载的索引项省略 `sizeBytes` 和图片尺寸。带尺寸信息的本地索引仍用于本地独有图片。现有 Unity 同步 Sprite 路径缺少尺寸时先创建 2×2 纹理，HTTP 的 PNG 验证不等于同步 Sprite 显示验收。

**2026-12-03 实测。** 上游 1,360 行，映射 1,421 个游戏 ID，纯线上索引 5,639 个难度/侧、6,561 个图片逻辑键和 1,297 个基础音乐编号。查询「千本桜」返回 0 条，`song/125` 返回 404，CDN 仍有 `chart/10125.txt`。适配器保留上游曲库的查询结果。

独立对照 SDEZ 1.70 MA2 时，将原谱和转换谱的格数换算成相同小节单位，再比较音符类型、键位、时刻、持续时间及滑条终点。`000030/03` 的 346 条、`111325/00_L` 的 637 条、`111325/00_R` 的 631 条事件完全相符。`010030/03` 的五类物量合计 631，含连接段共 635 条事件，其中 628 条与原谱逐项相符；simai 为部分连段只给出总时长，转换器按路径长度分配，各段时值与原版可有差异。遇到模块无法解析的记号、需要独立播放器偏移或速度覆盖的谱面、物量不符等情况，接口返回 502。全部索引项的可下载性和原机时序未逐一验收。

| 2026-12-03 HTTP 验收样本 | 结果 |
| --- | --- |
| 舞萌公开元数据 | 543 个标准、813 个 DX、65 个宴谱 ID。1,059 个头像、400 个姓名框、353 个背景、3,032 个称号；本次称号列表中图像称号为 0。别名列表有 1,084 条。 |
| 线上 PNG | `jacket/30` 400×400、`icon/1` 128×128、`plate/1` 720×116、`frame/2` 1080×452。四图均通过完整 PNG 解码，直链模式 302，代理模式 200。 |
| 线上音频与影片 | `music/30.mp3` 2,203,292 字节；转 Vorbis OGG 1,451,408 字节、PCM WAV 17,653,838 字节；三种音频均通过编码与 32 字节 Range 校验。线上 `30.mp4` 为 H.264，2,311,126 字节。 |
| 左右物量不同的双人谱 | `110532/00_L` 为 644、`00_R` 为 777。两侧的 tap、hold、slide、touch、break 均与分别下载的线上物量一致。 |
| 本地归档 | `tables-xml.zip` 16,902,077 字节、18,276 条；`slide-table.zip` 20,579 字节、42 条。ZIP 完整性和两个 SHA-256 均通过。`audio-cue-index.json` 772,488 字节、1,596 个 bank，SHA-256 通过。 |
| 本地媒体 | `Mai2Cue/129.wav`、`Voice_000001/1.mp3`、`fst_image/ui_fst_image_000002` 成功。`000125.mp4` 使用底包转码，61,797,908 字节，通过 H.264 与 Range 校验。 |

LXNS 的可选 simai 转换使用自备 `chart_module`；`local-sdez` 和静态导出直接读取原生 MA2。
