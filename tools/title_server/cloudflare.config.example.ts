import { bindings, defineConfig } from "cf/config";

export default defineConfig({
	worker: {
		name: "sinmai-title-server",
		compatibilityDate: "2025-04-01",
		entrypoint: "src/entries/cloudflare.ts",
		domains: [
			"sinmai.example.com",
		],
		env: {
			MAIMAI_ROM_VERSION: bindings.text("1.70.00"),
			MAIMAI_DATA_VERSION: bindings.text("1.70.00"),
			MAIMAI_SERVER_NAME: bindings.text("Sinmai CF"),
			DB: bindings.d1({
				name: "sinmai-db",
				id: "YOUR_D1_DATABASE_ID",
			}),
			ASSETS: bindings.r2({
				name: "sinmai-assets",
			}),
		},
	},
});
