import { createTitleServerApp, parseEnvConfig } from "../core/app";
import {
  HttpOriginAssetBucket,
  MemoryStore,
  WebKvStore,
  type AssetBucket,
  type KvStore,
  type WebKvLike,
} from "../core/store";

interface EdgeOneContext {
  request: Request;
  env?: Record<string, string | undefined>;
  params?: Record<string, string>;
}

const fallbackMemory = new MemoryStore();

function resolveEdgeOneStore(env: Record<string, string | undefined>): KvStore {
  // EdgeOne Pages KV namespaces are bound as global variables (e.g. MAIMAI_KV), not on context.env.
  const bindingName = env.MAIMAI_KV_BINDING || "MAIMAI_KV";
  const globalObj = globalThis as Record<string, unknown>;
  const candidate = globalObj[bindingName] ?? globalObj.KV;
  if (candidate && typeof (candidate as WebKvLike).get === "function" && typeof (candidate as WebKvLike).put === "function") {
    return new WebKvStore("edgeone-kv", candidate as WebKvLike);
  }
  return fallbackMemory;
}

export async function onRequest(context: EdgeOneContext): Promise<Response> {
  const env = context.env ?? {};
  const { config, crypto } = parseEnvConfig(env, "edgeone");
  const assets: AssetBucket | undefined = env.MAIMAI_ASSET_ORIGIN
    ? new HttpOriginAssetBucket(env.MAIMAI_ASSET_ORIGIN)
    : undefined;
  const app = createTitleServerApp({ store: resolveEdgeOneStore(env), config, crypto, assets });
  return app.fetch(context.request);
}
