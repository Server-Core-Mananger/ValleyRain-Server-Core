#!/usr/bin/env node
/**
 * 生成 Forge 目录（catalog.json）。
 *
 * 由 GitHub Actions 每 6 小时运行一次，输出到 `market` 分支。
 * 两种数据来源：
 *   1. 配置了 Secret `CURSEFORGE_API_KEY` → 官方 API（快、稳，1000 条约 20 次请求）。
 *   2. 没有 Key → 无头浏览器抓 CurseForge 热门列表 + cfwidget 公共镜像补详情（免 Key）。
 * 输出格式与 ValleyRain 服务端 `data/forge-cache.json` 完全一致。
 */

import fs from 'node:fs';
import path from 'node:path';

const API = 'https://api.curseforge.com/v1';
const CFWIDGET = 'https://api.cfwidget.com';
const PAGE_SIZE = 50;
const BROWSE_PAGE_SIZE = 20;
const LIMIT = Number(process.env.CATALOG_LIMIT || 1000);
const KEY = process.env.CURSEFORGE_API_KEY || '';
const OUT = process.env.CATALOG_OUT || 'catalog.json';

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

    await new Promise((resolve) => setTimeout(resolve, 400));
  }

  if (!mods.length) throw new Error('没有从 CurseForge 取到任何 mod。');
  writeCatalog(mods, 'CurseForge/api');
}

// ------------------------------------------------------------------ 免 Key 抓取

/** 等 Cloudflare 的自动校验过去（没有校验页时立即返回）。 */
async function waitPastChallenge(page) {
  for (let attempt = 0; attempt < 15; attempt++) {
    const title = await page.title();
    if (!/just a moment|attention required|access denied/i.test(title)) return true;
    await page.waitForTimeout(2000);
  }
  return false;
}

async function collectSlugs(page, pageNumber) {
  const url = `https://www.curseforge.com/stardewvalley/mods?page=${pageNumber}&sortBy=popularity`;
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 60000 });
  if (!(await waitPastChallenge(page))) {
    console.warn(`第 ${pageNumber} 页仍在 Cloudflare 校验中，跳过。`);
    return [];
  }

  await page.waitForSelector('a[href*="/stardewvalley/mods/"]', { timeout: 20000 }).catch(() => null);
  const hrefs = await page.$$eval('a[href*="/stardewvalley/mods/"]', (anchors) =>
    anchors.map((anchor) => anchor.getAttribute('href') || ''));

  const slugs = [];
  const reserved = new Set(['files', 'download', 'comments', 'images', 'relations']);
  for (const href of hrefs) {
    const match = href.match(/\/stardewvalley\/mods\/([a-zA-Z0-9._-]+)/);
    if (!match) continue;
    const slug = match[1].toLowerCase();
    if (reserved.has(slug) || slugs.includes(slug)) continue;
    slugs.push(slug);
  }
  return slugs;
}

function mapCfwidget(slug, data) {
  const latest = data.download ||
    (Array.isArray(data.files) && data.files.length ? data.files[0] : null);
  const author = Array.isArray(data.members) && data.members.length
    ? (data.members[0].username || '')
    : '';
  const uploaded = latest && latest.uploaded_at ? Number(latest.uploaded_at) : 0;

  return {
    modId: String(data.id || ''),
    name: data.title || slug,
    author,
    summary: data.summary || '',
    version: shortVersion(latest ? (latest.display || latest.name) : ''),
    pageUrl: (data.urls && data.urls.curseforge) ||
      `https://www.curseforge.com/stardewvalley/mods/${slug}`,
    imageUrl: data.thumbnail || '',
    fileId: latest ? String(latest.id) : '',
    downloads: Number((data.downloads && data.downloads.total) || 0),
    updatedAt: uploaded > 1e12 ? Math.floor(uploaded / 1000) : uploaded
  };
}

async function fetchCfwidget(slug) {
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      const response = await fetch(`${CFWIDGET}/stardewvalley/mods/${encodeURIComponent(slug)}`, {
        headers: { Accept: 'application/json' }
      });
      if (response.status === 202) {
        await new Promise((resolve) => setTimeout(resolve, 3000));
        continue;
      }
      if (!response.ok) return null;
      const data = await response.json();
      if (!data || data.error || !data.id) return null;
      return mapCfwidget(slug, data);
    } catch {
      await new Promise((resolve) => setTimeout(resolve, 1500));
    }
  }
  return null;
}

async function buildFromScrape() {
  let chromium;
  try {
    ({ chromium } = await import('playwright'));
  } catch {
    throw new Error('未安装 playwright：请先执行 `npm i playwright && npx playwright install --with-deps chromium`，或配置 CURSEFORGE_API_KEY。');
  }

  const browser = await chromium.launch({ headless: true, args: ['--no-sandbox'] });
  const context = await browser.newContext({
    userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 ' +
      '(KHTML, like Gecko) Chrome/124.0 Safari/537.36',
    locale: 'en-US',
    viewport: { width: 1440, height: 900 }
  });
  const page = await context.newPage();

  const slugs = [];
  const maxPages = Math.ceil(LIMIT / BROWSE_PAGE_SIZE);
  try {
    for (let pageNumber = 1; pageNumber <= maxPages && slugs.length < LIMIT; pageNumber++) {
      const found = await collectSlugs(page, pageNumber);
      for (const slug of found) {
        if (!slugs.includes(slug)) slugs.push(slug);
      }
      console.log(`第 ${pageNumber}/${maxPages} 页：累计 ${slugs.length} 个 slug。`);
      if (!found.length && pageNumber > 1) break;
      await page.waitForTimeout(800);
    }
  } finally {
    await browser.close();
  }

  if (!slugs.length) throw new Error('没有抓到任何 mod（可能是 Cloudflare 拦截了 Runner）。');

  const mods = [];
  const seen = new Set();
  for (let index = 0; index < slugs.length && mods.length < LIMIT; index += 4) {
    const batch = slugs.slice(index, index + 4);
    const results = await Promise.all(batch.map((slug) => fetchCfwidget(slug)));
    for (const result of results) {
      if (!result || !result.modId || seen.has(result.modId)) continue;
      seen.add(result.modId);
      mods.push(result);
      if (mods.length >= LIMIT) break;
    }
    if (index % 40 === 0) console.log(`补详情：${mods.length} 条…`);
    await new Promise((resolve) => setTimeout(resolve, 250));
  }

  if (!mods.length) throw new Error('没有取到任何 mod 详情（cfwidget 可能限流）。');
  writeCatalog(mods, 'CurseForge/scrape');
}

// ------------------------------------------------------------------ main

async function main() {
  if (KEY) {
    console.log('检测到 CURSEFORGE_API_KEY，使用官方 API 生成目录。');
    await buildFromApi();
  } else {
    console.log('未配置 CURSEFORGE_API_KEY，改用无头浏览器抓取 + cfwidget 补详情。');
    await buildFromScrape();
  }
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
