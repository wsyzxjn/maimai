#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
root=${MAIMAI_SERVER_DATA_ROOT:-${MAIMAI_DATA_ROOT:-}}
port=4178
cache=''
while (($#)); do
  case $1 in
    --data-root) root=${2:?missing data directory}; shift 2 ;;
    --port) port=${2:?missing port}; shift 2 ;;
    --cache-dir) cache=${2:?missing cache directory}; shift 2 ;;
    -h|--help) echo 'Usage: launch_web.sh [--data-root PATH] [--port PORT] [--cache-dir PATH]'; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
[[ -n $root ]] || { echo "Pass --data-root PATH or set MAIMAI_DATA_ROOT to StreamingAssets" >&2; exit 2; }
[[ -f Builds/WebGL/index.html && -d $root ]] || { echo 'Missing WebGL build or server data directory' >&2; exit 1; }
echo "Player: http://127.0.0.1:$port/"
set -- --data-root "$root" --web-root "$PWD/Builds/WebGL" --port "$port"
if [[ -n $cache ]]; then set -- "$@" --cache-dir "$cache"; fi
exec uv run --no-project --with-requirements tools/content_server/requirements.txt \
  python -B tools/content_server "$@"
