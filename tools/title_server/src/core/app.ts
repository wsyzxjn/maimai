import { Hono } from "hono";
import {
  decodeRequestBody,
  encodeResponseBody,
  md5Hex,
  parseAesKeyOrIv,
  type CryptoConfig,
} from "./crypto";
import type { ServerConfig } from "./defaults";
import { ALL_SDEZ_APIS, handleSdezApi, resolveAimeCard } from "./handlers";
import type { AssetBucket, KvStore } from "./store";

export interface AppOptions {
  store: KvStore;
  config: ServerConfig;
  crypto?: CryptoConfig;
  assets?: AssetBucket;
}

const CORS_HEADERS: Record<string, string> = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Methods": "GET, POST, OPTIONS",
  "Access-Control-Allow-Headers":
    "Content-Type, Authorization, Bearer, User-Agent, Content-Encoding, charset, Mai-Encoding, Range, If-None-Match",
  "Access-Control-Expose-Headers": "Bearer, Content-Length, Content-Range, Accept-Ranges, ETag",
};

function jsonResponse(data: unknown, status = 200, extra?: Record<string, string>): Response {
  // Avoid Response.json() for EdgeOne Edge Functions V8 runtime compatibility.
  return new Response(JSON.stringify(data), {
    status,
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      ...CORS_HEADERS,
      ...extra,
    },
  });
}

export function parseEnvConfig(env: Record<string, string | undefined>, runtime: string): {
  config: ServerConfig;
  crypto: CryptoConfig;
} {
  const aesKey = parseAesKeyOrIv(env.MAIMAI_AES_KEY);
  const aesIv = parseAesKeyOrIv(env.MAIMAI_AES_IV);
  const eventIds = (env.MAIMAI_EVENT_IDS ?? "1")
    .split(",")
    .map((s) => Number(s.trim()))
    .filter((n) => Number.isInteger(n) && n > 0);
  return {
    config: {
      runtime,
      serverName: env.MAIMAI_SERVER_NAME || `Sinmai ${runtime}`,
      romVersion: env.MAIMAI_ROM_VERSION || "1.70.00",
      dataVersion: env.MAIMAI_DATA_VERSION || "1.70.00",
      eventIds: eventIds.length > 0 ? eventIds : [1],
      apiToken: env.MAIMAI_SERVER_TOKEN || undefined,
      accessKey: env.MAIMAI_ACCESS_KEY || undefined,
    },
    crypto: {
      aesKey,
      aesIv,
      salt: env.MAIMAI_OBFUSCATE_SALT || "",
    },
  };
}

function guessContentType(path: string): { contentType: string; contentEncoding?: string } {
  let clean = path.toLowerCase();
  let contentEncoding: string | undefined;
  if (clean.endsWith(".br")) {
    contentEncoding = "br";
    clean = clean.slice(0, -3);
  } else if (clean.endsWith(".gz")) {
    contentEncoding = "gzip";
    clean = clean.slice(0, -3);
  }
  if (clean.endsWith(".html")) return { contentType: "text/html; charset=utf-8", contentEncoding };
  if (clean.endsWith(".js") || clean.endsWith(".mjs")) return { contentType: "application/javascript; charset=utf-8", contentEncoding };
  if (clean.endsWith(".wasm")) return { contentType: "application/wasm", contentEncoding };
  if (clean.endsWith(".json")) return { contentType: "application/json; charset=utf-8", contentEncoding };
  if (clean.endsWith(".css")) return { contentType: "text/css; charset=utf-8", contentEncoding };
  if (/\.jpe?g$/.test(clean)) return { contentType: "image/jpeg", contentEncoding };
  if (clean.endsWith(".pack")) return { contentType: "application/octet-stream", contentEncoding };
  if (clean.endsWith(".png")) return { contentType: "image/png", contentEncoding };
  if (clean.endsWith(".mp3")) return { contentType: "audio/mpeg", contentEncoding };
  if (clean.endsWith(".ogg")) return { contentType: "audio/ogg", contentEncoding };
  if (clean.endsWith(".wav")) return { contentType: "audio/wav", contentEncoding };
  if (clean.endsWith(".mp4")) return { contentType: "video/mp4", contentEncoding };
  if (clean.endsWith(".webm")) return { contentType: "video/webm", contentEncoding };
  if (clean.endsWith(".zip")) return { contentType: "application/zip", contentEncoding };
  if (clean.endsWith(".ma2") || clean.endsWith(".xml") || clean.endsWith(".txt"))
    return { contentType: "text/plain; charset=utf-8", contentEncoding };
  return { contentType: "application/octet-stream", contentEncoding };
}

