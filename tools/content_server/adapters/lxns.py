"""LXNS public catalogue, published media, and optional original SDEZ resources."""
import re
import shutil
import subprocess
from collections import Counter
from contextlib import contextmanager
from pathlib import Path
from urllib.parse import urlsplit

import requests
from werkzeug.exceptions import BadGateway, NotFound

from adapter import ContentAdapter, FileResult, JsonResult, RedirectResult
from adapters.http_upstream import UpstreamSession
from adapters.local_sdez import AUDIO_TYPES, LocalSdezAdapter
from cache import Cache, digest
from media import ffmpeg, ffmpeg_has_libvorbis

COLLECTIONS = {'icon': 'icons', 'plate': 'plates', 'frame': 'frames', 'trophy': 'trophies'}
REPO = Path(__file__).resolve().parents[3]
DEFAULT_MODULE = REPO / 'tools/asset_pipeline/chart-input.mjs'

# The player already validates slide geometry and timing and writes native MA2 records.
# Its optional playback overrides cannot all be expressed in a standalone MA2 file.
CONVERT = '''
import {readFileSync} from 'node:fs';
import {pathToFileURL} from 'node:url';
const {prepare} = await import(pathToFileURL(process.argv[1]).href);
const chart = await prepare({format:'simai', chart:readFileSync(0,'utf8'), difficulty:2, resolution:1920});
if (chart.metadata.firstMs || chart.noteOverrides.some(n => n.hiSpeed !== 1 || n.starSpin || n.headlessMode === 2))
  throw Error('Chart requires playback overrides outside standalone MA2');
process.stdout.write(chart.ma2Text);
'''


def selected_chart(text, slot):
    # LXNS buddy files store the right lane 100 slots above the left lane.
    # Pass just the selected body and global metadata to the single-difficulty converter.
    fields = re.split(r'(?m)^&', text.lstrip('\ufeff'))[1:]
    selected = []
    for field in fields:
        key, sep, value = field.partition('=')
        if sep and key.lower() == f'inote_{slot}':
            selected.append('&inote_2=' + value)
    if len(selected) != 1:
        raise BadGateway(f'Expected one LXNS inote_{slot} section')
    metadata = ['&' + field for field in fields if field.partition('=')[0].lower() in ('bpm', 'first')]
    return '\n'.join(metadata + selected)


def note_counts(text):
    counts = dict.fromkeys(('tap', 'hold', 'slide', 'touch', 'break'), 0)
    tags = Counter(line.partition('\t')[0] for line in text.splitlines())
    for tag, n in tags.items():
        prefix, kind = tag[:2], tag[2:]
        if prefix in ('BR', 'BX'):
            counts['break'] += n
        elif prefix in ('NM', 'EX'):
            category = {'TAP': 'tap', 'STR': 'tap', 'HLD': 'hold', 'THO': 'hold', 'TTP': 'touch'}.get(kind, 'slide')
            counts[category] += n
        # CN slide continuations share the judgement of their parent slide.
    counts['total'] = sum(counts.values())
    return counts, tags


def convert_chart(module, text, slot, expected):
    run = subprocess.run(['node', '--input-type=module', '-e', CONVERT, str(module)],
                         input=selected_chart(text, slot), capture_output=True, text=True, timeout=30)
    if run.returncode:
        message = next((line for line in run.stderr.splitlines() if 'Error:' in line), 'unsupported simai')
        raise BadGateway('LXNS chart conversion failed: ' + message)
    counts, tags = note_counts(run.stdout)
    if counts != expected:
        raise BadGateway(f'LXNS MA2 note counts {counts} differ from published notes {expected}')
    # NotesReader reads these three fields even in LOAD_HEADER mode.
    return run.stdout + f'T_REC_TTP\t{tags["NMTTP"]}\nT_REC_THO\t{tags["NMTHO"]}\nT_NUM_ALL\t{counts["total"]}\n'


