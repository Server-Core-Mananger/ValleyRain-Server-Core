#!/usr/bin/env node
/**
 * 谷雨插件市场构建与校验脚本（零第三方依赖）。
 *
 * 用法：
 *   node market/scripts/build.mjs                 构建到 market/_site
 *   node market/scripts/build.mjs --out _site     构建到指定目录（相对当前工作目录）
 *   node market/scripts/build.mjs --check         只校验插件 JSON，不写文件
 */
import { promises as fs } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const marketDir = path.resolve(__dirname, "..");
const pluginsDir = path.join(marketDir, "plugins");
const siteDir = path.join(marketDir, "site");

export const CATEGORIES = [
  { id: "gameplay", label: "玩法扩展" },
  { id: "chat", label: "聊天社交" },
  { id: "protection", label: "领地保护" },
  { id: "admin", label: "管理工具" },
  { id: "integration", label: "集成扩展" },
  { id: "utility", label: "实用工具" },
  { id: "developer", label: "开发调试" },
  { id: "other", label: "其他" }
];

const CATEGORY_IDS = new Set(CATEGORIES.map((item) => item.id));
const PERMISSIONS = new Set([
  "chat",
  "players",
  "world",
  "commands",
  "commands.admin",
  "web",
  "content",
  "*"
]);

const ALLOWED_KEYS = new Set([
  "$schema",
  "id",
  "name",
  "title",
  "version",
  "author",
  "description",
  "category",
  "tags",
  "highlights",
  "apiVersion",
  "minimumServerVersion",
  "permissions",
  "dependencies",
  "license",
  "featured",
  "downloadUrl",
  "fileName",
  "sha256",
  "sourceUrl",
  "homepage",
  "createdAt",
  "updatedAt"
]);

const ID_PATTERN = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const PLUGIN_NAME_PATTERN = /^[A-Za-z0-9_.-]{2,64}$/;
const VERSION_PATTERN = /^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$/;
const SHA256_PATTERN = /^[a-fA-F0-9]{64}$/;
const FILE_NAME_PATTERN = /^[^/\\:*?"<>|]+\.(?:vsp|zip)$/i;
const DATE_PATTERN = /^\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2})?(?:\.\d+)?(?:Z|[+-]\d{2}:?\d{2})?)?$/;

function parseArgs(argv) {
  const options = { check: false, out: "", quiet: false, pluginsDir: "" };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === "--check") options.check = true;
    else if (arg === "--quiet") options.quiet = true;
    else if (arg === "--out") {
      options.out = argv[++i] || "";
      if (!options.out) throw new Error("--out 需要一个输出目录");
    } else if (arg === "--plugins-dir") {
      options.pluginsDir = argv[++i] || "";
      if (!options.pluginsDir) throw new Error("--plugins-dir 需要一个插件目录");
    } else if (arg === "--help" || arg === "-h") {
      console.log([
        "谷雨插件市场构建脚本",
        "",
        "  node market/scripts/build.mjs [--out <目录>] [--check] [--quiet] [--plugins-dir <目录>]",
        "",
        "  --out <目录>         输出目录；默认 market/_site（相对路径按当前工作目录解析）",
        "  --check              只校验 market/plugins/*.json，不生成任何文件",
        "  --plugins-dir <目录> 校验/构建指定插件目录（默认 market/plugins）",
        "  --quiet              只输出错误与最终结果"
      ].join("\n"));
      process.exit(0);
    } else {
      throw new Error(`未知参数：${arg}`);
    }
  }
  return options;
}

