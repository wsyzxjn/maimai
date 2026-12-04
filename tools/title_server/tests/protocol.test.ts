import assert from "node:assert/strict";
import test from "node:test";
import { createTitleServerApp } from "../src/core/app";
import { decodeRequestBody, encodeResponseBody, md5Hex, parseAesKeyOrIv, zlibCompress, zlibDecompress } from "../src/core/crypto";
import { MemoryStore } from "../src/core/store";
import cfWorker from "../src/entries/cloudflare";
import { onRequest as eoOnRequest } from "../src/entries/edgeone";

async function postApi(
  fetcher: (req: Request) => Promise<Response>,
  path: string,
  payload: unknown,
  cryptoCfg: { aesKey?: Uint8Array; aesIv?: Uint8Array; salt?: string } = {},
) {
  const encoded = await encodeResponseBody(payload, cryptoCfg);
  const route = cryptoCfg.salt ? md5Hex(path + cryptoCfg.salt) : path;
  const res = await fetcher(
    new Request(`https://example.test/${route}`, {
      method: "POST",
      headers: { "Content-Type": "application/json", "Content-Encoding": "deflate" },
      body: encoded as BodyInit,
    }),
  );
  assert.equal(res.status, 200, `Expected 200 for ${path}, got ${res.status}`);
  const body = await decodeRequestBody(new Uint8Array(await res.arrayBuffer()), cryptoCfg);
  return { res, body };
}

test("RFC 1950 zlib framing matches Unity GameHttpClient", async () => {
  const sample = new TextEncoder().encode(JSON.stringify({ hello: "sdez170", score: 1009999 }));
  const compressed = await zlibCompress(sample);
  assert.equal(compressed[0], 0x78, "Zlib stream must start with 0x78 CMF byte");
  const restored = await zlibDecompress(compressed);
  assert.deepEqual(restored, sample);
});

test("Full SDEZ 1.70 lifecycle persists profile, options, and scores", async () => {
  const store = new MemoryStore();
  const app = createTitleServerApp({
    store,
    config: {
      runtime: "test",
      serverName: "TestServer",
      romVersion: "1.70.00",
      dataVersion: "1.70.00",
      eventIds: [1, 10],
    },
  });
  const run = (req: Request) => Promise.resolve(app.fetch(req));

  // 1. Health check
  const healthRes = await run(new Request("https://example.test/health"));
  assert.equal(healthRes.status, 200);
  const health = (await healthRes.json()) as { ok: boolean; gameVersion: string };
  assert.equal(health.ok, true);
  assert.equal(health.gameVersion, "1.70.00");

  // 2. HTTP Aime resolve (new 20-digit card)
  const aimeRes = await run(
    new Request("https://example.test/aime/resolve", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ accessCode: "12345678901234567890", nickname: "PLAYER" }),
    }),
  );
  const aime = (await aimeRes.json()) as { ok: boolean; userId: number; accessCode: string; isNew: boolean };
  assert.equal(aime.ok, true);
  assert.equal(aime.userId, 1000001);
  assert.equal(aime.isNew, true);

  // 3. Boot APIs
  const setting = await postApi(run, "GetGameSettingApi", {});
  assert.equal((setting.body.gameSetting as { isMaintenance: boolean }).isMaintenance, false);

  const events = await postApi(run, "GetGameEventApi", { type: 1 });
  assert.equal((events.body.gameEventList as unknown[]).length, 2);

  // 4. Preview for new user
  const previewNew = await postApi(run, "GetUserPreviewApi", { userId: aime.userId });
  assert.equal(previewNew.body.userName, "");
  assert.equal(previewNew.body.lastPlayDate, "");

  // 5. CreateToken + UserLogin (Bearer header required by Unity PacketCreateToken / PacketUserLogin)
  const token = await postApi(run, "CreateTokenApi", { userId: 0 });
  assert.ok(token.res.headers.get("Bearer"));

  const login = await postApi(run, "UserLoginApi", { userId: aime.userId, accessCode: aime.accessCode });
  assert.equal(login.body.returnCode, 1);
  assert.ok(login.res.headers.get("Bearer"));

  // 6. Upload playlog + UpsertUserAll
  const playlog = await postApi(run, "UploadUserPlaylogApi", {
    userId: aime.userId,
    userPlaylog: { musicId: 10125, level: 0, achievement: 1005000 },
  });
  assert.equal(playlog.body.returnCode, 1);

  const upsert = await postApi(run, "UpsertUserAllApi", {
    userId: aime.userId,
    upsertUserAll: {
      userData: [{ userName: "PLAYER", playerRating: 15234, iconId: 42 }],
      userOption: [{ noteSpeed: 22 }],
      userMusicDetailList: [
        {
          musicId: 10125,
          level: 0,
          playCount: 1,
          achievement: 1005000,
          comboStatus: 3,
          syncStatus: 0,
          deluxscoreMax: 1234,
          scoreRank: 13,
          extNum1: 0,
        },
      ],
    },
  });
  assert.equal(upsert.body.returnCode, 1);

  // 7. Logout + Re-login verify cloud persistence
  const logout = await postApi(run, "UserLogoutApi", { userId: aime.userId });
  assert.equal(logout.body.returnCode, 1);

  const previewReturning = await postApi(run, "GetUserPreviewApi", { userId: aime.userId });
  assert.equal(previewReturning.body.userName, "PLAYER");
  assert.equal(previewReturning.body.playerRating, 15234);
  assert.equal(previewReturning.body.iconId, 42);
  assert.ok(String(previewReturning.body.lastPlayDate).length > 0);

  const music = await postApi(run, "GetUserMusicApi", { userId: aime.userId, nextIndex: 0 });
  const list = (music.body.userMusicList as { userMusicDetailList: { musicId: number; achievement: number }[] }[])[0]
    .userMusicDetailList;
  assert.equal(list.length, 1);
  assert.equal(list[0].musicId, 10125);
  assert.equal(list[0].achievement, 1005000);

  const option = await postApi(run, "GetUserOptionApi", { userId: aime.userId });
  assert.equal((option.body.userOption as { noteSpeed: number }).noteSpeed, 22);
});

