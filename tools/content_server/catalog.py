import hashlib
import json
import os
import re
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

from cache import Cache, digest, write_json
from media import Images, cue_bank, module, movie_playback_key


@dataclass(frozen=True)
class Asset:
    path: Path
    logical: str
    pack: str
    stamp: str
    size: int


def scan(root, pack, entries, *, base=False):
    for parent, dirs, names in os.walk(root):
        folder = Path(parent)
        if base and folder == root:
            dirs[:] = [d for d in dirs if d.lower() == 'table']
        for name in names:
            if name.startswith('.'):
                continue
            path = folder / name
            rel = path.relative_to(root).as_posix()
            key = rel.lower()
            if not (key.startswith('table/slide/') or key.endswith(('.acb', '.awb', '.ab', '.ma2', '.xml', '.dat'))):
                continue
            stat = path.stat()
            entries[key] = Asset(path, rel, pack, digest([path, stat.st_size, stat.st_mtime_ns]), stat.st_size)


def zip_assets(output, assets):
    with ZipFile(output, 'w') as archive:
        for asset in assets:
            archive.writestr(ZipInfo(asset.logical), asset.path.read_bytes(), compress_type=ZIP_DEFLATED)


class Catalog:
    def __init__(self, root, opt, pipeline, cache_dir, prefab_root=None):
        self.cache = Cache(cache_dir)
        self.movie_key = movie_playback_key(root)
        candidates = [p for p in root.iterdir() if re.fullmatch('[AN][0-9]{3}', p.name) and p.is_dir()]
        if opt.is_dir():
            candidates.extend(p for p in opt.iterdir() if re.fullmatch('N[0-9]{3}', p.name) and p.is_dir())
        self.packs = sorted(set(candidates), key=lambda p: (p.name, p.parent == opt))
        if not self.packs:
            raise ValueError(f'No SDEZ content packs in {root}')
        entries = {}
        scan(root, '', entries, base=True)
        for pack in self.packs:
            scan(pack, pack.name, entries)
        entries = dict(sorted(entries.items()))
        self.prefabs = {}
        if prefab_root:
            scan(prefab_root, '', self.prefabs)
            self.prefabs = {k: a for k, a in self.prefabs.items() if k.endswith('.ab')}
        version = ET.parse(entries['dataconfig.xml'].path).find('version')
        self.version = '.'.join(version.findtext(part) for part in ('major', 'minor', 'release'))
        self.revision = digest(['sdez-http-v2', self.movie_key, *(a.stamp for a in entries.values()),
                                *(a.stamp for a in self.prefabs.values())])
        self.archives = {}
        self.summaries = {}
        slides = [a for k, a in entries.items() if k.startswith('table/slide/')]
        tables = [a for k, a in entries.items() if k.endswith('.xml') and not k.startswith('table/')]
        for name, group in [('tables-xml.zip', tables), ('slide-table.zip', slides)]:
            key = digest([name, *(a.stamp for a in group)])
            file = self.cache.get(key, '.zip', lambda out: zip_assets(out, group))
            self.add_pack(name, file, len(group))
        self.music_xml = [a for k, a in entries.items() if k.startswith('music/') and k.endswith('/music.xml')]
        self.charts = {Path(k).stem: a for k, a in entries.items() if k.startswith('music/') and k.endswith('.ma2')}
        self.movies = {Path(k).stem: a for k, a in entries.items() if k.startswith('moviedata/') and k.endswith('.dat')}
        image_files = {k[len('assetbundleimages/'):-3]: a for k, a in entries.items()
                       if k.startswith('assetbundleimages/') and k.endswith('.ab')
                       and '/animation/' not in k and '/prefab/' not in k}
        self.images = Images(pipeline, self.packs, image_files)
        self.banks = {Path(k).stem: a for k, a in entries.items() if k.startswith('sounddata/') and k.endswith('.acb')}
        self.awbs = {Path(k).stem: a for k, a in entries.items() if k.startswith('sounddata/') and k.endswith('.awb')}
        cue_key = digest(['cue-index-v3', *(a.stamp for a in self.banks.values()), *(a.stamp for a in self.awbs.values())])

        def build_cues(out):
            extractor = module(pipeline / 'sdez-extractor.py')
            result = {}
            for bank, asset in self.banks.items():
                awb = self.awbs.get(bank)
                with TemporaryDirectory(dir=out.parent) as tmp:
                    result[asset.path.stem] = cue_bank(extractor, asset.path, awb.path if awb else None, Path(tmp))
            write_json(out, result)

        file = self.cache.get(cue_key, '.json', build_cues)
        self.cues = {bank.lower(): cues for bank, cues in json.loads(file.read_bytes()).items()}
        self.add_pack('audio-cue-index.json', file, len(self.cues))

        def index(assets):
            return {k: dict(pack=a.pack, sizeBytes=a.size, revision=a.stamp) for k, a in assets.items()}

        def build_manifest(out):
            images = index(image_files)
            for key, asset in image_files.items():
                size = self.images.dimensions(asset.path)
                if size:
                    images[key]['width'], images[key]['height'] = size
            manifest = dict(version=self.version, revision=self.revision, packs=[p.name for p in self.packs],
                        archives=self.summaries, charts=index(self.charts), movies=index(self.movies),
                        images=images, audio=index(self.banks), prefabs=index(self.prefabs))
            write_json(out, manifest)

        self.manifest = self.cache.get(digest(['manifest-v2', self.revision, *[s['sha256'] for s in self.summaries.values()]]),
                                       '.json', build_manifest)

    def add_pack(self, name, path, count):
        with path.open('rb') as f:
            sha = hashlib.file_digest(f, 'sha256').hexdigest()
        self.archives[name] = path
        self.summaries[name] = dict(sha256=sha, sizeBytes=path.stat().st_size, count=count,
                                    url=f'/v1/packs/{name}?v={self.revision}')
