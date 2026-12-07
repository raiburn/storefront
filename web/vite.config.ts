/// <reference types="vitest/config" />
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

export default defineConfig({
  plugins: [react()],
  server: {
    // the API runs on :5080 (dotnet run --urls http://localhost:5080); same origin in dev, so no CORS
    proxy: { "/api": "http://localhost:5080" },
  },
  test: {
    environment: "jsdom",
    setupFiles: ["./src/test/setup.ts"],
  },
});