test("AES-128-CBC + MD5 route obfuscation works end-to-end", async () => {
  const aesKey = parseAesKeyOrIv("0123456789abcdef")!;
  const aesIv = parseAesKeyOrIv("fedcba9876543210")!;
  const salt = "TestSalt170";
  const app = createTitleServerApp({
    store: new MemoryStore(),
    config: {
      runtime: "test",
      serverName: "Encrypted",
      romVersion: "1.70.00",
      dataVersion: "1.70.00",
      eventIds: [1],
    },
    crypto: { aesKey, aesIv, salt },
  });
  const ping = await postApi((r) => Promise.resolve(app.fetch(r)), "Ping", {}, { aesKey, aesIv, salt });
  assert.equal(ping.body.result, "1");
});

test("Cloudflare Workers & EdgeOne Edge Functions entrypoints work with native KV bindings", async () => {
  // Cloudflare Workers with KV binding
  const cfMap = new Map<string, string>();
  const cfKv = {
    get: async (k: string) => cfMap.get(k) ?? null,
    put: async (k: string, v: string) => {
      cfMap.set(k, v);
    },
    delete: async (k: string) => {
      cfMap.delete(k);
    },
  };
  const cfHealth = await cfWorker.fetch(new Request("https://cf.test/health"), { KV: cfKv });
  const cfBody = (await cfHealth.json()) as { runtime: string; storage: string };
  assert.equal(cfBody.runtime, "cloudflare");
  assert.equal(cfBody.storage, "cf-kv");

  // EdgeOne Edge Functions with global MAIMAI_KV binding
  const eoMap = new Map<string, string>();
  const g = globalThis as Record<string, unknown>;
  g.MAIMAI_KV = {
    get: async (k: string) => eoMap.get(k) ?? null,
    put: async (k: string, v: string) => {
      assert.match(k, /^[A-Za-z0-9_]+$/, `EdgeOne KV key must be alphanumeric/underscore only: ${k}`);
      eoMap.set(k, v);
    },
    delete: async (k: string) => {
      eoMap.delete(k);
    },
  };
  try {
    const eoHealth = await eoOnRequest({ request: new Request("https://eo.test/health"), env: {} });
    const eoBody = (await eoHealth.json()) as { runtime: string; storage: string };
    assert.equal(eoBody.runtime, "edgeone");
    assert.equal(eoBody.storage, "edgeone-kv");

    const eoAime = await eoOnRequest({
      request: new Request("https://eo.test/aime/resolve", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ accessCode: "22223333444455556666", nickname: "EDGEONE" }),
      }),
      env: {},
    });
    const eoAimeBody = (await eoAime.json()) as { ok: boolean; userId: number };
    assert.equal(eoAimeBody.ok, true);
    assert.equal(eoAimeBody.userId, 1000001);
    assert.ok(eoMap.has("card_22223333444455556666"));
  } finally {
    delete g.MAIMAI_KV;
  }
});

