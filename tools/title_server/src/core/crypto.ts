const encoder = new TextEncoder();
const decoder = new TextDecoder();

export interface CryptoConfig {
  aesKey?: Uint8Array;
  aesIv?: Uint8Array;
  salt?: string;
}

export function parseAesKeyOrIv(raw?: string): Uint8Array | undefined {
  if (!raw) return undefined;
  const trimmed = raw.trim();
  if (!trimmed) return undefined;
  if (/^[0-9a-fA-F]{32}$/.test(trimmed)) {
    const bytes = new Uint8Array(16);
    for (let i = 0; i < 16; i++) {
      bytes[i] = parseInt(trimmed.slice(i * 2, i * 2 + 2), 16);
    }
    return bytes;
  }
  const utf8 = encoder.encode(trimmed);
  if (utf8.byteLength === 16) return utf8;
  throw new Error("AES key/IV must be 16 UTF-8 bytes or 32 hex characters.");
}

export async function zlibCompress(plain: Uint8Array): Promise<Uint8Array> {
  const stream = new Blob([plain as BlobPart]).stream().pipeThrough(new CompressionStream("deflate"));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

export async function zlibDecompress(compressed: Uint8Array): Promise<Uint8Array> {
  const stream = new Blob([compressed as BlobPart]).stream().pipeThrough(new DecompressionStream("deflate"));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

async function importAesKey(rawKey: Uint8Array, usage: KeyUsage): Promise<CryptoKey> {
  return crypto.subtle.importKey("raw", rawKey as BufferSource, { name: "AES-CBC" }, false, [usage]);
}

export async function decodeRequestBody(rawBytes: Uint8Array, cfg: CryptoConfig): Promise<Record<string, unknown>> {
  if (rawBytes.byteLength === 0) return {};
  let payload = rawBytes;
  if (cfg.aesKey && cfg.aesIv) {
    const key = await importAesKey(cfg.aesKey, "decrypt");
    const decrypted = await crypto.subtle.decrypt(
      { name: "AES-CBC", iv: cfg.aesIv as BufferSource },
      key,
      payload as BufferSource,
    );
    payload = new Uint8Array(decrypted);
  }
  let jsonBytes: Uint8Array;
  if (payload.byteLength >= 2 && payload[0] === 0x78) {
    jsonBytes = await zlibDecompress(payload);
  } else {
    jsonBytes = payload;
  }
  const text = decoder.decode(jsonBytes).trim();
  return text ? (JSON.parse(text) as Record<string, unknown>) : {};
}

export async function encodeResponseBody(data: unknown, cfg: CryptoConfig): Promise<Uint8Array> {
  const jsonBytes = encoder.encode(JSON.stringify(data));
  let payload = await zlibCompress(jsonBytes);
  if (cfg.aesKey && cfg.aesIv) {
    const key = await importAesKey(cfg.aesKey, "encrypt");
    const encrypted = await crypto.subtle.encrypt(
      { name: "AES-CBC", iv: cfg.aesIv as BufferSource },
      key,
      payload as BufferSource,
    );
    payload = new Uint8Array(encrypted);
  }
  return payload;
}

// Pure TypeScript RFC 1321 MD5 (works in V8 Edge Functions without Node crypto).
const MD5_SHIFT = [
  7, 12, 17, 22, 7, 12, 17, 22, 7, 12, 17, 22, 7, 12, 17, 22,
  5, 9, 14, 20, 5, 9, 14, 20, 5, 9, 14, 20, 5, 9, 14, 20,
  4, 11, 16, 23, 4, 11, 16, 23, 4, 11, 16, 23, 4, 11, 16, 23,
  6, 10, 15, 21, 6, 10, 15, 21, 6, 10, 15, 21, 6, 10, 15, 21,
];
const MD5_K = Array.from({ length: 64 }, (_, i) => Math.floor(Math.abs(Math.sin(i + 1)) * 0x100000000) >>> 0);

export function md5Hex(input: string): string {
  const src = encoder.encode(input);
  const bitLen = src.length * 8;
  const paddedLen = (((src.length + 8) >> 6) + 1) * 64;
  const buf = new Uint8Array(paddedLen);
  buf.set(src);
  buf[src.length] = 0x80;
  const view = new DataView(buf.buffer);
  view.setUint32(paddedLen - 8, bitLen >>> 0, true);
  view.setUint32(paddedLen - 4, Math.floor(bitLen / 0x100000000) >>> 0, true);

  let a0 = 0x67452301;
  let b0 = 0xefcdab89;
  let c0 = 0x98badcfe;
  let d0 = 0x10325476;

  for (let offset = 0; offset < paddedLen; offset += 64) {
    const words = new Uint32Array(16);
    for (let i = 0; i < 16; i++) words[i] = view.getUint32(offset + i * 4, true);
    let a = a0;
    let b = b0;
    let c = c0;
    let d = d0;
    for (let i = 0; i < 64; i++) {
      let f: number;
      let g: number;
      if (i < 16) {
        f = (b & c) | (~b & d);
        g = i;
      } else if (i < 32) {
        f = (d & b) | (~d & c);
        g = (5 * i + 1) & 15;
      } else if (i < 48) {
        f = b ^ c ^ d;
        g = (3 * i + 5) & 15;
      } else {
        f = c ^ (b | ~d);
        g = (7 * i) & 15;
      }
      const tmp = d;
      d = c;
      c = b;
      const sum = (a + f + MD5_K[i] + words[g]) >>> 0;
      const rot = ((sum << MD5_SHIFT[i]) | (sum >>> (32 - MD5_SHIFT[i]))) >>> 0;
      b = (b + rot) >>> 0;
      a = tmp;
    }
    a0 = (a0 + a) >>> 0;
    b0 = (b0 + b) >>> 0;
    c0 = (c0 + c) >>> 0;
    d0 = (d0 + d) >>> 0;
  }

  const out = new Uint8Array(16);
  const outView = new DataView(out.buffer);
  outView.setUint32(0, a0, true);
  outView.setUint32(4, b0, true);
  outView.setUint32(8, c0, true);
  outView.setUint32(12, d0, true);
  return Array.from(out, (byte) => byte.toString(16).padStart(2, "0")).join("");
}
