#!/usr/bin/env python3
"""Automated SDEZ Sinmai_Data -> Unity 6 project importer and upgrader.

Reconstructs the Unity project from a SDEZ release's `Sinmai_Data` directory
while preserving cross-platform overlays (`Assets/CrossPlatform/` and
`Assets/Editor/`), omitting the 68GB+ runtime data (`A000`/`A100`/`Table`),
and applying deterministic Unity 6 compatibility fixes.
"""

from __future__ import annotations

import argparse
import collections
import json
import os
import re
import shutil
import socket
import struct
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import zlib
from pathlib import Path

from unity_editor import default_editor

try:
    import TypeTreeGeneratorAPI
    import UnityPy
    import yaml
    from Crypto.Hash import MD4
    from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator
except ImportError as exc:
    raise SystemExit(f"Missing import dependency ({exc}). Run python3 -m pip install -r tools/import_requirements.txt")


PROTECTED_ASSET_TOP_ENTRIES = {
    "CrossPlatform",
    "CrossPlatform.meta",
    "Editor",
    "Editor.meta",
    "WebGLTemplates",
    "WebGLTemplates.meta",
    ".DS_Store",
}

REDUNDANT_MANAGED_PLUGINS = {
    "Unity.TextMeshPro.dll",
    "UnityEngine.UI.dll",
    "UnityEngine.Timeline.dll",
    "I18N.dll",
    "AMDaemon.NET.dll",
    "I18N.CJK.dll",
    "Mono.Posix.dll",
    "Unity.Analytics.DataPrivacy.dll",
}

LIGHTWEIGHT_STREAMING_CONFIGS = (
    "RomConfig.xml",
    "SupportConfig.xml",
)

TIMELINE_LEGACY_GUID = "f70555f144d8491a825f0804e09c671c"
DANGLING_CLIP_GUID = "0000000deadbeef15deadf00d0000000"

ASSET_TEXT_SUFFIXES = (
    ".prefab",
    ".asset",
    ".unity",
    ".anim",
    ".controller",
    ".mat",
    ".playable",
)


BLUR_SHADER_FRAG_REPLACEMENT = """\t\t\tfout frag(v2f inp)
\t\t\t{
                fout o;
                float2 uv = inp.texcoord.xy / inp.texcoord.w;
                float radius = _BlurIntensity * 0.01;
                float4 sum = 0;
                for (int x = -4; x <= 4; x++) {
                    for (int y = -4; y <= 4; y++) {
                        sum += tex2D(_GrabTexture, uv + float2(x, y) * (0.25 * radius));
                    }
                }
                o.sv_target = sum / 81.0;
                return o;
\t\t\t}"""

LAKE_SURFACE_VORONOI_REPLACEMENT = """                float2 vor1 = float2(8.0, 8.0);
                for (int vy1 = -1; vy1 <= 1; vy1++) {
                    for (int vx1 = -1; vx1 <= 1; vx1++) {
                        float2 offset = float2(vx1, vy1);
                        float2 cell = tmp5.xy + offset;
                        float2 rnd = frac(sin(float2(dot(cell, float2(127.1, 311.7)), dot(cell, float2(269.5, 183.3)))) * 43758.546875);
                        rnd = sin(rnd * 6.2831 + tmp0.zz) * 0.5 + 0.5;
                        float2 diff = rnd + offset - tmp4.xy;
                        float dist = dot(diff, diff) * 0.5;
                        if (dist < vor1.x) {
                            vor1.y = vor1.x;
                            vor1.x = dist;
                        } else if (dist < vor1.y) {
                            vor1.y = dist;
                        }
                    }
                }
                tmp0.xy = vor1;
                tmp0.x = tmp0.x + tmp0.y;
                tmp0.x = tmp0.x * 0.5 + -0.22;
                tmp0.x = saturate(tmp0.x * 1.282051);
                tmp0.y = tmp0.x * -2.0 + 3.0;
                tmp0.x = tmp0.x * tmp0.x;
                tmp0.x = tmp0.x * tmp0.y;
                float2 vor2 = float2(8.0, 8.0);
                for (int vy2 = -1; vy2 <= 1; vy2++) {
                    for (int vx2 = -1; vx2 <= 1; vx2++) {
                        float2 offset = float2(vx2, vy2);
                        float2 cell = tmp5.zw + offset;
                        float2 rnd = frac(sin(float2(dot(cell, float2(127.1, 311.7)), dot(cell, float2(269.5, 183.3)))) * 43758.546875);
                        rnd = sin(rnd * 6.2831 + tmp0.zz) * 0.5 + 0.5;
                        float2 diff = rnd + offset - tmp4.zw;
                        float dist = dot(diff, diff) * 0.5;
                        if (dist < vor2.x) {
                            vor2.y = vor2.x;
                            vor2.x = dist;
                        } else if (dist < vor2.y) {
                            vor2.y = dist;
                        }
                    }
                }
                tmp0.yw = vor2;"""


def log(message: str) -> None:
    print(f"[import_sdez] {message}", flush=True)


def read_meta_guid(meta_path: Path) -> str:
    match = re.search(r"^guid:\s*([a-f0-9]{32})", meta_path.read_text(encoding="utf-8", errors="ignore"), re.M)
    if not match:
        raise ValueError(f"Could not find guid in {meta_path}")
    return match.group(1)


def compute_script_file_id(namespace_name: str, type_name: str) -> int:
    digest = MD4.new(b"s\0\0\0" + (namespace_name + type_name).encode("utf-8")).digest()
    return int.from_bytes(digest[:4], "little", signed=True)


def detect_source_unity_version(source_dir: Path) -> str:
    ggm = source_dir / "globalgamemanagers"
    if not ggm.is_file():
        raise FileNotFoundError(f"Missing globalgamemanagers in {source_dir}")
    env = UnityPy.load(str(ggm))
    for loaded in env.files.values():
        version = getattr(loaded, "unity_version", None)
        if version:
            return str(version)
    raise RuntimeError(f"Could not detect Unity version from {ggm}")


def unity_builtin_packages_dir(unity_editor: Path) -> Path:
    editor_dir = unity_editor.resolve().parent
    resources = editor_dir.parent / "Resources" if sys.platform == "darwin" else editor_dir / "Data/Resources"
    packages_dir = resources / "PackageManager" / "BuiltInPackages"
    if not packages_dir.is_dir():
        raise FileNotFoundError(f"Unity BuiltInPackages directory not found: {packages_dir}")
    return packages_dir


def find_free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def stage_sinmai_data(source_dir: Path, stage_dir: Path) -> Path:
    staged = stage_dir / "Sinmai_Data"
    staged.mkdir(parents=True, exist_ok=True)
    skipped = {"StreamingAssets", "Plugins", ".DS_Store"}
    for entry in sorted(source_dir.iterdir()):
        if entry.name in skipped:
            continue
        link_path = staged / entry.name
        if link_path.exists() or link_path.is_symlink():
            link_path.unlink()
        link_path.symlink_to(entry.resolve(), target_is_directory=entry.is_dir())
    return staged


def http_request(url: str, form_data: dict[str, str] | None = None, timeout: float = 1800.0) -> tuple[int, bytes]:
    data = None
    headers = {}
    if form_data is not None:
        data = urllib.parse.urlencode(form_data).encode("utf-8")
        headers["Content-Type"] = "application/x-www-form-urlencoded"
    req = urllib.request.Request(url, data=data, headers=headers)
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return resp.status, resp.read()


def wait_for_server(base_url: str, proc: subprocess.Popen[bytes], timeout_seconds: float = 45.0) -> None:
    deadline = time.monotonic() + timeout_seconds
    while time.monotonic() < deadline:
        if proc.poll() is not None:
            raise RuntimeError(f"AssetRipper exited prematurely with code {proc.returncode}")
        try:
            status, _ = http_request(base_url + "/", timeout=2.0)
            if status == 200:
                return
        except (urllib.error.URLError, TimeoutError, ConnectionError, OSError):
            time.sleep(0.3)
    raise TimeoutError(f"Timed out waiting for AssetRipper at {base_url}")