test("UUID cloud save, R2 Brotli/.png static hosting, and accessKey gate work", async () => {
  const store = new MemoryStore();
  const files = new Map<string, Uint8Array>([
    ["index.html", new TextEncoder().encode("<!doctype html><title>Sinmai</title>")],
    ["Build/WebGL.wasm.br", new Uint8Array([1, 2, 3, 4])],
    ["v1/image/jacket/ui_jacket_000125.png", new Uint8Array([0x89, 0x50, 0x4e, 0x47])],
  ]);
  const assets = {
    kind: "mock-r2",
    async get(key: string) {
      const bytes = files.get(key);
      return bytes ? { body: bytes, size: bytes.byteLength } : null;
    },
  };
  const app = createTitleServerApp({
    store,
    assets,
    config: {
      runtime: "cloudflare",
      serverName: "R2Test",
      romVersion: "1.70.00",
      dataVersion: "1.70.00",
      eventIds: [1],
      accessKey: "secret-pass",
    },
  });

  // Gate blocks without key
  const denied = await app.fetch(new Request("https://play.test/"));
  assert.equal(denied.status, 401);

  // Valid ?key= serves index.html and sets cookie
  const okRoot = await app.fetch(new Request("https://play.test/?key=secret-pass"));
  assert.equal(okRoot.status, 200);
  const setCookie = okRoot.headers.get("Set-Cookie") ?? "";
  assert.ok(setCookie.includes("sinmai_key=secret-pass"));

  // Subsequent requests pass with cookie
  const cookieHeader = { Cookie: "sinmai_key=secret-pass" };
  const wasm = await app.fetch(new Request("https://play.test/Build/WebGL.wasm.br", { headers: cookieHeader }));
  assert.equal(wasm.status, 200);
  assert.equal(wasm.headers.get("Content-Encoding"), "br");
  assert.equal(wasm.headers.get("Content-Type"), "application/wasm");

  const img = await app.fetch(new Request("https://play.test/v1/image/jacket/ui_jacket_000125?fmt=png", { headers: cookieHeader }));
  assert.equal(img.status, 200);
  assert.equal(img.headers.get("Content-Type"), "image/png");

  // UUID resolve is idempotent across sessions
  const uuid = "550e8400-e29b-41d4-a716-446655440000";
  const r1 = await app.fetch(
    new Request("https://play.test/aime/resolve", {
      method: "POST",
      headers: { "Content-Type": "application/json", ...cookieHeader },
      body: JSON.stringify({ playerUuid: uuid, nickname: "FRIEND" }),
    }),
  );
  const b1 = (await r1.json()) as { ok: boolean; userId: number; accessCode: string; playerUuid: string };
  assert.equal(b1.ok, true);
  assert.equal(b1.playerUuid, uuid);
  assert.equal(b1.accessCode.length, 20);

  const r2 = await app.fetch(
    new Request("https://play.test/aime/resolve", {
      method: "POST",
      headers: { "Content-Type": "application/json", ...cookieHeader },
      body: JSON.stringify({ playerUuid: uuid }),
    }),
  );
  const b2 = (await r2.json()) as { userId: number; accessCode: string };
  assert.equal(b2.userId, b1.userId);
  assert.equal(b2.accessCode, b1.accessCode);
});

