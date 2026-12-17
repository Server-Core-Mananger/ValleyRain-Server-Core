# 谷雨插件市场：零服务器、全免费实施方案与分步指南

本指南描述 ValleyRain（谷雨端）插件市场的完整落地方式。方案 **100% 使用免费服务与 GitHub 原生能力**：
没有付费服务器、没有云函数、没有第三方付费 API，也没有需要绑卡的隐藏计费项。

- 部署位置：GitHub Pages（纯静态站点）
- 数据存储：本仓库 `market/plugins/*.json`（Git 仓库内 JSON 文件，PR 审核）
- 评论互动：Giscus（基于 GitHub Discussions，免费开源组件）
- 点赞 / 收藏：浏览器 `localStorage` 本地持久化（零后端）
- 插件提交与审核：GitHub Pull Request + GitHub Actions 校验
- 插件包分发：GitHub Releases（推荐，免费）或作者自己的 HTTPS 地址

对应代码已经位于仓库 `market/` 目录，工作流位于 `.github/workflows/market-*.yml`。

---

## 1. 技术选型与免费边界

### 1.1 选型对照

| 能力 | 选型 | 费用 | 说明 |
| --- | --- | --- | --- |
| 静态站点托管 | GitHub Pages | 免费 | 与仓库、PR、Actions 原生集成，不需要额外账号 |
| 插件元数据 | `market/plugins/<id>.json` | 免费 | 一处一文件，PR 差异清晰，方便审核和回滚 |
| 站点数据索引 | GitHub Actions 构建时生成 `data/index.json` | 免费 | 同时兼容服务端 `plugins repo add` 索引格式 |
| 插件包下载 | GitHub Releases / 任意外部 HTTPS | 免费 | 站点本身不托管二进制包，避免占用 Pages 体积与流量 |
| 评论 / 表情回应 | Giscus + GitHub Discussions | 免费 | 无需自建后端，不需要维护数据库 |
| 点赞 / 收藏 | localStorage | 免费 | 本地持久化；评论区的 GitHub 表情回应同时提供跨设备互动 |
| 提交审核 | Pull Request + Actions + Issue 模板 | 免费 | 无后台管理系统，不引入额外服务 |
| 构建工具 | Node.js 内置模块（无 npm 依赖） | 免费 | 不需要 `npm install`，没有供应链依赖 |

### 1.2 为什么不用 Vercel / Netlify / Supabase

- **GitHub Pages** 已经能直接托管 `market/site` 构建出的纯静态文件，而且与仓库权限、PR、Actions 使用同一套账号体系，维护成本最低。
- **Vercel / Netlify 免费版** 虽然也能托管静态页面，但需要绑定第三方平台账号，其免费额度、构建分钟数、商业使用条款可能随时间调整；本方案没有必要引入这层依赖。
- **Supabase 免费版** 需要创建项目、维护数据库表与 RLS 策略，免费项目长期不活跃可能被暂停；而插件列表是低频更新、强审核的数据，放在 Git 仓库 JSON 中更透明、可审计、可离线备份。
- 如果未来需要迁移到 Vercel/Netlify，`market/_site` 是纯静态目录，直接导入即可；本方案不依赖任何平台专属 API。

### 1.3 免费额度与“无隐性消费”说明

本方案不调用任何按量计费接口，也不会产生自动扣费。为便于长期运营，了解 GitHub 免费服务的软性边界即可：

- **GitHub Pages（公开仓库）**：站点发布大小建议控制在 1GB 以内、每月带宽约 100GB、每小时构建约 10 次。本市场是纯 HTML/CSS/JS/JSON，通常只有几百 KB 到几 MB；插件二进制包放在 Releases，不占 Pages 流量。
- **GitHub Actions**：公开仓库的标准托管运行器免费且不限分钟数；私有仓库免费额度为每月 2000 分钟。本方案的两个工作流只执行 `node` 校验/构建与 Pages 上传，每次运行通常几十秒。
- **GitHub Discussions / Giscus**：仓库公开时使用免费；Giscus 是开源项目，它只读取公开仓库的 Discussions，不需要你购买服务器。
- **GitHub Releases**：公开仓库发布附件免费；建议单个插件包控制在合理大小，避免滥用。
- **没有付费兜底**：即便未来超出某个软限制，GitHub 也是限制功能或暂停构建，不会自动从你的账户扣费；本方案没有任何需要填写信用卡的环节。

