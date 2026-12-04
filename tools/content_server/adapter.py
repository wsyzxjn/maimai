"""Public single-file adapter API. All hooks run on the server's request threads."""
import importlib
import importlib.util
import inspect
import sys
from abc import ABC, abstractmethod
from dataclasses import dataclass
from pathlib import Path


@dataclass(frozen=True)
class FileResult:
    path: Path
    content_type: str


@dataclass(frozen=True)
class BytesResult:
    data: bytes
    content_type: str


@dataclass(frozen=True)
class JsonResult:
    data: object


@dataclass(frozen=True)
class RedirectResult:
    url: str
    status: int = 302


class ContentAdapter(ABC):
    name = ''
    capabilities = ('songs', 'packs', 'chart', 'audio', 'movie', 'image')

    @abstractmethod
    def health(self): ...

    @abstractmethod
    def get_manifest(self): ...

    @abstractmethod
    def get_pack(self, name): ...

    @abstractmethod
    def list_songs(self, q, genre, limit, offset): ...

    @abstractmethod
    def get_song(self, music_id): ...

    @abstractmethod
    def get_chart(self, music_id, diff): ...

    @abstractmethod
    def get_audio(self, bank, cue_id, fmt): ...

    @abstractmethod
    def get_movie(self, movie_key, fmt): ...

    @abstractmethod
    def get_image(self, category, rel_path, fmt): ...

    def get_prefab(self, path):
        raise KeyError(path)

    def close(self):
        pass


BUILTINS = {'local-sdez': 'adapters.local_sdez:LocalSdezAdapter',
            'lxns': 'adapters.lxns:LxnsAdapter',
            'http-upstream': 'adapters.http_upstream:HttpUpstreamAdapter'}


def load_adapter(spec, options):
    source, _, name = BUILTINS.get(spec, spec).rpartition(':')
    if spec.endswith('.py') or not source:
        source, name = spec, None
    if source.endswith('.py'):
        loader = importlib.util.spec_from_file_location('maimai_external_adapter', Path(source).resolve())
        module = importlib.util.module_from_spec(loader)
        sys.modules[loader.name] = module
        loader.loader.exec_module(module)
    else:
        module = importlib.import_module(source)
    if name:
        cls = getattr(module, name)
    else:
        classes = [c for c in vars(module).values() if inspect.isclass(c) and c.__module__ == module.__name__
                   and issubclass(c, ContentAdapter) and not inspect.isabstract(c)]
        if len(classes) != 1:
            raise ValueError('Name one concrete adapter with path.py:ClassName')
        cls, = classes
    if not inspect.isclass(cls) or not issubclass(cls, ContentAdapter) or inspect.isabstract(cls) or not cls.name:
        raise ValueError('Expected a named, concrete ContentAdapter subclass')
    return cls(options)
