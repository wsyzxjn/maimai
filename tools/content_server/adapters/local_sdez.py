from pathlib import Path
import json
import xml.etree.ElementTree as ET

from adapter import ContentAdapter, FileResult, JsonResult
from cache import digest
from catalog import Catalog
from media import audio, movie

AUDIO_TYPES = {'ogg': 'audio/ogg', 'wav': 'audio/wav', 'mp3': 'audio/mpeg', 'm4a': 'audio/mp4'}


class LocalSdezAdapter(ContentAdapter):
    name = 'local-sdez'

    def __init__(self, options):
        root = Path(options['data_root']).resolve()
        self.data = data = Catalog(root, Path(options.get('option_root') or root / 'opt'),
                                   Path(options['asset_pipeline']), Path(options['cache_dir']),
                                   Path(options['prefab_root']) if options.get('prefab_root') else None)
        self.revision = data.revision
        self.songs = {}
        for asset in data.music_xml:
            xml = ET.parse(asset.path).getroot()
            music_id = f"{int(xml.findtext('name/id')):06d}"
            bank = f"music{int(xml.findtext('cueName/id')):06d}"
            movie_key = f"{int(xml.findtext('movieName/id')):06d}"
            levels = []
            for i, notes in enumerate(xml.findall('notesData/Notes')):
                if notes.findtext('isEnable') != 'true':
                    continue
                diff = f'{i:02d}'
                paths = [f'/v1/chart/{music_id}/{diff}{side}.ma2' for side in ('', '_L', '_R')
                         if f'{music_id}_{diff}{side.lower()}' in data.charts]
                levels.append(dict(diff=diff, level=int(notes.findtext('level')),
                                   levelDecimal=int(notes.findtext('levelDecimal')), charts=paths))
            self.songs[music_id] = dict(id=music_id, title=xml.findtext('name/str'), artist=xml.findtext('artistName/str'),
                bpm=float(xml.findtext('bpm')), genre=xml.findtext('genreName/str'), difficulties=levels,
                cover=f'/v1/image/jacket/ui_jacket_{music_id}?fmt=png', audio=f'/v1/audio/{bank}/0.ogg',
                preview=f'/v1/audio/{bank}/1.ogg', movie=f'/v1/movie/{movie_key}.mp4')
        self.manifest = json.loads(data.manifest.read_bytes())
        self.manifest.update(apiVersion='1.0', adapter=self.name, capabilities=self.capabilities, songCount=len(self.songs))

    def health(self):
        return JsonResult(dict(ok=True, apiVersion='1.0', adapter=self.name, version=self.data.version, capabilities=self.capabilities))

    def get_manifest(self):
        return JsonResult(self.manifest)

    def list_songs(self, q, genre, limit, offset):
        q = q.casefold()
        matches = [s for s in self.songs.values() if (not genre or s['genre'] == genre) and
                   any(q in field.casefold() for field in (s['id'], s['title'], s['artist']))]
        return JsonResult(dict(total=len(matches), offset=offset, limit=limit, items=matches[offset:offset + limit]))

    def get_song(self, music_id):
        return JsonResult(self.songs[music_id])

    def get_pack(self, name):
        return FileResult(self.data.archives[name], 'application/json' if name.endswith('.json') else 'application/zip')

    def get_chart(self, music_id, diff):
        return FileResult(self.data.charts[f'{music_id}_{diff.lower()}'].path, 'text/plain; charset=utf-8')

    def get_audio(self, bank, cue_id, fmt):
        data = self.data
        bank = bank.lower()
        cue = data.cues[bank][str(cue_id)]
        acb = data.banks[bank]
        awb = data.awbs.get(bank)
        source = awb if cue['source'] == 'awb' else acb
        awb_stamp = awb.stamp if awb else ''
        key = digest(['audio-v3', acb.stamp, awb_stamp, str(cue_id), fmt, cue])
        return FileResult(data.cache.get(key, '.' + fmt,
            lambda out: audio(source.path, cue, out, acb.path, awb.path if awb else None)), AUDIO_TYPES[fmt])

    def get_movie(self, movie_key, fmt):
        data = self.data
        asset = data.movies[movie_key.lower()]
        key = digest(['movie-v2', data.movie_key, asset.stamp, fmt])
        return FileResult(data.cache.get(key, '.' + fmt, lambda out: movie(asset.path, out, data.movie_key)), 'video/' + fmt)

    def get_image(self, category, rel_path, fmt):
        images = self.data.images
        asset = images.resolve(category.lower(), rel_path.lower().removesuffix('.png').removesuffix('.ab'))
        return FileResult(self.data.cache.get(digest(['png-v1', asset.stamp]), '.png', lambda out: images.png(asset.path, out)), 'image/png')

    def get_prefab(self, path):
        return FileResult(self.data.prefabs[path.lower()].path, 'application/octet-stream')