---

## 2. 总体架构与目录结构

```text
插件作者                     维护者 / 贡献者                 GitHub 原生自动化                 访客浏览器
   │                              │                              │                               │
   ├─ 构建 .vsp，发布到自己的 Releases（记录 SHA-256）              │                               │
   │                              │                              │                               │
   └────── 提交 PR：market/plugins/<id>.json ──► Pull Request ──► Validate Plugin Market（Actions）
                                                                  │ 校验通过、人工审核、合并 main
                                                                  ▼
                                                    Deploy Plugin Market（GitHub Pages）
                                                                  │ 生成 _site/data/index.json
                                                                  ▼
                                                    https://<owner>.github.io/<repo>/
                                                                  │
                                      浏览器本地加载 JSON ── 搜索/分类/详情/安装指引/收藏点赞
                                                                  │
                                                   详情页嵌入 Giscus iframe（GitHub Discussions）
```

仓库内相关目录：

```text
market/
├─ .gitignore                    # 忽略本地构建产物 _site/
├─ CONTRIBUTING.md               # 插件投稿说明（作者向）
├─ plugins/                      # ★ 插件元数据源文件，一插件一个 JSON
│  ├─ _template.json             # 投稿模板（以下划线开头，不参与构建）
│  ├─ welcome-plugin.json
│  ├─ protection-plugin.json
│  └─ ...
├─ schema/
│  └─ plugin-entry.schema.json   # JSON Schema（编辑器提示 / 数据规范）
├─ scripts/
│  ├─ build.mjs                  # 校验 + 生成静态站点（零依赖）
│  └─ serve.mjs                  # 本地预览（零依赖）
└─ site/                         # 纯前端静态源文件
   ├─ index.html                 # 单页：目录、筛选、详情弹窗、安装指引、投稿入口
   ├─ config.js                  # 仓库链接、Giscus 配置（唯一需要维护者改的配置）
   └─ assets/
      ├─ app.js                  # 搜索/筛选/排序/收藏/点赞/详情/Giscus 加载
      ├─ styles.css              # 响应式浅色/深色主题
      └─ favicon.svg

.github/
├─ workflows/
│  ├─ market-validate.yml        # PR 与主分支校验 + 站点构建冒烟
│  └─ market-pages.yml           # 构建并部署到 GitHub Pages
├─ PULL_REQUEST_TEMPLATE/
│  └─ market-plugin.md           # 插件投稿 PR 模板
└─ ISSUE_TEMPLATE/
   └─ plugin_report.md           # 插件举报 / 问题反馈模板

docs/
└─ plugin-market-guide.md        # 本文档
```

---

## 3. 数据模型

### 3.1 插件条目字段

每个插件对应 `market/plugins/<id>.json`，完整 schema 见 `market/schema/plugin-entry.schema.json`。

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `id` | 是 | 小写字母/数字/连字符，3-48 位，必须与文件名一致 |
| `name` | 是 | 与插件包 `plugin.json` 的 `Name` 一致，用于 `plugins install/update <名字>` |
| `title` | 是 | 市场展示标题 |
| `version` | 是 | SemVer 版本号，如 `1.0.1` |
| `author` | 是 | 作者名 |
| `description` | 是 | 6-500 字简介 |
| `category` | 是 | `gameplay` / `chat` / `protection` / `admin` / `integration` / `utility` / `developer` / `other` |
| `updatedAt` | 是 | 最近更新日期（`YYYY-MM-DD` 或 ISO 时间） |
| `tags` | 否 | 最多 8 个标签，每个 ≤24 字 |
| `highlights` | 否 | 最多 6 条功能亮点，展示在详情页 |
| `apiVersion` | 否 | 1-6，默认 6 |
| `minimumServerVersion` | 否 | 最低服务端版本，如 `0.9.0` |
| `permissions` | 否 | 与清单一致：`chat` / `players` / `world` / `commands` / `commands.admin` / `web` / `content` / `*` |
| `dependencies` | 否 | 依赖声明列表 |
| `license` | 否 | 许可证标识，如 `Apache-2.0` |
| `featured` | 否 | 推荐排序靠前 |
| `downloadUrl` | 条件 | `.vsp`/`.zip` 的 HTTPS 直链；提供时必填 `fileName`、`sha256` |
| `fileName` | 条件 | 下载/打包文件名；提供 `downloadUrl` 时必填 |
| `sha256` | 条件 | 64 位十六进制插件包摘要；提供 `downloadUrl` 时必填 |
| `sourceUrl` | 否 | 源码仓库 / 示例目录 HTTPS 地址 |
| `homepage` | 否 | 项目主页 HTTPS 地址 |
| `createdAt` | 否 | 首次收录日期，默认与 `updatedAt` 相同 |

