#!/usr/bin/env node
/**
 * 插件投稿 PR 的受信任校验脚本（由 pull_request_target 工作流运行）。
 *
 * 安全要点：
 *   - 只运行基分支（受信任）中的本脚本与 build.mjs
 *   - 不 checkout / 不执行 PR 分支的任何代码或工作流文件
 *   - 通过 GitHub REST API 读取改动文件列表与插件 JSON 内容
 *   - 强制投稿分支规则：
 *       * 目标分支必须是 market-plugins，且只允许修改 market/plugins/<id>.json
 *       * 其它分支（如 main）禁止直接修改 market/plugins/
 */
import { promises as fs } from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";

const TOKEN = process.env.GITHUB_TOKEN || "";
const REPO = process.env.REPO || "";
const PR_NUMBER = process.env.PR_NUMBER || "";
const BASE_REF = process.env.PR_BASE_REF || "";
const HEAD_SHA = process.env.PR_HEAD_SHA || "";
const HEAD_REPO = process.env.PR_HEAD_REPO || REPO;
const SUBMISSIONS_BRANCH = "market-plugins";
const PLUGIN_PATH_PATTERN = /^market\/plugins\/([a-z0-9][a-z0-9-]*\.json)$/;
const MAX_PLUGIN_JSON_BYTES = 256 * 1024;

function fail(message) {
  console.error(`\n✗ ${message}`);
  if (process.env.GITHUB_ACTIONS === "true") {
    console.error(`::error::${message.replace(/\r?\n/g, " ")}`);
  }
  process.exit(1);
}

function apiHeaders() {
  const headers = {
    Accept: "application/vnd.github+json",
    "User-Agent": "ValleyRain-Market-Validator"
  };
  if (TOKEN) headers.Authorization = `Bearer ${TOKEN}`;
  return headers;
}

async function apiGet(urlPath) {
  const response = await fetch(`https://api.github.com${urlPath}`, { headers: apiHeaders() });
  if (!response.ok) {
    const body = await response.text().catch(() => "");
    throw new Error(`GitHub API ${response.status} ${urlPath}${body ? `：${body.slice(0, 200)}` : ""}`);
  }
  return response.json();
}

async function listPullFiles() {
  const files = [];
  for (let page = 1; page <= 30; page++) {
    const batch = await apiGet(`/repos/${REPO}/pulls/${PR_NUMBER}/files?per_page=100&page=${page}`);
    if (!Array.isArray(batch) || batch.length === 0) break;
    files.push(...batch);
    if (batch.length < 100) break;
  }
  return files;
}

async function fetchHeadFile(filePath) {
  const encodedPath = filePath.split("/").map(encodeURIComponent).join("/");
  const data = await apiGet(`/repos/${HEAD_REPO}/contents/${encodedPath}?ref=${HEAD_SHA}`);
  if (!data || data.type !== "file" || typeof data.content !== "string") {
    throw new Error(`无法读取 PR 中的文件内容：${filePath}`);
  }
  if (data.encoding && data.encoding !== "base64") {
    throw new Error(`不支持的编码 ${data.encoding}：${filePath}`);
  }
  if (typeof data.size === "number" && data.size > MAX_PLUGIN_JSON_BYTES) {
    throw new Error(`插件条目文件过大（> ${MAX_PLUGIN_JSON_BYTES} 字节）：${filePath}`);
  }
  const buffer = Buffer.from(data.content.replace(/\s+/g, ""), "base64");
  if (buffer.length > MAX_PLUGIN_JSON_BYTES) {
    throw new Error(`插件条目文件过大（> ${MAX_PLUGIN_JSON_BYTES} 字节）：${filePath}`);
  }
  return buffer;
}

