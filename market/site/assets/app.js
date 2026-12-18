(() => {
  "use strict";

  const CONFIG = window.VALLEY_MARKET || {};
  const FALLBACK_CATEGORIES = [
    { id: "gameplay", label: "玩法扩展" },
    { id: "chat", label: "聊天社交" },
    { id: "protection", label: "领地保护" },
    { id: "admin", label: "管理工具" },
    { id: "integration", label: "集成扩展" },
    { id: "utility", label: "实用工具" },
    { id: "developer", label: "开发调试" },
    { id: "other", label: "其他" }
  ];
  const PAGE_LABELS = {
    catalog: "插件目录",
    install: "安装指引",
    submit: "提交插件",
    about: "关于 / 指南"
  };
  const PERMISSION_LABELS = {
    chat: "读取/发送聊天消息",
    players: "读取/修改玩家数据",
    world: "读取/修改世界与地块",
    commands: "注册玩家命令",
    "commands.admin": "注册管理员命令",
    web: "扩展 WebUI 面板",
    content: "修改内容与数据补丁",
    "*": "全部权限"
  };
  const STORAGE_KEYS = {
    favorites: "vr.market.favorites.v1",
    likes: "vr.market.likes.v1",
    rail: "vr.market.rail",
    theme: "vr.theme"
  };

  const state = {
    all: [],
    categories: FALLBACK_CATEGORIES,
    query: "",
    category: "all",
    sort: "recommended",
    favoritesOnly: false,
    downloadableOnly: false,
    officialOnly: false,
    page: "catalog",
    detailId: "",
    repositoryIndexUrl: ""
  };

  const els = {};
  let favorites = new Set();
  let likes = new Set();
  let lastFocus = null;
  let toastTimer = 0;

  function esc(value) {
    return String(value ?? "").replace(/[&<>"']/g, (char) => {
      switch (char) {
        case "&": return "&amp;";
        case "<": return "&lt;";
        case ">": return "&gt;";
        case '"': return "&quot;";
        default: return "&#39;";
      }
    });
  }

  function safeUrl(value) {
    if (typeof value !== "string" || !value.trim()) return "";
    try {
      const url = new URL(value.trim());
      return url.protocol === "https:" ? url.href : "";
    } catch {
      return "";
    }
  }

  function loadSet(key) {
    try {
      const parsed = JSON.parse(localStorage.getItem(key) || "[]");
      return new Set(Array.isArray(parsed) ? parsed.filter((item) => typeof item === "string") : []);
    } catch {
      return new Set();
    }
  }

  function saveSet(key, set) {
    try {
      localStorage.setItem(key, JSON.stringify([...set]));
    } catch {
      // 隐私模式或存储已满时忽略。
    }
  }

  function showToast(message) {
    const node = els.toast;
    if (!node) return;
    node.textContent = message;
    node.classList.add("show");
    window.clearTimeout(toastTimer);
    toastTimer = window.setTimeout(() => node.classList.remove("show"), 2400);
  }

  async function copyText(text, successMessage) {
    try {
      if (navigator.clipboard && window.isSecureContext) {
        await navigator.clipboard.writeText(text);
      } else {
        const area = document.createElement("textarea");
        area.value = text;
        area.setAttribute("readonly", "");
        area.style.position = "fixed";
        area.style.opacity = "0";
        document.body.appendChild(area);
        area.select();
        document.execCommand("copy");
        area.remove();
      }
      showToast(successMessage || "已复制到剪贴板");
    } catch {
      showToast("复制失败，请手动选择文本复制");
    }
  }

  function setHref(id, url) {
    const node = document.getElementById(id);
    if (node && url) node.href = url;
  }

  function setConnection(ok, text) {
    if (els.connDot) {
      els.connDot.classList.toggle("ok", ok);
      els.connDot.classList.toggle("bad", !ok);
    }
    if (els.connText) els.connText.textContent = text;
  }

  function applyConfigLinks() {
    const repo = CONFIG.repoUrl || (CONFIG.repoOwner && CONFIG.repoName
      ? `https://github.com/${CONFIG.repoOwner}/${CONFIG.repoName}`
      : "");
    const branch = CONFIG.branch || "main";
    const blobBase = repo ? `${repo}/blob/${branch}` : "";
    const guide = CONFIG.guideUrl || (blobBase ? `${blobBase}/docs/plugin-market-guide.md` : "");
    const contributing = CONFIG.contributingUrl || (blobBase ? `${blobBase}/market/CONTRIBUTING.md` : "");
    const discussions = CONFIG.discussionsUrl || (repo ? `${repo}/discussions` : "");

    setHref("headerSubmitLink", "#submit");
    setHref("catalogGuideLink", guide);
    setHref("catalogContribLink", contributing);
    setHref("submitPrLink", CONFIG.submitPrUrl || contributing);
    setHref("contributingLink", contributing);
    setHref("guideLink", guide);
    setHref("templateLink", blobBase ? `${blobBase}/market/plugins/_template.json` : "");
    setHref("reportIssueLink", repo ? `${repo}/issues/new?template=plugin_report.md` : "");
    setHref("topbarRepoLink", repo);
    setHref("footerRepoLink", repo);
    setHref("footerDiscussionsLink", discussions);
    setHref("footerGuideLink", guide);
    setHref("aboutRepoLink", repo);
    setHref("aboutDiscussionsLink", discussions);
    setHref("aboutGuideLink", guide);
    setHref("aboutContribLink", contributing);
    setHref("detailDiscussionLink", discussions);

    const indexUrl = CONFIG.repositoryIndexUrl || (() => {
      try {
        return new URL("data/index.json", window.location.href).href;
      } catch {
        return "";
      }
    })();
    state.repositoryIndexUrl = indexUrl;
    if (els.repoIndexUrl && indexUrl) els.repoIndexUrl.textContent = indexUrl;
    if (els.repoIndexCommand && indexUrl) {
      els.repoIndexCommand.textContent = [
        `plugins repo add valleyrain-market ${indexUrl}`,
        "plugins search 欢迎",
        "plugins install WelcomePlugin"
      ].join("\n");
    }
    if (els.copyRepoIndex) {
      els.copyRepoIndex.addEventListener("click", () => {
        if (indexUrl) copyText(indexUrl, "已复制仓库索引地址");
      });
    }
  }

  // ------------------------------------------------------------------ theme (同 WebUI: 默认深色 / 跟随系统浅色)
  function applyTheme(theme, persist = true) {
    const resolved = theme === "light" ? "light" : "dark";
    document.documentElement.dataset.theme = resolved;
    if (persist) {
      try {
        localStorage.setItem(STORAGE_KEYS.theme, resolved);
      } catch {
        // ignore
      }
    }
    if (els.themeBtn) {
      const label = resolved === "dark" ? "浅色" : "深色";
      els.themeBtn.title = `切换到${label}主题`;
      els.themeBtn.setAttribute("aria-label", `切换到${label}主题`);
    }
    syncGiscusTheme(resolved);
  }

  function initTheme() {
    let saved = "";
    try {
      saved = localStorage.getItem(STORAGE_KEYS.theme) || "";
    } catch {
      saved = "";
    }
    const prefersLight = window.matchMedia && window.matchMedia("(prefers-color-scheme: light)").matches;
    applyTheme(saved || (prefersLight ? "light" : "dark"), Boolean(saved));
    if (els.themeBtn) {
      els.themeBtn.addEventListener("click", () => {
        applyTheme(document.documentElement.dataset.theme === "dark" ? "light" : "dark");
      });
    }
  }

  // ------------------------------------------------------------------ shell / navigation
  function openSidebar() {
    els.sidebar?.classList.add("open");
    els.scrim?.classList.add("show");
  }

  function closeSidebar() {
    els.sidebar?.classList.remove("open");
    els.scrim?.classList.remove("show");
  }

  function initShell() {
    document.querySelectorAll(".nav-item").forEach((button) => {
      const label = button.querySelector("span")?.textContent?.trim() || "";
      button.dataset.label = label;
      button.title = label;
      button.addEventListener("click", () => navigatePage(button.dataset.page));
    });

    try {
      if (localStorage.getItem(STORAGE_KEYS.rail) === "1") els.app?.classList.add("rail");
    } catch {
      // ignore
    }
    els.railBtn?.addEventListener("click", () => {
      if (!els.app) return;
      els.app.classList.toggle("rail");
      try {
        localStorage.setItem(STORAGE_KEYS.rail, els.app.classList.contains("rail") ? "1" : "0");
      } catch {
        // ignore
      }
    });
    els.menuBtn?.addEventListener("click", openSidebar);
    els.scrim?.addEventListener("click", closeSidebar);
    els.headerSubmitLink?.addEventListener("click", (event) => {
      if ((els.headerSubmitLink.getAttribute("href") || "").startsWith("#")) {
        event.preventDefault();
        navigatePage("submit");
      }
    });
  }

  function navigatePage(page) {
    if (!PAGE_LABELS[page]) page = "catalog";
    const target = `#${page}`;
    if (window.location.hash !== target) {
      window.location.hash = target;
    } else {
      go(page);
    }
    closeSidebar();
  }

  function go(page) {
    if (!PAGE_LABELS[page]) page = "catalog";
    state.page = page;
    document.querySelectorAll(".view-page").forEach((section) => {
      section.hidden = section.dataset.view !== page;
    });
    document.querySelectorAll(".nav-item").forEach((button) => {
      button.classList.toggle("active", button.dataset.page === page);
    });
    if (els.crumbPage) els.crumbPage.textContent = PAGE_LABELS[page];
    if (els.crumbMeta) {
      els.crumbMeta.textContent = page === "catalog"
        ? "ValleyRain · Plugin Market"
        : `ValleyRain · ${PAGE_LABELS[page]}`;
    }
    closeSidebar();
    window.scrollTo({ top: 0, behavior: "auto" });
  }

  // ------------------------------------------------------------------ data helpers
  function normalizePlugin(raw) {
    const list = (value) => (Array.isArray(value) ? value.map((item) => String(item || "")).filter(Boolean) : []);
    return {
      id: String(raw.id || ""),
      name: String(raw.name || ""),
      title: String(raw.title || raw.name || raw.id || ""),
      version: String(raw.version || ""),
      author: String(raw.author || ""),
      description: String(raw.description || ""),
      category: String(raw.category || "other"),
      tags: list(raw.tags),
      highlights: list(raw.highlights),
      apiVersion: Number.isFinite(Number(raw.apiVersion)) ? Number(raw.apiVersion) : 6,
      minimumServerVersion: String(raw.minimumServerVersion || ""),
      permissions: list(raw.permissions),
      dependencies: list(raw.dependencies),
      license: String(raw.license || ""),
      featured: Boolean(raw.featured),
      downloadUrl: safeUrl(raw.downloadUrl),
      fileName: String(raw.fileName || ""),
      sha256: String(raw.sha256 || ""),
      sourceUrl: safeUrl(raw.sourceUrl),
      homepage: safeUrl(raw.homepage),
      createdAt: String(raw.createdAt || ""),
      updatedAt: String(raw.updatedAt || "")
    };
  }

  function categoryLabel(id) {
    const found = state.categories.find((item) => item.id === id);
    return found ? found.label : "其他";
  }

  function permissionLabel(id) {
    return PERMISSION_LABELS[id] || "";
  }

  function glyphFor(plugin) {
    const source = (plugin.name || plugin.title || "?").replace(/[^A-Za-z0-9]/g, "");
    return (source.slice(0, 2) || "VR").toUpperCase();
  }

  function versionCompare(a, b) {
    const parse = (value) => String(value || "")
      .replace(/^v/i, "")
      .split(/[.\-+]/)
      .map((part) => {
        const number = Number.parseInt(part, 10);
        return Number.isFinite(number) ? number : 0;
      });
    const left = parse(a);
    const right = parse(b);
    const length = Math.max(left.length, right.length);
    for (let i = 0; i < length; i++) {
      const diff = (left[i] || 0) - (right[i] || 0);
      if (diff !== 0) return diff;
    }
    return 0;
  }

  function dateValue(value) {
    const parsed = Date.parse(value || "");
    return Number.isFinite(parsed) ? parsed : 0;
  }

  function formatDate(value) {
    const parsed = Date.parse(value || "");
    if (!Number.isFinite(parsed)) return value || "—";
    const date = new Date(parsed);
    const pad = (n) => String(n).padStart(2, "0");
    return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
  }

  function matchesQuery(plugin, tokens) {
    if (tokens.length === 0) return true;
    const haystack = [
      plugin.title,
      plugin.name,
      plugin.author,
      plugin.description,
      plugin.category,
      categoryLabel(plugin.category),
      ...plugin.tags,
      ...plugin.permissions,
      ...plugin.permissions.map(permissionLabel)
    ].join(" ").toLowerCase();
    return tokens.every((token) => haystack.includes(token));
  }

  function isOfficialPlugin(plugin) {
    return String(plugin.author || "").trim().toLowerCase() === "valleyrain";
  }

  function visiblePlugins() {
    const tokens = state.query.trim().toLowerCase().split(/\s+/).filter(Boolean);
    const list = state.all.filter((plugin) => {
      if (state.category !== "all" && plugin.category !== state.category) return false;
      if (state.favoritesOnly && !favorites.has(plugin.id)) return false;
      if (state.downloadableOnly && !plugin.downloadUrl) return false;
      if (state.officialOnly && !isOfficialPlugin(plugin)) return false;
      return matchesQuery(plugin, tokens);
    });

    list.sort((a, b) => {
      switch (state.sort) {
        case "updated":
          return dateValue(b.updatedAt) - dateValue(a.updatedAt) || a.title.localeCompare(b.title, "zh-CN");
        case "name":
          return a.title.localeCompare(b.title, "zh-CN");
        case "version": {
          const diff = versionCompare(b.version, a.version);
          return diff !== 0 ? diff : a.title.localeCompare(b.title, "zh-CN");
        }
        default: {
          if (a.featured !== b.featured) return a.featured ? -1 : 1;
          const dateDiff = dateValue(b.updatedAt) - dateValue(a.updatedAt);
          if (dateDiff !== 0) return dateDiff;
          return a.title.localeCompare(b.title, "zh-CN");
        }
      }
    });
    return list;
  }

  function hasActiveFilters() {
    return state.query.trim().length > 0 ||
      state.category !== "all" ||
      state.favoritesOnly ||
      state.downloadableOnly ||
      state.officialOnly ||
      state.sort !== "recommended";
  }

  // ------------------------------------------------------------------ rendering
  function renderStats() {
    if (els.statPlugins) els.statPlugins.textContent = String(state.all.length);
    if (els.statCategories) els.statCategories.textContent = String(state.categories.length);
    if (els.statFeatured) els.statFeatured.textContent = String(state.all.filter((plugin) => plugin.featured).length);
    if (els.statFavorites) els.statFavorites.textContent = String(favorites.size);
    if (els.tbCount) els.tbCount.textContent = `${state.all.length} 个插件`;
    if (els.favCount) els.favCount.textContent = String(favorites.size);
  }

  function renderCategoryChips() {
    if (!els.categoryChips) return;
    const counts = new Map();
    for (const plugin of state.all) counts.set(plugin.category, (counts.get(plugin.category) || 0) + 1);
    const chips = [
      { id: "all", label: "全部", count: state.all.length },
      ...state.categories.map((category) => ({
        id: category.id,
        label: category.label,
        count: counts.get(category.id) || 0
      }))
    ];
    els.categoryChips.innerHTML = chips
      .map((chip) => `
        <button type="button" class="seg-item${state.category === chip.id ? " active" : ""}"
          data-category="${esc(chip.id)}" aria-pressed="${state.category === chip.id}">
          ${esc(chip.label)}<span class="chip-count">${chip.count}</span>
        </button>`)
      .join("");
  }

  function renderCard(plugin) {
    const favActive = favorites.has(plugin.id);
    const liked = likes.has(plugin.id);
    const download = plugin.downloadUrl
      ? `<a class="btn sm" href="${esc(plugin.downloadUrl)}" target="_blank" rel="noopener">下载 ${esc(plugin.fileName || ".vsp")}</a>`
      : plugin.sourceUrl
        ? `<a class="btn sm" href="${esc(plugin.sourceUrl)}" target="_blank" rel="noopener">源码</a>`
        : "";
    const tagBadges = plugin.tags.slice(0, 4)
      .map((tag) => `<span class="badge muted">${esc(tag)}</span>`)
      .join("");
    const permBadges = plugin.permissions.slice(0, 4)
      .map((permission) => `<span class="badge" title="${esc(permissionLabel(permission))}">${esc(permission)}</span>`)
      .join("");
    return `
      <article class="plugin-card" data-plugin-id="${esc(plugin.id)}">
        <div class="plugin-head">
          <div>
            <div class="plugin-title">
              ${esc(plugin.title)}
              <span class="badge muted">v${esc(plugin.version)}</span>
              ${plugin.featured ? '<span class="badge ok">推荐</span>' : ""}
              <span class="badge">${esc(categoryLabel(plugin.category))}</span>
            </div>
            <div class="plugin-meta">
              <code>${esc(plugin.name)}</code>
              <span>作者 ${esc(plugin.author)}</span>
              <span>更新 ${esc(formatDate(plugin.updatedAt))}</span>
            </div>
          </div>
          <button class="btn sm fav-btn${favActive ? " active" : ""}" type="button"
            data-action="favorite" data-id="${esc(plugin.id)}"
            aria-pressed="${favActive}" aria-label="${favActive ? "取消收藏" : "收藏"} ${esc(plugin.title)}"
            title="${favActive ? "取消收藏" : "收藏"}">${favActive ? "★" : "☆"}</button>
        </div>
        <div class="market-summary">${esc(plugin.description)}</div>
        <div class="plugin-perms">${tagBadges}${permBadges}</div>
        <div class="plugin-actions">
          <button class="btn sm primary" type="button" data-action="open" data-id="${esc(plugin.id)}">查看详情</button>
          ${download}
          <button class="btn sm like-btn${liked ? " active" : ""}" type="button"
            data-action="like" data-id="${esc(plugin.id)}"
            aria-pressed="${liked}" title="${liked ? "取消点赞" : "点赞"}">${liked ? "♥ 已赞" : "♡ 点赞"}</button>
        </div>
      </article>`;
  }

  function render() {
    if (!els.pluginGrid) return;
    const plugins = visiblePlugins();
    renderCategoryChips();
    renderStats();

    if (els.resultCount) {
      const total = state.all.length;
      els.resultCount.textContent = plugins.length === total
        ? `共 ${total} 个插件`
        : `显示 ${plugins.length} / 共 ${total} 个插件`;
    }
    if (els.clearFilters) els.clearFilters.hidden = !hasActiveFilters();
    if (els.emptyState) els.emptyState.hidden = plugins.length > 0;
    els.pluginGrid.hidden = plugins.length === 0;
    els.pluginGrid.innerHTML = plugins.map(renderCard).join("");
    syncActionButtons();
  }

  function syncActionButtons() {
    document.querySelectorAll('[data-action="favorite"]').forEach((button) => {
      const id = button.dataset.id;
      const active = favorites.has(id);
      button.classList.toggle("active", active);
      button.setAttribute("aria-pressed", String(active));
      button.textContent = button.closest(".detail-content")
        ? (active ? "★ 已收藏" : "☆ 收藏")
        : (active ? "★" : "☆");
      button.title = active ? "取消收藏" : "收藏";
    });
    document.querySelectorAll('[data-action="like"]').forEach((button) => {
      const id = button.dataset.id;
      const active = likes.has(id);
      button.classList.toggle("active", active);
      button.setAttribute("aria-pressed", String(active));
      button.textContent = active ? "♥ 已赞" : "♡ 点赞";
      button.title = active ? "取消点赞" : "点赞";
    });
    if (els.favCount) els.favCount.textContent = String(favorites.size);
    if (els.statFavorites) els.statFavorites.textContent = String(favorites.size);
  }

  function installSection(plugin) {
    const packageName = plugin.fileName || `${plugin.name}.vsp`;
    if (plugin.downloadUrl) {
      const indexUrl = state.repositoryIndexUrl || CONFIG.repositoryIndexUrl || "";
      const repoAdd = indexUrl ? `plugins repo add valleyrain-market ${indexUrl}\n` : "";
      return `
        <section class="detail-section">
          <h3>下载与安装</h3>
          <div class="page-actions" style="margin-bottom:10px">
            <a class="btn primary sm" href="${esc(plugin.downloadUrl)}" target="_blank" rel="noopener">下载 ${esc(packageName)}</a>
            <button class="btn sm" type="button" data-action="copy-url" data-url="${esc(plugin.downloadUrl)}">复制下载地址</button>
          </div>
          <ol class="install-steps">
            <li><strong>推荐安装（自动校验 SHA-256）：</strong>首次使用先添加市场仓库索引，再按插件名安装：
              <pre class="pre">${esc(`${repoAdd}plugins install ${plugin.name}`)}</pre>
              <span class="hint">服务端会按条目中的 SHA-256 校验下载包。</span>
            </li>
            <li><strong>直接安装 URL：</strong>在服务器控制台执行：
              <pre class="pre">plugins install "${esc(plugin.downloadUrl)}"</pre>
            </li>
            <li><strong>手动安装：</strong>下载 <code>${esc(packageName)}</code> 后复制到 <code>instances\\&lt;实例ID&gt;\\plugins\\</code>，或在实例 WebUI 的「插件」页上传安装。</li>
            <li><strong>启用与配置：</strong>启动实例后执行 <code>plugins list</code>、<code>plugins config ${esc(plugin.name)}</code> 查看或修改配置；运行中可用 <code>plugins reload ${esc(plugin.name)}</code> 热重载。</li>
          </ol>
        </section>`;
    }

    const sourceBlock = plugin.sourceUrl
      ? `<a href="${esc(plugin.sourceUrl)}" target="_blank" rel="noopener">打开源码页面</a>`
      : plugin.homepage
        ? `<a href="${esc(plugin.homepage)}" target="_blank" rel="noopener">打开项目主页</a>`
        : "仓库源码目录";
    return `
      <section class="detail-section">
        <h3>获取与安装</h3>
        <div class="notice">该条目目前只提供源码，暂无预编译的 .vsp 下载。请按以下步骤在源码仓库中构建并打包后安装。</div>
        <ol class="install-steps">
          <li><strong>获取源码：</strong>${sourceBlock}，或从仓库 <code>samples/</code> 对应示例目录获取源码。</li>
          <li><strong>编译并打包：</strong>在仓库根目录执行：
            <pre class="pre">dotnet build .\\samples\\${esc(plugin.name)} -c Release
.\\tools\\pack-plugin.ps1 -PluginDirectory .\\samples\\${esc(plugin.name)} -OutputPath .\\plugins\\${esc(packageName)}</pre>
          </li>
          <li><strong>安装到实例：</strong>把生成的 <code>${esc(packageName)}</code> 复制到 <code>instances\\&lt;实例ID&gt;\\plugins\\</code>，重启实例，或在控制台执行 <code>plugins reload ${esc(plugin.name)}</code>。</li>
        </ol>
      </section>`;
  }

  function renderDetail(plugin) {
    if (!els.detailContent) return;
    const favActive = favorites.has(plugin.id);
    const liked = likes.has(plugin.id);
    const highlights = plugin.highlights.length > 0
      ? `<section class="detail-section">
           <h3>功能亮点</h3>
           <ul class="detail-highlights">${plugin.highlights.map((item) => `<li>${esc(item)}</li>`).join("")}</ul>
         </section>`
      : "";
    const permissions = plugin.permissions.length > 0
      ? `<div class="perm-list">${plugin.permissions.map((permission) => `
          <span class="perm-chip"><code>${esc(permission)}</code>${esc(permissionLabel(permission))}</span>`).join("")}</div>`
      : `<span class="hint">未声明权限（兼容模式：全部授予并产生警告）</span>`;
    const dependencies = plugin.dependencies.length > 0
      ? plugin.dependencies.map((dependency) => `<code>${esc(dependency)}</code>`).join(" ")
      : "无";
    const shaRow = plugin.sha256
      ? `<div class="sha-row">
           <span class="sha-label">SHA-256</span>
           <code>${esc(plugin.sha256)}</code>
           <button class="btn sm" type="button" data-action="copy-sha" data-sha="${esc(plugin.sha256)}">复制</button>
         </div>`
      : "";

    els.detailContent.innerHTML = `
      <div class="detail-hero">
        <div class="brand-mark detail-mark" aria-hidden="true">${esc(glyphFor(plugin))}</div>
        <div class="detail-hero-main">
          <h2 id="detailTitle">${esc(plugin.title)}</h2>
          <p class="detail-sub">
            <span><code>${esc(plugin.name)}</code> · v${esc(plugin.version)}</span>
            <span>作者：${esc(plugin.author)}</span>
            <span>更新：${esc(formatDate(plugin.updatedAt))}</span>
          </p>
          <div class="detail-badges">
            <span class="badge">${esc(categoryLabel(plugin.category))}</span>
            ${plugin.featured ? '<span class="badge ok">推荐</span>' : ""}
            ${plugin.tags.map((tag) => `<span class="badge muted">${esc(tag)}</span>`).join("")}
          </div>
        </div>
      </div>

      <p class="detail-description">${esc(plugin.description)}</p>

      <div class="page-actions detail-actions">
        <button class="btn sm${favActive ? " active" : ""}" type="button"
          data-action="favorite" data-id="${esc(plugin.id)}" aria-pressed="${favActive}">
          ${favActive ? "★ 已收藏" : "☆ 收藏"}
        </button>
        <button class="btn sm like-btn${liked ? " active" : ""}" type="button"
          data-action="like" data-id="${esc(plugin.id)}" aria-pressed="${liked}">
          ${liked ? "♥ 已赞" : "♡ 点赞"}
        </button>
        <button class="btn sm" type="button" data-action="copy-link" data-id="${esc(plugin.id)}">复制插件链接</button>
      </div>

      ${highlights}

      <section class="detail-section">
        <h3>插件信息</h3>
        <div class="detail-grid">
          <div class="meta-item"><span class="meta-label">插件名</span><span class="meta-value"><code>${esc(plugin.name)}</code></span></div>
          <div class="meta-item"><span class="meta-label">版本 / API</span><span class="meta-value">v${esc(plugin.version)} · API v${esc(plugin.apiVersion)}</span></div>
          <div class="meta-item"><span class="meta-label">最低服务端版本</span><span class="meta-value">${esc(plugin.minimumServerVersion || "未声明")}</span></div>
          <div class="meta-item"><span class="meta-label">许可证</span><span class="meta-value">${esc(plugin.license || "未声明")}</span></div>
          <div class="meta-item"><span class="meta-label">依赖</span><span class="meta-value">${dependencies}</span></div>
          <div class="meta-item"><span class="meta-label">插件包文件名</span><span class="meta-value"><code>${esc(plugin.fileName || plugin.name + ".vsp")}</code></span></div>
        </div>
      </section>

      <section class="detail-section">
        <h3>权限声明</h3>
        ${permissions}
      </section>

      ${installSection(plugin)}

      ${shaRow}

      <div class="detail-link-row">
        ${plugin.sourceUrl ? `<a class="btn sm" href="${esc(plugin.sourceUrl)}" target="_blank" rel="noopener">源码仓库</a>` : ""}
        ${plugin.homepage ? `<a class="btn sm" href="${esc(plugin.homepage)}" target="_blank" rel="noopener">项目主页</a>` : ""}
      </div>`;
  }

  // ------------------------------------------------------------------ giscus comments
  function getGiscusConfig() {
    return CONFIG.giscus || {};
  }

  function giscusThemeValue(theme) {
    const resolved = theme || document.documentElement.dataset.theme;
    return resolved === "light" ? "light" : "dark";
  }

  function syncGiscusTheme(theme) {
    const iframe = document.querySelector("#giscusContainer iframe.giscus-frame");
    if (iframe && iframe.contentWindow) {
      iframe.contentWindow.postMessage(
        { giscus: { setConfig: { theme: giscusThemeValue(theme) } } },
        "https://giscus.app"
      );
    }
  }

  function renderComments(plugin) {
    const container = els.giscusContainer;
    const fallback = els.giscusFallback;
    if (!container || !fallback) return;
    container.innerHTML = "";
    const giscus = getGiscusConfig();

    if (!giscus.repoId || !giscus.categoryId) {
      fallback.hidden = false;
      fallback.innerHTML = `
        <p><strong>评论功能暂未开放。</strong>欢迎前往 <a href="${esc(CONFIG.discussionsUrl || "#")}" target="_blank" rel="noopener">GitHub Discussions</a> 参与插件讨论与反馈。</p>`;
      return;
    }

    fallback.hidden = true;
    const script = document.createElement("script");
    script.src = "https://giscus.app/client.js";
    script.async = true;
    script.crossOrigin = "anonymous";
    const attributes = {
      "data-repo": giscus.repo || `${CONFIG.repoOwner}/${CONFIG.repoName}`,
      "data-repo-id": giscus.repoId,
      "data-category": giscus.category || "General",
      "data-category-id": giscus.categoryId,
      "data-mapping": giscus.mapping || "specific",
      "data-term": `plugin:${plugin.id}`,
      "data-strict": "0",
      "data-reactions-enabled": giscus.reactionsEnabled || "1",
      "data-emit-metadata": "0",
      "data-input-position": giscus.inputPosition || "top",
      "data-theme": giscusThemeValue(),
      "data-lang": giscus.lang || "zh-CN",
      "data-loading": "lazy"
    };
    for (const [name, value] of Object.entries(attributes)) script.setAttribute(name, value);
    container.appendChild(script);
  }

  // ------------------------------------------------------------------ detail modal & routing
  function findPlugin(id) {
    return state.all.find((plugin) => plugin.id === id);
  }

  function showDetail(plugin) {
    const overlay = els.detailOverlay;
    if (!overlay) return;
    if (!state.detailId) lastFocus = document.activeElement;
    const changed = state.detailId !== plugin.id;
    state.detailId = plugin.id;
    renderDetail(plugin);
    overlay.hidden = false;
    document.body.classList.add("modal-open");
    if (changed) {
      renderComments(plugin);
      window.setTimeout(() => {
        const closeButton = overlay.querySelector(".modal-close");
        if (closeButton) closeButton.focus({ preventScroll: true });
      }, 30);
    }
  }

  function openDetail(id) {
    const plugin = findPlugin(id);
    if (!plugin) return;
    const target = `#plugin/${encodeURIComponent(plugin.id)}`;
    if (window.location.hash !== target) {
      window.location.hash = target;
    } else {
      showDetail(plugin);
    }
  }

  function closeDetail(updateHash = true) {
    if (!els.detailOverlay) return;
    const wasOpen = !els.detailOverlay.hidden;
    els.detailOverlay.hidden = true;
    document.body.classList.remove("modal-open");
    if (els.giscusContainer) els.giscusContainer.innerHTML = "";
    state.detailId = "";
    if (wasOpen && lastFocus && typeof lastFocus.focus === "function") {
      lastFocus.focus({ preventScroll: true });
    }
    lastFocus = null;
    if (updateHash && window.location.hash.startsWith("#plugin/")) {
      try {
        const targetHash = `#${PAGE_LABELS[state.page] ? state.page : "catalog"}`;
        history.replaceState(null, "", window.location.pathname + window.location.search + targetHash);
      } catch {
        // 某些本地 file:// 环境禁止 replaceState。
      }
    }
  }

  function routeFromHash() {
    const pluginMatch = /^#plugin\/(.+)$/.exec(window.location.hash);
    if (pluginMatch) {
      let id = pluginMatch[1];
      try {
        id = decodeURIComponent(id);
      } catch {
        // keep raw
      }
      const plugin = findPlugin(id);
      if (plugin) {
        showDetail(plugin);
        return;
      }
      closeDetail(false);
      return;
    }
    closeDetail(false);
    const page = window.location.hash.replace(/^#/, "");
    if (PAGE_LABELS[page]) {
      if (page !== state.page) go(page);
    } else if (state.page !== "catalog") {
      go("catalog");
    }
  }

  // ------------------------------------------------------------------ events
  function toggleFavorite(id) {
    const plugin = findPlugin(id);
    if (!plugin) return;
    if (favorites.has(id)) {
      favorites.delete(id);
      showToast(`已取消收藏：${plugin.title}`);
    } else {
      favorites.add(id);
      showToast(`已收藏：${plugin.title}`);
    }
    saveSet(STORAGE_KEYS.favorites, favorites);
    render();
    if (state.detailId === id) renderDetail(plugin);
  }

  function toggleLike(id) {
    const plugin = findPlugin(id);
    if (!plugin) return;
    if (likes.has(id)) {
      likes.delete(id);
      showToast(`已取消点赞：${plugin.title}`);
    } else {
      likes.add(id);
      showToast(`已点赞：${plugin.title}`);
    }
    saveSet(STORAGE_KEYS.likes, likes);
    render();
    if (state.detailId === id) renderDetail(plugin);
  }

  function handleActionClick(event) {
    const button = event.target.closest("[data-action]");
    if (!button) return;
    const action = button.dataset.action;
    if (action === "open") {
      openDetail(button.dataset.id);
    } else if (action === "favorite") {
      toggleFavorite(button.dataset.id);
    } else if (action === "like") {
      toggleLike(button.dataset.id);
    } else if (action === "copy-sha") {
      copyText(button.dataset.sha || "", "已复制 SHA-256 校验值");
    } else if (action === "copy-url") {
      copyText(button.dataset.url || "", "已复制下载地址");
    } else if (action === "copy-link") {
      const url = `${window.location.origin}${window.location.pathname}#plugin/${encodeURIComponent(button.dataset.id || "")}`;
      copyText(url, "已复制插件详情链接");
    }
  }

  function bindEvents() {
    if (els.searchInput) {
      els.searchInput.addEventListener("input", () => {
        state.query = els.searchInput.value;
        render();
      });
      els.searchInput.addEventListener("keydown", (event) => {
        if (event.key === "Escape" && els.searchInput.value) {
          els.searchInput.value = "";
          state.query = "";
          render();
        }
      });
    }

    if (els.sortSelect) {
      els.sortSelect.addEventListener("change", () => {
        state.sort = els.sortSelect.value;
        render();
      });
    }

    const bindFilterToggle = (element, key) => {
      if (!element) return;
      element.addEventListener("click", () => {
        state[key] = !state[key];
        element.setAttribute("aria-pressed", String(state[key]));
        element.classList.toggle("active", state[key]);
        render();
      });
    };
    bindFilterToggle(els.favoritesOnly, "favoritesOnly");
    bindFilterToggle(els.downloadableOnly, "downloadableOnly");
    bindFilterToggle(els.officialOnly, "officialOnly");

    if (els.categoryChips) {
      els.categoryChips.addEventListener("click", (event) => {
        const chip = event.target.closest("[data-category]");
        if (!chip) return;
        state.category = chip.dataset.category;
        render();
      });
    }

    const resetFilters = () => {
      state.query = "";
      state.category = "all";
      state.sort = "recommended";
      state.favoritesOnly = false;
      state.downloadableOnly = false;
      state.officialOnly = false;
      if (els.searchInput) els.searchInput.value = "";
      if (els.sortSelect) els.sortSelect.value = "recommended";
      for (const element of [els.favoritesOnly, els.downloadableOnly, els.officialOnly]) {
        if (!element) continue;
        element.setAttribute("aria-pressed", "false");
        element.classList.remove("active");
      }
      render();
    };
    els.clearFilters?.addEventListener("click", resetFilters);
    els.emptyClearFilters?.addEventListener("click", resetFilters);

    els.pluginGrid?.addEventListener("click", handleActionClick);
    els.detailContent?.addEventListener("click", handleActionClick);

    document.addEventListener("click", (event) => {
      const opener = event.target.closest("[data-open-plugin]");
      if (!opener) return;
      event.preventDefault();
      openDetail(opener.dataset.openPlugin);
    });

    els.detailOverlay?.addEventListener("click", (event) => {
      if (event.target.closest("[data-close]")) closeDetail(true);
    });

    document.addEventListener("keydown", (event) => {
      const target = event.target;
      const typing = target instanceof HTMLElement &&
        (target.tagName === "INPUT" || target.tagName === "TEXTAREA" || target.tagName === "SELECT" || target.isContentEditable);
      if (event.key === "Escape" && state.detailId) {
        closeDetail(true);
        return;
      }
      if (event.key === "/" && !typing && els.searchInput && state.page === "catalog") {
        event.preventDefault();
        els.searchInput.focus();
        els.searchInput.select();
      }
    });

    window.addEventListener("hashchange", routeFromHash);
    window.addEventListener("storage", (event) => {
      if (event.key === STORAGE_KEYS.favorites) {
        favorites = loadSet(STORAGE_KEYS.favorites);
        render();
      } else if (event.key === STORAGE_KEYS.likes) {
        likes = loadSet(STORAGE_KEYS.likes);
        render();
      }
    });
  }

  function showLoadError(error) {
    console.error("[market] failed to load catalog", error);
    setConnection(false, "数据加载失败");
    if (!els.pluginGrid) return;
    if (els.resultCount) els.resultCount.textContent = "插件目录加载失败";
    if (els.emptyState) els.emptyState.hidden = true;
    els.pluginGrid.hidden = false;
    els.pluginGrid.innerHTML = `
      <div class="error-block">
        <h3>无法加载插件目录</h3>
        <p>请检查网络连接后刷新页面重试；如果问题持续存在，欢迎通过 GitHub Issues 反馈。</p>
      </div>`;
  }

  async function init() {
    const ids = [
      "app", "sidebar", "scrim", "menu-btn", "rail-btn", "conn-dot", "conn-text",
      "crumb-page", "crumb-meta", "tb-count", "theme-btn", "headerSubmitLink",
      "searchInput", "sortSelect", "favoritesOnly", "downloadableOnly", "officialOnly", "favCount", "categoryChips",
      "resultCount", "clearFilters", "emptyClearFilters", "pluginGrid", "emptyState",
      "statPlugins", "statCategories", "statFeatured", "statFavorites",
      "repoIndexUrl", "repoIndexCommand", "copyRepoIndex",
      "detailOverlay", "detailContent", "giscusContainer", "giscusFallback", "toast"
    ];
    for (const id of ids) {
      const camel = id.replace(/-([a-z])/g, (_, ch) => ch.toUpperCase());
      const element = document.getElementById(id);
      els[id] = element;
      els[camel] = element;
    }
    els.themeBtn = document.getElementById("theme-btn");
    els.railBtn = document.getElementById("rail-btn");
    els.menuBtn = document.getElementById("menu-btn");
    els.scrim = document.getElementById("scrim");
    els.connDot = document.getElementById("conn-dot");
    els.connText = document.getElementById("conn-text");
    els.crumbPage = document.getElementById("crumb-page");
    els.crumbMeta = document.getElementById("crumb-meta");
    els.tbCount = document.getElementById("tb-count");
    els.repoIndexUrl = document.getElementById("repoIndexUrl");
    els.repoIndexCommand = document.getElementById("repoIndexCommand");
    els.copyRepoIndex = document.getElementById("copyRepoIndex");

    favorites = loadSet(STORAGE_KEYS.favorites);
    likes = loadSet(STORAGE_KEYS.likes);

    applyConfigLinks();
    initTheme();
    initShell();
    bindEvents();

    if (els.pluginGrid) {
      els.pluginGrid.innerHTML = '<div class="loading-block">正在加载插件目录…</div>';
    }

    try {
      const response = await fetch("data/index.json", { cache: "no-store" });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      const data = await response.json();
      state.all = (Array.isArray(data.plugins) ? data.plugins : [])
        .map(normalizePlugin)
        .filter((plugin) => plugin.id && plugin.title);
      state.categories = Array.isArray(data.categories) && data.categories.length > 0
        ? data.categories.map((category) => ({ id: String(category.id), label: String(category.label || category.id) }))
        : FALLBACK_CATEGORIES;
      setConnection(true, `目录已加载 · ${state.all.length} 个插件`);
    } catch (error) {
      showLoadError(error);
      return;
    }

    render();
    const hashPage = window.location.hash.replace(/^#/, "");
    if (PAGE_LABELS[hashPage]) go(hashPage);
    else go("catalog");
    routeFromHash();
    // 无 hash 时也把当前页写入地址栏，保证刷新/后退行为一致（不新增历史记录）。
    if (!window.location.hash) {
      try {
        history.replaceState(null, "", window.location.pathname + window.location.search + "#catalog");
      } catch {
        // ignore
      }
    }
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
  } else {
    init();
  }
})();
