#!/usr/bin/env python3
"""Resumable parallel uploader from a local static export directory to a Cloudflare R2 bucket via `cf r2 objects put`."""
import argparse
import json
from collections import defaultdict
import shutil
import subprocess
import threading
import time
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path


def guess_content_type(key: str) -> str:
    clean = key.lower()
    if clean.endswith(".br") or clean.endswith(".gz"):
        clean = clean[:-3]
    if clean.endswith(".html"):
        return "text/html; charset=utf-8"
    if clean.endswith(".js") or clean.endswith(".mjs"):
        return "application/javascript; charset=utf-8"
    if clean.endswith(".wasm"):
        return "application/wasm"
    if clean.endswith(".json"):
        return "application/json; charset=utf-8"
    if clean.endswith((".jpg", ".jpeg")):
        return "image/jpeg"
    if clean.endswith(".css"):
        return "text/css; charset=utf-8"
    if clean.endswith(".png"):
        return "image/png"
    if clean.endswith(".mp3"):
        return "audio/mpeg"
    if clean.endswith(".ogg"):
        return "audio/ogg"
    if clean.endswith(".wav"):
        return "audio/wav"
    if clean.endswith(".mp4"):
        return "video/mp4"
    if clean.endswith(".zip"):
        return "application/zip"
    if clean.endswith(".ma2") or clean.endswith(".xml") or clean.endswith(".txt"):
        return "text/plain; charset=utf-8"
    return "application/octet-stream"


def priority_key(rel: str) -> tuple[int, str]:
    if rel in ("index.html", "v1/health.json", "v1/manifest.json", "v1/manifest.json.br") or rel.startswith(("Build/", "StreamingAssets/", "v1/packs/")):
        return (0, rel)
    if rel.startswith(("v1/audio/Mai2Cue/", "v1/audio/Voice_000001/", "v1/audio/Voice_Partner_000001/")):
        return (1, rel)
    if rel.startswith("v1/chart/"):
        return (2, rel)
    if rel.startswith("v1/image/"):
        return (3, rel)
    return (4, rel)