约束：`id` 与 `name` 全局唯一；`downloadUrl` / `sourceUrl` / `homepage` 至少提供一个；未提供 `downloadUrl` 时不允许填写 `sha256`。

### 3.2 示例

带发布包的插件：

```json
{
  "$schema": "../schema/plugin-entry.schema.json",
  "id": "my-plugin",
  "name": "MyPlugin",
  "title": "我的插件",
  "version": "1.0.0",
  "author": "your-name",
  "description": "用一两句话说明插件做什么、适用场景以及主要功能。",
  "category": "utility",
  "tags": ["工具", "示例"],
  "highlights": ["功能亮点一", "功能亮点二"],
  "apiVersion": 6,
  "minimumServerVersion": "0.9.0",
  "permissions": ["chat"],
  "dependencies": [],
  "license": "Apache-2.0",
  "featured": false,
  "downloadUrl": "https://github.com/your-name/my-plugin/releases/download/v1.0.0/MyPlugin.vsp",
  "fileName": "MyPlugin.vsp",
  "sha256": "替换为 64 位十六进制 SHA-256",
  "sourceUrl": "https://github.com/your-name/my-plugin",
  "createdAt": "2026-12-17",
  "updatedAt": "2026-12-17"
}
```

只有源码的官方示例条目可以省略 `downloadUrl`、`fileName`、`sha256`，只填 `sourceUrl`；详情页会自动显示“自行构建打包”的步骤。

### 3.3 与服务器仓库索引的兼容

`node market/scripts/build.mjs` 生成的 `data/index.json` 结构为：

```json
{
  "schemaVersion": 1,
  "generatedAt": "2026-12-17T00:00:00.000Z",
  "categories": [{ "id": "chat", "label": "聊天社交" }],
  "plugins": [
    {
      "id": "my-plugin",
      "name": "MyPlugin",
      "version": "1.0.0",
      "author": "your-name",
      "description": "...",
      "downloadUrl": "https://.../MyPlugin.vsp",
      "sha256": "...",
      "homepage": "https://...",
      "permissions": ["chat"],
      "dependencies": [],
      "tags": ["工具"]
    }
  ]
}
```

服务端既有的 `PluginRepository` 会读取 `{ "plugins": [...] }` 数组，识别 `name`、`url`/`download`/`downloadUrl`、`version`、`author`、`description`、`permissions`、`dependencies`、`tags`、`sha256`、`homepage` 字段。因此部署后可以直接在服务器控制台执行：

```text
plugins repo add valleyrain-market https://<owner>.github.io/<repo>/data/index.json
plugins search 欢迎
plugins install MyPlugin
```

没有 `downloadUrl` 的纯源码示例会被服务器仓库索引自动跳过；带下载地址的条目可通过 `plugins install <名字>` 直接安装，并用 `plugins check-updates` 检查新版本（前提是插件包内 `plugin.json` 也配置了 `UpdateUrl` 与 `UpdateSha256`）。

---

## 4. 分步实施指南

以下步骤假设仓库为 `Server-Core-Mananger/ValleyRain-Server-Core`，默认分支为 `main`。如果你 Fork 到自己的账号或修改了仓库名，只需同步修改 `market/site/config.js`。

### 步骤 1：把市场代码合并到默认分支

本功能开发在 `feature/plugin-market` 分支。确认无误后通过 PR 合并到 `main`（或你所在仓库的默认分支）。
GitHub Actions 中的 `push` 触发条件基于 `main`/`master`，Pages 部署只会在默认分支变更 `market/**` 后运行。

### 步骤 2：本地校验与预览

需要 Node.js 18+（GitHub Actions 使用 Node 20），**不需要 `npm install`**。

```bash
# 只校验插件 JSON
node market/scripts/build.mjs --check

# 生成站点到 market/_site（已在 market/.gitignore 忽略）
node market/scripts/build.mjs

# 启动本地预览：会先构建，再在 http://127.0.0.1:4173/ 提供服务
node market/scripts/serve.mjs

# 也可以指定端口 / 不重新构建
node market/scripts/serve.mjs --port 8080
```

