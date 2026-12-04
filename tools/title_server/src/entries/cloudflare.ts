import { createTitleServerApp, parseEnvConfig } from "../core/app";
import {
  CloudflareR2AssetBucket,
  CloudflareD1Store,
  MemoryStore,
  WebKvStore,
  type AssetBucket,
  type CloudflareD1Like,
  type CloudflareR2Like,
  type KvStore,
  type WebKvLike,
} from "../core/store";

export interface CloudflareEnv {
  DB?: CloudflareD1Like;
  KV?: WebKvLike;
  ASSETS?: CloudflareR2Like;
  MAIMAI_AES_KEY?: string;
  MAIMAI_AES_IV?: string;
  MAIMAI_OBFUSCATE_SALT?: string;
  MAIMAI_ROM_VERSION?: string;
  MAIMAI_DATA_VERSION?: string;
  MAIMAI_SERVER_NAME?: string;
  MAIMAI_SERVER_TOKEN?: string;
  MAIMAI_ACCESS_KEY?: string;
  MAIMAI_EVENT_IDS?: string;
}

const fallbackMemory = new MemoryStore();

function resolveStore(env: CloudflareEnv): KvStore {
  if (env.DB) return new CloudflareD1Store(env.DB);
  if (env.KV) return new WebKvStore("cf-kv", env.KV);
  return fallbackMemory;
}

export default {
  async fetch(request: Request, env: CloudflareEnv): Promise<Response> {
    const { config, crypto } = parseEnvConfig(env as Record<string, string | undefined>, "cloudflare");
    const assets: AssetBucket | undefined = env.ASSETS ? new CloudflareR2AssetBucket(env.ASSETS) : undefined;
    const app = createTitleServerApp({ store: resolveStore(env), config, crypto, assets });
    return app.fetch(request);
  },
};
