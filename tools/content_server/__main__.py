"""Run with python -B tools/content_server --data-root /path/to/StreamingAssets."""
import sys
sys.dont_write_bytecode = True

import argparse
import hmac
import json
import logging
import os
import re
import secrets
import signal
import time
from pathlib import Path
from urllib.parse import urlencode

from baize.wsgi import FileResponse
from werkzeug.exceptions import BadRequest, HTTPException, NotAcceptable, NotFound
from werkzeug.serving import run_simple, WSGIRequestHandler
from werkzeug.utils import redirect, send_from_directory
from werkzeug.wrappers import Request, Response

from adapter import BUILTINS, BytesResult, FileResult, JsonResult, RedirectResult, load_adapter
from adapters.http_upstream import current_request

REPO = Path(__file__).resolve().parents[2]


def serve_file(request, path, content_type):
    file = FileResponse(str(path), content_type=content_type)
    result = Response(headers=dict(file.headers.items())).make_conditional(request)
    if result.status_code != 200:
        return result
    environ = request.environ
    # A suffix larger than the representation includes the entire file.
    raw = request.headers.get('Range', '')
    if raw.startswith('bytes='):
        size = file.stat_result.st_size
        spans = [re.sub(r'^-(\d+)$', lambda m: '-' + str(min(int(m[1]), size)), s.strip())
                 for s in raw[6:].split(',')]
        environ = dict(environ, HTTP_RANGE='bytes=' + ','.join(spans))
    result = Response.from_app(file, environ)
    if result.status_code == 416:
        result.headers['Content-Range'] = f'bytes */{file.stat_result.st_size}'
    result.headers.setdefault('ETag', file.headers['etag'])
    return result


