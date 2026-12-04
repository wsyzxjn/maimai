# maimai title server

The title server handles player profiles, scores, and virtual Aime card lookup (`/aime/resolve`). Run it locally with Node.js or deploy it to Cloudflare Workers or EdgeOne Pages. Both platforms can also serve the WebGL2 player and game content on the same domain.

## Run locally

From the repository root, install the dependencies, run the protocol tests and type check, build both deployment bundles, and start the local server.

```sh
cd tools/title_server
pnpm install --frozen-lockfile
pnpm test
pnpm run typecheck
pnpm run build
pnpm run dev
```

The server listens at `http://127.0.0.1:4180` and writes saves to `.local-data/`. In the client launcher, select the online save mode, enter the server URL, test the connection, and save.

## Export the player and content

For a saves-only deployment, go directly to your platform below. To host the player too, [build WebGL2](../../README.md#run-webgl2-or-deploy-it) and install the [media conversion dependencies](../content_server/USAGE.md). From the repository root, export the player and the content you have permission to host.

```sh
export MAIMAI_DATA_ROOT="/path/to/Package/Sinmai_Data/StreamingAssets"
export MAIMAI_STATIC_DIR="/path/to/maimai-static"
uv run --no-project --with-requirements tools/content_server/requirements.txt \
  python3 tools/export_r2_assets.py --out "$MAIMAI_STATIC_DIR" --audio-bitrate 192k
```

## Cloudflare Workers

1. Create a D1 database named `sinmai-db`. In `tools/title_server/`, copy `wrangler.example.toml` to `wrangler.toml`, set your domain, and paste the database ID into the `DB` binding.
2. To host the static export, create the R2 bucket `sinmai-assets` used by the `ASSETS` binding. With an authenticated Cloudflare `cf` CLI on your path, run these commands from the repository root. For a saves-only deployment, remove the `[[r2_buckets]]` block and skip the upload.

   ```sh
   python3 tools/upload_r2.py --src "$MAIMAI_STATIC_DIR" --bucket sinmai-assets --dry-run
   python3 tools/upload_r2.py --src "$MAIMAI_STATIC_DIR" --bucket sinmai-assets
   ```

3. From `tools/title_server/`, initialize the database and deploy with Wrangler authenticated to your account.

   ```sh
   pnpm exec wrangler d1 execute sinmai-db --remote --file=./migrations/0001_init.sql
   pnpm exec wrangler deploy
   ```

For Cloudflare KV storage, replace the D1 binding with the template's `KV` namespace binding and skip the SQL migration.

## EdgeOne Pages

1. In the EdgeOne Pages console, bind a KV namespace to your project as `MAIMAI_KV`.
2. To serve the static export, upload its contents to an origin such as R2 or COS and set `MAIMAI_ASSET_ORIGIN` to its accessible base URL.
3. From `tools/title_server/`, run `pnpm run build:eo`. This generates `edgeone/edge-functions/[[default]].js`. Deploy the generated directory with the EdgeOne CLI:

   ```sh
   cd edgeone
   edgeone pages deploy
   ```

## Environment variables

| Variable | Purpose | Default |
| --- | --- | --- |
| `MAIMAI_SERVER_NAME` | Shop name displayed by the client | `Sinmai <runtime>` |
| `MAIMAI_ROM_VERSION`, `MAIMAI_DATA_VERSION` | Reported ROM and data versions | `1.70.00` each |
| `MAIMAI_EVENT_IDS` | Comma-separated event IDs | `1` |
| `MAIMAI_AES_KEY`, `MAIMAI_AES_IV` | AES-CBC key and IV, each 16 UTF-8 bytes or 32 hex digits | Unset |
| `MAIMAI_OBFUSCATE_SALT` | Salt for hashed protocol routes | Unset |
| `MAIMAI_SERVER_TOKEN` | Bearer token for `/aime/resolve` | Unset |
| `MAIMAI_ACCESS_KEY` | Site access key. Visiting `?key=...` sets an access cookie. | Unset |
| `MAIMAI_KV_BINDING` | EdgeOne KV binding name | `MAIMAI_KV` |
| `MAIMAI_ASSET_ORIGIN` | EdgeOne static content origin | Unset |
| `HOST` | Local Node listen address | `127.0.0.1` |
| `PORT`, `MAIMAI_TITLE_PORT` | Local Node port. `PORT` takes precedence. | `4180` |
| `MAIMAI_TITLE_DATA_DIR` | Local Node save directory | `.local-data` |
| `MAIMAI_STATIC_DIR` | Static export directory served by Node | Unset |
