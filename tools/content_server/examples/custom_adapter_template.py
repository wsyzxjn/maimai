"""One-file adapter: v1 metadata plus optional public CDN assets.

Copy this file anywhere and pass --adapter /path/to/custom_adapter_template.py.
Example options: {"base_url": "http://127.0.0.1:4178", "mode": "redirect"}.
Add "token" for a protected metadata origin.
Set base_url to a v1 API. Without cdn_url, its own media endpoints are used.
With cdn_url, publish the encoded files under audio/, movie/ and image/.
"""
from urllib.parse import quote, urlsplit

from adapter import RedirectResult
from adapters.http_upstream import HttpUpstreamAdapter


class MyLibrary(HttpUpstreamAdapter):
    name = 'my-library'

    def __init__(self, options):
        # Reuse upstream metadata, pagination, archive streaming and chart handling.
        # token and header apply to the metadata origin. mode controls its media.
        super().__init__(options)
        self.cdn = options.get('cdn_url', '').rstrip('/')
        if self.cdn and urlsplit(self.cdn).scheme not in ('http', 'https'):
            raise ValueError('cdn_url must be an absolute HTTP(S) URL')

    def media_object(self, key):
        """Translate a logical key to an already-encoded object in your store.

        For a private bucket, use your storage SDK to presign a GET here and
        return RedirectResult(presigned_url). The player follows the Location
        and sends subsequent byte-range reads directly to the storage service.
        """
        return RedirectResult(self.cdn + '/' + quote(key, safe='/'))

    def get_audio(self, bank, cue_id, fmt):
        if self.cdn:
            return self.media_object(f'audio/{bank}/{cue_id}.{fmt}')
        return super().get_audio(bank, cue_id, fmt)

    def get_movie(self, movie_key, fmt):
        if self.cdn:
            return self.media_object(f'movie/{movie_key}.{fmt}')
        return super().get_movie(movie_key, fmt)

    def get_image(self, category, rel_path, fmt):
        if self.cdn:
            stem = rel_path.removesuffix('.png')
            return self.media_object(f'image/{category}/{stem}.{fmt}')
        return super().get_image(category, rel_path, fmt)

    # To integrate a non-v1 library, override list_songs and get_song to map
    # its IDs, credits, difficulties and delivery paths into the v1 schema.
    # Return JsonResult for these hooks. Keep the detail shape identical to
    # each item in a list page. Game startup also needs both XML ZIPs and the
    # cue index described in external-api-v1.md.
    #
    # A custom get_chart may return BytesResult(raw_ma2, 'text/plain') or
    # FileResult(path, 'text/plain'). Raise KeyError when a key is absent.
    # Hooks can run concurrently. Reuse your upstream SDK for auth, object
    # signing and connection management. Close owned clients in close().
