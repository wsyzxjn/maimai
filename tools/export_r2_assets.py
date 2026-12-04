#!/usr/bin/env python3
"""Export a resumable, static Cloudflare R2 / CDN asset tree.

Run with:
  uv run --no-project --with-requirements tools/content_server/requirements.txt --with Pillow --with Brotli \
    python -B tools/export_r2_assets.py --out /path/to/r2-dist --image-optimize --preview-bitrate 96k
"""
import argparse
import filecmp
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import zipfile
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor, as_completed
from pathlib import Path

import brotli

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "tools/content_server"))


_IMG_DECODER = None


def _init_img_worker(worker_path_str: str) -> None:
    from media import module as load_py_module
    global _IMG_DECODER
    mod = load_py_module(Path(worker_path_str))
    mod.resolve_ab_file = lambda category, resolved: Path(resolved)
    _IMG_DECODER = mod


def _export_one_image(job):
    key, src_str, dst_str = job
    dst = Path(dst_str)
    dst.parent.mkdir(parents=True, exist_ok=True)
    tmp = dst.with_suffix(".png.tmp")
    try:
        ok, message = _IMG_DECODER.extract_ab_to_png("", src_str, tmp)
        if not ok:
            if tmp.exists():
                tmp.unlink()
            return key, message
        os.replace(tmp, dst)
        return key, None
    except Exception as exc:
        if tmp.exists():
            tmp.unlink()
        return key, str(exc)


def copy_if_needed(src: Path, dst: Path) -> bool:
    if dst.is_file() and filecmp.cmp(src, dst, shallow=False):
        return False
    dst.parent.mkdir(parents=True, exist_ok=True)
    tmp = dst.with_suffix(dst.suffix + ".tmp")
    shutil.copyfile(src, tmp)
    os.replace(tmp, dst)
    return True


def write_json_atomic(dst: Path, data) -> None:
    write_bytes_atomic(dst, json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode())


def write_bytes_atomic(dst, data):
    if dst.exists() and dst.read_bytes() == data:
        return
    tmp = dst.with_suffix(dst.suffix + ".tmp")
    dst.parent.mkdir(parents=True, exist_ok=True)
    tmp.write_bytes(data)
    tmp.replace(dst)


def export_static_index(out, manifest):
    packs = out / "v1/packs"
    pack = packs / "tables-xml.pack"
    with zipfile.ZipFile(packs / "tables-xml.zip") as archive:
        names = sorted(info.filename for info in archive.infolist() if not info.is_dir())
        data = bytearray(struct.pack("<4sI", b"SMPK", len(names)))
        for name in names:
            key, xml = name.encode("utf-8"), archive.read(name)
            data.extend(struct.pack("<H", len(key)) + key + struct.pack("<I", len(xml)) + xml)
    write_bytes_atomic(pack, data)
    revision = manifest["revision"].removesuffix("-opt1") + "-opt1"
    manifest["archives"][pack.name] = dict(sha256=hashlib.sha256(data).hexdigest(), sizeBytes=len(data),
                                          count=len(names), url=f"/v1/packs/{pack.name}?v={revision}")
    compact = {k: manifest[k] for k in ("version", "apiVersion", "adapter", "capabilities", "songCount", "packs", "archives")}
    compact["revision"] = revision
    compact["charts"] = dict.fromkeys(manifest["charts"], 1)
    images = {}
    for key, entry in manifest["images"].items():
        if "width" in entry and "height" in entry:
            width, height = entry["width"], entry["height"]
        elif "w" in entry and "h" in entry:
            width, height = entry["w"], entry["h"]
        else:
            from PIL import Image
            jpg = out / "v1/image" / f"{key}.jpg"
            with Image.open(jpg if jpg.exists() else jpg.with_suffix(".png")) as image:
                width, height = image.size
        images[key] = {"w": width, "h": height}
    compact["images"] = images
    write_bytes_atomic(pack.with_suffix(".pack.br"), brotli.compress(data, quality=9))
    for path in (packs / "audio-cue-index.json", packs / "slide-table.zip"):
        write_bytes_atomic(path.with_suffix(path.suffix + ".br"), brotli.compress(path.read_bytes(), quality=9))
    index = out / "v1/manifest.json"
    write_json_atomic(index, compact)
    write_bytes_atomic(index.with_suffix(".json.br"), brotli.compress(index.read_bytes(), quality=9))


