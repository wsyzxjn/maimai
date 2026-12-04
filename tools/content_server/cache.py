"""Immutable, disk-backed artifacts shared by concurrent HTTP requests."""
import hashlib
import json
from concurrent.futures import Future
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Lock


def digest(items):
    h = hashlib.sha256()
    for item in items:
        h.update(str(item).encode('utf-8') + b'\0')
    return h.hexdigest()


def write_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, separators=(',', ':')), encoding='utf-8')


class Cache:
    def __init__(self, root):
        self.root = root
        self.root.mkdir(parents=True, exist_ok=True)
        self.lock = Lock()
        self.pending = {}

    def get(self, key, suffix, build):
        path = self.root / key[:2] / (key + suffix)
        if path.is_file():
            return path
        with self.lock:
            if path.is_file():
                return path
            future = self.pending.get(path)
            owner = future is None
            if owner:
                future = self.pending[path] = Future()
        if not owner:
            return future.result()
        try:
            path.parent.mkdir(exist_ok=True)
            with TemporaryDirectory(dir=path.parent) as work:
                output = Path(work) / ('output' + suffix)
                build(output)
                if not output.stat().st_size:
                    raise ValueError('Empty output')
                output.replace(path)
            future.set_result(path)
            return path
        except BaseException as exc:
            future.set_exception(exc)
            raise
        finally:
            with self.lock:
                del self.pending[path]