打开 `http://127.0.0.1:4173/` 检查列表、搜索、分类、详情弹窗、收藏/点赞、安装指引是否正常。

> 不要直接双击打开 `market/site/index.html`：浏览器会因 `file://` 的安全策略拒绝 `fetch("data/index.json")`，页面会给出提示。请使用本地 HTTP 服务或部署后的 Pages 地址。

### 步骤 3：启用 GitHub Pages

1. 进入 GitHub 仓库 **Settings → Pages**。
2. 在 **Build and deployment → Source** 选择 **GitHub Actions**（不要选 “Deploy from a branch”）。
3. 确认 `main` 分支已包含 `.github/workflows/market-pages.yml` 与 `market/` 目录。
4. 进入 **Actions → Deploy Plugin Market (GitHub Pages)**，点击 **Run workflow** 手动触发一次（或在 `market/**` 有提交后自动触发）。
5. 等待 `build` 与 `deploy` 成功，在日志里看到 `Page URL`，或回到 Settings → Pages 查看站点地址：
   `https://<owner>.github.io/<repo>/`。
6. 打开站点地址，确认能加载插件列表与 `data/index.json`。

> 免费方案使用 `*.github.io` 子域名，不需要购买域名；GitHub Pages 的 HTTPS 证书由 GitHub 自动提供。

如果工作流在 `configure-pages` 阶段报错，通常是 Pages 尚未切换到 GitHub Actions，或仓库为私有且组织策略未允许 Pages；公开仓库按上面步骤切换即可。

### 步骤 4：配置 Giscus 评论（基于 GitHub Discussions）

`market/site/config.js` 中已经预留了 Giscus 配置。未填写 `repoId` / `categoryId` 时，详情页会显示“评论区尚未启用”的配置提示，不会报错。启用步骤如下：

1. 打开仓库 **Settings → General → Features**，勾选 **Discussions**。
2. 进入仓库 **Discussions**，点击右侧分类编辑按钮，新建一个分类：
   - 名称：`Plugin Comments`（也可以自定义，但需与 `config.js` 的 `giscus.category` 一致）
   - 类型：建议选 `Open` 或 `Announcements`（如果允许访客创建讨论）；只要 Giscus 能按 term 创建讨论即可。
3. 打开 <https://github.com/apps/giscus>，点击 **Install**，选择仓库 `Server-Core-Mananger/ValleyRain-Server-Core` 并授权。Giscus 只读取公开仓库的 Discussions，完全免费开源。
4. 打开 <https://giscus.app>，在配置表单中填写：
   - Repository：`Server-Core-Mananger/ValleyRain-Server-Core`
   - Page ↔ Discussions Mapping：选择 **Specific term**（页面会自动用 `plugin:<plugin-id>` 作为 `data-term`，每个插件拥有独立讨论串）
   - Discussion Category：`Plugin Comments`
   - 其他项保持默认即可（Reactions 开启后，读者可以在评论中给插件点表情回应）。
5. 复制页面生成的 `data-repo-id` 与 `data-category-id`，填入 `market/site/config.js`：

```js
giscus: {
  repo: "Server-Core-Mananger/ValleyRain-Server-Core",
  repoId: "粘贴 data-repo-id（形如 R_kgDO...）",
  category: "Plugin Comments",
  categoryId: "粘贴 data-category-id（形如 DIC_kwDO...）",
  mapping: "specific",
  reactionsEnabled: "1",
  inputPosition: "top",
  lang: "zh-CN"
}
```

6. 运行 `node market/scripts/build.mjs --check` 后提交到 `main`，等待 Pages 自动重新部署。
7. 打开任意插件详情页，确认评论区加载了 Giscus iframe；首次评论会由 Giscus 在 Discussions 中创建对应讨论串 `plugin:<plugin-id>`。
8. 如仓库不是公开仓库，Giscus 无法读取 Discussions；请将仓库保持为 Public（公开仓库的 Pages、Actions、Discussions、Releases 均免费）。

### 步骤 5：按你的仓库调整 `market/site/config.js`

所有站点链接集中在 `market/site/config.js`，无需改 HTML：