function readCookie(header: string | undefined, name: string): string {
  if (!header) return "";
  for (const part of header.split(";")) {
    const eq = part.indexOf("=");
    if (eq <= 0) continue;
    if (part.slice(0, eq).trim() === name) return decodeURIComponent(part.slice(eq + 1).trim());
  }
  return "";
}

function checkAccessKey(req: Request, accessKey?: string): { ok: boolean; setCookie?: string } {
  if (!accessKey) return { ok: true };
  const url = new URL(req.url);
  const queryKey = url.searchParams.get("key") ?? "";
  if (queryKey === accessKey) {
    const secure = url.protocol === "https:" ? "; Secure" : "";
    return {
      ok: true,
      setCookie: `sinmai_key=${encodeURIComponent(accessKey)}; Path=/; Max-Age=2592000; HttpOnly; SameSite=Lax${secure}`,
    };
  }
  const auth = req.headers.get("Authorization") ?? "";
  if (auth === `Bearer ${accessKey}`) return { ok: true };
  if (readCookie(req.headers.get("Cookie") ?? undefined, "sinmai_key") === accessKey) return { ok: true };
  return { ok: false };
}

function acceptsBrotli(request: Request): boolean {
  // Workers normalizes the header at the edge and exposes the original in cf.
  const cf = (request as Request & { cf?: { clientAcceptEncoding?: string } }).cf;
  const encodings = cf?.clientAcceptEncoding ?? request.headers.get("Accept-Encoding") ?? "";
  let wildcard = false;
  for (const entry of encodings.toLowerCase().split(",")) {
    const match = /^\s*(br|\*)\s*(?:;\s*q\s*=\s*(0(?:\.\d{0,3})?|1(?:\.0{0,3})?))?\s*$/.exec(entry);
    if (!match) continue;
    const accepted = Number(match[2] ?? 1) > 0;
    if (match[1] === "br") return accepted;
    wildcard = accepted;
  }
  return wildcard;
}

async function serveAssetFromBucket(assets: AssetBucket, request: Request, path = new URL(request.url).pathname): Promise<Response | null> {
  const pathname = decodeURIComponent(path).replace(/^\/+/, "") || "index.html";
  if (pathname.split("/").some((seg) => seg === "." || seg === "..")) return null;

  let candidates: string[];
  if (pathname.startsWith("v1/image/")) {
    const stem = pathname.replace(/\.(?:png|jpe?g)$/i, "");
    const lower = stem.toLowerCase();
    candidates = [stem + ".jpg", lower + ".jpg", stem + ".png", lower + ".png"];
  } else {
    candidates = [pathname, pathname.toLowerCase()];
  }

  const negotiable = !/\.(?:br|gz)$/i.test(pathname) && (pathname.startsWith("v1/packs/") ||
    pathname === "index.html" || /\.(?:js|css|json|pack|ma2|xml)$/i.test(pathname));
  const preferBr = negotiable && acceptsBrotli(request);
  for (const key of new Set(candidates)) {
    const compressed = preferBr ? await assets.get(key + ".br") : null;
    const obj = compressed ?? await assets.get(key);
    if (!obj) continue;
    const guessed = guessContentType(key);
    const isImmutable = key.startsWith("Build/") || key.startsWith("v1/audio/") || key.startsWith("v1/image/") || key.startsWith("v1/chart/") || key.startsWith("v1/packs/");
    const headers: Record<string, string> = {
      "Content-Type": compressed ? guessed.contentType : obj.contentType || guessed.contentType,
      "Cache-Control": isImmutable ? "public, max-age=31536000, immutable" : "no-cache",
      ...CORS_HEADERS,
      ...(negotiable ? { Vary: "Accept-Encoding" } : {}),
    };
    const encoding = compressed ? "br" : obj.contentEncoding || guessed.contentEncoding;
    if (encoding) headers["Content-Encoding"] = encoding;
    if (obj.etag) headers.ETag = obj.etag;
    if (obj.size !== undefined) headers["Content-Length"] = String(obj.size);
    const init: ResponseInit & { encodeBody?: "manual" } = { status: 200, headers };
    if (encoding) init.encodeBody = "manual";
    return new Response(obj.body as BodyInit, init);
  }
  return null;
}