def category(key):
    if key.startswith("v1/audio/music") and key.endswith(("/0.mp3", "/1.mp3")):
        return "music/" + key.rsplit("/", 1)[1]
    if key.startswith("v1/image/"):
        return "image/" + Path(key).suffix
    if key.startswith("v1/chart/"):
        return "charts/.ma2"
    if key.startswith(("v1/packs/", "v1/manifest.json")):
        return key
    return "/".join(key.split("/")[:2]) if key.startswith("v1/") else key.split("/")[0]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--src", type=Path, required=True, help="Local exported static directory")
    parser.add_argument("--bucket", required=True, help="Cloudflare R2 bucket name")
    parser.add_argument("--workers", type=int, default=20)
    parser.add_argument("--only-prefix", default="", help="Optional relative key prefix filter")
    parser.add_argument("--rate", type=float, default=3.8, help="Max requests/sec pacing (0 = unlimited, default 3.8 under CF 1200/5m)")
    parser.add_argument("--dry-run", action="store_true", help="Print the local plan without calling cf or changing the ledger")
    parser.add_argument("--delete-list", type=Path, help="Delete only these obsolete keys, one per line, skipping locally present files")
    args = parser.parse_args()

    src = args.src.resolve()
    ledger_path = src / f".r2-uploaded-{args.bucket}.jsonl"
    if not src.is_dir():
        parser.error(f"Source directory does not exist: {src}")
    uploaded = {}
    deleted = set()
    legacy_cutoff = None
    if ledger_path.is_file():
        for line in ledger_path.read_text(encoding="utf-8").splitlines():
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                continue
            if "legacy_cutoff_ns" in row:
                legacy_cutoff = row["legacy_cutoff_ns"]
            elif row.get("deleted"):
                uploaded.pop(row["k"], None)
                deleted.add(row["k"])
            elif "k" in row and "s" in row:
                uploaded[row["k"]] = row
                deleted.discard(row["k"])
    save_cutoff = legacy_cutoff is None and bool(uploaded)
    if save_cutoff:
        legacy_cutoff = ledger_path.stat().st_mtime_ns

    files = []
    skipped = 0
    if args.delete_list:
        for key in sorted(set(args.delete_list.read_text(encoding="utf-8").splitlines())):
            if not key or not key.startswith(args.only_prefix):
                continue
            if key.startswith("/") or any(part in (".", "..", "") for part in key.split("/")):
                parser.error(f"Expected a relative object key: {key!r}")
            if (src / key).exists() or key in deleted:
                skipped += 1
                continue
            files.append((key, src / key, uploaded.get(key, {}).get("s", 0), None))
    else:
        for path in src.rglob("*"):
            if not path.is_file() or path.name.startswith(".r2-") or path.name.endswith(".tmp"):
                continue
            key = path.relative_to(src).as_posix()
            if not key.startswith(args.only_prefix):
                continue
            stat = path.stat()
            old = uploaded.get(key)
            if old and old["s"] == stat.st_size:
                # Legacy rows have no per-file timestamp. Preserve the original
                # ledger cutoff across future appends, including partial uploads.
                same = (old["mtime_ns"] == stat.st_mtime_ns if "mtime_ns" in old
                        else stat.st_mtime_ns <= legacy_cutoff)
                if same:
                    skipped += 1
                    continue
            files.append((key, path, stat.st_size, stat.st_mtime_ns))

    files.sort(key=lambda item: priority_key(item[0]))
    total_bytes = sum(item[2] for item in files)
    action = "delete" if args.delete_list else "upload"
    print(f"{action}: {len(files)} pending, {total_bytes:,} bytes ({total_bytes / 1024**3:.6f} GiB), skipped={skipped}")
    counts = defaultdict(lambda: [0, 0])
    for key, path, size, mtime in files:
        group = counts[category(key)]
        group[0] += 1
        group[1] += size
    for label in sorted(counts.keys() | {"music/0.mp3", "charts/.ma2"}):
        count, size = counts[label]
        print(f"  {label}: {count} files, {size:,} bytes")
    if args.dry_run or not files:
        return

    cf = shutil.which("cf") or shutil.which("cf", path=str(Path.home() / ".vite-plus/bin"))
    if not cf:
        parser.error("Install the Cloudflare cf CLI and add it to PATH")

    ledger = ledger_path.open("a", encoding="utf-8")
    if save_cutoff:
        ledger.write(json.dumps({"legacy_cutoff_ns": legacy_cutoff}) + "\n")
        ledger.flush()
    t0 = time.monotonic()
    done = failed = bytes_done = 0
    rate_lock = threading.Lock()
    next_slot = time.monotonic()
    min_interval = (1.0 / args.rate) if args.rate > 0 else 0.0

    def pace():
        nonlocal next_slot
        if min_interval <= 0.0:
            return
        with rate_lock:
            now = time.monotonic()
            wait = next_slot - now
            if wait > 0:
                next_slot += min_interval
            else:
                next_slot = now + min_interval
                wait = 0.0
        if wait > 0:
            time.sleep(wait)

    def transfer_one(item):
        rel, path, size, mtime = item
        operation = "delete" if args.delete_list else "put"
        cmd = [cf, "-q", "r2", "objects", operation, rel, "--bucket-name", args.bucket]
        if args.delete_list:
            cmd.append("--force")
        else:
            cmd.extend(["--content-type", guess_content_type(rel), "--file", str(path)])
        last_err = ""
        for attempt in range(5):
            pace()
            res = subprocess.run(cmd, capture_output=True, text=True)
            if res.returncode == 0:
                return rel, size, mtime, None
            last_err = " ".join((res.stderr or res.stdout).split())
            time.sleep(3.0 * (2 ** attempt))
        return rel, size, mtime, last_err

    try:
        with ThreadPoolExecutor(max_workers=args.workers) as pool:
            futures = [pool.submit(transfer_one, item) for item in files]
            for idx, fut in enumerate(as_completed(futures), 1):
                rel, size, mtime, err = fut.result()
                if err is None:
                    done += 1
                    bytes_done += size
                    row = {"k": rel, "deleted": True} if args.delete_list else {"k": rel, "s": size, "mtime_ns": mtime}
                    ledger.write(json.dumps(row) + "\n")
                    if done % 20 == 0:
                        ledger.flush()
                else:
                    failed += 1
                    if failed <= 15:
                        print(f"  [warn] failed {rel}: {err[:180]}", flush=True)
                if idx % 200 == 0 or idx == len(files) or idx == 15:
                    dt = max(0.1, time.monotonic() - t0)
                    rate = done / dt
                    mb_s = bytes_done / (1024 * 1024) / dt
                    print(
                        f"  progress: {idx}/{len(files)} (ok={done}, failed={failed}, "
                        f"{bytes_done / (1024 ** 3):.2f}/{total_bytes / (1024 ** 3):.2f} GiB, "
                        f"{rate:.1f} files/s, {mb_s:.2f} MiB/s)",
                        flush=True,
                    )
    finally:
        ledger.flush()
        ledger.close()

    dt = max(0.1, time.monotonic() - t0)
    print(f"{action} finished in {dt:.1f}s: ok={done}, failed={failed}, processed={bytes_done / (1024 ** 3):.2f} GiB", flush=True)
    if failed:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