class Service:
    def __init__(self, adapter, web_root=None, token=None):
        self.adapter = adapter
        self.web_root = web_root
        self.token = token
        self.signing_key = secrets.token_bytes(32)

    def signature(self, path, expires):
        return hmac.digest(self.signing_key, f'{path}\n{expires}'.encode(), 'sha256').hex()

    def resolve(self, request):
        path, args, data = request.path, request.args, self.adapter
        if path == '/v1/health':
            return data.health()
        if path == '/v1/manifest.json':
            return data.get_manifest()
        if path == '/v1/songs':
            try:
                limit, offset = int(args.get('limit', 50)), int(args.get('offset', 0))
            except ValueError:
                raise BadRequest('Invalid pagination') from None
            if not (0 <= limit <= 500 and offset >= 0):
                raise BadRequest('Invalid pagination')
            return data.list_songs(args.get('q', ''), args.get('genre', ''), limit, offset)
        if m := re.fullmatch(r'/v1/songs/(\d{6})', path):
            return data.get_song(m[1])
        if m := re.fullmatch(r'/v1/packs/(tables-xml\.zip|slide-table\.zip|audio-cue-index\.json)', path):
            return data.get_pack(m[1])
        if m := re.fullmatch(r'/v1/chart/(\d{6})/(\d{2}(?:_[LR])?)\.ma2', path, re.I):
            return data.get_chart(*m.groups())
        if m := re.fullmatch(r'/v1/audio/([\w-]+)/(\d+)\.(ogg|wav|mp3|m4a)', path):
            return data.get_audio(m[1], int(m[2]), m[3])
        if m := re.fullmatch(r'/v1/movie/([\w-]+)\.(mp4|webm)', path):
            return data.get_movie(*m.groups())
        if m := re.fullmatch(r'/v1/image/([\w-]+)/([\w.-]+(?:/[\w.-]+)*)', path):
            if (args.get('fmt', 'png').lower() != 'png' or
                ('fmt' not in args and 'Accept' in request.headers and request.accept_mimetypes['image/png'] == 0)):
                raise NotAcceptable('Available image format: PNG')
            return data.get_image(*m.groups(), 'png')
        if path.startswith('/v1/prefab/'):
            return data.get_prefab(path.removeprefix('/v1/prefab/'))
        raise NotFound()

    def api(self, request):
        path, args = request.path, request.args
        if any(p in ('.', '..') for p in path.split('/')):
            raise NotFound()
        media = path.startswith(('/v1/audio/', '/v1/movie/', '/v1/image/'))
        issue = media and args.get('ticket') == '1'
        if self.token:
            bearer = hmac.compare_digest(request.headers.get('Authorization', '').encode(), ('Bearer ' + self.token).encode())
            expiry = args.get('expires', type=int) or 0
            signed = media and not issue and expiry > time.time() and hmac.compare_digest(
                args.get('sig', '').encode(), self.signature(path, expiry).encode())
            if not (bearer or signed):
                return Response(status=401, headers={'WWW-Authenticate': 'Bearer'})
        if 'v' in args and getattr(self.adapter, 'revision', args['v']) != args['v']:
            raise NotFound('Unknown content revision')
        if issue:
            query = {k: args[k] for k in ('fmt', 'v') if k in args}
            if self.token:
                expiry = int(time.time()) + 900
                query.update(expires=expiry, sig=self.signature(path, expiry))
            result = JsonResult({'url': path + ('?' + urlencode(query) if query else '')})
        else:
            result = self.resolve(request)
        if isinstance(result, FileResult):
            return serve_file(request, result.path, result.content_type)
        if isinstance(result, RedirectResult):
            return redirect(result.url, result.status)
        if isinstance(result, Response):
            return result
        if isinstance(result, JsonResult):
            response = Response(json.dumps(result.data, ensure_ascii=False, separators=(',', ':')), content_type='application/json')
        elif isinstance(result, BytesResult):
            response = Response(result.data, content_type=result.content_type)
        else:
            raise TypeError('Unknown adapter result')
        if issue:
            response.headers['Cache-Control'] = 'no-store'
        response.add_etag()
        return response.make_conditional(request, accept_ranges=True, complete_length=response.content_length)

    @Request.application
    def __call__(self, request):
        context = current_request.set(request)
        try:
            if request.method == 'OPTIONS':
                result = Response(status=204)
            elif request.method not in ('GET', 'HEAD'):
                result = Response(status=405, headers={'Allow': 'GET, HEAD, OPTIONS'})
            elif self.web_root and not request.path.startswith('/v1/'):
                rel = request.path.lstrip('/') or 'index.html'
                resp = send_from_directory(self.web_root, rel, request.environ, conditional=True)
                lower = rel.lower()
                if lower.endswith('.br'):
                    resp.headers['Content-Encoding'] = 'br'
                    base = lower[:-3]
                elif lower.endswith('.gz'):
                    resp.headers['Content-Encoding'] = 'gzip'
                    base = lower[:-3]
                else:
                    base = lower
                if base.endswith('.wasm'):
                    resp.headers['Content-Type'] = 'application/wasm'
                elif base.endswith('.js'):
                    resp.headers['Content-Type'] = 'application/javascript; charset=utf-8'
                elif base.endswith('.data'):
                    resp.headers['Content-Type'] = 'application/octet-stream'
                return resp
            else:
                result = self.api(request)
        except KeyError:
            result = NotFound().get_response(request.environ)
        except HTTPException as exc:
            result = exc.get_response(request.environ)
        except Exception:
            logging.exception('Processing %s', request.path)
            result = Response('Content processing failed', status=500)
        finally:
            current_request.reset(context)
        if self.token or result.status_code >= 300:
            result.headers['Cache-Control'] = 'no-store'
        elif 'v' in request.args:
            result.headers.setdefault('Cache-Control', 'public, max-age=31536000, immutable')
        result.headers.setdefault('Cache-Control', 'no-cache')
        if request.path.startswith('/v1/image/'):
            result.vary.add('Accept')
        result.headers.update({'Access-Control-Allow-Origin': '*', 'Access-Control-Allow-Methods': 'GET, HEAD, OPTIONS',
            'Access-Control-Allow-Headers': 'Authorization, Range, If-None-Match, If-Range, If-Modified-Since',
            'Access-Control-Expose-Headers': 'Content-Length, Content-Range, Accept-Ranges, ETag'})
        return result