function isPlainObject(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

function validateDate(value) {
  if (typeof value !== "string" || !DATE_PATTERN.test(value.trim())) return false;
  return Number.isFinite(Date.parse(value.trim()));
}

function validateHttpsUrl(value) {
  if (typeof value !== "string" || value.trim().length === 0) return false;
  try {
    const url = new URL(value.trim());
    return url.protocol === "https:" && !url.username && !url.password;
  } catch {
    return false;
  }
}

function validatePluginEntry(raw, file, problems) {
  const fail = (field, message) => problems.push(`${file}${field ? ` [${field}]` : ""}：${message}`);
  if (!isPlainObject(raw)) {
    fail("", "插件条目必须是一个 JSON 对象");
    return null;
  }

  for (const key of Object.keys(raw)) {
    if (!ALLOWED_KEYS.has(key)) fail(key, "未知字段（请检查拼写或参考 schema/plugin-entry.schema.json）");
  }

  const text = (key, { required = false, min = 1, max = 500, pattern = null, label = key } = {}) => {
    const value = raw[key];
    if (value === undefined || value === null) {
      if (required) fail(key, `${label} 不能为空`);
      return "";
    }
    if (typeof value !== "string") {
      fail(key, `${label} 必须是字符串`);
      return "";
    }
    const trimmed = value.trim();
    if (trimmed.length < min || trimmed.length > max) {
      fail(key, `${label} 长度需在 ${min}-${max} 个字符之间`);
      return "";
    }
    if (pattern && !pattern.test(trimmed)) {
      fail(key, `${label} 格式无效：${trimmed}`);
      return "";
    }
    return trimmed;
  };

  const id = text("id", { required: true, min: 3, max: 48, pattern: ID_PATTERN, label: "插件 ID（小写字母/数字/连字符）" });
  const name = text("name", { required: true, min: 2, max: 64, pattern: PLUGIN_NAME_PATTERN, label: "插件名（与 plugin.json 的 Name 一致）" });
  const title = text("title", { required: true, min: 1, max: 60, label: "展示标题" });
  const version = text("version", { required: true, min: 5, max: 32, pattern: VERSION_PATTERN, label: "版本号（SemVer，如 1.0.0）" });
  const author = text("author", { required: true, min: 1, max: 60, label: "作者" });
  const description = text("description", { required: true, min: 6, max: 500, label: "简介" });
  const category = text("category", { required: true, min: 1, max: 32, label: "分类" });
  if (category && !CATEGORY_IDS.has(category)) {
    fail("category", `未知分类 "${category}"，可选：${[...CATEGORY_IDS].join(" / ")}`);
  }

  const updatedAt = text("updatedAt", { required: true, min: 10, max: 40, label: "更新时间" });
  if (updatedAt && !validateDate(updatedAt)) fail("updatedAt", "需要 YYYY-MM-DD 或 ISO 8601 时间");
  const createdAt = text("createdAt", { required: false, min: 10, max: 40, label: "创建时间" }) || updatedAt;
  if (createdAt && !validateDate(createdAt)) fail("createdAt", "需要 YYYY-MM-DD 或 ISO 8601 时间");

  const license = text("license", { required: false, min: 1, max: 40, label: "许可证" });

  let apiVersion = 6;
  if (raw.apiVersion !== undefined) {
    if (!Number.isInteger(raw.apiVersion) || raw.apiVersion < 1 || raw.apiVersion > 6) {
      fail("apiVersion", "必须是 1-6 的整数");
    } else {
      apiVersion = raw.apiVersion;
    }
  }

  const minimumServerVersion = text("minimumServerVersion", { required: false, min: 1, max: 32, label: "最低服务端版本" });
  if (minimumServerVersion && !/^\d+(?:\.\d+){1,3}(?:[-+][0-9A-Za-z.-]+)?$/.test(minimumServerVersion)) {
    fail("minimumServerVersion", "需要版本号格式，如 0.9.0");
  }

  const readStringArray = (key, { maxItems = 8, maxLength = 120, itemLabel = key } = {}) => {
    const value = raw[key];
    if (value === undefined || value === null) return [];
    if (!Array.isArray(value)) {
      fail(key, `${itemLabel} 必须是数组`);
      return [];
    }
    if (value.length > maxItems) fail(key, `${itemLabel} 最多 ${maxItems} 项`);
    const result = [];
    const seen = new Set();
    for (const item of value) {
      if (typeof item !== "string" || item.trim().length === 0 || item.trim().length > maxLength) {
        fail(key, `${itemLabel} 每项需为 1-${maxLength} 个字符的字符串`);
        continue;
      }
      const trimmed = item.trim();
      const lowered = trimmed.toLowerCase();
      if (seen.has(lowered)) {
        fail(key, `存在重复项 "${trimmed}"`);
        continue;
      }
      seen.add(lowered);
      result.push(trimmed);
    }
    return result;
  };

  const tags = readStringArray("tags", { maxItems: 8, maxLength: 24, itemLabel: "标签" });
  const highlights = readStringArray("highlights", { maxItems: 6, maxLength: 120, itemLabel: "亮点" });
  const permissions = readStringArray("permissions", { maxItems: 8, maxLength: 24, itemLabel: "权限声明" });
  for (const permission of permissions) {
    if (!PERMISSIONS.has(permission)) {
      fail("permissions", `未知权限 "${permission}"，可选：${[...PERMISSIONS].join(" / ")}`);
    }
  }
  const dependencies = readStringArray("dependencies", { maxItems: 16, maxLength: 100, itemLabel: "依赖" });
  for (const dependency of dependencies) {
    if (/[\r\n\t]/.test(dependency)) fail("dependencies", "依赖项不能包含控制字符");
  }

  let featured = false;
  if (raw.featured !== undefined) {
    if (typeof raw.featured !== "boolean") fail("featured", "必须是布尔值 true/false");
    else featured = raw.featured;
  }

  const downloadUrl = text("downloadUrl", { required: false, min: 1, max: 500, label: "下载地址" });
  if (downloadUrl) {
    if (!validateHttpsUrl(downloadUrl)) fail("downloadUrl", "必须是 https:// 地址");
    else {
      const pathname = new URL(downloadUrl).pathname.toLowerCase();
      if (!pathname.endsWith(".vsp") && !pathname.endsWith(".zip")) {
        fail("downloadUrl", "下载地址指向的文件必须是 .vsp 或 .zip");
      }
    }
  }

  const rawFileName = raw.fileName;
  const fileNameProvided = rawFileName !== undefined && rawFileName !== null && String(rawFileName).trim() !== "";
  const fileNameText = text("fileName", { required: false, min: 5, max: 120, pattern: FILE_NAME_PATTERN, label: "插件包文件名（.vsp/.zip）" });
  const fileName = fileNameText || (name ? `${name}.vsp` : "");
  const rawSha256 = raw.sha256;
  const shaProvided = rawSha256 !== undefined && rawSha256 !== null && String(rawSha256).trim() !== "";
  const sha256Text = text("sha256", { required: false, min: 64, max: 64, pattern: SHA256_PATTERN, label: "SHA-256（64 位十六进制）" });
  const sha256 = sha256Text.toLowerCase();
  if (downloadUrl && !shaProvided) {
    fail("sha256", "提供 downloadUrl 时必须同时提供插件包的 SHA-256 校验值");
  }
  if (!downloadUrl && shaProvided) {
    fail("sha256", "只有提供 downloadUrl 时才需要 sha256");
  }
  if (downloadUrl && !fileNameProvided) {
    fail("fileName", "提供 downloadUrl 时必须填写 fileName");
  }

  const sourceUrl = text("sourceUrl", { required: false, min: 1, max: 500, label: "源码地址" });
  if (sourceUrl && !validateHttpsUrl(sourceUrl)) fail("sourceUrl", "必须是 https:// 地址");
  const homepage = text("homepage", { required: false, min: 1, max: 500, label: "主页地址" });
  if (homepage && !validateHttpsUrl(homepage)) fail("homepage", "必须是 https:// 地址");

  if (!downloadUrl && !sourceUrl && !homepage) {
    fail("downloadUrl", "至少需要 downloadUrl、sourceUrl 或 homepage 之一");
  }

  if (id && file && file !== `${id}.json`) {
    fail("id", `文件名必须与 id 一致：应为 ${id}.json（当前 ${file}）`);
  }

  return {
    id,
    name,
    title,
    version,
    author,
    description,
    category,
    tags,
    highlights,
    apiVersion,
    minimumServerVersion,
    permissions,
    dependencies,
    license,
    featured,
    downloadUrl,
    fileName,
    sha256,
    sourceUrl,
    homepage,
    createdAt,
    updatedAt
  };
}

export async function loadPlugins(pluginsDirOverride = "") {
  const sourceDir = pluginsDirOverride ? path.resolve(process.cwd(), pluginsDirOverride) : pluginsDir;
  const errors = [];
  const warnings = [];
  let files;
  try {
    files = (await fs.readdir(sourceDir, { withFileTypes: true }))
      .filter((entry) => entry.isFile() && entry.name.endsWith(".json") && !entry.name.startsWith("_"))
      .map((entry) => entry.name)
      .sort((a, b) => a.localeCompare(b));
  } catch (error) {
    return { plugins: [], errors: [`无法读取 ${path.relative(process.cwd(), sourceDir)}：${error.message}`], warnings };
  }

  const plugins = [];
  const seenIds = new Map();
  const seenNames = new Map();

  for (const file of files) {
    const fullPath = path.join(sourceDir, file);
    let raw;
    try {
      const content = await fs.readFile(fullPath, "utf8");
      raw = JSON.parse(content);
    } catch (error) {
      errors.push(`${file}：JSON 解析失败（${error.message}）`);
      continue;
    }

    const problems = [];
    const plugin = validatePluginEntry(raw, file, problems);
    if (problems.length > 0) {
      errors.push(...problems);
      continue;
    }
    if (!plugin) continue;

    const idKey = plugin.id.toLowerCase();
    if (seenIds.has(idKey)) {
      errors.push(`${file}：id "${plugin.id}" 与 ${seenIds.get(idKey)} 重复`);
      continue;
    }
    const nameKey = plugin.name.toLowerCase();
    if (seenNames.has(nameKey)) {
      errors.push(`${file}：name "${plugin.name}" 与 ${seenNames.get(nameKey)} 重复`);
      continue;
    }
    seenIds.set(idKey, file);
    seenNames.set(nameKey, file);
    plugins.push(plugin);
  }

  return { plugins, errors, warnings };
}

export async function build({ outDir = "", check = false, quiet = false, pluginsDir: pluginsDirOverride = "" } = {}) {
  const { plugins, errors, warnings } = await loadPlugins(pluginsDirOverride);
  if (!quiet) {
    for (const warning of warnings) console.warn(`警告：${warning}`);
  }
  if (errors.length > 0) {
    console.error(`\n插件校验失败（${errors.length} 个问题）：`);
    for (const error of errors) console.error(`  ✗ ${error}`);
    console.error("\n请修正后重新运行：node market/scripts/build.mjs --check");
    process.exitCode = 1;
    return false;
  }

  const sorted = [...plugins].sort((a, b) => a.title.localeCompare(b.title, "zh-CN"));
  if (check) {
    if (!quiet) console.log(`✓ 校验通过：${sorted.length} 个插件，全部符合市场数据规范。`);
    return true;
  }

  const outputDir = outDir ? path.resolve(process.cwd(), outDir) : path.join(marketDir, "_site");
  await fs.rm(outputDir, { recursive: true, force: true });
  await fs.mkdir(outputDir, { recursive: true });
  await fs.cp(siteDir, outputDir, { recursive: true });

  const dataDir = path.join(outputDir, "data");
  const detailDir = path.join(dataDir, "plugins");
  await fs.mkdir(detailDir, { recursive: true });

  const index = {
    schemaVersion: 1,
    generatedAt: new Date().toISOString(),
    categories: CATEGORIES,
    plugins: sorted
  };
  await fs.writeFile(path.join(dataDir, "index.json"), `${JSON.stringify(index, null, 2)}\n`, "utf8");
  for (const plugin of sorted) {
    await fs.writeFile(
      path.join(detailDir, `${plugin.id}.json`),
      `${JSON.stringify(plugin, null, 2)}\n`,
      "utf8"
    );
  }

  if (!quiet) {
    console.log(`✓ 已构建插件市场：${sorted.length} 个插件`);
    console.log(`  站点目录：${outputDir}`);
    console.log(`  仓库索引：${path.join(outputDir, "data", "index.json")}`);
  }
  return true;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const options = parseArgs(process.argv.slice(2));
    const ok = await build({
      outDir: options.out,
      check: options.check,
      quiet: options.quiet,
      pluginsDir: options.pluginsDir
    });
    if (!ok) process.exitCode = 1;
  } catch (error) {
    console.error(`错误：${error.message}`);
    process.exitCode = 1;
  }
}