export function createTitleServerApp(options: AppOptions): Hono {
  const { store, config, assets } = options;
  const cryptoCfg: CryptoConfig = options.crypto ?? {};

  const routeMap = new Map<string, string>();
  for (const api of ALL_SDEZ_APIS) {
    routeMap.set(api, api);
    if (cryptoCfg.salt) {
      routeMap.set(md5Hex(api + cryptoCfg.salt), api);
    }
  }

  const app = new Hono();

  app.options("*", () => new Response(null, { status: 204, headers: CORS_HEADERS }));

  app.get("/health", () =>
    jsonResponse({
      ok: true,
      runtime: config.runtime,
      storage: store.kind,
      assets: assets?.kind ?? "none",
      serverName: config.serverName,
      gameVersion: config.romVersion,
      encrypted: Boolean(cryptoCfg.aesKey && cryptoCfg.aesIv),
      obfuscated: Boolean(cryptoCfg.salt),
      accessKeyProtected: Boolean(config.accessKey),
    }),
  );

  app.use("*", async (c, next) => {
    if (c.req.path === "/health") return next();
    const gate = checkAccessKey(c.req.raw, config.accessKey);
    if (!gate.ok) {
      return jsonResponse({ ok: false, error: "Access key required (?key=...)" }, 401);
    }
    await next();
    if (gate.setCookie) {
      c.res.headers.append("Set-Cookie", gate.setCookie);
    }
  });

  app.get("/v1/health", async (c) => {
    if (assets) {
      const fromBucket = await serveAssetFromBucket(assets, c.req.raw, "/v1/health.json");
      if (fromBucket) return fromBucket;
      return jsonResponse({
        ok: true,
        apiVersion: "1.0",
        adapter: `static-${assets.kind}`,
        version: "1.70.0",
        capabilities: ["packs", "chart", "audio", "image"],
      });
    }
    return jsonResponse({ ok: false, error: "No static asset bucket configured" }, 404);
  });

  app.get("/", async (c) => {
    if (assets) {
      const served = await serveAssetFromBucket(assets, c.req.raw);
      if (served) return served;
    }
    return jsonResponse({
      ok: true,
      service: "sinmai-serverless-title-server",
      runtime: config.runtime,
      storage: store.kind,
      assets: assets?.kind ?? "none",
      gameVersion: config.romVersion,
      encrypted: Boolean(cryptoCfg.aesKey && cryptoCfg.aesIv),
      obfuscated: Boolean(cryptoCfg.salt),
      apis: ALL_SDEZ_APIS.length,
    });
  });

  app.post("/aime/resolve", async (c) => {
    if (config.apiToken) {
      const auth = c.req.header("Authorization") ?? "";
      if (auth !== `Bearer ${config.apiToken}`) {
        return jsonResponse({ ok: false, error: "Unauthorized" }, 401);
      }
    }
    let payload: { accessCode?: string; nickname?: string; playerUuid?: string } = {};
    try {
      const text = await c.req.text();
      if (text.trim()) payload = JSON.parse(text) as { accessCode?: string; nickname?: string; playerUuid?: string };
    } catch {
      return jsonResponse({ ok: false, error: "Invalid JSON body" }, 400);
    }
    const resolved = await resolveAimeCard(store, config, payload.accessCode, payload.nickname, payload.playerUuid);
    return jsonResponse({ ok: true, ...resolved });
  });

  app.get("/*", async (c) => {
    if (!assets) return jsonResponse({ ok: false, error: "Not found" }, 404);
    const served = await serveAssetFromBucket(assets, c.req.raw);
    if (served) return served;
    return jsonResponse({ ok: false, error: "Asset not found" }, 404);
  });

  // Match both root `/<api>` and prefixed `/Maimai2Servlet/<api>` routes.
  app.post("/*", async (c) => {
    const url = new URL(c.req.url);
    const segments = url.pathname.split("/").filter(Boolean);
    const leaf = segments[segments.length - 1] ?? "";
    const apiName = routeMap.get(leaf);
    if (!apiName) {
      return jsonResponse({ ok: false, error: `Unknown SDEZ API route: ${leaf}` }, 404);
    }
    try {
      const rawBytes = new Uint8Array(await c.req.arrayBuffer());
      const requestJson = await decodeRequestBody(rawBytes, cryptoCfg);
      const result = await handleSdezApi(apiName, requestJson, store, config);
      const encoded = await encodeResponseBody(result.body, cryptoCfg);
      const headers: Record<string, string> = {
        "Content-Type": "application/octet-stream",
        ...CORS_HEADERS,
      };
      if (result.bearer) {
        headers.Bearer = result.bearer;
      }
      return new Response(encoded as BodyInit, { status: 200, headers });
    } catch (error) {
      const message = error instanceof Error ? error.message : String(error);
      return jsonResponse({ ok: false, apiName, error: message }, 400);
    }
  });

  return app;
}