class AccessLog(WSGIRequestHandler):
    def log_request(self, code='-', size='-'):
        self.log('info', '%s %s %s', self.command, self.path.partition('?')[0], code)


def main():
    parser = argparse.ArgumentParser(description='SDEZ unified content server')
    parser.add_argument('--data-root', type=Path)
    parser.add_argument('--option-root', type=Path, help='Additional N??? packages (default: DATA_ROOT/opt)')
    parser.add_argument('--asset-pipeline', type=Path)
    parser.add_argument('--prefab-root', type=Path, help='Prebuilt Unity 6 bundles: PLATFORM/CATEGORY/path.ab')
    if os.environ.get('XDG_CACHE_HOME'):
        cache = Path(os.environ['XDG_CACHE_HOME'])
    elif sys.platform == 'darwin':
        cache = Path.home() / 'Library/Caches'
    elif os.name == 'nt':
        cache = Path(os.environ['LOCALAPPDATA'])
    else:
        cache = Path.home() / '.cache'
    parser.add_argument('--cache-dir', type=Path, default=os.environ.get('MAIMAI_SERVER_CACHE') or cache / 'maimai/content-server')
    parser.add_argument('--host', default='127.0.0.1')
    parser.add_argument('--port', type=int, default=4178)
    parser.add_argument('--web-root', type=Path, help='Serve a built WebGL player alongside /v1/')
    parser.add_argument('--api-token')
    parser.add_argument('--adapter', default='local-sdez')
    parser.add_argument('--adapter-config', type=Path)
    parser.add_argument('--adapter-opt', action='append', default=[], metavar='KEY=VALUE')
    parser.add_argument('--list-adapters', action='store_true')
    args = parser.parse_args()
    if args.list_adapters:
        print('\n'.join(BUILTINS))
        return
    try:
        options = json.loads(args.adapter_config.read_text()) if args.adapter_config else {}
        if not isinstance(options, dict):
            raise ValueError('Expected a JSON object')
        options.update(dict(item.split('=', 1) for item in args.adapter_opt))
        if args.adapter in ('local-sdez', 'lxns'):
            root = options.get('fallback_data_root')
            if args.adapter == 'local-sdez':
                root = args.data_root or options.get('data_root') or os.getenv('MAIMAI_SERVER_DATA_ROOT') or \
                       os.getenv('MAIMAI_DATA_ROOT')
                if not root:
                    parser.error('Pass --data-root PATH or set MAIMAI_DATA_ROOT to StreamingAssets')
                options['data_root'] = root
            cache = args.cache_dir.resolve()
            if cache.is_relative_to(REPO) or (root and cache.is_relative_to(Path(root).resolve())):
                parser.error('Choose a cache outside the repository and StreamingAssets')
            options.update(cache_dir=cache, option_root=args.option_root or options.get('option_root'),
                           asset_pipeline=args.asset_pipeline or options.get('asset_pipeline') or REPO / 'tools/asset_pipeline',
                           prefab_root=args.prefab_root or options.get('prefab_root'))
        data = load_adapter(args.adapter, options)
    except (ValueError, ImportError, AttributeError, KeyError, OSError, HTTPException) as exc:
        parser.error(str(exc))

    def shutdown(signum, frame):
        raise SystemExit(0)

    signal.signal(signal.SIGTERM, shutdown)
    try:
        print(f'{data.name} ready', flush=True)
        run_simple(args.host, args.port, Service(data, args.web_root, args.api_token), threaded=True, request_handler=AccessLog)
    finally:
        data.close()


if __name__ == '__main__':
    main()