def optimize_image(path):
    from PIL import Image
    with Image.open(path) as img:
        rgba = img.convert("RGBA")
        opaque = rgba.getchannel("A").getextrema()[0] >= 250
        dest = path.with_suffix(".jpg") if opaque else path
        tmp = dest.with_suffix(dest.suffix + ".tmp")
        try:
            if opaque:
                rgba.convert("RGB").save(tmp, "JPEG", quality=82, optimize=True, progressive=False)
            else:
                palette = img if img.mode == "P" else rgba.quantize(colors=256, method=Image.Quantize.FASTOCTREE,
                                                                     dither=Image.Dither.FLOYDSTEINBERG)
                palette.save(tmp, "PNG", optimize=True)
            if tmp.stat().st_size >= path.stat().st_size:
                return None
            with Image.open(tmp) as check:
                check.load()
                if check.size != img.size or check.format != ("JPEG" if opaque else "PNG"):
                    raise ValueError(f"Invalid encoded image: {path}")
            tmp.replace(dest)
            return path if opaque else None
        finally:
            tmp.unlink(missing_ok=True)


def encode_preview(src, dst, bitrate):
    subprocess.run(["ffmpeg", "-loglevel", "error", "-nostdin", "-y", "-i", src, "-vn", "-c:a", "libmp3lame",
                    "-b:a", bitrate, "-ar", "44100", "-f", "mp3", dst], check=True)


def optimize_preview(path, bitrate):
    probe = subprocess.check_output(["ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries",
                                     "stream=bit_rate", "-of", "csv=p=0", path], text=True)
    if int(probe.strip()) <= int(bitrate[:-1]) * 1000:
        return
    tmp = path.with_suffix(".mp3.tmp")
    try:
        encode_preview(path, tmp, bitrate)
        if 0 < tmp.stat().st_size < path.stat().st_size:
            tmp.replace(path)
    finally:
        tmp.unlink(missing_ok=True)


def optimize_media(out, args):
    if args.image_optimize and not args.skip_images:
        images = sorted((out / "v1/image").rglob("*.png"))
        obsolete = out / ".r2-obsolete-keys.txt"
        recorded = set(obsolete.read_text().splitlines()) if obsolete.exists() else set()
        with ProcessPoolExecutor(args.workers) as pool, obsolete.open("a", encoding="utf-8") as log:
            for i, old in enumerate(pool.map(optimize_image, images, chunksize=8), 1):
                if old:
                    key = old.relative_to(out).as_posix()
                    if key not in recorded:
                        log.write(key + "\n")
                        log.flush()
                        recorded.add(key)
                    old.unlink()
                if i % 1000 == 0 or i == len(images):
                    print(f"Images processed: {i}/{len(images)}", flush=True)
    if args.preview_bitrate and not args.skip_audio:
        previews = sorted((out / "v1/audio").glob("music*/1.mp3"))
        with ThreadPoolExecutor(args.workers) as pool:
            jobs = [pool.submit(optimize_preview, p, args.preview_bitrate) for p in previews]
            for i, job in enumerate(as_completed(jobs), 1):
                job.result()
                if i % 200 == 0 or i == len(jobs):
                    print(f"Previews processed: {i}/{len(jobs)}", flush=True)


def export_webgl(web_root: Path, out: Path) -> int:
    if not web_root.is_dir():
        print(f"[warn] WebGL root not found ({web_root}); skipping WebGL static copy.", flush=True)
        return 0
    copied = 0
    for src in web_root.rglob("*"):
        if not src.is_file():
            continue
        rel = src.relative_to(web_root)
        if copy_if_needed(src, out / rel):
            copied += 1
    return copied


