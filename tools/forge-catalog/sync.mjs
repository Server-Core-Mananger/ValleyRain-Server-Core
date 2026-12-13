#!/usr/bin/env node
/**
 * 生成 Forge 目录（catalog.json），供 ValleyRain 的 mod 市场使用。
 *
 * 由 GitHub Actions 每 6 小时运行一次，输出到 `market` 分支。
 * 两种数据来源：
 *   1. 配置了 Secret `CURSEFORGE_API_KEY` → 官方 API（快、稳）。
 *   2. 没有 Key → 通过 cfwidget 公共镜像做「项目 ←→ 作者」关系遍历：
 *      从 seeds.json 的种子 mod 出发，收集作者的全部项目，再继续展开。
 *      cfwidget 不在 Cloudflare 后面，Actions 机房 IP 也能用。
 * 输出格式与 ValleyRain 服务端 `data/forge-cache.json` 完全一致。
 */

import fs from 'node:fs';
import path from 'node:path';

const API = 'https://api.curseforge.com/v1';
const CFWIDGET = 'https://api.cfwidget.com';
const PAGE_SIZE = 50;
const LIMIT = Number(process.env.CATALOG_LIMIT || 1000);
const KEY = process.env.CURSEFORGE_API_KEY || '';
const OUT = process.env.CATALOG_OUT || 'catalog.json';
const SEEDS = process.env.CATALOG_SEEDS || './seeds.json';
const MAX_REQUESTS = Number(process.env.CATALOG_MAX_REQUESTS || 6000);

const headers = { Accept: 'application/json' };
if (KEY) headers['x-api-key'] = KEY;

function shortVersion(raw) {
  const text = String(raw || '');
  const match = text.match(/\d+(?:\.\d+)+/);
  return match ? match[0] : text.replace(/\.zip$/i, '');
}

async function getJson(url, extraHeaders = {}) {
  const response = await fetch(url, { headers: { ...headers, ...extraHeaders } });
  if (!response.ok) {
    throw new Error(`HTTP ${response.status} ${response.statusText} for ${url}`);
  }
  return response.json();
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function writeCatalog(mods, source) {
  mods.sort((a, b) => b.downloads - a.downloads);
  const document = {
    syncedAtUtc: new Date().toISOString(),
    source,
    mods
  };

  fs.mkdirSync(path.dirname(path.resolve(OUT)), { recursive: true });
  fs.writeFileSync(OUT, JSON.stringify(document));
  console.log(`已写入 ${OUT}：${mods.length} 条 mod（来源 ${source}）。`);
}

// ------------------------------------------------------------------ 官方 API

async function resolveGameId() {
  const data = await getJson(`${API}/games?pageSize=50`);
  const game = (data.data || []).find((item) =>
    String(item.slug || '').toLowerCase() === 'stardew-valley' ||
    String(item.name || '').toLowerCase().includes('stardew'));
  if (!game) throw new Error('在 CurseForge 里找不到 Stardew Valley 游戏条目。');
  return game.id;
}

function mapApiMod(item) {
  const files = item.latestFiles || [];
  const latest = files.find((file) => file.releaseType === 1) ||
    files.slice().sort((a, b) => new Date(b.fileDate) - new Date(a.fileDate))[0];
  const author = (item.authors && item.authors[0] && item.authors[0].name) || '';
  const logo = (item.logo && (item.logo.thumbnailUrl || item.logo.url)) || '';

  return {
    modId: String(item.id),
    name: item.name || '',
    author,
    summary: item.summary || '',
    version: shortVersion(latest ? (latest.displayName || latest.fileName) : ''),
    pageUrl: (item.links && item.links.websiteUrl) || `https://www.curseforge.com/stardewvalley/mods/${item.slug || item.id}`,
    imageUrl: logo,
    fileId: latest ? String(latest.id) : '',
    downloads: Number(item.downloadCount) || 0,
    updatedAt: latest && latest.fileDate ? Math.floor(new Date(latest.fileDate).getTime() / 1000) : 0
  };
}

async function buildFromApi() {
  const gameId = await resolveGameId();
  const pages = Math.ceil(LIMIT / PAGE_SIZE);
  const seen = new Set();
  const mods = [];

  for (let page = 0; page < pages && mods.length < LIMIT; page++) {
    const url = `${API}/mods/search?gameId=${gameId}&pageSize=${PAGE_SIZE}` +
      `&index=${page * PAGE_SIZE}&sortField=2&sortOrder=desc`;
    const data = await getJson(url);
    const found = data.data || [];
    if (!found.length) break;

    for (const item of found) {
      if (seen.has(item.id)) continue;
      seen.add(item.id);
      mods.push(mapApiMod(item));
      if (mods.length >= LIMIT) break;
    }

    await sleep(400);
  }

  if (!mods.length) throw new Error('没有从 CurseForge 取到任何 mod。');
  writeCatalog(mods, 'CurseForge/api');
}

// ------------------------------------------------------------------ 免 Key：cfwidget 关系遍历

function mapCfwidget(slug, data) {
  const latest = data.download ||
    (Array.isArray(data.files) && data.files.length ? data.files[0] : null);
  const author = Array.isArray(data.members) && data.members.length
    ? (data.members[0].username || '')
    : '';
  const uploaded = latest && latest.uploaded_at ? Number(latest.uploaded_at) : 0;

  return {
    modId: String(data.id || ''),
    name: data.title || slug || String(data.id),
    author,
    summary: data.summary || '',
    version: shortVersion(latest ? (latest.display || latest.name) : ''),
    pageUrl: (data.urls && data.urls.curseforge) ||
      (slug ? `https://www.curseforge.com/stardewvalley/mods/${slug}` : ''),
    imageUrl: data.thumbnail || '',
    fileId: latest ? String(latest.id) : '',
    downloads: Number((data.downloads && data.downloads.total) || 0),
    updatedAt: uploaded > 1e12 ? Math.floor(uploaded / 1000) : uploaded
  };
}

/** Fetch one cfwidget project (by numeric id or slug); null when unknown / rate limited. */
async function fetchProject(ref) {
  const url = /^\d+$/.test(String(ref))
    ? `${CFWIDGET}/${ref}`
    : `${CFWIDGET}/stardewvalley/mods/${encodeURIComponent(ref)}`;

  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      const response = await fetch(url, { headers: { Accept: 'application/json' } });
      if (response.status === 202 || response.status === 429) {
        await sleep(2500 + attempt * 1500);
        continue;
      }
      if (!response.ok) return null;
      const data = await response.json();
      if (!data || data.error || !data.id) return null;

      const game = String(data.game || '').toLowerCase();
      if (game && !game.includes('stardew')) return null;
      return data;
    } catch {
      await sleep(1000 + attempt * 1000);
    }
  }
  return null;
}

