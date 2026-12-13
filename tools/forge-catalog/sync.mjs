#!/usr/bin/env node
/**
 * 生成 Forge 目录（catalog.json）。
 *
 * 由 GitHub Actions 每 6 小时运行一次，用仓库 Secret `CURSEFORGE_API_KEY`
 * 拉取 CurseForge 热门 mod，写入 catalog/catalog.json 并提交到 `catalog` 分支。
 * 输出格式与 ValleyRain 服务端 `data/forge-cache.json` 完全一致。
 */

const API = 'https://api.curseforge.com/v1';
const PAGE_SIZE = 50;
const LIMIT = Number(process.env.CATALOG_LIMIT || 1000);
const KEY = process.env.CURSEFORGE_API_KEY;
const OUT = process.env.CATALOG_OUT || 'catalog/catalog.json';

if (!KEY) {
  console.error('缺少环境变量 CURSEFORGE_API_KEY（在仓库 Settings → Secrets 里配置）。');
  process.exit(1);
}

const headers = { 'x-api-key': KEY, Accept: 'application/json' };

function shortVersion(raw) {
  const text = String(raw || '');
  const match = text.match(/\d+(?:\.\d+)+/);
  return match ? match[0] : text.replace(/\.zip$/i, '');
}

async function getJson(url) {
  const response = await fetch(url, { headers });
  if (!response.ok) {
    throw new Error(`HTTP ${response.status} ${response.statusText} for ${url}`);
  }
  return response.json();
}

async function resolveGameId() {
  const data = await getJson(`${API}/games?pageSize=50`);
  const game = (data.data || []).find((item) =>
    String(item.slug || '').toLowerCase() === 'stardew-valley' ||
    String(item.name || '').toLowerCase().includes('stardew'));
  if (!game) throw new Error('在 CurseForge 里找不到 Stardew Valley 游戏条目。');
  return game.id;
}

function mapMod(item) {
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

async function main() {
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
      mods.push(mapMod(item));
      if (mods.length >= LIMIT) break;
    }

    // CurseForge 免费额度有限，稍微放慢避免 429。
    await new Promise((resolve) => setTimeout(resolve, 400));
  }

  if (!mods.length) throw new Error('没有从 CurseForge 取到任何 mod。');

  mods.sort((a, b) => b.downloads - a.downloads);
  const document = {
    syncedAtUtc: new Date().toISOString(),
    source: 'CurseForge/api',
    mods
  };

  const fs = await import('node:fs');
  const path = await import('node:path');
  fs.mkdirSync(path.dirname(OUT), { recursive: true });
  fs.writeFileSync(OUT, JSON.stringify(document));
  console.log(`已写入 ${OUT}：${mods.length} 条 mod。`);
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
