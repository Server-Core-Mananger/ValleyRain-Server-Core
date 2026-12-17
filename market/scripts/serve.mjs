#!/usr/bin/env node
/**
 * 本地预览插件市场：先构建到 market/_site，再用 Node 内置 HTTP 服务器托管。
 *
 * 用法：
 *   node market/scripts/serve.mjs [--port 4173] [--no-build]
 */
import { createServer } from "node:http";
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "./build.mjs";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const marketDir = path.resolve(__dirname, "..");
const outputDir = path.join(marketDir, "_site");

const MIME_TYPES = {
  ".html": "text/html; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".mjs": "text/javascript; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
  ".jpg": "image/jpeg",
  ".jpeg": "image/jpeg",
  ".webp": "image/webp",
  ".ico": "image/x-icon",
  ".txt": "text/plain; charset=utf-8",
  ".md": "text/markdown; charset=utf-8",
  ".zip": "application/zip",
  ".vsp": "application/octet-stream"
};

function parseArgs(argv) {
  const options = { port: 4173, shouldBuild: true };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === "--port") {
      options.port = Number.parseInt(argv[++i] || "", 10);
      if (!Number.isInteger(options.port) || options.port < 1 || options.port > 65535) {
        throw new Error("--port 需要 1-65535 之间的整数");
      }
    } else if (arg === "--no-build") {
      options.shouldBuild = false;
    } else if (arg === "--help" || arg === "-h") {
      console.log("用法：node market/scripts/serve.mjs [--port 4173] [--no-build]");
      process.exit(0);
    } else {
      throw new Error(`未知参数：${arg}`);
    }
  }
  return options;
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  if (options.shouldBuild) {
    const ok = await build({ outDir: outputDir });
    if (!ok) process.exit(1);
  }

  const server = createServer(async (request, response) => {
    try {
      const url = new URL(request.url || "/", "http://localhost");
      let pathname = decodeURIComponent(url.pathname);
      if (pathname.endsWith("/")) pathname += "index.html";
      const target = path.resolve(outputDir, `.${pathname}`);
      const rootPrefix = `${outputDir}${path.sep}`;
      if (target !== outputDir && !target.startsWith(rootPrefix)) {
        response.writeHead(403, { "Content-Type": "text/plain; charset=utf-8" });
        response.end("403 Forbidden");
        return;
      }

      const data = await fs.readFile(target);
      const ext = path.extname(target).toLowerCase();
      response.writeHead(200, {
        "Content-Type": MIME_TYPES[ext] || "application/octet-stream",
        "Cache-Control": "no-store"
      });
      response.end(data);
    } catch (error) {
      const status = error && error.code === "ENOENT" ? 404 : 500;
      response.writeHead(status, { "Content-Type": "text/plain; charset=utf-8" });
      response.end(status === 404 ? "404 Not Found" : `500 ${error.message}`);
    }
  });

  server.listen(options.port, "127.0.0.1", () => {
    console.log(`\n谷雨插件市场本地预览：http://127.0.0.1:${options.port}/`);
    console.log("按 Ctrl+C 停止预览（不会上传任何内容）。\n");
  });
}

main().catch((error) => {
  console.error(`错误：${error.message}`);
  process.exit(1);
});