def default_cache_dir() -> Path:
    if os.environ.get("MAIMAI_SERVER_CACHE"):
        return Path(os.environ["MAIMAI_SERVER_CACHE"])
    if os.environ.get("XDG_CACHE_HOME"):
        return Path(os.environ["XDG_CACHE_HOME"]) / "maimai/content-server"
    if sys.platform == "darwin":
        return Path.home() / "Library/Caches/maimai/content-server"
    return Path.home() / ".cache/maimai/content-server"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True, help="Output directory ready to upload to R2 / object storage")
    parser.add_argument("--data-root", type=Path, default=os.environ.get("MAIMAI_DATA_ROOT"))
    parser.add_argument("--option-root", type=Path)
    parser.add_argument("--web-root", type=Path, default=REPO / "Builds/WebGL")
    parser.add_argument("--asset-pipeline", type=Path, default=REPO / "tools/asset_pipeline")
    parser.add_argument("--cache-dir", type=Path, default=default_cache_dir())
    parser.add_argument("--audio-format", choices=("mp3", "ogg"), default="mp3")
    parser.add_argument("--audio-bitrate", default="192k", help="Target bitrate for audio transcoding (default: 192k)")
    parser.add_argument("--workers", type=int, default=max(2, (os.cpu_count() or 4) // 2))
    parser.add_argument("--songs-limit", type=int, default=0, help="Limit music banks exported (0 = all)")
    parser.add_argument("--optimize-existing", action="store_true", help="Optimize the exported v1 tree without accessing WebGL or the SDEZ catalog")
    parser.add_argument("--image-optimize", action="store_true", help="Use baseline JPEG or PNG8 when smaller")
    parser.add_argument("--preview-bitrate", metavar="96k", help="Target MP3 bitrate for music cue 1 only")
    parser.add_argument("--skip-images", action="store_true")
    parser.add_argument("--skip-audio", action="store_true")
    args = parser.parse_args()

    if not args.optimize_existing and not args.data_root:
        parser.error("Pass --data-root PATH or set MAIMAI_DATA_ROOT to StreamingAssets")
    if args.preview_bitrate and (not re.fullmatch(r"[1-9]\d*k", args.preview_bitrate) or args.audio_format != "mp3"):
        parser.error("--preview-bitrate requires MP3 and a bitrate such as 96k")
    t0 = time.monotonic()
    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=True)

    if args.optimize_existing:
        manifest = json.loads((out / "v1/manifest.json").read_bytes())
        optimize_media(out, args)
        export_static_index(out, manifest)
        return

    from catalog import Catalog
    from media import audio as convert_audio

    print(f"[1/5] Copying WebGL build from {args.web_root} ...", flush=True)
    web_copied = export_webgl(args.web_root, out)
    print(f"      WebGL files updated: {web_copied}", flush=True)

    print(f"[2/5] Loading SDEZ catalog from {args.data_root} ...", flush=True)
    catalog = Catalog(
        args.data_root.resolve(),
        (args.option_root or args.data_root / "opt").resolve(),
        args.asset_pipeline.resolve(),
        args.cache_dir.resolve(),
        None,
    )

    manifest = json.loads(catalog.manifest.read_bytes())
    manifest.update(
        apiVersion="1.0",
        adapter="static-r2",
        capabilities=["packs", "chart", "audio", "image"],
        songCount=len(catalog.music_xml),
    )
    write_json_atomic(
        out / "v1/health.json",
        {
            "ok": True,
            "apiVersion": "1.0",
            "adapter": "static-r2",
            "version": catalog.version,
            "capabilities": ["packs", "chart", "audio", "image"],
        },
    )
    for pack_name, pack_path in catalog.archives.items():
        copy_if_needed(pack_path, out / "v1/packs" / pack_name)

    print(f"[3/5] Exporting {len(catalog.charts)} charts (.ma2) ...", flush=True)
    charts_copied = 0
    for key, asset in catalog.charts.items():
        music_id, _, diff = key.partition("_")
        dst = out / "v1/chart" / music_id / f"{diff}.ma2"
        if copy_if_needed(asset.path, dst):
            charts_copied += 1
    print(f"      Charts copied/updated: {charts_copied}", flush=True)

    if not args.skip_images:
        image_items = sorted(catalog.images.files.items())
        pending_images = []
        skipped = 0
        for key, asset in image_items:
            dst = out / "v1/image" / f"{key}.png"
            if (dst.is_file() and dst.stat().st_size > 0) or (args.image_optimize and dst.with_suffix(".jpg").is_file()):
                skipped += 1
                continue
            pending_images.append((key, str(asset.path), str(dst)))
        print(
            f"[4/5] Exporting {len(pending_images)} pending PNG images (skipped={skipped}, workers={args.workers}) ...",
            flush=True,
        )
        done = failed = 0
        if pending_images:
            worker_script = str((args.asset_pipeline.resolve() / "sdez-runtime-worker.py"))
            with ProcessPoolExecutor(
                max_workers=args.workers,
                initializer=_init_img_worker,
                initargs=(worker_script,),
            ) as pool:
                for idx, (key, err) in enumerate(pool.map(_export_one_image, pending_images, chunksize=16), 1):
                    if err is None:
                        done += 1
                    else:
                        failed += 1
                        if failed <= 10:
                            print(f"      [warn] image {key}: {err}", flush=True)
                    if idx % 1000 == 0 or idx == len(pending_images):
                        print(
                            f"      images progress: {idx + skipped}/{len(image_items)} (new={done}, skipped={skipped}, failed={failed})",
                            flush=True,
                        )
        print(f"      Images done: new={done}, skipped={skipped}, failed={failed}", flush=True)
    else:
        print("[4/5] Skipping images (--skip-images)", flush=True)

    if not args.skip_audio:
        music_banks = sorted(b for b in catalog.cues if b.startswith("music"))
        if args.songs_limit > 0:
            music_banks = music_banks[: args.songs_limit]
        system_banks = [b for b in ("mai2cue", "voice_000001", "voice_partner_000001") if b in catalog.cues]
        selected_banks = system_banks + music_banks
        jobs = []
        for bank in selected_banks:
            acb = catalog.banks[bank]
            awb = catalog.awbs.get(bank)
            for cue_id, cue in catalog.cues[bank].items():
                # Preserve original bank folder casing used by SDEZ requests (e.g. Mai2Cue, Voice_000001, music000125)
                dst = out / "v1/audio" / acb.path.stem / f"{cue_id}.{args.audio_format}"
                if dst.is_file() and dst.stat().st_size > 0:
                    continue
                src = awb.path if cue["source"] == "awb" and awb else acb.path
                jobs.append((acb.path.stem, cue_id, src, cue, dst, acb.path, awb.path if awb else None))

        print(
            f"[5/5] Exporting {len(jobs)} pending audio cues across {len(selected_banks)} banks "
            f"({args.audio_format} @ {args.audio_bitrate}, workers={args.workers}) ...",
            flush=True,
        )
        done = failed = 0

        def run_job(job):
            bank_name, cue_id, src, cue, dst, acb_path, awb_path = job
            dst.parent.mkdir(parents=True, exist_ok=True)
            with tempfile.TemporaryDirectory(dir=dst.parent) as tmp_dir:
                tmp_out = Path(tmp_dir) / f"out.{args.audio_format}"
                if args.preview_bitrate and bank_name.lower().startswith("music") and str(cue_id) == "1":
                    wav = tmp_out.with_name("preview.wav")
                    convert_audio(src, cue, wav, acb_path, awb_path)
                    encode_preview(wav, tmp_out, args.preview_bitrate)
                else:
                    convert_audio(src, cue, tmp_out, acb_path, awb_path, bitrate=args.audio_bitrate)
                os.replace(tmp_out, dst)
            return bank_name, cue_id

        with ThreadPoolExecutor(max_workers=args.workers) as pool:
            futures = [pool.submit(run_job, job) for job in jobs]
            for idx, fut in enumerate(as_completed(futures), 1):
                try:
                    fut.result()
                    done += 1
                except Exception as exc:
                    failed += 1
                    if failed <= 10:
                        print(f"      [warn] audio job failed: {exc}", flush=True)
                if idx % 100 == 0 or idx == len(jobs):
                    print(f"      audio progress: {idx}/{len(jobs)} (ok={done}, failed={failed})", flush=True)
    else:
        print("[5/5] Skipping audio (--skip-audio)", flush=True)

    optimize_media(out, args)
    export_static_index(out, manifest)

    total_bytes = sum(p.stat().st_size for p in out.rglob("*") if p.is_file())
    elapsed = time.monotonic() - t0
    print(f"\nExport complete in {elapsed:.1f}s -> {out} ({total_bytes / (1024 ** 3):.2f} GiB)", flush=True)



if __name__ == "__main__":
    main()
