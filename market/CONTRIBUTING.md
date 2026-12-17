# 谷雨插件市场投稿说明

本市场没有后台服务器或数据库：每个插件是 `market/plugins/<id>.json` 里的一个 JSON 文件，
通过 GitHub Pull Request 提交，由 GitHub Actions 自动校验，合并后自动部署到 GitHub Pages。
完整方案、部署与审核流程见 [docs/plugin-market-guide.md](../docs/plugin-market-guide.md)。

## 投稿分支规则（必须遵守）

- 外部作者提交插件时，**只能把 PR 的目标分支设为 `plugin-submissions`**，不能直接向 `main` 提交 `market/plugins/` 改动。
- 自动校验 `Validate Plugin Market` 会：
  - 拒绝向 `main` 提交且修改了 `market/plugins/` 的 PR；
  - 要求 `plugin-submissions` 的 PR 只修改 `market/plugins/<id>.json`（不允许夹带站点、脚本或工作流改动）。
- 维护者审核后把 `plugin-submissions` 的改动合并到 `main`，GitHub Pages 自动重新部署上线。
- 站点 UI、脚本、文档或工作流改进请直接向 `main` 提交普通 PR。

## 新增插件

1. Fork 本仓库，并从 **`plugin-submissions` 分支**新建你的投稿分支，例如 `add-my-plugin`。
2. 复制模板：

   ```bash
   cp market/plugins/_template.json market/plugins/my-plugin.json
   ```

3. 按 [schema/plugin-entry.schema.json](schema/plugin-entry.schema.json) 填写字段：

   - `id`：小写字母/数字/连字符，必须与文件名一致（`my-plugin.json` → `id: "my-plugin"`）。
   - `name`：与 `.vsp` 内 `plugin.json` 的 `Name` 完全一致，大小写敏感名称请保持一致，用于 `plugins install/update <名字>`。
   - `title` / `description` / `category` / `tags` / `highlights`：用于市场展示。
   - `permissions` / `dependencies` / `apiVersion` / `minimumServerVersion`：与插件清单保持一致。
   - `downloadUrl` / `fileName` / `sha256`：三者必须同时提供（指向 `.vsp` 或 `.zip` 的 HTTPS 地址）。
   - `sourceUrl` / `homepage`：没有预编译包时至少提供其中之一。
   - `updatedAt`：发布新版本时更新。

4. 本地校验（需要 Node.js 18+，无需安装任何依赖）：

   ```bash
   node market/scripts/build.mjs --check
   # 可选：本地预览
   node market/scripts/serve.mjs
   ```

5. 提交 Pull Request：**base / 目标分支选择 `plugin-submissions`**，选择模板 `market-plugin.md`（新建 PR 时在 URL 加 `?template=market-plugin.md`），勾选检查清单并等待自动校验通过。

## 插件包放哪里？

- **不要把 `.vsp` / `.zip` 提交进 Git 仓库**（仓库根 `.gitignore` 也忽略了 `*.vsp`）。
- 推荐在自己仓库的 **GitHub Releases** 上传插件包，把资产的 `https://github.com/.../releases/download/.../MyPlugin.vsp` 填到 `downloadUrl`。
- 发布前用 `tools/pack-plugin.ps1` 打包并记录它输出的 SHA-256，填到 `sha256`。

## 更新插件

1. 在你的仓库构建并发布新版本 `.vsp`，计算新的 SHA-256。
2. 从最新的 `plugin-submissions` 分支新建分支，修改 `market/plugins/<id>.json` 中的 `version`、`updatedAt`、`downloadUrl`、`sha256`（如有变化）。
3. 运行 `node market/scripts/build.mjs --check`，向 `plugin-submissions` 提交 PR（标题建议 `market: 更新 <插件名> 到 vX.Y.Z`）。

## 下架 / 删除插件

- 从 `plugin-submissions` 分支提交 PR 删除 `market/plugins/<id>.json`，并在 PR 中说明原因（维护者也可能会直接在 `main` 上处理紧急下架）。
- 如遇安全或侵权问题，也可以先使用「插件市场举报 / 问题反馈」Issue 模板通知维护者。

## 审核标准

- 数据通过 `market/scripts/build.mjs --check` 校验。
- 权限声明最小化，且与 `plugin.json` 一致；说明权限用途。
- 提供 `downloadUrl` 时必须提供准确 SHA-256，下载地址必须为 HTTPS 可信地址。
- 不允许提交二进制插件包到仓库；不接受混淆、远程下载执行、恶意后门或破坏存档的实现。
- 条目信息（分类、简介、标签、亮点）应与插件实际功能相符。

## 许可

投稿即表示你确认对该插件拥有分发权限，并同意市场仅作为索引展示条目；插件本身的许可证由作者在条目 `license` 字段与源码仓库中说明。