def run_asset_ripper(asset_ripper: Path, staged_sinmai_data: Path, rip_output_dir: Path, log_path: Path) -> Path:
    port = find_free_port()
    base_url = f"http://127.0.0.1:{port}"
    rip_output_dir.mkdir(parents=True, exist_ok=True)

    cmd = [
        str(asset_ripper),
        "--launch-browser",
        "false",
        "--port",
        str(port),
        "--log",
        "true",
        "--log-path",
        str(log_path),
    ]
    log(f"Starting AssetRipper on {base_url}")
    proc = subprocess.Popen(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        wait_for_server(base_url, proc)

        settings = {
            "BundledAssetsExportMode": "DirectExport",
            "ScriptContentLevel": "Level2",
            "AudioExportFormat": "Default",
            "ImageExportFormat": "Png",
            "LightmapTextureExportFormat": "Yaml",
            "SpriteExportMode": "Yaml",
            "ShaderExportMode": "Decompile",
            "TextExportMode": "Parse",
            "ScriptLanguageVersion": "AutoSafe",
            "ScriptExportMode": "Hybrid",
            "IgnoreStreamingAssets": "true",
            "DefaultVersion": "0.0.0a0",
            "TargetVersion": "0.0.0a0",
        }
        log("Updating AssetRipper settings (ShaderExportMode=Decompile, IgnoreStreamingAssets=true)")
        http_request(base_url + "/Settings/Update", settings, timeout=60.0)

        log(f"Loading folder into AssetRipper: {staged_sinmai_data}")
        http_request(base_url + "/LoadFolder", {"Path": str(staged_sinmai_data)}, timeout=600.0)

        log(f"Exporting Unity project to: {rip_output_dir}")
        http_request(base_url + "/Export/UnityProject", {"Path": str(rip_output_dir)}, timeout=1800.0)
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait(timeout=5)

    exported_project = rip_output_dir / "ExportedProject"
    if not (exported_project / "Assets").is_dir():
        raise RuntimeError(f"AssetRipper export did not produce {exported_project / 'Assets'}; see {log_path}")
    return exported_project


def remove_path(target: Path) -> None:
    if target.is_symlink() or target.is_file():
        target.unlink()
    elif target.is_dir():
        shutil.rmtree(target)


def sync_exported_project(exported_project: Path, project_dir: Path) -> None:
    assets_dir = project_dir / "Assets"
    assets_dir.mkdir(parents=True, exist_ok=True)

    log("Cleaning previous imported directories in Assets/ (preserving Assets/CrossPlatform/ and Assets/Editor/)")
    for entry in list(assets_dir.iterdir()):
        if entry.name in PROTECTED_ASSET_TOP_ENTRIES:
            continue
        remove_path(entry)

    stale_amp = assets_dir / "Editor" / "amp_shader_functions"
    if stale_amp.exists():
        remove_path(stale_amp)
    stale_amp_meta = assets_dir / "Editor" / "amp_shader_functions.meta"
    if stale_amp_meta.exists():
        remove_path(stale_amp_meta)

    exported_assets = exported_project / "Assets"
    log("Copying exported Assets/ into project")
    for entry in sorted(exported_assets.iterdir()):
        if entry.name in PROTECTED_ASSET_TOP_ENTRIES:
            log(f"Skipping protected overlay path from export: Assets/{entry.name}")
            continue
        dest = assets_dir / entry.name
        if entry.is_dir():
            shutil.copytree(entry, dest)
        else:
            shutil.copy2(entry, dest)


    # These two settings contain references to GUIDs assigned by this export.
    for name in ("EditorBuildSettings.asset", "GraphicsSettings.asset"):
        shutil.copy2(exported_project / "ProjectSettings" / name, project_dir / "ProjectSettings" / name)


def restore_playback_settings(project_dir: Path) -> None:
    initializer = project_dir / "Assets/Resources/cri/CriWareLibraryInitializer.prefab"
    text = initializer.read_text()
    match = re.search(r"(?m)^(  decrypterConfig:\n    key: )(\d+)$", text)
    if not match:
        raise ValueError(f"Missing CRI playback settings in {initializer}")
    generated = project_dir / "Assets/CrossPlatform/Media/SdezPlaybackSettings.g.cs"
    generated.write_text("namespace Maimai.CrossPlatform.Media { internal static class SdezPlaybackSettings { "
                         f"internal const ulong Key = {int(match[2])}UL; }} }}\n")



def remove_legacy_prefab_components(exported_project: Path, project_dir: Path) -> None:
    # AssetRipper assigns fresh GUIDs and local fileIDs on each export.
    scripts = exported_project / "Assets/Plugins/Assembly-CSharp-firstpass"
    script_refs = {"{fileID: 0}"}
    for name in ("CriWareInitializer", "CriWareErrorHandler"):
        guid = read_meta_guid(scripts / (name + ".cs.meta"))
        script_refs.add(f"{{fileID: 11500000, guid: {guid}, type: 3}}")
    document = re.compile(r"(?ms)^--- !u!114 &(\d+)\nMonoBehaviour:\n.*?(?=^--- !u!|\Z)")
    count = 0
    for prefab in (project_dir / "Assets/Resources").rglob("*.prefab"):
        text = prefab.read_text()
        removed = set()
        def keep_component(match):
            script = re.search(r"(?m)^  m_Script: (.+)$", match[0])
            if script and script[1] in script_refs:
                removed.add(match[1])
                return ""
            return match[0]
        updated = document.sub(keep_component, text)
        if removed:
            refs = "|".join(removed)
            updated, deleted = re.subn(rf"(?m)^  - component: \{{fileID: (?:{refs})\}}\n", "", updated)
            if deleted != len(removed):
                raise ValueError(f"Unmatched prefab component references in {prefab}")
            prefab.write_text(updated)
            count += deleted
    log(f"Removed {count} null or legacy CRI prefab components")


def configure_plugins(exported_project: Path, project_dir: Path) -> dict[str, str]:
    """Configure Assets/Plugins/ and return legacy GUIDs for TMP/UGUI/Timeline DLLs."""
    legacy_dll_guids: dict[str, str] = {}
    exported_plugins = exported_project / "Assets" / "Plugins"
    for dll_name in ("Unity.TextMeshPro", "UnityEngine.UI", "UnityEngine.Timeline"):
        meta = exported_plugins / f"{dll_name}.dll.meta"
        if meta.is_file():
            legacy_dll_guids[dll_name] = read_meta_guid(meta)

    plugins_dir = project_dir / "Assets" / "Plugins"
    plugins_dir.mkdir(parents=True, exist_ok=True)

    removed = []
    for dll_name in sorted(REDUNDANT_MANAGED_PLUGINS):
        dll_path = plugins_dir / dll_name
        meta_path = plugins_dir / f"{dll_name}.meta"
        if dll_path.exists():
            dll_path.unlink()
            removed.append(dll_name)
        if meta_path.exists():
            meta_path.unlink()
    log(f"Removed redundant managed plugins: {', '.join(removed) if removed else 'none'}")

    # The overlay supplies the AMDaemon, Win32 and media implementations.
    for entry in ("Assembly-CSharp-firstpass", "x86_64"):
        remove_path(plugins_dir / entry)
        remove_path(plugins_dir / (entry + ".meta"))
    return legacy_dll_guids


def setup_lightweight_streaming_assets(source_dir: Path, project_dir: Path, copy_configs: bool) -> list[str]:
    streaming_dst = project_dir / "Assets" / "StreamingAssets"
    streaming_dst.mkdir(parents=True, exist_ok=True)
    copied: list[str] = []
    if copy_configs:
        streaming_src = source_dir / "StreamingAssets"
        for filename in LIGHTWEIGHT_STREAMING_CONFIGS:
            src_file = streaming_src / filename
            shutil.copy2(src_file, streaming_dst / filename)
            copied.append(filename)
    log(
        "Configured lightweight Assets/StreamingAssets/ "
        f"(copied configs: {', '.join(copied) if copied else 'none'}; A000/A100/Table excluded)"
    )
    return copied


def build_package_script_map(package_runtime_dir: Path) -> dict[int, str]:
    mapping: dict[int, str] = {}
    for cs_path in package_runtime_dir.rglob("*.cs"):
        meta_path = Path(f"{cs_path}.meta")
        if not meta_path.is_file():
            continue
        source = cs_path.read_text(encoding="utf-8-sig", errors="ignore")
        ns_match = re.search(r"^\s*namespace\s+([\w.]+)", source, re.M)
        if not ns_match:
            continue
        if not re.search(r"\b(?:class|struct)\s+" + re.escape(cs_path.stem) + r"\b", source):
            continue
        file_id = compute_script_file_id(ns_match.group(1), cs_path.stem)
        mapping[file_id] = read_meta_guid(meta_path)
    return mapping


def remap_package_script_references(
    project_dir: Path,
    builtin_packages: Path,
    legacy_dll_guids: dict[str, str],
) -> tuple[collections.Counter[str], collections.Counter[tuple[str, int]]]:
    mapping: dict[tuple[str, int], str] = {}
    guid_to_label: dict[str, str] = {}

    ugui_runtime = builtin_packages / "com.unity.ugui" / "Runtime"
    for subfolder, dll_name in (("TMP", "Unity.TextMeshPro"), ("UGUI", "UnityEngine.UI")):
        old_guid = legacy_dll_guids.get(dll_name)
        if not old_guid:
            continue
        guid_to_label[old_guid] = dll_name
        for file_id, new_guid in build_package_script_map(ugui_runtime / subfolder).items():
            mapping[(old_guid, file_id)] = new_guid

    timeline_runtime = builtin_packages / "com.unity.timeline" / "Runtime"
    timeline_map = build_package_script_map(timeline_runtime)
    timeline_guids = {TIMELINE_LEGACY_GUID}
    if "UnityEngine.Timeline" in legacy_dll_guids:
        timeline_guids.add(legacy_dll_guids["UnityEngine.Timeline"])
    for old_guid in timeline_guids:
        guid_to_label[old_guid] = "UnityEngine.Timeline"
        for file_id, new_guid in timeline_map.items():
            mapping[(old_guid, file_id)] = new_guid

    pattern = re.compile(
        rb"fileID: (-?\d+), guid: ("
        + b"|".join(re.escape(g).encode("ascii") for g in sorted(guid_to_label))
        + rb"), type: 3"
    )

    counts: collections.Counter[str] = collections.Counter()
    unresolved: collections.Counter[tuple[str, int]] = collections.Counter()

    def replace_match(match: re.Match[bytes]) -> bytes:
        file_id = int(match.group(1))
        old_guid = match.group(2).decode("ascii")
        new_guid = mapping.get((old_guid, file_id))
        if new_guid is None:
            unresolved[(guid_to_label[old_guid], file_id)] += 1
            return match.group(0)
        counts[guid_to_label[old_guid]] += 1
        return f"fileID: 11500000, guid: {new_guid}, type: 3".encode("ascii")

    assets_dir = project_dir / "Assets"
    for top in sorted(assets_dir.iterdir()):
        if not top.is_dir() or top.name in ("StreamingAssets", "Plugins", "Scripts", "CrossPlatform", "Editor"):
            continue
        for asset_path in top.rglob("*"):
            if asset_path.suffix not in ASSET_TEXT_SUFFIXES:
                continue
            src = asset_path.read_bytes()
            dst = pattern.sub(replace_match, src)
            if dst != src:
                asset_path.write_bytes(dst)

    log(f"Remapped script references: {dict(counts)} (unresolved: {dict(unresolved)})")
    return counts, unresolved


def _yaml_scalar(value: object) -> str:
    if isinstance(value, bool):
        return "1" if value else "0"
    if isinstance(value, (int, float)):
        return str(value)
    if isinstance(value, str):
        return json.dumps(value, ensure_ascii=False)
    return str(value)


def _deserialize_clip_fields_binary(cls_name: str, data: bytes) -> tuple[str, str] | None:
    """Exact binary decoder for known SDEZ PlayableAsset subclasses."""
    known = {
        "TimeControlAsset",
        "SePlayableAsset",
        "SeLoopPlayableAsset",
        "VoicePlayableAsset",
        "TextCommentPlayableAsset",
        "MultiImagePlayableAsset",
    }
    if cls_name not in known:
        return None

    pos = 28

    def read_i32() -> int:
        nonlocal pos
        (val,) = struct.unpack_from("<i", data, pos)
        pos += 4
        return val

    def read_str() -> str:
        nonlocal pos
        length = read_i32()
        val = data[pos : pos + length].decode("utf-8")
        pos = (pos + length + 3) & ~3
        return val

    def read_pptr() -> str:
        nonlocal pos
        file_id, path_id = struct.unpack_from("<iq", data, pos)
        pos += 12
        if file_id != 0 or path_id != 0:
            raise ValueError(f"Unexpected non-null PPtr ({file_id}, {path_id}) in {cls_name}")
        return "{fileID: 0}"

    def read_exposed(key: str) -> str:
        exposed_name = read_i32()
        default_val = read_pptr()
        return f"  {key}:\n    exposedName: {exposed_name}\n    defaultValue: {default_val}\n"

    asset_name = read_str()
    extras = ""
    if cls_name == "TimeControlAsset":
        extras = read_exposed("Target") + f"  TargetObject: {read_pptr()}\n"
    else:
        extras = read_exposed("Monitor")
        if cls_name in ("SePlayableAsset", "SeLoopPlayableAsset", "VoicePlayableAsset"):
            monitor_index = read_i32()
            cue_code = read_str()
            extras += f"  MonitorIndex: {monitor_index}\n  CueCode: {json.dumps(cue_code, ensure_ascii=False)}\n"
            if cls_name == "VoicePlayableAsset":
                extras += f"  IsPartnerVoice: {read_i32()}\n"
        elif cls_name == "TextCommentPlayableAsset":
            extras += read_exposed("text") + f"  MessageID: {json.dumps(read_str(), ensure_ascii=False)}\n"
        elif cls_name == "MultiImagePlayableAsset":
            extras += read_exposed("image") + f"  index: {read_i32()}\n"

    if pos != len(data):
        raise ValueError(f"Binary size mismatch for {cls_name}: consumed {pos} != {len(data)}")
    return asset_name, extras


def _serialize_typetree_extras(tree: dict[str, object]) -> tuple[str, str]:
    """Fallback YAML serializer for any newly introduced PlayableAsset subclass."""
    standard_keys = {"m_GameObject", "m_Enabled", "m_Script", "m_Name"}
    asset_name = str(tree.get("m_Name") or "")
    lines: list[str] = []
    for key, val in tree.items():
        if key in standard_keys:
            continue
        if isinstance(val, dict):
            if "m_FileID" in val and "m_PathID" in val:
                lines.append(f"  {key}: {{fileID: 0}}")
            elif "exposedName" in val:
                lines.append(f"  {key}:")
                lines.append(f"    exposedName: {_yaml_scalar(val['exposedName'])}")
                lines.append("    defaultValue: {fileID: 0}")
            else:
                dumped = yaml.safe_dump({key: val}, sort_keys=False, allow_unicode=True).rstrip()
                for sub_line in dumped.splitlines():
                    lines.append("  " + sub_line)
        else:
            lines.append(f"  {key}: {_yaml_scalar(val)}")
    return asset_name, ("\n".join(lines) + "\n" if lines else "")


def restore_missing_timeline_clips(
    staged_sinmai_data: Path,
    unity_version: str,
    project_dir: Path,
) -> dict[str, int]:
    """Identify and restore Timeline clip MonoBehaviours that AssetRipper left dangling."""
    asset_files = [
        str(staged_sinmai_data / name)
        for name in ("resources.assets", "globalgamemanagers.assets", "globalgamemanagers", "sharedassets0.assets")
        if (staged_sinmai_data / name).is_file()
    ]
    env = UnityPy.load(*asset_files)
    try:
        ttg = TypeTreeGenerator(unity_version)
    except ImportError as exc:
        raise RuntimeError(
            "Missing Python dependency `TypeTreeGeneratorAPI` required for Timeline clip recovery. "
            "Install it with: python3 -m pip install TypeTreeGeneratorAPI"
        ) from exc
    ttg.load_local_dll_folder(str(staged_sinmai_data / "Managed"))
    env.typetree_generator = ttg

    files = {f.name: f for f in env.files.values() if hasattr(f, "objects")}
    resources = files["resources.assets"]
    monos = files["globalgamemanagers.assets"]

    labels: dict[str, object] = {}
    for loaded in files.values():
        for obj in loaded.objects.values():
            if obj.type.name == "ResourceManager":
                labels.update(dict(obj.read().m_Container))

    assets_dir = project_dir / "Assets"
    guid_to_path: dict[str, Path] = {}
    for root in (assets_dir / "MonoBehaviour", assets_dir / "Resources"):
        if not root.is_dir():
            continue
        for asset_file in root.rglob("*"):
            if asset_file.suffix in (".asset", ".playable") and Path(f"{asset_file}.meta").is_file():
                guid_to_path[read_meta_guid(Path(f"{asset_file}.meta"))] = asset_file
    for cs_file in (assets_dir / "Scripts").rglob("*.cs"):
        meta = Path(f"{cs_file}.meta")
        if meta.is_file():
            guid_to_path[read_meta_guid(meta)] = cs_file

    blocks_cache: dict[Path, dict[int, tuple[str, dict]]] = {}
    reached: set[tuple[Path, int, int]] = set()
    missing: list[tuple[Path, int, int]] = []
    unmapped: list[str] = []

    def read_blocks(path: Path) -> dict[int, tuple[str, dict]]:
        if path not in blocks_cache:
            text = path.read_text(encoding="utf-8")
            blocks_cache[path] = {
                int(m.group(1)): (m.group(2), yaml.safe_load(m.group(2))["MonoBehaviour"])
                for m in re.finditer(r"^--- !u!114 &(\d+)\n(.*?)(?=^--- !u!|\Z)", text, re.M | re.S)
            }
        return blocks_cache[path]

    def walk(path: Path, fid: int, oid: int) -> None:
        key = (path, fid, oid)
        if key in reached:
            return
        reached.add(key)
        _, doc = read_blocks(path)[fid]
        orig_obj = resources.objects[oid]
        src = orig_obj.read_typetree(check_read=False)
        if (src.get("m_Name") or "") != (doc.get("m_Name") or ""):
            raise AssertionError(f"Timeline name mismatch in {path}: {src.get('m_Name')} != {doc.get('m_Name')}")

        for list_key in ("m_Tracks", "m_Children"):
            exported_items = doc.get(list_key, [])
            raw_items = src.get(list_key, [])
            if len(exported_items) != len(raw_items):
                raise AssertionError(
                    f"Length mismatch for {list_key} in {path}: {len(exported_items)} != {len(raw_items)}"
                )
            for exp_ptr, raw_ptr in zip(exported_items, raw_items):
                child_path = guid_to_path[exp_ptr["guid"]] if "guid" in exp_ptr else path
                walk(child_path, exp_ptr["fileID"], raw_ptr["m_PathID"])

        for exp_clip, raw_clip in zip(doc.get("m_Clips", []), src.get("m_Clips", []), strict=True):
            exp_ptr = exp_clip["m_Asset"]
            raw_ptr = raw_clip["m_Asset"]
            clip_oid = raw_ptr["m_PathID"]
            if abs(exp_clip["m_Start"] - raw_clip["m_Start"]) >= 1e-6:
                raise AssertionError(f"Clip start mismatch in {path}: {exp_clip['m_Start']} != {raw_clip['m_Start']}")
            if exp_ptr.get("guid") == DANGLING_CLIP_GUID:
                missing.append((path, fid, clip_oid))

    playables = sorted((assets_dir / "Resources").rglob("*.playable"))
    for playable in playables:
        rel_key = str(playable.relative_to(assets_dir / "Resources").with_suffix("")).lower()
        ref = labels.get(rel_key)
        root_name = read_blocks(playable)[11400000][1]["m_Name"]
        alt_key = rel_key.rsplit("/", 1)[0] + "/" + str(root_name).lower() if "/" in rel_key else str(root_name).lower()
        alt = labels.get(alt_key)
        if alt is not None and alt.deref().peek_name() == root_name:
            ref = alt
        if ref is None:
            unmapped.append(rel_key)
            continue
        walk(playable, 11400000, ref.path_id)

    if unmapped:
        raise RuntimeError(f"Unmapped Timeline playables in ResourceManager: {unmapped}")

    groups: dict[Path, list[tuple[int, int]]] = collections.defaultdict(list)
    for path, fid, oid in missing:
        groups[path].append((fid, oid))

    dangling_ref = f"fileID: 11400000, guid: {DANGLING_CLIP_GUID}, type: 3"
    restored_by_class: collections.Counter[str] = collections.Counter()

    script_guids: dict[str, list[Path]] = collections.defaultdict(list)
    for cs_file in (assets_dir / "Scripts" / "Assembly-CSharp").rglob("*.cs"):
        script_guids[cs_file.stem].append(cs_file)

    for track_path, items in groups.items():
        content = track_path.read_text(encoding="utf-8")
        if content.count(dangling_ref) != len(items):
            raise AssertionError(
                f"Dangling count mismatch in {track_path}: {content.count(dangling_ref)} != {len(items)}"
            )
        docs: list[str] = []
        for fid, oid in items:
            if fid != 11400000:
                raise AssertionError(f"Expected root fileID 11400000 in {track_path}, got {fid}")
            obj = resources.objects[oid]
            raw_data = obj.get_raw_data()
            external_file, script_path_id = struct.unpack_from("<iq", raw_data, 16)
            if external_file != 1:
                raise AssertionError(f"Unexpected external MonoScript file index {external_file} for oid {oid}")
            mono_script = monos.objects[script_path_id].read()
            cls_name = mono_script.m_ClassName
            if mono_script.m_AssemblyName != "Assembly-CSharp.dll":
                raise AssertionError(f"Unexpected clip assembly {mono_script.m_AssemblyName} for {cls_name}")
            matches = script_guids.get(cls_name, [])
            if len(matches) != 1:
                raise AssertionError(f"Expected unique script {cls_name}.cs, found {matches}")
            script_guid = read_meta_guid(Path(f"{matches[0]}.meta"))

            decoded = _deserialize_clip_fields_binary(cls_name, raw_data)
            if decoded is None:
                log(f"Using TypeTree fallback for new PlayableAsset class: {cls_name}")
                tree = obj.read_typetree(check_read=False)
                asset_name, extras = _serialize_typetree_extras(tree)
            else:
                asset_name, extras = decoded

            if f"&{oid}\n" in content:
                raise AssertionError(f"Object id &{oid} already exists in {track_path}")
            content = content.replace(dangling_ref, f"fileID: {oid}", 1)
            docs.append(
                f"""--- !u!114 &{oid}
MonoBehaviour:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {{fileID: 0}}
  m_PrefabInstance: {{fileID: 0}}
  m_PrefabAsset: {{fileID: 0}}
  m_GameObject: {{fileID: 0}}
  m_Enabled: 1
  m_EditorHideFlags: 0
  m_Script: {{fileID: 11500000, guid: {script_guid}, type: 3}}
  m_Name: {json.dumps(asset_name, ensure_ascii=False)}
  m_EditorClassIdentifier:
"""
                + extras
            )
            restored_by_class[cls_name] += 1

        track_path.write_text(content.rstrip() + "\n" + "".join(docs), encoding="utf-8")

    summary = {
        "playables": len(playables),
        "tracks_walked": len(reached),
        "restored_clips": sum(len(v) for v in groups.values()),
        "patched_track_files": len(groups),
    }
    log(f"Timeline restoration summary: {summary}, classes={dict(restored_by_class)}")
    return summary


def restore_director_references(project_dir: Path) -> None:
    # Unity 6 serializes a sequence of one-entry mappings. AssetRipper emits one mapping.
    block = re.compile(rb"(  m_ExposedReferences:\n    m_References:\n)((?:      -?\d+: \{fileID: [^}]+\}\n)+)")
    def serialize(match: re.Match[bytes]) -> bytes:
        # The director binary-searches the signed PropertyName hashes. The new names
        # are strings containing the original numeric IDs, so their hash order changes.
        entries = [line.strip() for line in match[2].splitlines()]
        entries.sort(key=lambda line: (zlib.crc32(line.split(b":", 1)[0]) ^ 0x80000000))
        return match[1] + b"".join(b"    - " + entry + b"\n" for entry in entries)

    count = 0
    for prefab in (project_dir / "Assets" / "Resources").rglob("*.prefab"):
        source = prefab.read_bytes()
        fixed, changed = block.subn(serialize, source)
        if changed:
            prefab.write_bytes(fixed)
            count += changed
    log(f"Restored exposed reference tables on {count} PlayableDirectors")


def extract_shader_name(source: bytes) -> bytes | None:
    match = re.search(rb'^\s*Shader\s+"([^"]+)"', source, re.I | re.M)
    return match.group(1) if match else None


def deduplicate_shader_properties(text: str) -> tuple[str, int]:
    """Remove duplicate property declarations inside Unity ShaderLab Properties { ... } blocks."""
    prop_block = re.search(r"(Properties\s*\{)(.*?)(\n\t?\})", text, re.S)
    if not prop_block:
        return text, 0
    seen: set[str] = set()
    kept_lines: list[str] = []
    removed = 0
    for line in prop_block.group(2).splitlines(keepends=True):
        prop_match = re.match(r"^\s*(?:\[[^\]]+\]\s*)*(_?\w+)\s*\(", line)
        if prop_match:
            prop_name = prop_match.group(1)
            if prop_name in seen:
                removed += 1
                continue
            seen.add(prop_name)
        kept_lines.append(line)
    if removed == 0:
        return text, 0
    new_block = prop_block.group(1) + "".join(kept_lines) + prop_block.group(3)
    return text[: prop_block.start()] + new_block + text[prop_block.end() :], removed


def existing_sprite_ids(resources: Path) -> dict:
    identities = {}
    for path in resources.rglob('*.png.meta'):
        text = path.read_text()
        if '    - serializedVersion:' not in text:
            continue
        section = re.search(r'(?ms)^    sprites:\n(.*?)(?=^    \w)', text)
        if section:
            # Preserve leading zeroes in Unity's hexadecimal IDs.
            sprites = yaml.load(section[1], Loader=yaml.BaseLoader)
            identities[read_meta_guid(path)] = {s['name']: s for s in sprites}
    return identities


def restore_resource_sprite_sheets(source_dir: Path, project_dir: Path, previous_ids=None) -> None:
    """Rebuild TextureImporter subassets in ResourceManager order, retaining exported Sprite assets."""
    env = UnityPy.load(str(source_dir / 'globalgamemanagers'), *map(str, source_dir.glob('*.assets')))
    groups = collections.defaultdict(list)
    for obj in env.objects:
        if obj.type.name == 'ResourceManager':
            for key, pointer in obj.read().m_Container:
                if pointer.m_PathID and (target := pointer.deref()).type.name == 'Sprite':
                    groups[key].append(target.read())

    resources = project_dir / 'Assets/Resources'
    textures = {p.relative_to(resources).as_posix()[:-9].lower(): p for p in resources.rglob('*.png.meta')}
    for key, sprites in groups.items():
        if len(sprites) < 2:
            continue
        path = textures[key.lower()]
        names = [s.m_Name for s in sprites]
        if len(set(names)) != len(names):
            # The texture's implicit sprite is first in Resources.LoadAll. Pair it with
            # the other serialized sprite, keeping each .meta with its asset for PPtrs.
            standalone = path.with_suffix('').with_suffix('.asset')
            if len(names) == 2 and names[0] == names[1] == standalone.stem and standalone.is_file():
                guid, local_id = sprites[1].m_RenderDataKey
                key = ''.join(f'{word:08x}'[::-1] for word in
                              (guid.data_0_, guid.data_1_, guid.data_2_, guid.data_3_))
                signature = f'  m_RenderDataKey:\n    {key}: {local_id}\n'
                other, = (p for p in standalone.parent.glob(standalone.stem + '*.asset')
                          if signature in p.read_text())
                if other != standalone:
                    for suffix in ('', '.meta'):
                        left, right = Path(str(standalone) + suffix), Path(str(other) + suffix)
                        temporary = left.with_suffix('.swap')
                        left.rename(temporary)
                        right.rename(left)
                        temporary.rename(right)
                continue
            raise ValueError(f'{path}: duplicate sprite names {names}')
        text = path.read_text()
        meta = yaml.load(text, Loader=yaml.BaseLoader)
        importer = meta['TextureImporter']
        sheet = importer['spriteSheet']
        existing = {s['name']: s for s in sheet.get('sprites') or []}
        if not existing and previous_ids:
            previous = previous_ids.get(meta['guid'], {})
            existing = {name: previous[name] for name in names if name in previous}
            if not existing and len(previous) == 1:
                existing[names[0]] = next(iter(previous.values()))
        if len(existing) == 1 and names[0] not in existing:
            existing[names[0]] = existing.pop(next(iter(existing)))
        if existing.keys() - set(names):
            raise ValueError(f'{path}: unmapped existing sprite IDs')
        first_id = int(existing.get(names[0], {}).get('internalID', sprites[0].m_RenderDataKey[1]))
        entries, id_table, file_table = [], [], []
        for index, sprite in enumerate(sprites):
            name = sprite.m_Name
            previous = existing.get(name, {})
            local_id = int(previous.get('internalID', first_id + index))
            sprite_id = previous.get('spriteID') or f'{local_id & ((1 << 64) - 1):016x}'[::-1] + '0800000000000000'
            rect, pivot, border = sprite.m_Rect, sprite.m_Pivot, sprite.m_Border
            entries.append(f'''    - serializedVersion: 2
      name: {name}
      rect:
        serializedVersion: 2
        x: {rect.x:.9g}
        y: {rect.y:.9g}
        width: {rect.width:.9g}
        height: {rect.height:.9g}
      alignment: 9
      pivot: {{x: {pivot.x:.9g}, y: {pivot.y:.9g}}}
      border: {{x: {border.x:.9g}, y: {border.y:.9g}, z: {border.z:.9g}, w: {border.w:.9g}}}
      spriteID: {sprite_id}
      internalID: {local_id}
''')
            id_table.append(f'  - first:\n      213: {local_id}\n    second: {name}\n')
            file_table.append(f'      {name}: {local_id}\n')
        if len(set(line.rsplit(': ', 1)[1] for line in file_table)) != len(names):
            raise ValueError(f'{path}: conflicting sprite fileIDs')
        text = re.sub(r'(?m)^  spriteMode: .*', '  spriteMode: 2', text)
        text = re.sub(r'(?m)^  spritePixelsToUnits: .*', f'  spritePixelsToUnits: {sprites[0].m_PixelsToUnits:.9g}', text)
        text = re.sub(r'(?ms)^    sprites:[^\n]*\n.*?(?=^    outline:)', '    sprites:\n' + ''.join(entries), text)
        # AssetRipper exports v9 metas. Unity 6 uses the internal ID table and the sheet's name table.
        text = re.sub(r'(?m)^  fileIDToRecycleName: \{\}\n|^  internalIDToNameTable:[^\n]*\n(?:  - first:\n      213: .*\n    second: .*\n)*',
                      '  internalIDToNameTable:\n' + ''.join(id_table), text)
        text = re.sub(r'(?m)^    nameFileIdTable:[^\n]*\n(?:      [^\n]*\n)*', '', text)
        text = re.sub(r'(?m)(^    weights: \[\]\n)', r'\g<1>' + '    nameFileIdTable:\n' + ''.join(file_table), text, count=1)
        if text != path.read_text():
            path.write_text(text)


def restore_sprite_layout(source_dir: Path, project_dir: Path) -> int:
    """Restore logical UI bounds separately from the tight texture sampling bounds."""
    sources = {}
    for asset_file in source_dir.glob('*.assets'):
        for obj in UnityPy.load(str(asset_file)).objects:
            if obj.type.name != 'Sprite':
                continue
            sprite = obj.read()
            guid, local_id = sprite.m_RenderDataKey
            # Unity's YAML GUID reverses the nibbles in each serialized UInt32.
            key = ''.join(f'{word:08x}'[::-1] for word in
                          (guid.data_0_, guid.data_1_, guid.data_2_, guid.data_3_))
            sources[key, local_id] = sprite

    count = 0
    for path in (project_dir / 'Assets').rglob('*.asset'):
        with path.open('rb') as stream:
            if b'\nSprite:\n' not in stream.read(128):
                continue
        text = path.read_text()
        match = re.search(r'^  m_RenderDataKey:\n    (\w+): (-?\d+)$', text, re.M)
        sprite = sources.get((match[1], int(match[2]))) if match else None
        if sprite is None:
            continue
        rd = sprite.m_RD
        # Packed layouts require the atlas' own rect and rotation. The exported
        # standalone SDEZ textures use the same tight sampling rect as the source.
        if rd.settingsRaw & 1:
            continue
        rect = sprite.m_Rect
        def replace_values(match, values):
            tokens = iter(values)
            def number(m):
                value = next(tokens)
                # Preserve the exporter's spelling of the same float32.
                if struct.pack('<f', float(m[0])) == struct.pack('<f', value):
                    return m[0]
                return format(value, '.9g')
            return re.sub(r'(?<=: )[-+.\deE]+', number, match[0])

        updated = re.sub(r'^    x: .*\n    y: .*\n    width: .*\n    height: .*',
                         lambda m: replace_values(m, [rect.x, rect.y, rect.width, rect.height]),
                         text, count=1, flags=re.M)
        for field, values in [('m_Offset', sprite.m_Offset), ('m_Border', sprite.m_Border),
                              ('m_Pivot', sprite.m_Pivot), ('textureRectOffset', rd.textureRectOffset)]:
            coords = [getattr(values, axis) for axis in ('xyzw' if field == 'm_Border' else 'xy')]
            updated = re.sub(r'^ +' + field + r': \{[^\n]+\}', lambda m: replace_values(m, coords),
                             updated, count=1, flags=re.M)
        if updated != text:
            path.write_text(updated)
            count += 1
    log(f'Restored original Sprite layout on {count} assets')
    return count


def restore_shader_state_properties(source_dir: Path, project_dir: Path) -> int:
    """AssetRipper emits the zero numeric slot even when a state is material-driven."""
    states = {}
    for file in source_dir.glob('*.assets'):
        for obj in UnityPy.load(str(file)).objects:
            if obj.type.name == 'Shader':
                shader = obj.read().m_ParsedForm
                for sub in shader.m_SubShaders:
                    for p in sub.m_Passes:
                        states[shader.m_Name, p.m_State.gpuProgramID] = p.m_State

    def bind(header, indent, command, *fields):
        if not any(f.name and f.name != '<noninit>' for f in fields):
            return header
        # Parameterized RGB and alpha factors in SDEZ are stored as pairs.
        # Refuse ambiguous mixed states when importing a different release.
        if not all(f.name and f.name != '<noninit>' for f in fields):
            raise ValueError(f'Mixed literal/material factors for {command}: {fields}')
        values = [f'[{f.name}]' for f in fields]
        if command == 'Blend':
            args = f'{values[0]} {values[1]}, {values[2]} {values[3]}'
        else:
            args = ', '.join(values)
        line = indent + command + ' ' + args
        pattern = rf'(?m)^{indent}{command}[ \t]+[^\n]*$'
        if re.search(pattern, header):
            return re.sub(pattern, lambda _: line, header, count=1)
        if indent == '\t\t\t\t':
            return header.replace('Stencil {\n', 'Stencil {\n' + line + '\n', 1)
        return header + line + '\n'

    count = 0
    for path in (project_dir / 'Assets').rglob('*.shader'):
        text = path.read_text()
        name = extract_shader_name(text.encode())
        if not name or 'GpuProgramID' not in text:
            continue
        def restore(match):
            st = states[name.decode(), int(match['id'])]
            header = match['head']
            blend = st.rtBlend0
            for cmd, fields in [('Blend', (blend.srcBlend, blend.destBlend, blend.srcBlendAlpha, blend.destBlendAlpha)),
                                ('BlendOp', (blend.blendOp, blend.blendOpAlpha)), ('ColorMask', (blend.colMask,)),
                                ('ZTest', (st.zTest,)), ('ZWrite', (st.zWrite,)), ('Cull', (st.culling,))]:
                header = bind(header, '\t\t\t', cmd, *fields)
            for cmd, field in [('Ref', st.stencilRef), ('ReadMask', st.stencilReadMask), ('WriteMask', st.stencilWriteMask)]:
                header = bind(header, '\t\t\t\t', cmd, field)
            for suffix, op in [('', st.stencilOp), ('Front', st.stencilOpFront), ('Back', st.stencilOpBack)]:
                for cmd, field in [('Comp', op.comp), ('Pass', op.pass_), ('Fail', op.fail), ('ZFail', op.zFail)]:
                    header = bind(header, '\t\t\t\t', cmd + suffix, field)
            return match['start'] + header + match['program']
        updated = re.sub(r'(?ms)^(?P<start>\t\tPass \{\n)(?P<head>(?:(?!^\t\t\}).)*?)(?P<program>^\t\t\tGpuProgramID (?P<id>\d+))', restore, text)
        if updated != text:
            path.write_text(updated)
            count += 1
    log(f'Restored serialized material state bindings on {count} shaders')
    return count


def adapt_cabinet_screen_clip(text: str) -> str:
    # These passes compare normalized projection X to the original cabinet's
    # [0,.5] / [.5,1] monitor ranges. Both single-view cameras render P1.
    text = text.replace('float _ClipMinX;', 'float _ClipMinX;\n\t\t\tfloat _CabinetSingleView;')
    return re.sub(r'(?m)^([ \t]*)(tmp\d+)\.y = _ClipMaxX >= \2\.x;',
                  r'\1\2.x *= 1.0 - 0.5 * _CabinetSingleView;\n\g<0>', text)


def fix_grab_coordinates(shader_name: bytes, text: str) -> str:
    # Match the decompiled DX11 instructions. A changed export requires review.
    if shader_name == b"Custom/BlurShader":
        edits = [
            ("""tmp1.xyz = tmp0.xwy * float3(0.5, 0.5, -0.5);
                o.texcoord.xy = tmp1.yy + tmp1.xz;
                o.texcoord.zw = tmp0.zw;""", """o.texcoord = ComputeGrabScreenPos(tmp0);"""),
        ]
    elif shader_name == b"RD3FX/FX/hy/FX_PFC":
        edits = [
            ("""tmp0.y = tmp0.y * _ProjectionParams.x;
                tmp1.xzw = tmp0.xwy * float3(0.5, 0.5, 0.5);
                o.texcoord3.zw = tmp0.zw;
                o.texcoord3.xy = tmp1.zz + tmp1.xw;""", """o.texcoord3 = ComputeGrabScreenPos(tmp0);"""),
            ("""tmp1.z = inp.texcoord3.w + 0.0;
                tmp1.yw = tmp1.yz * float2(0.4774649, 0.5);
                tmp2.x = -tmp1.z * 0.5 + inp.texcoord3.y;
                tmp2.yw = -tmp2.xx * _ProjectionParams.xx + tmp1.ww;
                tmp2.xz = inp.texcoord3.xx;
                tmp2 = tmp2 / tmp1.zzzz;""", """tmp1.y *= 0.4774649;
                tmp2 = inp.texcoord3.xyxy / inp.texcoord3.w;"""),
            ("""tmp3 = inp.texcoord.xyxy * float4(-1.0, 1.0, -1.0, 1.0) + float4(0.5, -0.5, 0.5, -0.5);""", """tmp3 = inp.texcoord.xyxy * float4(-1.0, 1.0, -1.0, 1.0) + float4(0.5, -0.5, 0.5, -0.5);
#if !UNITY_UV_STARTS_AT_TOP
                tmp3.yw = -tmp3.yw;
#endif"""),
        ]
    else:
        return text
    for original, replacement in edits:
        if replacement in text:
            continue
        if text.count(original) != 1:
            raise ValueError(f"Unexpected GrabPass instructions in {shader_name!r}")
        text = text.replace(original, replacement)
    return text


def guard_probe_volume(text: str) -> tuple[str, int]:
    # UnityShaderVariables.cginc only declares these uniforms for LPPV variants.
    return re.subn(r"(?m)^([ \t]*)(\w+\.\w+ = unity_ProbeVolumeParams\.x == 1\.0;\n"
                   r"[ \t]*if \([^)]+\) \{[^{}]+\} else) \{",
                   r"#if UNITY_LIGHT_PROBE_PROXY_VOLUME\n\1\2\n#endif\n\1{", text)


def fix_shaders_and_resources(project_dir: Path, builtin_packages: Path) -> dict[str, int]:
    tmp_pkg = builtin_packages / "com.unity.ugui" / "Package Resources" / "TMP Essential Resources.unitypackage"
    if not tmp_pkg.is_file():
        raise FileNotFoundError(f"TMP Essential Resources package not found: {tmp_pkg}")

    passes = Path(__file__).parent / "gameplay_passes"
    gameplay = {path.stem.encode(): path for path in passes.glob("*.shaderpart")}

    tmp_shaders: dict[bytes, bytes] = {}
    tmp_includes: dict[str, bytes] = {}
    with tarfile.open(tmp_pkg) as archive:
        for member in archive.getmembers():
            if not member.name.endswith("/pathname"):
                continue
            pathname_file = archive.extractfile(member)
            if pathname_file is None:
                continue
            rel_path = Path(pathname_file.read().decode("utf-8").strip())
            if rel_path.name == "LiberationSans SDF - Fallback.asset":
                # AssetRipper omits the zero-sized atlas of the dynamic fallback font.
                # Recover TMP's native empty subasset and point its material at it.
                folder = project_dir / "Assets/Resources/fonts & materials"
                font = folder / rel_path.name
                text = font.read_text()
                atlas = re.search(r"  m_AtlasTextures:\n  - (\{fileID: \d+, guid: \w+, type: 3\})", text)
                if atlas and "  m_AtlasPopulationMode: 1\n" in text:
                    template = archive.extractfile(member.name[:-8] + "asset").read().decode()
                    texture = re.search(r"(?ms)^--- !u!28 &(\d+)\nTexture2D:.*?(?=^--- !u!|\Z)", template)
                    if not texture or "  m_Width: 0\n  m_Height: 0\n" not in texture[0]:
                        raise ValueError("Cannot recover TMP's empty dynamic atlas")
                    font.write_text(text.replace(atlas[1], f"{{fileID: {texture[1]}}}") + texture[0])
                    ref = f"{{fileID: {texture[1]}, guid: {read_meta_guid(Path(str(font) + '.meta'))}, type: 2}}"
                    for mat in folder.glob("*.mat"):
                        material = mat.read_text()
                        if atlas[1] in material:
                            mat.write_text(material.replace(atlas[1], ref))
            if rel_path.suffix not in (".shader", ".cginc", ".hlsl"):
                continue
            asset_file = archive.extractfile(member.name[:-8] + "asset")
            if asset_file is None:
                continue
            content = asset_file.read()
            if rel_path.suffix == ".shader":
                name = extract_shader_name(content)
                if name:
                    tmp_shaders[name] = content
            else:
                tmp_includes[rel_path.name] = content

    assets_dir = project_dir / "Assets"
    used_includes: set[bytes] = set()
    stats: collections.Counter[str] = collections.Counter()

    for root in (assets_dir / "Resources", assets_dir / "Shader"):
        if not root.is_dir():
            continue
        for shader_path in sorted(root.rglob("*.shader")):
            raw = shader_path.read_bytes()
            shader_name = extract_shader_name(raw)
            shader_leaf = shader_name.rsplit(b"/", 1)[-1] if shader_name else None
            if shader_leaf in gameplay:
                properties, boundary, _ = raw.partition(b"SubShader")
                if not boundary:
                    raise ValueError(f"Missing SubShader in {shader_path}")
                if shader_leaf == b"AroundFillShade":
                    properties = re.sub(rb'(\b_Flip\s*\([^\n]*\)\s*=\s*)0\b', rb'\g<1>1', properties)
                shader_path.write_bytes(properties + gameplay[shader_leaf].read_bytes())
                stats["gameplay_shaders_restored"] += 1
                continue
            if shader_name in tmp_shaders:
                raw = tmp_shaders[shader_name]
                shader_path.write_bytes(raw)
                used_includes.update(re.findall(rb'#include\s+"([^"]+)"', raw))
                stats["tmp_replaced"] += 1
                continue

            if b"DummyShaderTextExporter" in raw:
                stats["dummy_remaining"] += 1
                log(f"WARNING: DummyShaderTextExporter still present in {shader_path}")
                continue

            text = raw.decode("utf-8", errors="replace")
            updated = text
            if "glstate_matrix_projection." in text:
                # Same deterministic source upgrade that the Unity Editor applies on first import.
                note = "// Upgrade NOTE: replaced 'glstate_matrix_projection' with 'UNITY_MATRIX_P'\n\n"
                updated = note + text.replace("glstate_matrix_projection", "UNITY_MATRIX_P")

            updated, fog_count = re.subn(r"(Fog\s*\{\s*Mode\s+)0(\s*\})", r"\1Off\2", updated)
            updated, probe_count = guard_probe_volume(updated)
            stats["probe_volume_guards"] += probe_count
            if fog_count:
                stats["fog_mode_fixed"] += fog_count

            updated, dup_count = deduplicate_shader_properties(updated)
            if dup_count:
                stats["duplicate_props_removed"] += dup_count

            # DXBC log/exp are base two; the decompiler emits HLSL's natural-base intrinsics.
            if "GpuProgramID" in updated:
                updated, count = re.subn(r"( = )(exp|log)\(", r"\1\g<2>2(", updated)
                stats["dxbc_base2_instructions"] += count

            if "float _ClipMinX;" in updated and "_CabinetSingleView" not in updated:
                updated = adapt_cabinet_screen_clip(updated)

            updated = fix_grab_coordinates(shader_name, updated)

            if shader_name == b"Custom/BlurShader" and "tmp2.y = i > 1.0;" in updated:
                patched, blur_n = re.subn(
                    r"\t*fout frag\(v2f inp\)\s*\{.*?\n\t*\}",
                    BLUR_SHADER_FRAG_REPLACEMENT,
                    updated,
                    count=1,
                    flags=re.S,
                )
                if blur_n == 1:
                    updated = patched
                    stats["blur_shader_fixed"] += 1

            if shader_name == b"v170BG/LakeSurface" and "float3(8.0, 8.0, NaN)" in updated:
                patched, lake_n = re.subn(
                    r"[ \t]*tmp0\.xyw = float3\(8\.0, 8\.0, NaN\);.*?tmp0\.yw = tmp3\.yw;\s*j = j \+ 1;\s*\}",
                    LAKE_SURFACE_VORONOI_REPLACEMENT,
                    updated,
                    count=1,
                    flags=re.S,
                )
                if lake_n == 1:
                    updated = re.sub(r"\bj\b", "tmp1.y", patched).rstrip() + "\n"
                    stats["lake_surface_shader_fixed"] += 1

            if updated != text:
                shader_path.write_text(updated, encoding="utf-8")
            stats["decompiled_custom"] += 1

    shaders_dir = assets_dir / "Resources" / "shaders"
    shaders_dir.mkdir(parents=True, exist_ok=True)
    for fname, content in tmp_includes.items():
        if fname.encode("utf-8") in used_includes or any(
            fname.encode("utf-8") in other for other in tmp_includes.values()
        ):
            (shaders_dir / fname).write_bytes(content)
            stats["tmp_includes_written"] += 1
            stub_asset = shaders_dir / (Path(fname).stem + ".asset")
            for stub in (stub_asset, Path(f"{stub_asset}.meta")):
                if stub.exists():
                    stub.unlink()
                    stats["cgprogram_stubs_removed"] += 1

    resources_dir = assets_dir / "Resources"
    if resources_dir.is_dir():
        for asset_path in sorted(resources_dir.rglob("*.asset")):
            head = asset_path.read_bytes()[:600]
            if b"MonoBehaviour:" in head and b"m_Script: {fileID: 0}" in head:
                asset_path.unlink()
                meta_path = Path(f"{asset_path}.meta")
                if meta_path.exists():
                    meta_path.unlink()
                stats["stripped_resource_monobehaviours_removed"] += 1
                parent = asset_path.parent
                if parent.is_dir() and not any(parent.iterdir()):
                    parent.rmdir()
                    parent_meta = Path(f"{parent}.meta")
                    if parent_meta.exists():
                        parent_meta.unlink()

    log(f"Shader & resource fix summary: {dict(stats)}")
    return dict(stats)


def patch_csharp_for_unity6(project_dir: Path) -> dict[str, int]:
    """Apply deterministic C# compatibility patches for Unity 6000.6."""
    stats: collections.Counter[str] = collections.Counter()
    script_roots = [
        project_dir / "Assets" / "Scripts",
        project_dir / "Assets" / "Plugins" / "Assembly-CSharp-firstpass",
    ]

    for root in script_roots:
        if not root.is_dir():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            original = cs_path.read_text(encoding="utf-8")
            updated = original

            updated, count = re.subn(
                r"^.*\[module:\s*System\.Runtime\.CompilerServices\.RefSafetyRules\(\d+\)\]\r?\n?",
                "",
                updated,
                flags=re.M,
            )
            if count:
                stats["ref_safety_rules_removed"] += count

            updated, count = re.subn(r"\[IsReadOnly\]\s+get\b", "readonly get", updated)
            if count:
                stats["readonly_get_fixed"] += count

            updated, count = re.subn(
                r"\[SerializeField\](\r?\n[ \t]*(?:public|private|protected|internal)\s+[\w.<>\[\],\s]+\s+\w+\s*\{\s*get;\s*(?:private\s+|protected\s+)?set;\s*\})",
                r"[field: SerializeField]\1",
                updated,
            )
            if count:
                stats["field_serializefield_fixed"] += count

            updated, count = re.subn(r"^[ \t]*base\._002Ector\(\);\r?\n", "", updated, flags=re.M)
            if count:
                stats["base_ctor_artifact_removed"] += count

            updated, count = re.subn(
                r"^[ \t]*\[(?:System\.Runtime\.CompilerServices\.)?TupleElementNames\([^\n]*\)\]\r?\n",
                "",
                updated,
                flags=re.M,
            )
            if count:
                stats["tuple_element_names_removed"] += count

            updated, count = re.subn(
                r"^([ \t]*)(from\s+\w+\s+in\s+)",
                r"\1_ = \2",
                updated,
                flags=re.M,
            )
            if count:
                stats["standalone_linq_fixed"] += count

            if cs_path.name == "TextureScale.cs" and "tex.Resize(newWidth, newHeight);" in updated:
                updated = updated.replace("tex.Resize(newWidth, newHeight);", "tex.Reinitialize(newWidth, newHeight);")
                stats["texture_reinitialize_fixed"] += 1

            if cs_path.name == "CustomImage.cs" and "base.gameObject.GetInstanceID()" in updated:
                updated = updated.replace("base.gameObject.GetInstanceID()", "base.gameObject.GetEntityId()")
                stats["entity_id_fixed"] += 1
            elif cs_path.name == "CustomMaterial.cs":
                replaced = updated.replace("public int id;", "public EntityId id;").replace(
                    "public static Material Add(int instanceId,",
                    "public static Material Add(EntityId instanceId,",
                )
                if replaced != updated:
                    updated = replaced
                    stats["entity_id_fixed"] += 1
            elif cs_path.name == "Profiler.cs" and "val.GetInstanceID()" in updated:
                updated = updated.replace("val.GetInstanceID()", "val.GetEntityId()")
                stats["entity_id_fixed"] += 1
            elif cs_path.name == "CriManaTrack.cs" and "GetInstanceID()" in updated:
                updated = (
                    updated.replace(
                        "Dictionary<int, Guid> bindDict = new Dictionary<int, Guid>();",
                        "Dictionary<EntityId, Guid> bindDict = new Dictionary<EntityId, Guid>();",
                    )
                    .replace(
                        "int instanceID = criManaMovieMaterial.GetInstanceID();",
                        "EntityId instanceID = criManaMovieMaterial.GetEntityId();",
                    )
                    .replace("List<int> list = new List<int>();", "List<EntityId> list = new List<EntityId>();")
                    .replace(
                        "foreach (KeyValuePair<int, Guid> item in bindDict)",
                        "foreach (KeyValuePair<EntityId, Guid> item in bindDict)",
                    )
                    .replace("foreach (int item2 in list)", "foreach (EntityId item2 in list)")
                )
                stats["entity_id_fixed"] += 1

            if cs_path.name in ("FestaFinalResultMonitor.cs", "FestaPlayResultMonitor.cs"):
                state_cls = cs_path.stem + "State"
                field_pat = f"private {state_cls} stateMachine = new {state_cls}();"
                if field_pat in updated:
                    updated = updated.replace(field_pat, f"private {state_cls} stateMachine;")
                    updated = updated.replace(
                        "\t\tstateMachine.manualUpdate = true;",
                        f"\t\tif (stateMachine == null)\n\t\t{{\n\t\t\tstateMachine = gameObject.AddComponent<{state_cls}>();\n\t\t}}\n\t\tstateMachine.manualUpdate = true;",
                        1,
                    )
                    stats["monobehaviour_new_fixed"] += 1

            if updated != original:
                cs_path.write_text(updated, encoding="utf-8")
                stats["files_modified"] += 1

    remaining_get_instance_id = []
    for root in script_roots:
        if not root.is_dir():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            if "GetInstanceID(" in cs_path.read_text(encoding="utf-8"):
                remaining_get_instance_id.append(str(cs_path.relative_to(project_dir)))
    if remaining_get_instance_id:
        log(f"WARNING: Remaining GetInstanceID() calls found in: {remaining_get_instance_id}")

    log(f"C# Unity 6 patch summary: {dict(stats)}")
    return dict(stats)


def audit_guid_references(project_dir: Path, builtin_packages: Path) -> int:
    roots = [
        p
        for p in (project_dir / "Assets").iterdir()
        if p.is_dir() and p.name != "StreamingAssets"
    ] + [project_dir / "ProjectSettings"]

    known_guids: set[bytes] = set()
    for root in roots + [builtin_packages / "com.unity.ugui", builtin_packages / "com.unity.timeline"]:
        if not root.is_dir():
            continue
        for meta in root.rglob("*.meta"):
            match = re.search(rb"^guid: ([a-f0-9]{32})", meta.read_bytes()[:256], re.M)
            if match:
                known_guids.add(match.group(1))

    missing: collections.Counter[bytes] = collections.Counter()
    samples: dict[bytes, Path] = {}
    for root in roots:
        for asset_path in root.rglob("*"):
            if asset_path.suffix not in ASSET_TEXT_SUFFIXES:
                continue
            for guid_bytes in re.findall(rb"guid: ([a-f0-9]{32}), type:", asset_path.read_bytes()):
                if guid_bytes not in known_guids and not guid_bytes.startswith(b"0000000000000000"):
                    missing[guid_bytes] += 1
                    samples.setdefault(guid_bytes, asset_path)

    if missing:
        log(f"GUID reference audit found {len(missing)} unresolved GUIDs:")
        for guid_bytes, count in missing.most_common(20):
            log(f"  {guid_bytes.decode('ascii')} x{count} (sample: {samples[guid_bytes].relative_to(project_dir)})")
    else:
        log("GUID reference audit passed: 0 unresolved GUIDs")
    return len(missing)


def run_unity_batchmode(
    unity_editor: Path,
    project_dir: Path,
    log_path: Path,
    extra_args: list[str] | None = None,
) -> None:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    cmd = [
        str(unity_editor),
        "-batchmode",
        "-quit",
        "-projectPath",
        str(project_dir),
        "-logFile",
        str(log_path),
    ]
    if extra_args:
        cmd.extend(extra_args)
    log(f"Running Unity batchmode: {' '.join(cmd)}")
    result = subprocess.run(cmd)
    if result.returncode != 0:
        raise RuntimeError(f"Unity exited with code {result.returncode}; see {log_path}")


def parse_args(argv: list[str]) -> argparse.Namespace:
    default_project = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description="Import/upgrade a SDEZ Sinmai_Data package into Unity 6.")
    parser.add_argument("--source", default=os.environ.get("MAIMAI_DATA_ROOT"), type=Path, help="Path to SDEZ Sinmai_Data directory")
    parser.add_argument("--project", default=default_project, type=Path, help="Target Unity project root")
    parser.add_argument("--asset-ripper", default=os.getenv("ASSET_RIPPER_BIN") or shutil.which("AssetRipper.GUI.Free") or shutil.which("AssetRipper"), type=Path, help="Path to AssetRipper binary")
    parser.add_argument("--unity", default=default_editor(), type=Path, help="Path to Unity 6 Editor binary")
    parser.add_argument("--work-dir", type=Path, default=None, help="Optional working directory for staging/export")
    parser.add_argument("--keep-work-dir", action="store_true", help="Keep temporary working directory after completion")
    parser.add_argument(
        "--reuse-rip",
        type=Path,
        default=None,
        help="Reuse an existing AssetRipper output directory (containing ExportedProject/) instead of re-running AssetRipper",
    )
    parser.add_argument("--clean-library", action="store_true", help="Delete Library/ before running Unity import")
    parser.add_argument("--clean-builds", action="store_true", help="Delete Builds/ before importing")
    parser.add_argument("--no-streaming-configs", action="store_true", help="Leave Assets/StreamingAssets/ completely empty")
    parser.add_argument("--skip-unity-import", action="store_true", help="Skip running Unity batchmode import")
    parser.add_argument("--build-mac", action="store_true", help="Run PlayerBuild.BuildMac after import")
    parser.add_argument("--build-windows", action="store_true", help="Run PlayerBuild.BuildWindows after import")
    args = parser.parse_args(argv)
    if not args.source:
        parser.error("Pass --source Sinmai_Data or set MAIMAI_DATA_ROOT to its StreamingAssets directory")
    if args.source.name == "StreamingAssets":
        args.source = args.source.parent
    if not args.unity or not args.unity.is_file():
        parser.error("Install Unity 6000.6.0f1 via Unity Hub, then set UNITY_EDITOR or pass --unity")
    if not args.reuse_rip and (not args.asset_ripper or not args.asset_ripper.is_file()):
        parser.error("Install AssetRipper and add its binary to PATH, set ASSET_RIPPER_BIN, or pass --asset-ripper")
    return args


