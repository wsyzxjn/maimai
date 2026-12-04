import { build } from "esbuild";

const target = process.argv[2] || "all";
const common = {
  bundle: true,
  format: "esm",
  target: "es2022",
  platform: "browser",
  minify: false,
};

if (target === "cf" || target === "all") {
  await build({
    ...common,
    entryPoints: ["src/entries/cloudflare.ts"],
    outfile: "dist/cloudflare-worker.js",
  });
  console.log("Built dist/cloudflare-worker.js");
}

if (target === "eo" || target === "all") {
  await build({
    ...common,
    entryPoints: ["src/entries/edgeone.ts"],
    outfile: "edgeone/edge-functions/[[default]].js",
  });
  console.log("Built edgeone/edge-functions/[[default]].js");
}
