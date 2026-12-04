"""CRI UTF table and preview readers used by the content catalog."""
import struct
from pathlib import Path
from typing import Any


def _parse_cri_utf(buf: bytes, offset: int = 0) -> list[dict[str, Any]]:
    if offset + 32 > len(buf) or buf[offset : offset + 4] != b"@UTF":
        return []
    base = offset + 8
    _unk, rows_off, str_off, data_off, _name_off, num_cols, row_width, num_rows = struct.unpack(
        ">HHIIIHHI", buf[base : base + 24]
    )

    def read_cstr(off: int) -> str:
        start = base + str_off + off
        end = buf.index(b"\x00", start)
        return buf[start:end].decode("utf-8", errors="replace")

    def read_val(ctype: int, cur: int) -> tuple[Any, int]:
        if ctype in (0, 1):
            return (struct.unpack(">b" if ctype == 1 else ">B", buf[cur : cur + 1])[0], cur + 1)
        if ctype in (2, 3):
            return (struct.unpack(">h" if ctype == 3 else ">H", buf[cur : cur + 2])[0], cur + 2)
        if ctype in (4, 5):
            return (struct.unpack(">i" if ctype == 5 else ">I", buf[cur : cur + 4])[0], cur + 4)
        if ctype in (6, 7):
            return (struct.unpack(">q" if ctype == 7 else ">Q", buf[cur : cur + 8])[0], cur + 8)
        if ctype == 8:
            return (struct.unpack(">f", buf[cur : cur + 4])[0], cur + 4)
        if ctype == 9:
            return (struct.unpack(">d", buf[cur : cur + 8])[0], cur + 8)
        if ctype == 10:
            off = struct.unpack(">I", buf[cur : cur + 4])[0]
            return (read_cstr(off), cur + 4)
        if ctype == 11:
            off, size = struct.unpack(">II", buf[cur : cur + 8])
            return (buf[base + data_off + off : base + data_off + off + size], cur + 8)
        return (None, cur)

    cur = base + 24
    cols: list[tuple[str, int, int, Any]] = []
    for _ in range(num_cols):
        flags = buf[cur]
        cur += 1
        cname_off = struct.unpack(">I", buf[cur : cur + 4])[0]
        cur += 4
        cname = read_cstr(cname_off)
        ctype = flags & 0x0F
        storage = flags & 0xF0
        default_val = None
        if storage == 0x30:
            default_val, cur = read_val(ctype, cur)
        cols.append((cname, ctype, storage, default_val))

    rows: list[dict[str, Any]] = []
    for row_idx in range(num_rows):
        rcur = base + rows_off + row_idx * row_width
        row: dict[str, Any] = {}
        for cname, ctype, storage, default_val in cols:
            if storage == 0x50:
                val, rcur = read_val(ctype, rcur)
                row[cname] = val
            elif storage == 0x30:
                row[cname] = default_val
            else:
                row[cname] = None
        rows.append(row)
    return rows


def extract_acb_preview_ms(acb_path: Path) -> tuple[int, int] | None:
    """解析 CRI ADX2 music*.acb 中的 Preview cue 试听起止毫秒（opcode 0x03e7 / 0x07d1）"""
    if not acb_path.is_file():
        return None
    try:
        buf = acb_path.read_bytes()
        root_rows = _parse_cri_utf(buf, 0)
        if not root_rows:
            return None
        r0 = root_rows[0]
        cues = _parse_cri_utf(r0.get("CueTable") or b"", 0)
        names = _parse_cri_utf(r0.get("CueNameTable") or b"", 0)
        seqs = _parse_cri_utf(r0.get("SequenceTable") or b"", 0)
        tracks = _parse_cri_utf(r0.get("TrackTable") or b"", 0)
        events = _parse_cri_utf(r0.get("TrackEventTable") or b"", 0)
        prev_cue_idx = next((n["CueIndex"] for n in names if n.get("CueName") == "Preview"), None)
        if prev_cue_idx is None or prev_cue_idx >= len(cues):
            return None
        seq_idx = cues[prev_cue_idx].get("ReferenceIndex")
        if seq_idx is None or seq_idx >= len(seqs):
            return None
        track_bytes = seqs[seq_idx].get("TrackIndex")
        if not isinstance(track_bytes, bytes) or len(track_bytes) < 2:
            return None
        tidx = struct.unpack(">H", track_bytes[:2])[0]
        if tidx >= len(tracks):
            return None
        ev_idx = tracks[tidx].get("EventIndex")
        if ev_idx is None or ev_idx >= len(events):
            return None
        cmd = events[ev_idx].get("Command")
        if not isinstance(cmd, bytes):
            return None
        pos = 0
        start_ms: int | None = None
        end_ms: int | None = None
        while pos + 3 <= len(cmd):
            op = struct.unpack(">H", cmd[pos : pos + 2])[0]
            sz = cmd[pos + 2]
            arg = cmd[pos + 3 : pos + 3 + sz]
            if op == 0x03E7 and sz == 4:
                start_ms = struct.unpack(">I", arg)[0]
            elif op == 0x07D1 and sz == 4:
                end_ms = struct.unpack(">I", arg)[0]
            pos += 3 + sz
        if start_ms is not None and end_ms is not None and end_ms > start_ms:
            return (start_ms, end_ms)
    except Exception:
        return None
    return None
