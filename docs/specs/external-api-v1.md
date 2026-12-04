# maimai 外部资源 API v1.0

客户端配置服务根 URL，例如 `https://music.example.org`。以下路径支持 GET 和 HEAD。JSON 使用 UTF-8。适配器负责将源数据映射到稳定的逻辑键，客户端无需知道包目录或 CDN 布局。

| 路径 | 表示与语义 |
| --- | --- |
| `/v1/health` | JSON 对象，`ok` 为布尔值，`apiVersion` 为 `"1.0"`，`adapter` 为适配器名，`version` 为游戏数据版本，`capabilities` 为字符串数组。|
| `/v1/manifest.json` | 包含相同的版本、适配器和能力字段，另有 `revision`、整数 `songCount`、按覆盖顺序排列的 `packs` 及 `archives`、`charts`、`audio`、`movies`、`images` 字典。本地服务另外提供 `prefabs`。|
| `/v1/songs` | `q` 对 ID、曲名、曲师作大小写无关的子串过滤，`genre` 是分类全名，两个条件同时生效。按六位 ID 升序分页。`offset` 默认 0，`limit` 默认 50，允许 0–500。响应为 `{ "total": n, "offset": n, "limit": n, "items": [...] }`。`total` 是过滤后的总数。越过末页返回空数组，非法分页返回 400。|
| `/v1/songs/{musicId}` | 单曲对象，与列表项结构相同。`musicId` 是保留前导零的六位十进制字符串。|
| `/v1/packs/tables-xml.zip` | 游戏数据表、根配置与多包合并后的原始 XML，ZIP 条目保留相对目录、大小写和 XML 编码。|
| `/v1/packs/slide-table.zip` | `Table/slide/` 的 SVG、DAT 等原始文件。|
| `/v1/packs/audio-cue-index.json` | `bank → cueId → {cueName, durationMs, previewStartMs, previewEndMs, ...}`，时间单位毫秒，试听文件从已裁切片段的 0 ms 起播。|
| `/v1/chart/{musicId}/{diff}.ma2` | 原始谱面文本，难度为两位数字，可追加 `_L` 或 `_R`，例如 `00_R.ma2`。|
| `/v1/audio/{bank}/{cueId}.{fmt}` | `ogg`、`wav`、`mp3`、`m4a`；返回相应 MIME、字节范围，或 302。曲目通常使用 Cue 0 完整曲、Cue 1 试听。|
| `/v1/movie/{movieKey}.{fmt}` | `mp4` 或 `webm`，支持 Range 或 302。电影键可以是六位编号、`dummy` 或命名影片。|
| `/v1/image/{category}/{relPath}?fmt=png` | PNG 或 302。相对路径可含多级目录，来自 manifest 的 `images` 字典。默认 PNG；显式请求不可用格式返回 406。|
| `/v1/prefab/{platform}/{relPath}.ab` | 可选扩展，提供已针对目标平台构建的 Unity 6 资源包。|

`capabilities` 的基本值为 `songs`、`packs`、`chart`、`audio`、`movie`、`image`。清单中的 `archives[name]` 含 `url`、`sha256`（小写十六进制）、`sizeBytes`、`count`。其他资源索引的值含 `pack`、`revision`、`sizeBytes`，图片可附 `width`、`height`。源文件的大小可能与转码后的 HTTP 响应长度不同。`revision` 是不透明字符串，版本化 URL 使用 `?v=<revision>`。资源集发生变化时应更新 revision。未知版本或键返回 404。

### 曲目对象

下例展示一个难度。实际返回所有启用难度。若源包的 XML 声明难度但缺少对应文件，`charts` 为空数组。宴谱可以在同一难度的 `charts` 中列出两侧的路径。`level` 和 `levelDecimal` 分别保留 `Music.xml` 中的两个等级分量。

```json
{
  "id": "010125", "title": "千本桜", "artist": "黒うさP", "bpm": 154,
  "genre": "niconicoボーカロイド",
  "difficulties": [{"diff":"00", "level":4, "levelDecimal":0, "charts":["/v1/chart/010125/00.ma2"]}],
  "cover":"/v1/image/jacket/ui_jacket_010125?fmt=png",
  "audio":"/v1/audio/music000125/0.ogg", "preview":"/v1/audio/music000125/1.ogg",
  "movie":"/v1/movie/000125.mp4"
}
```

### 鉴权、重定向与缓存

默认开放。配置 `--api-token` 后，所有 `/v1/` 资源（含 health 和 manifest）要求 `Authorization: Bearer <token>`。缺失或错误时返回 401 与 `WWW-Authenticate: Bearer`。OPTIONS 预检和 `--web-root` 下的页面可公开访问；私有资源放在适配器内。部署到网络时使用 HTTPS。

对于无法设置 Header 的视频播放器，先用 Bearer 向**同一媒体路径**发送 `GET ...?ticket=1`（已有查询参数时追加 `&ticket=1`），服务返回 `{"url":"/v1/movie/000125.mp4?expires=...&sig=..."}`。相对 URL 按服务地址解析。再把 URL 提交给播放器，可在 15 分钟内对这一媒体资源发起多次 Range 请求。过期或服务重启后重新换票。签名仅授权该资源路径，不能签发新票。音频和图片支持同样的换票流程。长期 Token 仅出现在请求头。票据响应、私有响应和重定向使用 `Cache-Control: no-store`。

媒体资源可直接返回 302 和 `Location`。目标应接受无原站凭据的 GET/HEAD、提供正确 MIME 和有效期足以覆盖播放的公开或预签名 URL。音视频请求 `Range: bytes=17-48` 预期 206、`Content-Range` 及这 32 个字节，范围越界返回 416。WebGL 部署时 API 与跳转目标都需允许应用源的 CORS，处理 Authorization、Range 预检，并暴露 `Content-Range`、`Content-Length`、`Accept-Ranges`、`ETag`。公开版本化资源可使用 immutable 缓存。上游故障可返回 502，资源加工失败返回 500。

Unity 插件可通过 `HttpContentProvider.ListSongsAsync(query, genre, limit, offset)` 和 `GetSongAsync(musicId)` 获取 JSON；游戏内选曲复用原版 `DataManager` 读取已下载的 XML 表。

### LXNS 在线数据源

`lxns` 的 `songCount` 按六位游戏 ID 计数。`upstreamSongCount`、`catalogueVersion` 来自线上目录。`mode=hybrid` 时 `version` 表示底包版本，`mode=online` 时表示线上目录版本。`mediaMode` 和 `chartConverterAvailable` 描述服务的媒体输出及在线谱面转换能力。纯线上模式不声明 `packs`，未提供的试听字段可为 `null`。难度可附 `displayLevel` 与 `notes`，当上游仅发布显示等级时 `levelDecimal` 可为 `null`。

`pack=lxns` 表示从公开元数据索引得到的资源键，CDN 对象在实际请求时解析；未知的文件长度、宽高省略。`audio`、`movies` 按基础资源编号索引，多个六位曲目可能共享资源。谱面端点仅返回转换成功且音符物量匹配的 MA2 或已有的底包 MA2。纯线上可请求数字编号 MP4，底包独有的影片、归档和 cue 缺失时返回 404。
