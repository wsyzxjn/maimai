"""Use another v1 API as a source. Private upstreams issue scoped URLs for redirects."""
from contextvars import ContextVar
from urllib.parse import urljoin, urlsplit

import requests
from werkzeug.exceptions import BadGateway
from werkzeug.wrappers import Response

from adapter import ContentAdapter, JsonResult, RedirectResult

# The service supplies transport details for the built-in streaming proxy only.
current_request = ContextVar('content_request', default=None)


class UpstreamSession(requests.Session):
    def __init__(self, origin_headers):
        super().__init__()
        self.origin_headers = origin_headers
        self.headers.update(origin_headers)

    def rebuild_auth(self, prepared_request, response):
        super().rebuild_auth(prepared_request, response)
        if self.should_strip_auth(response.request.url, prepared_request.url):
            for key in self.origin_headers:
                prepared_request.headers.pop(key, None)


class HttpUpstreamAdapter(ContentAdapter):
    name = 'http-upstream'

    def __init__(self, options):
        self.base = options['base_url'].rstrip('/') + '/'
        if urlsplit(self.base).scheme not in ('http', 'https'):
            raise ValueError('base_url must be HTTP(S)')
        self.mode = options.get('mode', 'proxy')
        if self.mode not in ('proxy', 'redirect'):
            raise ValueError('mode must be proxy or redirect')
        self.headers = {}
        if options.get('token'):
            self.headers['Authorization'] = 'Bearer ' + options['token']
        if options.get('header'):
            key, value = options['header'].split(':', 1)
            self.headers[key.strip()] = value.strip()

    def _fetch(self, path, *, params=None, stream=False):
        req = current_request.get()
        params = dict(params or {})
        if req is not None and 'v' in req.args:
            params['v'] = req.args['v']
        conditions = ('Range', 'If-Range', 'If-None-Match', 'If-Modified-Since')
        headers = {k: req.headers[k] for k in conditions if stream and req is not None and k in req.headers}
        try:
            with UpstreamSession(self.headers) as session:
                return session.request(req.method if stream and req is not None else 'GET', self.base + 'v1/' + path,
                                       headers=headers, params=params, stream=True, timeout=(10, 180))
        except requests.RequestException:
            raise BadGateway('Upstream unavailable') from None

    def _json(self, path, params=None):
        with self._fetch(path, params=params) as upstream:
            if upstream.status_code == 404:
                raise KeyError(path)
            if not upstream.ok:
                raise BadGateway(f'Upstream returned {upstream.status_code}')
            try:
                return upstream.json()
            except requests.exceptions.JSONDecodeError:
                raise BadGateway('Invalid upstream JSON') from None

    def health(self):
        info = self._json('health')
        return JsonResult(dict(info, adapter=self.name))

    def get_manifest(self):
        return JsonResult(dict(self._json('manifest.json'), adapter=self.name))

    def list_songs(self, q, genre, limit, offset):
        return JsonResult(self._json('songs', dict(q=q, genre=genre, limit=limit, offset=offset)))

    def get_song(self, music_id):
        return JsonResult(self._json('songs/' + music_id))

    def _asset(self, path, media=False, params=None):
        if media and self.mode == 'redirect':
            if self.headers:
                ticket = self._json(path, dict(params or {}, ticket='1'))
                return RedirectResult(urljoin(self.base, ticket['url']))
            query = dict(params or {})
            req = current_request.get()
            if req is not None and 'v' in req.args:
                query['v'] = req.args['v']
            return RedirectResult(requests.Request('GET', self.base + 'v1/' + path, params=query).prepare().url)
        upstream = self._fetch(path, stream=True, params=params)
        headers = {k: upstream.headers[k] for k in ('Content-Type', 'Content-Length', 'Content-Range', 'Accept-Ranges',
                   'Content-Encoding', 'ETag', 'Last-Modified') if k in upstream.headers}
        response = Response(upstream.raw.stream(65536, decode_content=False), status=upstream.status_code, headers=headers)
        response.call_on_close(upstream.close)
        return response

    def get_pack(self, name):
        return self._asset('packs/' + name)

    def get_chart(self, music_id, diff):
        return self._asset(f'chart/{music_id}/{diff}.ma2')

    def get_audio(self, bank, cue_id, fmt):
        return self._asset(f'audio/{bank}/{cue_id}.{fmt}', True)

    def get_movie(self, movie_key, fmt):
        return self._asset(f'movie/{movie_key}.{fmt}', True)

    def get_image(self, category, rel_path, fmt):
        return self._asset(f'image/{category}/{rel_path}', True, {'fmt': fmt})

    def get_prefab(self, path):
        return self._asset('prefab/' + path)