def main(argv: list[str]) -> int:
    args = parse_args(argv)
    source_dir = args.source.resolve()
    project_dir = args.project.resolve()
    unity_editor = args.unity.resolve()

    if not source_dir.is_dir():
        raise FileNotFoundError(f"Source Sinmai_Data not found: {source_dir}")
    if not shutil.which("git"):
        raise SystemExit("Install Git and add it to PATH to apply the cross-platform patch")

    builtin_packages = unity_builtin_packages_dir(unity_editor)
    source_unity_version = detect_source_unity_version(source_dir)
    log(f"Source: {source_dir} (Unity {source_unity_version})")
    log(f"Project: {project_dir}")

    if args.clean_builds and (project_dir / "Builds").exists():
        log("Removing Builds/")
        shutil.rmtree(project_dir / "Builds")

    temp_dir_obj = None
    if args.work_dir is not None:
        work_dir = args.work_dir.resolve()
        work_dir.mkdir(parents=True, exist_ok=True)
    else:
        temp_dir_obj = tempfile.TemporaryDirectory(prefix="sdez-import-")
        work_dir = Path(temp_dir_obj.name)

    try:
        staged_sinmai_data = stage_sinmai_data(source_dir, work_dir)
        if args.reuse_rip is not None:
            reuse_dir = args.reuse_rip.resolve()
            exported_project = reuse_dir if (reuse_dir / "Assets").is_dir() else reuse_dir / "ExportedProject"
            if not (exported_project / "Assets").is_dir():
                raise FileNotFoundError(f"Could not find ExportedProject/Assets in {reuse_dir}")
            log(f"Reusing existing AssetRipper export: {exported_project}")
        else:
            exported_project = run_asset_ripper(
                asset_ripper=args.asset_ripper.resolve(),
                staged_sinmai_data=staged_sinmai_data,
                rip_output_dir=work_dir / "rip",
                log_path=work_dir / "assetripper.log",
            )

        previous_sprite_ids = existing_sprite_ids(project_dir / "Assets/Resources")
        sync_exported_project(exported_project, project_dir)
        legacy_dll_guids = configure_plugins(exported_project, project_dir)
        setup_lightweight_streaming_assets(source_dir, project_dir, copy_configs=not args.no_streaming_configs)
        remap_package_script_references(project_dir, builtin_packages, legacy_dll_guids)
        restore_missing_timeline_clips(staged_sinmai_data, source_unity_version, project_dir)
        restore_director_references(project_dir)
        restore_resource_sprite_sheets(staged_sinmai_data, project_dir, previous_sprite_ids)
        restore_sprite_layout(staged_sinmai_data, project_dir)
        fix_shaders_and_resources(project_dir, builtin_packages)
        restore_shader_state_properties(staged_sinmai_data, project_dir)
        restore_playback_settings(project_dir)
        remove_legacy_prefab_components(exported_project, project_dir)
        patch_csharp_for_unity6(project_dir)
        patch = Path(__file__).resolve().with_name("sdez-cross-platform.patch")
        subprocess.run(["git", "apply", "--whitespace=nowarn", str(patch)], cwd=project_dir,
                       env={**os.environ, "GIT_CEILING_DIRECTORIES": str(project_dir.parent)}, check=True)
        if audit_guid_references(project_dir, builtin_packages):
            raise ValueError("Imported project contains unresolved asset references")

        if args.clean_library and (project_dir / "Library").exists():
            log("Removing Library/ for clean Unity 6 import")
            shutil.rmtree(project_dir / "Library")

        logs_dir = project_dir / "Logs"
        if not args.skip_unity_import:
            run_unity_batchmode(unity_editor, project_dir, logs_dir / "sdez-import.log")

        if args.build_mac:
            run_unity_batchmode(
                unity_editor,
                project_dir,
                logs_dir / "mac-build.log",
                extra_args=["-buildTarget", "OSXUniversal", "-executeMethod", "PlayerBuild.BuildMac"],
            )

        if args.build_windows:
            run_unity_batchmode(
                unity_editor,
                project_dir,
                logs_dir / "windows-build.log",
                extra_args=["-buildTarget", "Win64", "-executeMethod", "PlayerBuild.BuildWindows"],
            )
    finally:
        if temp_dir_obj is not None and not args.keep_work_dir:
            temp_dir_obj.cleanup()
        elif temp_dir_obj is not None and args.keep_work_dir:
            log(f"Kept temporary work directory: {work_dir}")
            temp_dir_obj._finalizer.detach()

    log("Done.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
