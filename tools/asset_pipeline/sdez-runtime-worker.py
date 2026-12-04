#!/usr/bin/env python3
"""
SDEZ 1.65 AssetBundle 按需高速解包工作器

支持两种调用模式：
1. 常驻管道模式：`--server`，通过 stdin 接收 JSON 行请求并实时返回 JSON 结果（避免重复加载 Python / UnityPy，单次解包 ~20ms）。
2. 单次命令行模式：`sdez-runtime-worker.py <category> <name> <out_png_path>`
"""

from __future__ import annotations

import json
import os
import re
import sys
from pathlib import Path

import UnityPy


def _resolve_ab_root() -> Path:
    explicit = os.environ.get("SDEZ_AB_ROOT")
    if explicit:
        return Path(explicit)
    sdez_root = os.environ.get("SDEZ_ROOT")
    if sdez_root:
        return Path(sdez_root) / "AssetBundleImages"
    sinmai_data = os.environ.get("SDEZ_SINMAI_DATA")
    if sinmai_data:
        return Path(sinmai_data) / "StreamingAssets" / "A000" / "AssetBundleImages"
    return Path.cwd() / "sdez_assets" / "A000" / "AssetBundleImages"


AB_ROOT = _resolve_ab_root()

ALLOWED_CATEGORIES = {
    "jacket",
    "jacket_s",
    "icon",
    "nameplate",
    "frame",
    "frame_s",
    "chara",
    "partner",
    "map",
    "tabtitle",
    "scoreranking",
    "photoframe",
    "navichara",
}


def resolve_ab_file(category: str, name: str) -> Path | None:
    if category not in ALLOWED_CATEGORIES:
        return None
    if not re.fullmatch(r"[A-Za-z0-9._-]+", name):
        return None

    stem = name[:-4] if name.lower().endswith(".png") else name
    stem = stem[:-3] if stem.lower().endswith(".ab") else stem
    lower_stem = stem.lower()

    cat_dir = AB_ROOT / category
    if not cat_dir.is_dir():
        return None

    # 直接匹配同级目录
    direct = cat_dir / f"{lower_stem}.ab"
    if direct.is_file():
        return direct

    # jacket 支持 10000 取模规范化（DX 与宴谱复用标准曲绘 ID）
    if category in ("jacket", "jacket_s"):
        m = re.search(r"(\d+)", lower_stem)
        if m:
            raw_id = int(m.group(1))
            norm_id = raw_id % 10000
            suffix = "_s" if category == "jacket_s" else ""
            for cand_id in (raw_id, norm_id):
                cand = cat_dir / f"ui_jacket_{cand_id:06d}{suffix}.ab"
                if cand.is_file():
                    return cand

    # partner 兼容 ui_partner 与 ui_partnerresult
    if category == "partner":
        m = re.search(r"(\d+)", lower_stem)
        if m:
            pid = int(m.group(1))
            prefixes = (
                ("ui_partnerresult", "ui_partner")
                if lower_stem.startswith("ui_partnerresult_")
                else ("ui_partner", "ui_partnerresult")
            )
            for pfx in prefixes:
                cand = cat_dir / f"{pfx}_{pid:06d}.ab"
                if cand.is_file():
                    return cand

    # map 资产位于子目录 (map/sprite/bg/{id}/..., map/sprite/island/...)
    if category == "map":
        m = re.search(r"(\d+)", lower_stem)
        if m:
            mid = int(m.group(1))
            mid6 = f"{mid:06d}"
            bg_dir = cat_dir / "sprite" / "bg" / mid6
            spr_dir = cat_dir / "sprite" / mid6
            top_dir = cat_dir / mid6
            old_body = cat_dir / "sprite" / "island" / "old" / f"ui_chs_island_body_{mid6}.ab"
            if lower_stem.startswith("ui_runbg_"):
                candidates = [
                    bg_dir / "ui_runbg_01.ab",
                    cat_dir / "sprite" / "bg" / "000001" / "ui_runbg_01.ab",
                ]
            elif lower_stem.startswith("ui_island_icon_"):
                lock_cands = (
                    [
                        bg_dir / "ui_island_icon_lock.ab",
                        spr_dir / "ui_island_icon_lock.ab",
                        top_dir / "ui_island_icon_lock.ab",
                    ]
                    if lower_stem.startswith("ui_island_icon_lock_")
                    else []
                )
                candidates = [
                    *lock_cands,
                    bg_dir / "ui_island_icon.ab",
                    spr_dir / "ui_island_icon.ab",
                    top_dir / "ui_island_icon.ab",
                    bg_dir / "ui_island_body.ab",
                    old_body,
                    bg_dir / "ui_island.ab",
                    spr_dir / "ui_island.ab",
                    top_dir / "ui_island.ab",
                    bg_dir / "ui_islandcomp.ab",
                ]
            else:
                candidates = [
                    bg_dir / "ui_island.ab",
                    spr_dir / "ui_island.ab",
                    top_dir / "ui_island.ab",
                    bg_dir / "ui_islandcomp.ab",
                    spr_dir / "ui_islandcomp.ab",
                    top_dir / "ui_islandcomp.ab",
                    bg_dir / "ui_island_body.ab",
                    old_body,
                    bg_dir / "ui_island_icon.ab",
                ]
            for cand in candidates:
                if cand.is_file():
                    return cand
            isl_dir = cat_dir / "sprite" / "island" / f"ui_{mid6}"
            if isl_dir.is_dir():
                for pref in ("ui_chs_base.ab", "ui_chs_base_01.ab", "ui_chs_base01.ab"):
                    if (isl_dir / pref).is_file():
                        return isl_dir / pref
                abs_in_dir = sorted(isl_dir.glob("*.ab"))
                if abs_in_dir:
                    return abs_in_dir[0]
        # 兜底按名字匹配
        for found in cat_dir.rglob(f"{lower_stem}.ab"):
            if found.is_file():
                return found

    return None