- `repoOwner` / `repoName` / `branch`：仓库信息。
- `submitPrUrl`：PR 提交链接，默认带 `template=market-plugin.md`。
- `guideUrl` / `contributingUrl` / `discussionsUrl` / `repoUrl`：页面导航链接。
- `repositoryIndexUrl`：部署后的 `data/index.json` 地址；默认已填 `https://server-core-mananger.github.io/ValleyRain-Server-Core/data/index.json`，Fork 或改名后需要同步修改（页面底部“加载指引”区域也会展示并支持一键复制）。
- `giscus`：评论区配置。

### 步骤 6：验证插件提交流程

1. 新建分支，复制 `market/plugins/_template.json` 为 `market/plugins/demo-plugin.json`。
2. 填写合法字段（或故意少填 `sha256` 测试失败提示）。
3. 运行 `node market/scripts/build.mjs --check`：
   - 合法：输出 `✓ 校验通过：N 个插件`，退出码 0。
   - 非法：逐条列出 `文件 [字段]：错误原因`，退出码 1。
4. 推送分支并创建 Pull Request，URL 加 `?template=market-plugin.md` 或通过 GitHub 模板选择。
5. 观察 Actions 中 `Validate Plugin Market` 运行结果；合并后观察 `Deploy Plugin Market (GitHub Pages)` 是否自动部署。
6. 可选（推荐）：在仓库 **Settings → Branches → Branch protection rules** 为 `main` 设置规则，要求状态检查 `Validate Plugin Market / 校验插件条目与构建` 通过后才能合并，并启用必需 PR 审核。该功能是 GitHub 原生免费功能。

---

## 5. 插件提交、更新与下架机制

### 5.1 作者提交流程

1. 在自己的仓库开发插件并通过 `tools/pack-plugin.ps1` 打包（脚本会校验清单并输出 SHA-256）。
2. 在 GitHub Releases 发布 `.vsp` 资产，记录下载地址与 SHA-256（也可使用其他可信 HTTPS 直链）。
3. Fork 插件市场仓库，复制 `market/plugins/_template.json` 为 `<id>.json` 并填写字段。
4. 运行 `node market/scripts/build.mjs --check`。
5. 提交 PR（模板 `market-plugin.md`），等待自动校验与维护者审核；合并后市场自动更新。

### 5.2 更新插件版本

1. 作者发布新版本 `.vsp`，计算新的 SHA-256。
2. 在 `market/plugins/<id>.json` 修改 `version`、`updatedAt`、`downloadUrl`、`sha256`，必要时更新 `description` / `highlights`。
3. 发起 PR；合并后 Pages 自动重新部署。条目文件变更历史即插件发布历史，可通过 Git 回滚。

### 5.3 下架 / 删除插件

- 维护者或作者提交 PR 删除 `market/plugins/<id>.json` 并说明原因；自动校验与 Pages 部署后条目立即从市场消失。
- 仓库 Git 历史保留记录，必要时可 `git revert` 恢复。
- 涉及安全、侵权或恶意行为的插件应先通过举报 Issue 留痕，再执行删除，并可访问作者源码仓库/Release 平台进行进一步举报。

---

## 6. 数据更新与内容审核机制（完全基于 GitHub 原生工作流）

### 6.1 自动化校验（`Validate Plugin Market`）

`market/scripts/build.mjs --check` 在 PR 和推送时自动拦截：

- JSON 语法错误、未知字段、必填字段缺失。
- `id` 格式与文件名不一致、`id` / `name` 重复。
- SemVer 版本号、日期格式、URL 协议（仅允许 `https://`）、`sha256` 格式错误。
- `permissions` 不在插件清单允许枚举内。
- 提供 `downloadUrl` 但未填写 `fileName` / `sha256`；下载地址不是 `.vsp`/`.zip`；未提供 `downloadUrl` 却填写 `sha256`。
- 完全没有下载地址、源码地址或主页的条目。

校验失败时 Actions 日志会列出文件、字段与原因，PR 不能合并（配合分支保护）。

### 6.2 人工审核清单（维护者在 PR 中核对）

- [ ] 插件功能描述与分类、标签一致，没有夸大或误导。
- [ ] 权限最小化：例如仅聊天功能不应声明 `world` / `commands.admin`；权限用途在 PR 说明中解释。
- [ ] 下载地址为 HTTPS，建议指向作者仓库的 GitHub Releases；`sha256` 与发布包一致（必要时维护者下载复核）。
- [ ] 仓库里没有提交 `.vsp` / `.zip` 二进制文件；没有可疑脚本、加密压缩包或混淆文件。
- [ ] 没有远程下载执行、后门、窃取存档/令牌、破坏性写盘等高危行为。
- [ ] 不包含侵权内容（盗用素材、他人插件改名、违反许可证分发）。
- [ ] PR 模板检查清单已勾选，作者确认拥有分发权限。

