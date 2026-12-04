"""Exercise SDEZ 1.70 over HTTP. Start the server first. Downloads stay in a temporary directory."""
import argparse
import hashlib
import io
import json
import os
import secrets
import subprocess
import sys
import tempfile
import time
import wave
import xml.etree.ElementTree as ET
from contextlib import contextmanager
from pathlib import Path
from urllib.parse import urlencode, urljoin, urlsplit, urlunsplit
from zipfile import ZipFile

import requests
from PIL import Image


@contextmanager
def external_service(base, token, mode, directory):
    # Let the OS choose the port before serving; the child reports the actual bound address.
    folder = Path(directory)
    custom = folder / 'external.py'
    custom.write_text("from adapters.http_upstream import HttpUpstreamAdapter\n"
                      "class ExternalLibrary(HttpUpstreamAdapter):\n    name = 'external-library'\n")
    child_token = secrets.token_urlsafe()
    config = folder / 'config.json'
    config.write_text(json.dumps(dict(base_url=base, mode=mode, token=token)))
    child = subprocess.Popen([sys.executable, '-B', str(Path(__file__).parent.resolve()), '--port', '0',
                              '--adapter', str(custom) if mode == 'redirect' else 'http-upstream',
                              '--adapter-config', str(config), '--api-token', child_token],
                             stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    try:
        for line in child.stdout:
            if 'Running on http://' in line:
                address = line.split('Running on ')[1].strip()
                break
        else:
            raise RuntimeError('External service failed to start')
        yield address, child_token
    finally:
        child.terminate()
        child.wait(timeout=15)
        child.stdout.close()


def verify_adapter(base, token, mode, directory, song):
    with external_service(base, token, mode, directory) as (addr, child_token):
        auth = {'Authorization': 'Bearer ' + child_token}
        def fetch(path, headers=None, **kwargs):
            return requests.get(addr + path, headers=(auth | (headers or {})), timeout=120, **kwargs)
        assert requests.get(addr + '/v1/health', timeout=10).status_code == 401
        health = fetch('/v1/health').json()
        assert health['adapter'] == ('external-library' if mode == 'redirect' else 'http-upstream')
        assert fetch('/v1/manifest.json').json()['adapter'] == health['adapter']
        assert fetch('/v1/songs/' + song['id']).json() == song
        for key in ('audio', 'preview', 'movie', 'cover'):
            path = song[key]
            part = {'Range': 'bytes=0-31'}
            with fetch(path, headers=part, allow_redirects=False, stream=True) as first:
                if mode == 'redirect':
                    assert first.status_code == 302
                    location = first.headers['Location']
                    assert not token or token not in location
                    assert child_token not in location
                    with requests.get(location, headers=part, timeout=180) as target:
                        assert target.status_code == 206 and len(target.content) == 32
                else:
                    assert first.status_code == 206 and len(first.content) == 32
            print(f"{health['adapter']} {path} {mode} => {first.status_code} (32 bytes)")


def verify_lxns_structure():
    from unittest.mock import patch
    from werkzeug.exceptions import BadGateway, NotFound
    from adapters.lxns import DEFAULT_MODULE, LxnsAdapter, convert_chart, note_counts, selected_chart

    notes = dict(total=1, tap=1, hold=0, slide=0, touch=0, **{'break': 0})
    level = dict(level='7+', level_value=7.7, difficulty=0, notes=notes)
    common = dict(title='Fixture', artist='Artist', genre='Test', bpm=120)
    regular = dict(common, id=42, difficulties=dict(dx=[level], standard=[level]))
    buddy = dict(common, id=110042, difficulties=dict(utage=[
        dict(level, is_buddy=True, notes={'left': notes, 'right': notes}, level_value=0, level='7+?')]))
    catalogue = dict(songs=[buddy, regular], versions=[{'version': 25000}])
    replies = [catalogue, {'icons': []}, {'plates': [dict(id=4)]}, {'frames': [dict(id=1)]},
               {'trophies': [dict(id=2, color='Normal'), dict(id=3, color='Image')]}]
    with patch('adapters.lxns.Cache'), patch.object(LxnsAdapter, '_json', side_effect=replies):
        adapter = LxnsAdapter(dict(cache_dir='.'))
    assert list(adapter.songs) == ['000042', '010042', '110042']
    assert adapter.list_songs('ARTIST', 'Test', 1, 1).data['items'] == [adapter.get_song('010042').data]
    assert adapter.get_song('010042').data['difficulties'][0]['levelDecimal'] == 7
    assert adapter.get_song('110042').data['difficulties'][0]['levelDecimal'] is None
    assert adapter.get_audio('music010042', 0, 'mp3').url.endswith('/42.mp3')
    assert adapter.get_image('jacket_s', 'ui_jacket_110042_s.ab', 'png').url.endswith('/42.png')
    assert adapter.get_image('nameplate', 'ui_plate_000004', 'png').url.endswith('/plate/4.png')
    assert 'trophy/ui_trophy_000003' in adapter.images and 'trophy/ui_trophy_000002' not in adapter.images
    assert 'frame/ui_frame_000001' not in adapter.images
    try:
        adapter.get_pack('tables-xml.zip')
    except NotFound:
        pass
    else:
        raise AssertionError('Pure LXNS must not advertise a base archive')
    duet = '&bpm=120\n&inote_2=(120){4}1,E\n&inote_102=(120){4}8,E\n'
    assert '1,E' not in selected_chart(duet, 102)
    counts, _ = note_counts('NMTAP\nEXTTP\nEXTHO\nBRSI_\nNMSV_\nCNSCL\nBXSTR\n')
    assert counts == dict(total=6, tap=1, touch=1, hold=1, slide=1, **{'break': 2})
    if adapter.convert:
        assert adapter.charts['110042_00_r'] == (102, notes)
        assert 'NMTAP\t0\t0\t7' in convert_chart(DEFAULT_MODULE, duet, 102, notes)
        try:
            convert_chart(DEFAULT_MODULE, duet, 2, dict(notes, total=2))
        except BadGateway:
            pass
        else:
            raise AssertionError('Mismatched upstream counts must fail conversion')
    print('LXNS offline structure OK; converter:', adapter.convert)


def verify_live_lxns(address, token, api_base):
    from adapters.lxns import note_counts
    base = address.rstrip('/')
    headers = {'Authorization': 'Bearer ' + token} if token else {}

    def fetch(path, **kwargs):
        response = requests.get(base + path, headers=headers | kwargs.pop('headers', {}), timeout=300, **kwargs)
        response.raise_for_status()
        return response

    def media(path, *, online=True):
        first = fetch(path, allow_redirects=False)
        direct = online and health['mediaMode'] == 'redirect' and (
            path.startswith('/v1/image/') or path.endswith(('.mp3', '.mp4')))
        assert first.status_code == (302 if direct else 200), (path, first.status_code)
        if first.status_code == 302:
            data = requests.get(first.headers['Location'], timeout=90)
            data.raise_for_status()
        else:
            data = first
        print(path, first.status_code, data.headers['Content-Type'], len(data.content), 'bytes')
        return data.content

    def probe(body, expected):
        result = subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'stream=codec_name',
                                 '-of', 'json', '-i', 'pipe:0'], input=body, capture_output=True, check=True)
        codecs = [s['codec_name'] for s in json.loads(result.stdout)['streams']]
        assert expected in codecs, (codecs, expected)

    def ranged(path):
        response = fetch(path, headers={'Range': 'bytes=17-48'})
        assert response.status_code == 206 and len(response.content) == 32 and response.headers['Content-Range']
        return response.content

    manifest = fetch('/v1/manifest.json').json()
    health = fetch('/v1/health').json()
    assert health['ok'] and health['adapter'] == 'lxns'
    assert all(manifest[k] == health[k] for k in ('mode', 'capabilities', 'version', 'songCount'))
    upstream = requests.get(api_base.rstrip('/') + '/maimai/song/list', params={'notes': 'true'}, timeout=60)
    upstream.raise_for_status()
    songs = upstream.json()['songs']
    assert health['upstreamSongCount'] == len(songs)
    assert health['songCount'] == sum(bool(levels) for s in songs for levels in s['difficulties'].values())
    assert fetch('/v1/songs?limit=0').json()['total'] == health['songCount']
    query = '千本桜'
    result = fetch('/v1/songs', params={'q': query}).json()
    hits = sum(bool(levels) for s in songs if query in s['title'] or query in s['artist']
               for levels in s['difficulties'].values())
    assert result['total'] == hits
    print(health, query, hits, {k: len(manifest[k]) for k in ('charts', 'movies', 'images', 'audio')})
    dual = next(s for s in songs if s['difficulties'].get('dx') and s['difficulties'].get('standard'))
    buddy = next(s for s in songs if any(d.get('is_buddy') and d['notes']['left'] != d['notes']['right']
                                         for d in s['difficulties'].get('utage', [])))
    for entry, kind in ((dual, 'standard'), (dual, 'dx'), (buddy, 'utage')):
        number = entry['id'] + (10000 if kind == 'dx' else 0)
        song = fetch(f'/v1/songs/{number:06d}').json()
        assert song['title'] == entry['title']
        levels = entry['difficulties'][kind]
        level = next(d for d in levels if d.get('is_buddy')) if kind == 'utage' else levels[-1]
        diff = next(d for d in song['difficulties'] if int(d['diff']) == level['difficulty'])
        assert len(diff['charts']) == (2 if level.get('is_buddy') else 1)
        for path in diff['charts']:
            r = fetch(path)
            key = path.split('/chart/')[1].replace('/', '_').removesuffix('.ma2').lower()
            assert manifest['charts'][key]['pack'] == 'lxns'
            expected = level['notes']
            if level.get('is_buddy'):
                expected = expected['left' if '_L.' in path else 'right']
            actual, _ = note_counts(r.content.decode())
            assert actual == expected and b'VERSION\t' in r.content
            print(path, len(r.content), actual)
    song = fetch(f"/v1/songs/{dual['id']:06d}").json()
    paths = [song['cover']]
    for category in ('icon', 'plate', 'frame'):
        key = next(k for k, v in manifest['images'].items() if k.startswith(category + '/') and v['pack'] == 'lxns')
        paths.append('/v1/image/' + key)
    for path in paths:
        with Image.open(io.BytesIO(media(path))) as png:
            png.load()
            assert png.format == 'PNG'
            print('PNG dimensions', png.size)
    for fmt, codec in [('mp3', 'mp3'), ('ogg', 'vorbis'), ('wav', 'pcm_s16le')]:
        path = song['audio'].rsplit('.', 1)[0] + '.' + fmt
        body = media(path)
        assert ranged(path) == body[17:49]
        probe(body, codec)
    if health['mode'] == 'online':
        assert requests.get(base + '/v1/packs/tables-xml.zip', headers=headers, timeout=10).status_code == 404
        probe(media(song['movie']), 'h264')
    else:
        for name, item in manifest['archives'].items():
            body = fetch(item['url']).content
            assert len(body) == item['sizeBytes'] and hashlib.sha256(body).hexdigest() == item['sha256']
            if name.endswith('.zip'):
                with ZipFile(io.BytesIO(body)) as archive:
                    assert archive.testzip() is None and len(archive.namelist()) == item['count']
            else:
                index = json.loads(body)
            print(name, len(body), item['count'], 'SHA-256 OK')
        cue = next(k for k, v in index['Mai2Cue'].items() if v['cueName'] == 'SE_SYS_BUTTON')
        probe(media(f'/v1/audio/Mai2Cue/{cue}.wav', online=False), 'pcm_s16le')
        probe(media('/v1/audio/Voice_000001/1.mp3', online=False), 'mp3')
        assert manifest['movies']['000125']['pack'] != 'lxns'
        probe(media('/v1/movie/000125.mp4', online=False), 'h264')
        ranged('/v1/movie/000125.mp4')
        with Image.open(io.BytesIO(media('/v1/image/fst_image/ui_fst_image_000002', online=False))) as png:
            assert png.format == 'PNG'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--base-url', default='http://127.0.0.1:4178')
    parser.add_argument('--music-id', default='010125', help='Music.xml ID with Play and Preview cues')
    parser.add_argument('--api-token', default=os.getenv('MAIMAI_API_TOKEN', ''))
    parser.add_argument('--exercise-adapters', action='store_true', help='Start and stop an external file adapter and a streaming proxy')
    parser.add_argument('--work-dir', type=Path, help='Parent for temporary verification downloads')
    parser.add_argument('--offline-lxns', action='store_true', help='Run LXNS structure checks without a server')
    parser.add_argument('--live-lxns', action='store_true', help='Verify a running LXNS adapter against its public upstream')
    parser.add_argument('--lxns-api-base', default='https://maimai.lxns.net/api/v0')
    args = parser.parse_args()
    if args.offline_lxns or args.live_lxns:
        verify_lxns_structure()
        if args.live_lxns:
            verify_live_lxns(args.base_url, args.api_token, args.lxns_api_base)
        return
    base = args.base_url.rstrip('/') + '/v1/'

    def get(path, **headers):
        start = time.monotonic()
        if args.api_token:
            headers['Authorization'] = 'Bearer ' + args.api_token
        with requests.get(base + path, headers=headers, timeout=300) as res:
            res.raise_for_status()
            body = res.content
            assert res.headers['Access-Control-Allow-Origin'] == '*' and res.headers['ETag'] and res.headers['Cache-Control']
            if 'Range' in headers:
                assert res.status_code == 206 and res.headers['Content-Range']
        print(f'{path}  {len(body):,} bytes  {time.monotonic() - start:.4f} s')
        return body

    manifest = json.loads(get('manifest.json'))
    health = json.loads(get('health'))
    assert health['ok'] and health['apiVersion'] == '1.0'
    assert all(health[k] == manifest[k] for k in ('adapter', 'apiVersion', 'version', 'capabilities'))
    if args.api_token:
        for headers in ({}, {'Authorization': 'Bearer invalid'}):
            assert requests.get(base + 'health', headers=headers, timeout=10).status_code == 401
        print('Missing / incorrect bearer => 401; correct bearer => 200')
    song_info = json.loads(get('songs/' + args.music_id))
    assert song_info['id'] == args.music_id and song_info['difficulties']
    assert json.loads(get('songs?limit=1'))['total'] == manifest['songCount']
    page = json.loads(get('songs?' + urlencode(dict(q=args.music_id, genre=song_info['genre'], limit=1, offset=0))))
    assert page['items'] == [song_info]
    assert not json.loads(get('songs?q=' + args.music_id + '&offset=1'))['items']
    print(health['adapter'], manifest['songCount'], song_info['title'])
    if args.api_token:
        auth = {'Authorization': 'Bearer ' + args.api_token}
        media = urljoin(base, song_info['movie'])
        issued = requests.get(media, params={'ticket': '1'}, headers=auth, timeout=10)
        issued.raise_for_status()
        signed = urljoin(media, issued.json()['url'])
        assert args.api_token not in signed and issued.headers['Cache-Control'] == 'no-store'
        assert requests.head(signed, allow_redirects=True, timeout=180).status_code == 200
        parsed = urlsplit(signed)
        other = urlunsplit(parsed._replace(path='/v1/movie/dummy.mp4'))
        assert requests.head(other, timeout=10).status_code == 401
        assert requests.get(signed + '&ticket=1', timeout=10).status_code == 401
        print('Media ticket: HEAD 200, different resource / reissue without bearer 401')
    if args.exercise_adapters:
        with tempfile.TemporaryDirectory(dir=args.work_dir) as folder:
            for mode in ('proxy', 'redirect'):
                verify_adapter(args.base_url, args.api_token, mode, folder, song_info)
    for name, summary in manifest['archives'].items():
        data = get('packs/' + name)
        assert hashlib.sha256(data).hexdigest() == summary['sha256'] and len(data) == summary['sizeBytes']
        if name == 'audio-cue-index.json':
            index = json.loads(data)
            continue
        with ZipFile(io.BytesIO(data)) as archive:
            assert archive.testzip() is None and len(archive.namelist()) == summary['count']
            if name == 'tables-xml.zip':
                song = ET.fromstring(archive.read(f'music/music{args.music_id}/Music.xml'))
                bank = f"music{int(song.findtext('cueName/id')):06d}"
                movie = f"{int(song.findtext('movieName/id')):06d}"
                print(song.findtext('name/str'), bank, movie)
    preview = index[bank]['1']
    start, end = preview['previewStartMs'], preview['previewEndMs']
    assert end > start and preview['durationMs'] == end - start
    categories = {key.split('/')[0] for key in manifest['images']}
    for category in sorted(categories):
        key = next(key for key in manifest['images'] if key.startswith(category + '/'))
        if category == 'jacket':
            key = f'jacket/ui_jacket_{args.music_id}'
        with Image.open(io.BytesIO(get('image/' + key + '?fmt=png'))) as image:
            image.load()
            assert image.format == 'PNG'
            print(image.size)
    buddy = next(key[:-2] for key in manifest['charts'] if key.endswith('_l') and key[:-2] + '_r' in manifest['charts'])
    for chart in [args.music_id + '_03', buddy + '_L', buddy + '_R']:
        assert b'VERSION' in get('chart/' + chart.replace('_', '/', 1) + '.ma2')
    tracks = [f'audio/{bank}/{cue}.{ext}' for cue in (0, 1) for ext in ('wav', 'ogg', 'mp3', 'm4a')]
    for name, ext in [('SE_GAME_EXTAP_000001', 'ogg'), ('SE_SYS_BUTTON', 'wav')]:
        cue = next(k for k, v in index['Mai2Cue'].items() if v['cueName'] == name)
        tracks.append(f'audio/Mai2Cue/{cue}.{ext}')
    movies = [f'movie/{key}.{ext}' for key in (movie, 'dummy') for ext in ('mp4', 'webm')]
    with tempfile.TemporaryDirectory(dir=args.work_dir) as folder:
        tmp = Path(folder)
        for key in tracks + movies:
            path = tmp / key.replace('/', '-')
            body = get(key)
            path.write_bytes(body)
            assert get(key) == body and get(key, Range='bytes=17-48') == body[17:49]
            probe = json.loads(subprocess.check_output(['ffprobe', '-v', 'error', '-show_streams', '-show_format', '-of', 'json', path]))
            stream, = probe['streams']
            assert float(probe['format']['duration']) > 0
            if key in movies:
                assert stream['codec_name'] == ('vp9' if key.endswith('.webm') else 'h264')
                assert stream['pix_fmt'] == 'yuv420p' and stream['width'] and stream['height']
            else:
                assert stream['channels'] and int(stream['sample_rate']) > 0
            subprocess.run(['ffmpeg', '-v', 'error', '-xerror', '-i', path, '-f', 'null', '-'], check=True)
            print({k: stream[k] for k in ('codec_name', 'channels', 'sample_rate', 'width', 'height', 'r_frame_rate', 'pix_fmt') if k in stream}, probe['format']['duration'])
        with wave.open(str(tmp / f'audio-{bank}-0.wav')) as full, wave.open(str(tmp / f'audio-{bank}-1.wav')) as clip:
            rate = full.getframerate()
            full.setpos(round(start * rate / 1000))
            count = clip.getnframes()
            samples = clip.readframes(count)
            assert count == round(end * rate / 1000) - full.tell()
            assert any(samples) and samples == full.readframes(count)
            print(f'Preview matches {count:,} PCM frames at {start}–{end} ms')


if __name__ == '__main__':
    main()
