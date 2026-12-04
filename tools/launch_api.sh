#!/usr/bin/env bash
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
exec uv run --no-project --with-requirements "$repo/tools/content_server/requirements.txt" \
  python -B "$repo/tools/content_server" "$@"