审核建议至少一名维护者批准；涉及 `permissions: ["*"]`、`commands.admin`、新增下载域名的插件建议维护者本地试装后再合并。

### 6.3 内容举报与处置

- 新增了 `.github/ISSUE_TEMPLATE/plugin_report.md`，类型包括：失效下载 / SHA-256 不匹配 / 无法加载 / 恶意行为 / 侵权 / 信息错误。
- 仓库维护者可在 **Settings → Labels** 创建 `plugin-report` 标签（Issue 模板会尝试自动打标）。
- 处置流程：
  1. 举报 Issue 中收集插件 ID 与证据链接。
  2. 维护者复核（必要时向作者确认或要求更新 SHA-256/下载地址）。
  3. 一般问题：走 PR 更新/下架条目；紧急恶意插件：先合并删除条目的 PR 让市场立即下架，再在 Issue 中记录结论。
  4. 多次违规或恶意投稿：在 GitHub 上 block 对应用户 / 限制 PR 评论，无需额外服务。
- 评论区治理：Giscus 评论实际存储在 GitHub Discussions 中，维护者可直接在仓库 **Discussions** 里隐藏、锁定、转移或删除评论与讨论，操作权限完全由 GitHub 仓库权限控制。

### 6.4 维护与巡检方案

- **持续集成**：每次 `market/**` 变更自动校验与部署；无需服务器或定时守护进程。
- **日常更新**：作者发起版本更新 PR；维护者合并即可发布。
- **定期巡检（建议每月/每季度）**：抽查带 `downloadUrl` 的条目是否可下载、SHA-256 是否与发布包一致；可在本地运行脚本或手动抽检。发现失效则通知作者更新，或先移除 `downloadUrl` 降级为源码条目。
- **备份与恢复**：数据全部在 Git 仓库中；仓库镜像/Fork 即备份。误操作通过 `git revert <commit>` 恢复后重新触发 Pages 部署。
- **工作流状态**：在仓库 **Actions** 页面查看 `Validate Plugin Market` 与 `Deploy Plugin Market (GitHub Pages)` 是否成功；Pages 部署失败时可手动 `workflow_dispatch` 重跑。
- 不需要任何常驻服务器、数据库备份脚本或第三方监控服务。

---

## 7. 页面功能与实现说明

### 7.1 插件列表、分类、搜索与排序

- `market/site/assets/app.js` 在浏览器端加载 `data/index.json`。
- 关键词搜索匹配标题、插件名、作者、简介、分类、标签、权限及权限中文说明（支持空格分隔多个关键词，全部匹配）。
- 分类标签由 `index.json` 的 `categories` 生成，并显示各分类数量。
- 支持排序：推荐（`featured` 优先 + 最近更新）、最近更新、名称 A→Z、版本号。
- URL 使用 `#plugin/<id>` 哈希路由，可分享插件详情链接；弹窗支持 `Esc`、点击遮罩关闭与焦点管理。

### 7.2 插件详情与下载/安装指引

- 详情展示：标题、插件名、版本、作者、分类、标签、亮点、API 版本、最低服务端版本、许可证、依赖、权限说明、插件包文件名、SHA-256（支持一键复制）。
- 有 `downloadUrl`：显示下载按钮、复制下载地址、`plugins install "<url>"` 命令、手动放入 `instances/<实例ID>/plugins/` 的路径说明、启用/配置/热重载命令。
- 无 `downloadUrl`（纯源码示例）：显示提示与 `dotnet build` + `tools/pack-plugin.ps1` 的本地构建打包步骤。
- 安装指引区同时说明命令行仓库索引的用法。

### 7.3 点赞与收藏（零后端）

- 收藏与点赞状态存储在当前浏览器的 `localStorage`（键：`vr-market-favorites-v1`、`vr-market-likes-v1`），支持切换“只看收藏”。
- 这属于**本机持久化**：不同设备/浏览器不共享；清除浏览器数据会重置。它不会伪造一个全局真实计数，也不依赖任何付费后端。
- 跨设备互动与公开表情回应由 Giscus 评论区承担（GitHub 账号登录后可在讨论中点表情/评论）。
- 详情页可复制插件链接分享给他人。

