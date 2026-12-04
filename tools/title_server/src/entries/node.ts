import { createServer } from "node:http";
import { mkdirSync, readFileSync, writeFileSync, unlinkSync, existsSync, statSync } from "node:fs";
import { join, resolve } from "node:path";
import { createTitleServerApp, parseEnvConfig } from "../core/app";
import { sanitizeKey, type AssetBucket, type AssetObject, type KvStore } from "../core/store";

class FileStore implements KvStore {
  readonly kind = "file";

  constructor(private readonly dir: string) {
    mkdirSync(dir, { recursive: true });
  }

  private pathOf(key: string): string {
    return join(this.dir, `${sanitizeKey(key)}.json`);
  }

  async get<T>(key: string): Promise<T | null> {
    const file = this.pathOf(key);
    if (!existsSync(file)) return null;
    return JSON.parse(readFileSync(file, "utf8")) as T;
  }

  async put<T>(key: string, value: T): Promise<void> {
    writeFileSync(this.pathOf(key), JSON.stringify(value, null, 2), "utf8");
  }

  async delete(key: string): Promise<void> {
    const file = this.pathOf(key);
    if (existsSync(file)) unlinkSync(file);
  }
}

class LocalStaticBucket implements AssetBucket {
  readonly kind = "local-static";

  constructor(private readonly root: string) {}

  async get(key: string): Promise<AssetObject | null> {
    const file = resolve(this.root, key.replace(/^\/+/, ""));
    if (!file.startsWith(this.root) || !existsSync(file)) return null;
    const st = statSync(file);
    if (!st.isFile()) return null;
    return { body: new Uint8Array(readFileSync(file)), size: st.size };
  }
}

const port = Number(process.env.PORT ?? process.env.MAIMAI_TITLE_PORT ?? 4180);
const host = process.env.HOST ?? "127.0.0.1";
const dataDir = resolve(process.env.MAIMAI_TITLE_DATA_DIR ?? ".local-data");
const staticDir = process.env.MAIMAI_STATIC_DIR ? resolve(process.env.MAIMAI_STATIC_DIR) : undefined;
const { config, crypto } = parseEnvConfig(process.env, "node");
const assets = staticDir ? new LocalStaticBucket(staticDir) : undefined;
const app = createTitleServerApp({ store: new FileStore(dataDir), config, crypto, assets });

const server = createServer(async (req, res) => {
  try {
    const url = `http://${req.headers.host ?? `${host}:${port}`}${req.url ?? "/"}`;
    const chunks: Buffer[] = [];
    for await (const chunk of req) chunks.push(chunk as Buffer);
    const body = chunks.length > 0 && req.method !== "GET" && req.method !== "HEAD" ? Buffer.concat(chunks) : undefined;
    const headers = new Headers();
    for (const [k, v] of Object.entries(req.headers)) {
      if (Array.isArray(v)) headers.set(k, v.join(", "));
      else if (v !== undefined) headers.set(k, v);
    }
    const response = await app.fetch(new Request(url, { method: req.method, headers, body }));
    res.statusCode = response.status;
    response.headers.forEach((value, key) => res.setHeader(key, value));
    const out = new Uint8Array(await response.arrayBuffer());
    res.end(out);
    console.log(`${req.method} ${req.url} -> ${response.status} (${out.byteLength}B)`);
  } catch (err) {
    res.statusCode = 500;
    res.setHeader("Content-Type", "application/json");
    res.end(JSON.stringify({ ok: false, error: err instanceof Error ? err.message : String(err) }));
  }
});

server.listen(port, host, () => {
  console.log(
    `Sinmai Serverless Title Server (local node) listening on http://${host}:${port}/ (data: ${dataDir}${staticDir ? `, static: ${staticDir}` : ""})`,
  );
});
