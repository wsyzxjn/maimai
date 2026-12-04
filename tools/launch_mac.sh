#!/usr/bin/env bash
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
root=${MAIMAI_SERVER_DATA_ROOT:-${MAIMAI_DATA_ROOT:-}}
port=4178
cache=''
remote=0
serve=0
args=()
while (($#)); do
  case $1 in
    --data-root) root=${2:?missing server data directory}; shift 2 ;;
    --port) port=${2:?missing port}; serve=1; shift 2 ;;
    --cache-dir) cache=${2:?missing cache directory}; serve=1; shift 2 ;;
    --remote-content) remote=1; serve=1; shift ;;
    --) shift; args+=("$@"); break ;;
    -h|--help) echo 'Usage: launch_mac.sh [--data-root PATH] [--remote-content] [--port PORT] [--cache-dir PATH] [-- PLAYER_ARGS...]'; exit 0 ;;
    *) echo "Unknown option $1" >&2; exit 2 ;;
  esac
done
[[ -n $root ]] || { echo "Pass --data-root PATH or set MAIMAI_DATA_ROOT to StreamingAssets" >&2; exit 2; }
cd "$repo"
player=Builds/macOS/Sinmai.app/Contents/MacOS/Sinmai
[[ -x $player && -d $root ]] || { echo 'Missing macOS build or server data directory' >&2; exit 1; }
if ((!serve)); then
  exec "$player" --data-root "$root" ${args[@]+"${args[@]}"}
fi
url="http://127.0.0.1:$port"
if lsof -nP -iTCP:"$port" -sTCP:LISTEN >/dev/null; then echo "Port $port is in use" >&2; exit 1; fi
# Keep uv's temporary environment alive and give the server and its converters their own process group.
set -m
set -- --data-root "$root" --port "$port"
if [[ -n $cache ]]; then set -- "$@" --cache-dir "$cache"; fi
uv run --no-project --with-requirements tools/content_server/requirements.txt \
  python -B tools/content_server "$@" &
server_pid=$!
set +m
player_pid=''
cleanup() {
  if [[ -n $player_pid ]]; then kill -TERM "$player_pid" 2>/dev/null || true; fi
  kill -TERM -- "-$server_pid" 2>/dev/null || true
  wait "$server_pid" 2>/dev/null || true
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
until curl -fsS --max-time 2 "$url/v1/health" >/dev/null 2>&1; do
  kill -0 "$server_pid" 2>/dev/null || { wait "$server_pid"; exit 1; }
  sleep 0.5
done
if ((remote)); then args+=(--remote-content); else export MAIMAI_DATA_ROOT="$root"; fi
"$player" "--content-server=$url" ${args[@]+"${args[@]}"} &
player_pid=$!
wait "$player_pid"
player_pid=''