async function main() {
  if (!REPO || !PR_NUMBER) {
    fail("缺少 REPO / PR_NUMBER 环境变量，请在 Pull Request 事件中运行。");
  }

  const files = await listPullFiles();
  if (files.length === 0) fail("PR 中没有检测到任何文件改动。");

  const touchedPaths = new Set();
  for (const file of files) {
    if (file.filename) touchedPaths.add(file.filename);
    if (file.previous_filename) touchedPaths.add(file.previous_filename);
  }

  console.log(`目标分支：${BASE_REF}`);
  console.log("改动文件：");
  for (const touched of [...touchedPaths].sort()) console.log(`  - ${touched}`);

  // ---------------------------------------------------------------- 分支规则
  if (BASE_REF === SUBMISSIONS_BRANCH) {
    const disallowed = [...touchedPaths].filter((file) => !PLUGIN_PATH_PATTERN.test(file));
    if (disallowed.length > 0) {
      fail(
        `向 ${SUBMISSIONS_BRANCH} 提交的 PR 只能修改 market/plugins/<id>.json，检测到不允许的文件：\n` +
        disallowed.map((file) => `  - ${file}`).join("\n") +
        "\n站点 / 脚本 / 工作流改动请改向 main 分支提交 PR。"
      );
    }
    console.log(`✓ 目标分支 ${SUBMISSIONS_BRANCH} 与改动范围符合投稿规则。`);
  } else {
    const pluginFiles = [...touchedPaths].filter((file) => file.startsWith("market/plugins/"));
    if (pluginFiles.length > 0) {
      fail(
        `插件投稿只能提交到 ${SUBMISSIONS_BRANCH} 分支：请把 PR 的目标分支改为 ${SUBMISSIONS_BRANCH}，` +
        `不要直接向 ${BASE_REF} 提交插件数据：\n` +
        pluginFiles.map((file) => `  - ${file}`).join("\n")
      );
    }
    console.log(`✓ 非投稿 PR 未直接修改 market/plugins/，允许继续校验。`);
  }

  // ---------------------------------------------------------------- 校验 PR 插件 JSON
  const tempDir = await fs.mkdtemp(path.join(os.tmpdir(), "vr-market-pr-"));
  try {
    const basePluginsDir = path.resolve(process.cwd(), "market/plugins");
    for (const name of await fs.readdir(basePluginsDir)) {
      if (!name.endsWith(".json")) continue;
      await fs.copyFile(path.join(basePluginsDir, name), path.join(tempDir, name));
    }

    const pluginChanges = files.filter(
      (file) => PLUGIN_PATH_PATTERN.test(file.filename || "") ||
        (file.previous_filename && PLUGIN_PATH_PATTERN.test(file.previous_filename))
    );

    for (const file of pluginChanges) {
      if (file.previous_filename && PLUGIN_PATH_PATTERN.test(file.previous_filename)) {
        const oldName = path.basename(file.previous_filename);
        await fs.rm(path.join(tempDir, oldName), { force: true });
      }
      if (!PLUGIN_PATH_PATTERN.test(file.filename || "")) continue;
      const targetName = path.basename(file.filename);
      if (file.status === "removed") {
        await fs.rm(path.join(tempDir, targetName), { force: true });
        continue;
      }
      const content = await fetchHeadFile(file.filename);
      await fs.writeFile(path.join(tempDir, targetName), content);
      console.log(`  已读取 PR 插件条目：${file.filename}（${content.length} 字节）`);
    }

    const script = path.resolve(process.cwd(), "market/scripts/build.mjs");
    const result = spawnSync(process.execPath, [script, "--check", "--plugins-dir", tempDir], {
      cwd: process.cwd(),
      stdio: "inherit"
    });
    if (result.status !== 0) {
      fail("插件条目校验未通过，请根据上面的错误信息修正后重新推送。");
    }
    if (result.error) fail(`运行校验脚本失败：${result.error.message}`);
  } finally {
    await fs.rm(tempDir, { recursive: true, force: true }).catch(() => {});
  }

  console.log(`\n✓ PR #${PR_NUMBER} 校验通过。`);
}

main().catch((error) => fail(error && error.message ? error.message : String(error)));
