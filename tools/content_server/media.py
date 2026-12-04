"""Adapters for the resident image worker, ADX2 decoder and USM demuxer."""
import importlib.util
import json
import os
import struct
import subprocess
from contextlib import contextmanager
from functools import lru_cache
from pathlib import Path
from threading import Lock

from wannacri.usm import OpMode, Usm


def module(path):
    spec = importlib.util.spec_from_file_location(path.stem, path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


class Images:
    def __init__(self, pipeline, packs, files):
        self.files = files
        self.roots = []
        worker_path = pipeline / 'sdez-runtime-worker.py'
        for pack in reversed(packs):
            worker = module(worker_path)
            worker.AB_ROOT = pack / 'AssetBundleImages'
            self.roots.append(worker)
        self.decoder = module(worker_path)
        # extract_ab_to_png resolves its input through this hook. Only the catalog
        # supplies these physical paths, after pack and logical-name resolution.
        self.decoder.resolve_ab_file = lambda category, resolved: Path(resolved)
        self.lock = Lock()
        self.by_name = {}
        for key, asset in sorted(files.items()):
            cat, _, rel = key.partition('/')
            if '/' in rel:
                self.by_name.setdefault((cat, Path(rel).name), []).append(asset)

    def resolve(self, category, name):
        key = f'{category}/{name}'
        exact = self.files.get(key)
        for worker in self.roots:
            if exact and exact.path.is_relative_to(worker.AB_ROOT):
                return exact
            if '/' not in name and category in worker.ALLOWED_CATEGORIES:
                found = worker.resolve_ab_file(category, name)
                if found:
                    rel = found.relative_to(worker.AB_ROOT).with_suffix('').as_posix().lower()
                    if rel in self.files:
                        return self.files[rel]
        if '/' not in name:
            matches = self.by_name.get((category, name), [])
            if len(matches) == 1:
                return matches[0]
        raise KeyError(key)

    def dimensions(self, source):
        import UnityPy
        objects = list(UnityPy.load(str(source)).objects)
        sizes = [(t.m_Width, t.m_Height) for obj in objects if obj.type.name == 'Texture2D' for t in [obj.read()]]
        if not sizes:
            sizes = [(int(r.width), int(r.height)) for obj in objects if obj.type.name == 'Sprite' for r in [obj.read().m_Rect]]
        return max(sizes, key=lambda size: size[0] * size[1], default=None)

    def png(self, source, target):
        with self.lock:
            ok, message = self.decoder.extract_ab_to_png('', str(source), target)
        if not ok:
            raise ValueError(message)


@contextmanager
def bank_pair(acb, awb, work):
    # vgmstream reads cue names from the AWB's sibling ACB. Present the
    # merged pair even when a patch replaced only one half of the bank.
    if awb is None or acb.with_suffix('.awb') == awb:
        yield acb, awb
        return
    folder = work / 'bank'
    folder.mkdir()
    for source, suffix in [(acb, '.acb'), (awb, '.awb')]:
        target = folder / ('bank' + suffix)
        try:
            target.symlink_to(source)
        except OSError:
            os.link(source, target)
    yield folder / 'bank.acb', folder / 'bank.awb'


MIX_HEADROOM = 0.60
DEFAULT_CATEGORY_GAINS = {4: 0.71, 5: 0.75, 6: 0.70}
_CATEGORY_CACHE = {}


def _parse_cmd_gain(blob, category_gains=None):
    gain = 1.0
    pos = 0
    length = len(blob)
    while pos + 3 <= length:
        op, size = struct.unpack_from('>HB', blob, pos)
        pos += 3
        if op == 0 and size == 0:
            break
        if pos + size > length:
            break
        if op == 87 and size == 2:
            gain *= struct.unpack_from('>H', blob, pos)[0] / 100.0
        elif op == 65 and category_gains is not None and size >= 4:
            for off in range(0, size - 3, 4):
                cat_id = struct.unpack_from('>I', blob, pos + off)[0]
                if cat_id in category_gains:
                    gain *= category_gains[cat_id]
        pos += size
    return gain


def _category_gains_for(parse, acb_path):
    folder = acb_path.parent
    if folder in _CATEGORY_CACHE:
        return _CATEGORY_CACHE[folder]
    gains = dict(DEFAULT_CATEGORY_GAINS)
    acf = folder / 'Mai2.acf'
    if acf.is_file():
        try:
            root, = parse(acf.read_bytes())
            cats = parse(root['CategoryTable']) if root.get('CategoryTable') else []
            cmds = parse(root['CommandTable']) if root.get('CommandTable') else []
            gains = {}
            for cat in cats:
                idx = cat.get('CommandIndex', 0xFFFF)
                if idx != 0xFFFF and idx < len(cmds):
                    val = _parse_cmd_gain(cmds[idx]['Command'])
                    if abs(val - 1.0) > 1e-4:
                        gains[int(cat['Id'])] = val
        except Exception:
            gains = dict(DEFAULT_CATEGORY_GAINS)
    _CATEGORY_CACHE[folder] = gains
    return gains


def _afs2_wave_map(blob):
    if not blob or len(blob) < 16 or blob[:4] != b'AFS2':
        return {}
    id_size = blob[6]
    count, = struct.unpack_from('<I', blob, 8)
    fmt = f'<{count}' + ('H' if id_size == 2 else 'I')
    if 16 + struct.calcsize(fmt) > len(blob):
        return {}
    ids = struct.unpack_from(fmt, blob, 16)
    return {wid: idx + 1 for idx, wid in enumerate(ids)}


def _resolve_layers(seqs, seq_cmds, tracks, trk_cmds, tevs, synths, syn_cmds, waves, emb_map, ext_map, cue, name, category_gains):
    if cue.get('ReferenceType') != 3 or not seqs:
        return [], 1.0
    ref = cue['ReferenceIndex']
    if ref >= len(seqs):
        return [], 1.0
    seq = seqs[ref]
    cmd_idx = seq.get('CommandIndex', 0xFFFF)
    seq_gain = _parse_cmd_gain(seq_cmds[cmd_idx]['Command'], category_gains) if cmd_idx != 0xFFFF and cmd_idx < len(seq_cmds) else 1.0
    if name == 'Preview':
        if abs(seq_gain - 1.0) < 1e-4:
            cmd0 = seqs[0].get('CommandIndex', 0xFFFF)
            if cmd0 != 0xFFFF and cmd0 < len(seq_cmds):
                seq_gain = _parse_cmd_gain(seq_cmds[cmd0]['Command'], category_gains)
        return [], seq_gain
    track_blob = seq.get('TrackIndex') or b''
    layers = []
    if not (tracks and tevs and synths):
        return layers, seq_gain
    for off in range(0, len(track_blob) - 1, 2):
        tid = struct.unpack_from('>H', track_blob, off)[0]
        if tid >= len(tracks):
            continue
        trk = tracks[tid]
        tcmd = trk.get('CommandIndex', 0xFFFF)
        trk_gain = seq_gain * (_parse_cmd_gain(trk_cmds[tcmd]['Command']) if tcmd != 0xFFFF and tcmd < len(trk_cmds) else 1.0)
        ev_idx = trk.get('EventIndex', 0xFFFF)
        if ev_idx >= len(tevs):
            continue
        ev = tevs[ev_idx]['Command']
        pos = 0
        delay_ms = 0
        while pos + 3 <= len(ev):
            op, sz = struct.unpack_from('>HB', ev, pos)
            pos += 3
            if op == 0 and sz == 0:
                break
            if pos + sz > len(ev):
                break
            if op == 2001 and sz == 4:
                wait_ms = struct.unpack_from('>I', ev, pos)[0]
                if wait_ms > 0:
                    delay_ms += wait_ms
            elif op == 2000 and sz == 4:
                rt, ri = struct.unpack_from('>HH', ev, pos)
                if rt == 2 and ri < len(synths):
                    syn = synths[ri]
                    scmd = syn.get('CommandIndex', 0xFFFF)
                    syn_gain = trk_gain * (_parse_cmd_gain(syn_cmds[scmd]['Command']) if scmd != 0xFFFF and scmd < len(syn_cmds) else 1.0)
                    ref_items = syn.get('ReferenceItems') or b''
                    for roff in range(0, len(ref_items) - 3, 4):
                        it, ii = struct.unpack_from('>HH', ref_items, roff)
                        if it != 1 or ii >= len(waves):
                            continue
                        w = waves[ii]
                        streaming = bool(w['Streaming'])
                        wid = int(w['StreamAwbId'] if streaming else w['MemoryAwbId'])
                        sidx = (ext_map if streaming else emb_map).get(wid)
                        if not sidx:
                            continue
                        dur_ms = round(w['NumSamples'] * 1000 / w['SamplingRate']) if w.get('SamplingRate') else 0
                        layers.append(dict(
                            source='awb' if streaming else 'acb',
                            streamIndex=sidx,
                            delayMs=delay_ms,
                            durationMs=dur_ms,
                            gain=round(syn_gain * MIX_HEADROOM, 5),
                        ))
            pos += sz
    return layers, seq_gain


def cue_bank(extractor, acb, awb, work):
    parse = extractor._parse_cri_utf
    root, = parse(acb.read_bytes())
    category_gains = _category_gains_for(parse, acb)
    cues = parse(root['CueTable'])
    names = {row['CueIndex']: row['CueName'] for row in parse(root['CueNameTable'])}
    waves = parse(root['WaveformTable'])
    seqs = parse(root['SequenceTable']) if root.get('SequenceTable') else []
    seq_cmds = parse(root['SeqCommandTable']) if root.get('SeqCommandTable') else []
    tracks = parse(root['TrackTable']) if root.get('TrackTable') else []
    trk_cmds = parse(root['TrackCommandTable']) if root.get('TrackCommandTable') else []
    tevs = parse(root['TrackEventTable']) if root.get('TrackEventTable') else []
    synths = parse(root['SynthTable']) if root.get('SynthTable') else []
    syn_cmds = parse(root['SynthCommandTable']) if root.get('SynthCommandTable') else []
    emb_map = _afs2_wave_map(root.get('AwbFile'))
    ext_map = _afs2_wave_map(awb.read_bytes()[:65536]) if awb and awb.is_file() else {}
    streams = {}
    preview = extractor.extract_acb_preview_ms(acb) if 'Preview' in names.values() else None
    if len(waves) == 1:
        wave = waves[0]
        source = 'awb' if wave['Streaming'] else 'acb'
        if source == 'awb' and awb is None:
            raise ValueError(f'Missing AWB for {acb.name}')
        for name in names.values():
            streams[name] = (source, 1, round(wave['NumSamples'] * 1000 / wave['SamplingRate']))
    else:
        with bank_pair(acb, awb, work) as (memory, streaming):
            for path in (memory if root.get('AwbFile') else None, streaming):
                if not path:
                    continue
                # Same subsong enumeration as parse_vgmstream_list, using its
                # JSON form to also get sample-accurate, unlooped durations.
                result = subprocess.run(['vgmstream-cli', '-m', '-i', '-I', '-S', '0', path],
                                        capture_output=True, text=True, check=True)
                for line in result.stdout.splitlines():
                    row = json.loads(line)
                    info = row['streamInfo']
                    ms = round(row['numberOfSamples'] * 1000 / row['sampleRate'])
                    for name in (info['name'] or '').split(';'):
                        streams.setdefault(name.strip(), (path.suffix[1:], info['index'] or 1, ms))
    records = {}
    for i, cue in enumerate(cues):
        name = names[i]
        source, index, duration = streams[name]
        start, end = preview if name == 'Preview' and preview else (0, 0)
        if name == 'Preview' and len(waves) == 1 and not end:
            raise ValueError(f'Missing preview interval for {acb.name}')
        layers, seq_gain = _resolve_layers(
            seqs, seq_cmds, tracks, trk_cmds, tevs, synths, syn_cmds, waves,
            emb_map, ext_map, cue, name, category_gains)
        if len(layers) > 1:
            total_dur = max(layer['delayMs'] + layer['durationMs'] for layer in layers)
            primary = layers[0]
            records[str(cue['CueId'])] = dict(
                cueName=name,
                streamIndex=primary['streamIndex'],
                source=primary['source'],
                durationMs=max(duration, total_dur),
                previewStartMs=0,
                previewEndMs=0,
                gain=primary['gain'],
                layers=[{k: v for k, v in layer.items() if k != 'durationMs'} for layer in layers],
            )
        else:
            gain = layers[0]['gain'] if len(layers) == 1 else round(seq_gain * MIX_HEADROOM, 5)
            records[str(cue['CueId'])] = dict(cueName=name, streamIndex=index, source=source,
                durationMs=end - start if end else duration, previewStartMs=start, previewEndMs=end, gain=gain)
    return records


def ffmpeg(*args):
    subprocess.run(['ffmpeg', '-hide_banner', '-loglevel', 'error', '-nostdin', '-y', '-xerror', *args], check=True)


@lru_cache(maxsize=1)
def ffmpeg_has_libvorbis():
    encoders = subprocess.check_output(['ffmpeg', '-hide_banner', '-encoders'], text=True)
    return ' libvorbis ' in encoders


def _mix_layers_to_wav(acb_path, awb_path, layers, out_wav):
    import numpy as np
    import soundfile as sf

    decoded = {}
    out_rate = 0
    out_channels = 1
    total_frames = 0
    for layer in layers:
        key = (layer['source'], layer['streamIndex'])
        if key not in decoded:
            src_path = awb_path if layer['source'] == 'awb' else acb_path
            tmp_wav = out_wav.parent / f"layer_{layer['source']}_{layer['streamIndex']}.wav"
            subprocess.run(['vgmstream-cli', '-i', '-s', str(layer['streamIndex']), '-o', tmp_wav, src_path],
                           stdout=subprocess.DEVNULL, check=True)
            data, sr = sf.read(tmp_wav, dtype='float32', always_2d=True)
            decoded[key] = (data, sr)
        data, sr = decoded[key]
        if out_rate == 0:
            out_rate = sr
        out_channels = max(out_channels, data.shape[1])
        delay_frames = round(layer['delayMs'] * out_rate / 1000)
        total_frames = max(total_frames, delay_frames + data.shape[0])
    mixed = np.zeros((max(1, total_frames), out_channels), dtype=np.float32)
    for layer in layers:
        data, _ = decoded[(layer['source'], layer['streamIndex'])]
        delay_frames = round(layer['delayMs'] * out_rate / 1000)
        gain = float(layer.get('gain', 1.0))
        if data.shape[1] == 1 and out_channels > 1:
            chunk = np.repeat(data, out_channels, axis=1)
        else:
            chunk = data[:, :out_channels]
        mixed[delay_frames:delay_frames + chunk.shape[0]] += chunk * gain
    np.clip(mixed, -1.0, 1.0, out=mixed)
    sf.write(out_wav, mixed, out_rate, subtype='PCM_16')


def audio(source, cue, target, acb_path=None, awb_path=None, bitrate=None):
    wav = target.parent / 'decoded.wav'
    layers = cue.get('layers')
    if layers and len(layers) > 1 and acb_path is not None:
        _mix_layers_to_wav(acb_path, awb_path, layers, wav)
        gain = 1.0
    else:
        subprocess.run(['vgmstream-cli', '-i', '-s', str(cue['streamIndex']), '-o', wav, source],
                       stdout=subprocess.DEVNULL, check=True)
        gain = float(cue.get('gain', 1.0))
    start, end = cue['previewStartMs'], cue['previewEndMs']
    if target.suffix == '.ogg' and not ffmpeg_has_libvorbis():
        # Homebrew's ffmpeg omits libvorbis. libsndfile preserves mono and
        # stereo and produces Unity's exact OGGVORBIS format for both.
        import soundfile as sf
        with sf.SoundFile(wav) as src, sf.SoundFile(target, 'w', src.samplerate, src.channels,
                                                    format='OGG', subtype='VORBIS') as out:
            src.seek(round(start * src.samplerate / 1000))
            frames = round(end * src.samplerate / 1000) - src.tell() if end else -1
            for block in src.blocks(blocksize=65536, frames=frames, dtype='float32'):
                out.write(block * gain if abs(gain - 1.0) > 1e-4 else block)
    elif target.suffix == '.wav' and not end and abs(gain - 1.0) <= 1e-4:
        wav.replace(target)
    else:
        trim = ['-ss', str(start / 1000), '-t', str((end-start) / 1000)] if end else []
        filt = ['-af', f'volume={gain:.6f}'] if abs(gain - 1.0) > 1e-4 else []
        codec = {'.ogg': 'libvorbis', '.wav': 'pcm_s16le', '.mp3': 'libmp3lame', '.m4a': 'aac'}[target.suffix]
        rate = ['-b:a', bitrate] if bitrate and target.suffix in ('.mp3', '.m4a', '.ogg') else []
        ffmpeg('-i', wav, *trim, *filt, '-c:a', codec, *rate, target)


def movie_playback_key(data_root):
    """Read the same serialized Mana playback settings as the original player."""
    import UnityPy
    from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator

    if 'SDEZ_USM_KEY' in os.environ:
        return int(os.environ['SDEZ_USM_KEY'], 0)
    player = data_root.parent
    if not (player / 'globalgamemanagers').is_file() or not (player / 'Managed').is_dir():
        return None
    env = UnityPy.load(str(player / 'globalgamemanagers'))
    for obj in env.objects:
        if obj.type.name != 'ResourceManager':
            continue
        prefab = dict(obj.read().m_Container).get('cri/criwarelibraryinitializer')
        if not prefab:
            continue
        for component in prefab.read().m_Component:
            reader = component.component.deref()
            if reader.type.name != 'MonoBehaviour':
                continue
            behaviour = reader.read(check_read=False)
            if behaviour.m_Script.read().m_ClassName != 'CriWareInitializer':
                continue
            generator = TypeTreeGenerator(reader.assets_file.unity_version)
            generator.load_local_dll_folder(str(player / 'Managed'))
            env.typetree_generator = generator
            settings = reader.read_typetree()
            config = settings['decrypterConfig']
            if settings['useDecrypter'] and config['enableManaDecryption']:
                return int(config['key'] or '0')
    return None


def movie(source, target, playback_key):
    usm = Usm.open(source, key=playback_key, encoding='cp932')
    if len(usm.videos) != 1 or usm.audios or usm.alphas:
        raise ValueError('Expected a single video-only SDEZ USM')
    ivf = target.parent / 'video.ivf'
    with ivf.open('wb') as out:
        mode = OpMode.NONE if playback_key is None else OpMode.DECRYPT
        for i, (packet, _) in enumerate(usm.videos[0].stream(mode, usm.video_key)):
            if i == 0 and (packet[:4] != b'DKIF' or packet[8:12] != b'VP90'):
                raise ValueError('Expected IVF/VP90 in USM video channel')
            out.write(packet)
    codec = ['-c:v', 'copy'] if target.suffix == '.webm' else [
        '-c:v', 'libx264', '-preset', 'veryfast', '-pix_fmt', 'yuv420p', '-movflags', '+faststart']
    # A stream copy alone accepts damaged or still-encrypted IVF. Decode to a
    # null sink in the same pass before publishing the untouched VP9 packets.
    validate = ['-map', '0:v:0', '-f', 'null', '-'] if target.suffix == '.webm' else []
    ffmpeg('-i', ivf, '-map', '0:v:0', *codec, target, *validate)