def extract_ab_to_png(category: str, name: str, out_path: Path) -> tuple[bool, str]:
    if out_path.is_file() and out_path.stat().st_size > 0:
        return True, "cached"

    ab_path = resolve_ab_file(category, name)
    if ab_path is None:
        return False, f"not_found: {category}/{name}"

    try:
        env = UnityPy.load(str(ab_path))
        best_img = None
        best_area = -1
        for obj in env.objects:
            if obj.type.name == "Texture2D":
                tex = obj.read()
                img = tex.image
                area = img.width * img.height
                if area > best_area:
                    best_area = area
                    best_img = img
        if best_img is None:
            for obj in env.objects:
                if obj.type.name == "Sprite":
                    sp = obj.read()
                    img = sp.image
                    area = img.width * img.height
                    if area > best_area:
                        best_area = area
                        best_img = img
        if best_img is None:
            return False, f"no_texture_in_ab: {ab_path.name}"

        out_path.parent.mkdir(parents=True, exist_ok=True)
        tmp_path = out_path.with_name(f".{out_path.name}.{os.getpid()}.tmp")
        best_img.save(tmp_path, format="PNG")
        os.replace(tmp_path, out_path)
        return True, "extracted"
    except Exception as exc:
        return False, f"error: {exc}"


def run_server() -> None:
    for line in sys.stdin:
        line_s = line.strip()
        if not line_s:
            continue
        req_id = None
        try:
            req = json.loads(line_s)
            req_id = req.get("id")
            category = str(req.get("category", ""))
            name = str(req.get("name", ""))
            out = Path(str(req.get("out", "")))
            ok, msg = extract_ab_to_png(category, name, out)
            resp = {"id": req_id, "ok": ok, "message": msg, "out": str(out)}
        except Exception as exc:
            resp = {"id": req_id, "ok": False, "message": f"bad_request: {exc}"}
        sys.stdout.write(json.dumps(resp, ensure_ascii=False) + "\n")
        sys.stdout.flush()


def main() -> None:
    if len(sys.argv) >= 2 and sys.argv[1] == "--server":
        run_server()
        return

    if len(sys.argv) != 4:
        print("用法: sdez-runtime-worker.py <category> <name> <out_png_path> 或 --server", file=sys.stderr)
        sys.exit(2)

    ok, msg = extract_ab_to_png(sys.argv[1], sys.argv[2], Path(sys.argv[3]))
    if not ok:
        print(msg, file=sys.stderr)
        sys.exit(1)
    print(msg)


if __name__ == "__main__":
    main()