/** All projects of one author (id + name only), or an empty list. */
async function fetchAuthorProjects(username) {
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      const url = `${CFWIDGET}/author/search/${encodeURIComponent(username)}`;
      const response = await fetch(url, { headers: { Accept: 'application/json' } });
      if (response.status === 202 || response.status === 429) {
        await sleep(2500);
        continue;
      }
      if (!response.ok) return [];
      const data = await response.json();
      return Array.isArray(data.projects) ? data.projects : [];
    } catch {
      await sleep(1000);
    }
  }
  return [];
}

function readSeeds() {
  try {
    const parsed = JSON.parse(fs.readFileSync(SEEDS, 'utf8'));
    return Array.isArray(parsed) ? parsed.filter((item) => typeof item === 'string' && item) : [];
  } catch (error) {
    console.warn(`读取种子文件失败（${SEEDS}）：${error.message}`);
    return [];
  }
}

async function buildFromGraph() {
  const seeds = readSeeds();
  if (!seeds.length) throw new Error(`没有可用的种子 mod（${SEEDS} 为空或不存在）。`);

  const slugQueue = [...seeds];
  const authorQueue = [];
  const seenAuthors = new Set();
  const seenIds = new Set();
  const seenRefs = new Set();
  const mods = [];
  let requests = 0;

  const enqueueAuthor = (username) => {
    const name = String(username || '').trim();
    if (!name || seenAuthors.has(name.toLowerCase())) return;
    seenAuthors.add(name.toLowerCase());
    authorQueue.push(name);
  };

  const addProject = (slug, data) => {
    const entry = mapCfwidget(slug, data);
    if (!entry.modId || seenIds.has(entry.modId)) return false;
    seenIds.add(entry.modId);
    mods.push(entry);
    enqueueAuthor(entry.author);
    if (Array.isArray(data.members)) {
      for (const member of data.members) enqueueAuthor(member.username);
    }
    return true;
  };

  while (mods.length < LIMIT && requests < MAX_REQUESTS) {
    if (slugQueue.length > 0) {
      const batch = slugQueue.splice(0, 4);
      const results = await Promise.all(batch.map(async (slug) => {
        requests++;
        seenRefs.add(slug);
        return [slug, await fetchProject(slug)];
      }));
      for (const [slug, data] of results) {
        if (data) addProject(slug, data);
      }
      await sleep(250);
    } else if (authorQueue.length > 0) {
      const username = authorQueue.shift();
      requests++;
      const projects = await fetchAuthorProjects(username);
      for (const project of projects) {
        const id = String(project.id || '');
        if (!id || seenIds.has(id) || seenRefs.has(id)) continue;
        seenRefs.add(id);
        slugQueue.push(id);
      }
      await sleep(250);
    } else {
      break;
    }

    if (mods.length > 0 && mods.length % 100 === 0 && slugQueue.length % 4 === 0) {
      console.log(`遍历中：已收集 ${mods.length} 条，待处理 slug ${slugQueue.length}、作者 ${authorQueue.length}。`);
    }
  }

  if (!mods.length) throw new Error('没有从 cfwidget 取到任何 mod（可能被限流）。');
  console.log(`共请求 ${requests} 次，发现 ${mods.length} 条 mod。`);
  writeCatalog(mods.slice(0, LIMIT), 'CurseForge/cfwidget');
}

// ------------------------------------------------------------------ main

async function main() {
  if (KEY) {
    console.log('检测到 CURSEFORGE_API_KEY，使用官方 API 生成目录。');
    await buildFromApi();
  } else {
    console.log('未配置 CURSEFORGE_API_KEY，改用 cfwidget 关系遍历生成目录。');
    await buildFromGraph();
  }
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