### 7.4 评论（Giscus）

- 每条插件详情页使用 `data-mapping="specific"`、`data-term="plugin:<id>"` 对应一个独立 GitHub Discussion。
- 主题切换会通过 `postMessage` 同步 Giscus 主题（浅色/深色）。
- 未配置 `repoId`/`categoryId` 时显示引导卡片，不会出现空白 iframe 或脚本报错。

### 7.5 主题与响应式

- 支持浅色 / 深色主题切换，默认跟随系统 `prefers-color-scheme`，选择保存在 `localStorage`。
- 纯 CSS 响应式布局，适配桌面与移动端；无外部字体/CDN 请求。

---

## 8. 部署检查与常见问题

### 8.1 上线检查清单

- [ ] `feature/plugin-market` 代码已合并到默认分支（`main`）。
- [ ] 本地 `node market/scripts/build.mjs --check` 通过。
- [ ] 仓库 Settings → Pages → Source 已设置为 **GitHub Actions**。
- [ ] `Deploy Plugin Market (GitHub Pages)` 运行成功，页面地址可访问。
- [ ] 页面能加载插件列表，搜索/分类/详情/安装指引/收藏点赞正常。
- [ ] 已开启 Discussions、安装 Giscus App，并把 `repoId` / `categoryId` 填入 `market/site/config.js`。
- [ ] 在某个插件详情页发表测试评论成功，Discussions 出现 `plugin:<id>` 讨论串。
- [ ] 测试提交一个插件 PR，`Validate Plugin Market` 自动运行并按预期通过/失败。
- [ ] 已按需设置分支保护要求校验通过；已创建 `plugin-report` 标签与举报 Issue 流程。
- [ ] 确认 `market/site/config.js` 中的仓库链接与 `repositoryIndexUrl` 与你的仓库地址一致。

### 8.2 常见问题

**Q1：Pages 打开是 404 或空页面？**
- 确认 Settings → Pages 的 Source 是 GitHub Actions，且 Pages 工作流在默认分支上运行成功。
- 项目站点地址形如 `https://<owner>.github.io/<repo>/`；若仓库名大小写或路径不一致请以 Pages 设置页显示的 URL 为准。
- 检查是否把 `_site` 当成了源码提交（不应提交，工作流会在 CI 重新构建）。

**Q2：页面显示“无法加载插件数据”？**
- 直接双击 `index.html` 会触发浏览器本地文件 fetch 限制，请使用 `node market/scripts/serve.mjs` 或部署后的 Pages 地址。
- 本地修改了 `market/plugins` 后需要重新运行 `node market/scripts/build.mjs` 生成 `data/index.json`（`serve.mjs` 会自动先构建）。
- 查看浏览器控制台与 Network，确认 `data/index.json` 返回 200。

**Q3：详情页评论区提示“尚未启用”？**
- 这是未填写 `repoId` / `categoryId` 的正常降级状态；按第 4 节步骤 4 配置 Giscus 即可。
- 如果已填写仍不显示：确认仓库为 Public、已开启 Discussions、Giscus App 已授权该仓库、分类名与 ID 匹配；浏览器扩展或隐私模式也可能拦截 `giscus.app` iframe。

**Q4：插件包下载地址应该放哪里？**
- 推荐作者在 GitHub Releases 上传 `.vsp`，使用资产的 HTTPS 直链；不要提交到仓库，避免仓库膨胀与 Pages 带宽消耗。
- 提供下载链接时必须在条目 JSON 中填写 `sha256` 与 `fileName`，否则校验失败。

**Q5：服务器 `plugins install` 找不到市场里的插件？**
- 只有带 `downloadUrl` 的条目会出现在兼容仓库索引中；纯源码示例不会。
- 确认执行过 `plugins repo add valleyrain-market <data/index.json 地址>`，并等待 Pages 部署完成；服务器对仓库索引有约 5 分钟缓存。

**Q6：以后不想用 GitHub Pages，能迁移吗？**
- 可以。`node market/scripts/build.mjs --out <目录>` 生成的是纯静态目录，可直接拖到任意静态托管（包括 Vercel/Netlify 免费版）。但本方案默认推荐继续使用 GitHub Pages，以避免额外平台依赖与潜在计费。