function assetFixture(entries: string[]) {
  const keys = new Set(entries);
  const reads: string[] = [];
  const app = createTitleServerApp({
    config: { runtime: "test", serverName: "test", romVersion: "1", dataVersion: "1", eventIds: [] },
    store: new MemoryStore(),
    assets: {
      kind: "test",
      async get(key) {
        reads.push(key);
        return keys.has(key) ? { body: new TextEncoder().encode(key) } : null;
      },
    },
  });
  return { app, reads };
}

test("static assets negotiate Brotli, vary on identity, and pass explicit encodings through", async () => {
  const { app, reads } = assetFixture(["index.html", "index.html.br", "v1/health.json.br", "v1/manifest.json",
    "v1/packs/tables.pack.br", "v1/packs/slide.zip.br", "Build/client.js.gz", "track.mp3"]);
  for (const [path, accept, key, mime, encoding, probes] of [
    ["/", "gzip, BR;q=0.5", "index.html.br", "text/html", "br", ["index.html.br"]],
    ["/", "", "index.html", "text/html", null, ["index.html"]],
    ["/", "*;q=1, br;q=0", "index.html", "text/html", null, ["index.html"]],
    ["/v1/health", "br", "v1/health.json.br", "application/json", "br", ["v1/health.json.br"]],
    ["/v1/manifest.json", "br", "v1/manifest.json", "application/json", null, ["v1/manifest.json.br", "v1/manifest.json"]],
    ["/v1/packs/tables.pack", "br", "v1/packs/tables.pack.br", "application/octet-stream", "br", ["v1/packs/tables.pack.br"]],
    ["/v1/packs/slide.zip", "br", "v1/packs/slide.zip.br", "application/zip", "br", ["v1/packs/slide.zip.br"]],
    ["/Build/client.js.gz", "br", "Build/client.js.gz", "application/javascript", "gzip", ["Build/client.js.gz"]],
    ["/track.mp3", "br", "track.mp3", "audio/mpeg", null, ["track.mp3"]],
  ] as const) {
    reads.length = 0;
    const res = await app.request(path, { headers: { "Accept-Encoding": accept } });
    assert.equal(res.status, 200);
    assert.equal(await res.text(), key);
    assert.equal(res.headers.get("Content-Type")?.split(";")[0], mime);
    assert.equal(res.headers.get("Content-Encoding"), encoding);
    assert.equal(res.headers.get("Vary"), path.endsWith(".gz") || path.endsWith(".mp3") ? null : "Accept-Encoding");
    assert.deepEqual(reads, probes);
  }
});

test("image routes prefer original-case then lowercase JPEG before both PNG variants", async () => {
  const stem = "v1/image/icon/Item", lower = stem.toLowerCase();
  const candidates = [stem + ".jpg", lower + ".jpg", stem + ".png", lower + ".png"];
  for (const suffix of ["", ".jpg", ".png?fmt=png"]) {
    for (let i = 0; i < candidates.length; i++) {
      const { app, reads } = assetFixture(candidates.slice(i));
      const res = await app.request("/" + stem + suffix);
      assert.equal(await res.text(), candidates[i]);
      assert.equal(res.headers.get("Content-Type"), i < 2 ? "image/jpeg" : "image/png");
      assert.deepEqual(reads, candidates.slice(0, i + 1));
    }
  }
});

test("Cloudflare uses the visitor's original Accept-Encoding when the edge rewrites it", async () => {
  const { app } = assetFixture(["index.html", "index.html.br"]);
  const req = new Request("https://example.test/", { headers: { "Accept-Encoding": "gzip, br" } });
  Object.assign(req, { cf: { clientAcceptEncoding: "gzip" } });
  assert.equal(await (await app.fetch(req)).text(), "index.html");
});
