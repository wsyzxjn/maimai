# maimai

A cross-platform Unity 6 client for maimai targeting macOS ARM64, Windows x64, WebGL2, and iOS. A C# compatibility layer handles arcade hardware calls. Desktop players can read game data locally, while the content API serves charts and media over HTTP. An optional serverless title server stores player profiles and scores.

## Build a desktop player

Start with your own complete maimai 1.70.0 `Sinmai_Data` directory, including `Managed/`, `resources.assets`, `globalgamemanagers`, `StreamingAssets/A000/`, and `StreamingAssets/Table/`. Keep runtime data outside the repository.

Install Git, Python 3.11+, uv, AssetRipper 1.2.1, and Unity 6000.6.0f1 with Build Support for your target. Close the Unity Editor before importing. Reimporting replaces the restored project files.

From the repository root, run the following in a POSIX shell. Set `ASSET_RIPPER_BIN` to the AssetRipper executable and `UNITY_EDITOR` to the Unity executable if needed.

```sh
export MAIMAI_DATA_ROOT="/path/to/Package/Sinmai_Data/StreamingAssets"
uv run --no-project --with-requirements tools/import_requirements.txt \
  python3 tools/import_sdez.py --build-mac
```

For Windows x64, use `--build-windows`. Open the player in `Builds/macOS/` or `Builds/Windows/` and select your external `StreamingAssets` folder in the launcher.

## Run WebGL2 or deploy it

After importing, set `UNITY_EDITOR` to the Unity executable and install Web Build Support. From the repository root, build the player and serve it alongside the local content API. The [content server guide](tools/content_server/USAGE.md) lists the media conversion dependencies.

```sh
"$UNITY_EDITOR" -batchmode -quit -projectPath "$PWD" -buildTarget WebGL \
  -executeMethod PlayerBuild.BuildWebGL -logFile -
tools/launch_web.sh --data-root "$MAIMAI_DATA_ROOT" --port 4178
```

Open `http://127.0.0.1:4178/` and click the player to enable audio. To host the player and saves on one domain, export `Builds/WebGL/` with your content, then deploy to Cloudflare Workers or EdgeOne Pages using the [title server guide](tools/title_server/README.md).

## Repository layout

| Path | Purpose |
| --- | --- |
| `Assets/CrossPlatform/` | Hardware compatibility, content providers, media playback, input, and launcher |
| `Assets/Editor/` | Unity build entry points and project checks |
| `Assets/Scripts/Assembly-CSharp/` | Game code restored by the importer |
| `tools/content_server/` | HTTP content API and library adapters |
| `tools/title_server/` | Serverless title API, virtual card lookup, and save storage |
| `docs/specs/` | API contracts and changes applied during import |

## Game data

This repository contains no original game assets or proprietary game data. Use it with game data you own and have permission to use.