@contextmanager
def upstream(url, headers=None, method='GET'):
    try:
        with UpstreamSession(headers or {}) as session, session.request(method, url, stream=True, timeout=(10, 90)) as r:
            if r.status_code in (404, 410):
                raise KeyError(url)
            if not r.ok:
                raise BadGateway(f'LXNS returned HTTP {r.status_code} for {urlsplit(url).path}')
            yield r
    except requests.RequestException as exc:
        raise BadGateway(f'LXNS request failed for {urlsplit(url).path}: {type(exc).__name__}') from None


class LxnsAdapter(ContentAdapter):
    name = 'lxns'

    def __init__(self, options):
        def base(key, default):
            url = options.get(key, default).rstrip('/')
            if urlsplit(url).scheme not in ('https', 'http') or not urlsplit(url).netloc:
                raise ValueError(f'{key} must be an HTTP(S) URL')
            return url

        self.api = base('api_base', 'https://maimai.lxns.net/api/v0')
        self.asset = base('asset_base', 'https://assets.lxns.net')
        self.asset2 = base('asset2_base', 'https://assets2.lxns.net')
        self.video = base('video_base', 'https://maimai-video.lxns.net')
        self.mode = options.get('media_mode', 'redirect')
        if self.mode not in ('proxy', 'redirect'):
            raise ValueError('media_mode must be proxy or redirect')
        if options.get('developer_token') and options.get('api_token'):
            raise ValueError('Choose one LXNS credential')
        token = options.get('developer_token') or ('Bearer ' + options['api_token'] if options.get('api_token') else None)
        self.headers = {'Authorization': token} if token else {}
        self.cache = Cache(Path(options['cache_dir']))
        self.module = Path(options.get('chart_module', DEFAULT_MODULE)).resolve()
        self.convert = self.module.is_file() and bool(shutil.which('node'))
        self.local = LocalSdezAdapter(dict(options, data_root=options['fallback_data_root'])) if options.get('fallback_data_root') else None
        listing = self._json('song/list?notes=true')
        if not listing.get('songs'):
            raise BadGateway('LXNS returned an empty song catalogue')
        collections = {key: self._json(key + '/list?required=false')[field] for key, field in COLLECTIONS.items()}
        local = self.local.manifest if self.local else {}
        self.revision = digest(['lxns-v1', self.api, self.asset, self.asset2, self.video, listing, collections,
                                self.module.read_bytes() if self.convert else '', local.get('revision', ''),
                                options.get('media_revision', '')])
        self.images = {}
        self.banks = set()
        self.movies = set()
        self.charts = {}
        self.songs = {}
        self._songs(listing['songs'])
        self.songs = dict(sorted(self.songs.items()))
        for kind, entries in collections.items():
            for entry in entries:
                if kind == 'trophy' and entry.get('color', '').lower() != 'image':
                    continue
                if kind == 'frame' and entry['id'] == 1:  # CollectionCard hides the default frame.
                    continue
                number = entry['id']
                path = f'ui_{kind}_{number:06d}'
                url = f'{self.asset2}/maimai/{kind}/{number}.png'
                self.images[f'{kind}/{path}'] = url
                if kind == 'plate':
                    self.images['nameplate/' + path] = url
        def index(group, online):
            return {**local.get(group, {}), **{key: dict(pack='lxns', revision=self.revision) for key in online}}
        self.capabilities = ['songs', 'image', 'audio', 'movie']
        if self.charts or local.get('charts'):
            self.capabilities.append('chart')
        if self.local:
            self.capabilities.append('packs')
        catalogue_version = str(max(v['version'] for v in listing['versions']))
        self.info = dict(apiVersion='1.0', adapter=self.name, mode='hybrid' if self.local else 'online',
                         mediaMode=self.mode, catalogueVersion=catalogue_version,
                         version=local.get('version') or catalogue_version,
                         capabilities=self.capabilities, songCount=len(self.songs), upstreamSongCount=len(listing['songs']),
                         chartConverterAvailable=self.convert)
        archives = {k: dict(v, url=f'/v1/packs/{k}?v={self.revision}') for k, v in local.get('archives', {}).items()}
        self.manifest = dict(self.info, revision=self.revision, packs=[*local.get('packs', []), 'lxns'], archives=archives,
                             images=index('images', self.images), charts=index('charts', self.charts),
                             audio=index('audio', self.banks), movies=index('movies', self.movies - local.get('movies', {}).keys()),
                             prefabs=local.get('prefabs', {}))

    def _json(self, path):
        with upstream(f'{self.api}/maimai/{path}', self.headers) as response:
            return response.json()

    def _songs(self, songs):
        for song in songs:
            for kind, levels in song['difficulties'].items():
                if not levels or kind not in ('standard', 'dx', 'utage'):
                    continue
                number = song['id']
                if kind == 'dx':
                    number += 10000
                elif kind == 'utage' and number < 100000:
                    number += 100000
                key, resource = f'{number:06d}', number % 10000
                bank, movie = f'music{resource:06d}', f'{resource:06d}'
                self.banks.add(bank)
                self.movies.add(movie)
                for suffix in (key, movie):
                    url = f'{self.asset}/maimai/jacket/{resource}.png'
                    self.images['jacket/ui_jacket_' + suffix] = url
                    self.images['jacket_s/ui_jacket_' + suffix + '_s'] = url
                difficulties = []
                for level in levels:
                    diff = f"{level['difficulty']:02d}"
                    notes = level.get('notes', {})
                    sides = {'_L': ('left', 0), '_R': ('right', 100)} if level.get('is_buddy') else {'': (None, 0)}
                    paths = []
                    for side, (lane, shift) in sides.items():
                        expected = notes.get(lane) if lane else notes
                        chart = f'{key}_{diff}{side.lower()}'
                        if self.convert and expected and 'total' in expected:
                            self.charts[chart] = (level['difficulty'] + 2 + shift, expected)
                        elif not self.local or chart not in self.local.data.charts:
                            continue
                        paths.append(f'/v1/chart/{key}/{diff}{side}.ma2')
                    value = round(level['level_value'] * 10)
                    integer, decimal = divmod(value, 10) if value else (int(re.match(r'\d+', level['level'])[0]), None)
                    difficulties.append(dict(diff=diff, level=integer, levelDecimal=decimal, displayLevel=level['level'],
                                             charts=paths, notes=notes))
                preview = None
                if self.local and '1' in self.local.data.cues.get(bank, {}):
                    preview = f'/v1/audio/{bank}/1.ogg'
                if key in self.songs:
                    raise ValueError(f'Duplicate LXNS musicId {key}')
                self.songs[key] = dict(id=key, title=song['title'], artist=song['artist'], genre=song['genre'], bpm=song['bpm'],
                                       difficulties=difficulties, cover=f'/v1/image/jacket/ui_jacket_{key}?fmt=png',
                                       audio=f'/v1/audio/{bank}/0.mp3', preview=preview, movie=f'/v1/movie/{movie}.mp4')

    def health(self):
        return JsonResult(dict(ok=True, **self.info))

    def get_manifest(self):
        return JsonResult(self.manifest)

    # LocalSdezAdapter filters and paginates the same sorted six-digit song dictionary.
    list_songs = LocalSdezAdapter.list_songs
    get_song = LocalSdezAdapter.get_song

    def _fallback(self, resource):
        if not self.local:
            raise NotFound(f'LXNS has no {resource}; configure fallback_data_root for original SDEZ resources')
        return self.local

    def get_pack(self, name):
        return self._fallback(name).get_pack(name)

    def get_prefab(self, path):
        return self._fallback(path).get_prefab(path)

    def _download(self, url, suffix):
        def build(path):
            with upstream(url) as response, path.open('wb') as f:
                for chunk in response.iter_content(65536):
                    f.write(chunk)
        return self.cache.get(digest([self.revision, url]), suffix, build)

    def _media(self, url, suffix, mime, *, local_candidate=False):
        if self.mode == 'redirect':
            if local_candidate:
                # Once a client follows the redirect, the service can no longer provide its fallback.
                with upstream(url, method='HEAD'):
                    pass
            return RedirectResult(url)
        return FileResult(self._download(url, suffix), mime)

    def get_image(self, category, rel_path, fmt):
        category, name = category.lower(), rel_path.lower().removesuffix('.png').removesuffix('.ab')
        if category == 'jacket_s' and not name.endswith('_s'):
            name += '_s'
        url = self.images.get(f'{category}/{name}')
        if not url:
            # No public maimai character catalogue. Probe the actual object before redirecting.
            match = re.fullmatch(r'ui_chara_(\d{6})', name) if category == 'chara' else None
            if match:
                candidate = f'{self.asset2}/maimai/character/{int(match[1])}.png'
                try:
                    with upstream(candidate, method='HEAD'):
                        url = candidate
                except KeyError:
                    pass
        if url:
            try:
                local_candidate = self.local and f'{category}/{name}' in self.local.manifest['images']
                return self._media(url, '.png', 'image/png', local_candidate=local_candidate and category != 'chara')
            except KeyError:
                pass
        return self._fallback(category).get_image(category, rel_path, fmt)

    def get_audio(self, bank, cue_id, fmt):
        match = re.fullmatch(r'music(\d{6})', bank.lower())
        if cue_id == 0 and match and (bank.lower() in self.banks or match[1] in self.songs):
            url = f'{self.asset2}/maimai/music/{int(match[1]) % 10000}.mp3'
            try:
                if fmt == 'mp3':
                    return self._media(url, '.mp3', AUDIO_TYPES[fmt],
                                       local_candidate=self.local and bank.lower() in self.local.data.cues)
                source = self._download(url, '.mp3')
            except KeyError:
                return self._fallback(bank).get_audio(bank, cue_id, fmt)
            def encode(out):
                if fmt == 'ogg' and not ffmpeg_has_libvorbis():
                    import soundfile as sf
                    wav = out.parent / 'decoded.wav'
                    ffmpeg('-i', source, '-vn', '-c:a', 'pcm_s16le', wav)
                    with sf.SoundFile(wav) as src, sf.SoundFile(out, 'w', src.samplerate, src.channels, subtype='VORBIS') as dst:
                        for block in src.blocks(blocksize=65536, dtype='float32'):
                            dst.write(block)
                else:
                    ffmpeg('-i', source, '-vn', '-c:a', {'ogg':'libvorbis', 'wav':'pcm_s16le', 'm4a':'aac'}[fmt], out)
            return FileResult(self.cache.get(digest([source.name, fmt]), '.' + fmt, encode), AUDIO_TYPES[fmt])
        return self._fallback(f'{bank}/{cue_id}').get_audio(bank, cue_id, fmt)

    def get_movie(self, movie_key, fmt):
        if self.local and movie_key.lower() in self.local.data.movies:
            return self.local.get_movie(movie_key, fmt)
        if movie_key in self.movies and fmt == 'mp4':
            return self._media(f'{self.video}/{int(movie_key)}.mp4', '.mp4', 'video/mp4')
        raise NotFound('LXNS serves numeric MP4s; other movie keys and WebM require a matching SDEZ movie')

    def get_chart(self, music_id, diff):
        key = f'{music_id}_{diff.lower()}'
        if key not in self.charts:
            return self._fallback(key).get_chart(music_id, diff)
        slot, expected = self.charts[key]
        try:
            raw = self._download(f'{self.asset2}/maimai/chart/{int(music_id)}.txt', '.txt')
        except KeyError:
            return self._fallback(key).get_chart(music_id, diff)
        def build(out):
            text = convert_chart(self.module, raw.read_text(encoding='utf-8-sig'), slot, expected)
            out.write_text(text, encoding='utf-8')
        return FileResult(self.cache.get(digest(['ma2-v1', raw.name, slot]), '.ma2', build), 'text/plain; charset=utf-8')
