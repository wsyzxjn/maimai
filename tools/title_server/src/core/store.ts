export interface KvStore {
  readonly kind: string;
  get<T>(key: string): Promise<T | null>;
  put<T>(key: string, value: T): Promise<void>;
  delete(key: string): Promise<void>;
}

export function sanitizeKey(key: string): string {
  // EdgeOne KV restricts keys to alphanumeric and underscore characters (<= 512 bytes).
  return key.replace(/[^A-Za-z0-9_]/g, "_").slice(0, 512);
}

export class MemoryStore implements KvStore {
  readonly kind = "memory";
  private readonly map = new Map<string, string>();

  async get<T>(key: string): Promise<T | null> {
    const raw = this.map.get(sanitizeKey(key));
    return raw === undefined ? null : (JSON.parse(raw) as T);
  }

  async put<T>(key: string, value: T): Promise<void> {
    this.map.set(sanitizeKey(key), JSON.stringify(value));
  }

  async delete(key: string): Promise<void> {
    this.map.delete(sanitizeKey(key));
  }
}

export interface CloudflareD1Like {
  prepare(query: string): {
    bind(...values: unknown[]): {
      first<T = Record<string, unknown>>(): Promise<T | null>;
      run(): Promise<unknown>;
    };
  };
  exec?(query: string): Promise<unknown>;
}

export class CloudflareD1Store implements KvStore {
  readonly kind = "d1";
  private initialized = false;

  constructor(private readonly db: CloudflareD1Like) {}

  private async ensureTable(): Promise<void> {
    if (this.initialized) return;
    this.initialized = true;
    try {
      await this.db
        .prepare(
          "CREATE TABLE IF NOT EXISTS kv_store (k TEXT PRIMARY KEY NOT NULL, v TEXT NOT NULL, updated_at INTEGER NOT NULL)",
        )
        .bind()
        .run();
    } catch {
      // Table may already exist via migration.
    }
  }

  async get<T>(key: string): Promise<T | null> {
    await this.ensureTable();
    const row = await this.db
      .prepare("SELECT v FROM kv_store WHERE k = ?")
      .bind(sanitizeKey(key))
      .first<{ v: string }>();
    return row ? (JSON.parse(row.v) as T) : null;
  }

  async put<T>(key: string, value: T): Promise<void> {
    await this.ensureTable();
    await this.db
      .prepare(
        "INSERT INTO kv_store (k, v, updated_at) VALUES (?, ?, ?) ON CONFLICT(k) DO UPDATE SET v = excluded.v, updated_at = excluded.updated_at",
      )
      .bind(sanitizeKey(key), JSON.stringify(value), Date.now())
      .run();
  }

  async delete(key: string): Promise<void> {
    await this.ensureTable();
    await this.db.prepare("DELETE FROM kv_store WHERE k = ?").bind(sanitizeKey(key)).run();
  }
}

export interface WebKvLike {
  get(key: string, type?: "text" | "json"): Promise<unknown>;
  put(key: string, value: string): Promise<void>;
  delete(key: string): Promise<void>;
}

export class WebKvStore implements KvStore {
  constructor(
    readonly kind: string,
    private readonly kv: WebKvLike,
  ) {}

  async get<T>(key: string): Promise<T | null> {
    const raw = await this.kv.get(sanitizeKey(key), "text");
    if (raw === null || raw === undefined || raw === "") return null;
    if (typeof raw === "string") return JSON.parse(raw) as T;
    return raw as T;
  }

  async put<T>(key: string, value: T): Promise<void> {
    await this.kv.put(sanitizeKey(key), JSON.stringify(value));
  }

  async delete(key: string): Promise<void> {
    await this.kv.delete(sanitizeKey(key));
  }
}

export interface AssetObject {
  body: ReadableStream | Uint8Array | ArrayBuffer;
  contentType?: string;
  contentEncoding?: string;
  etag?: string;
  size?: number;
}

export interface AssetBucket {
  readonly kind: string;
  get(key: string): Promise<AssetObject | null>;
}

export interface CloudflareR2ObjectLike {
  body: ReadableStream;
  size?: number;
  httpEtag?: string;
  httpMetadata?: {
    contentType?: string;
    contentEncoding?: string;
  };
}

export interface CloudflareR2Like {
  get(key: string): Promise<CloudflareR2ObjectLike | null>;
}

export class CloudflareR2AssetBucket implements AssetBucket {
  readonly kind = "r2";

  constructor(private readonly bucket: CloudflareR2Like) {}

  async get(key: string): Promise<AssetObject | null> {
    const obj = await this.bucket.get(key);
    if (!obj) return null;
    return {
      body: obj.body,
      contentType: obj.httpMetadata?.contentType,
      contentEncoding: obj.httpMetadata?.contentEncoding,
      etag: obj.httpEtag,
      size: obj.size,
    };
  }
}

export class HttpOriginAssetBucket implements AssetBucket {
  readonly kind = "http-origin";
  private readonly baseUrl: string;

  constructor(origin: string) {
    this.baseUrl = origin.replace(/\/+$/, "");
  }

  async get(key: string): Promise<AssetObject | null> {
    const res = await fetch(`${this.baseUrl}/${key.replace(/^\/+/, "")}`);
    if (!res.ok || !res.body) return null;
    return {
      body: res.body,
      contentType: res.headers.get("Content-Type") ?? undefined,
      contentEncoding: res.headers.get("Content-Encoding") ?? undefined,
      etag: res.headers.get("ETag") ?? undefined,
      size: Number(res.headers.get("Content-Length") ?? 0) || undefined,
    };
  }
}
