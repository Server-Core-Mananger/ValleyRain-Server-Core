## 插件市场投稿

> **分支要求：插件投稿 PR 的目标分支必须是 `plugin-submissions`，不能直接向 `main` 提交 `market/plugins/` 改动。**
> 自动校验会拒绝目标分支不是 `plugin-submissions` 的插件投稿，并且限制 `plugin-submissions` 的 PR 只能修改 `market/plugins/<id>.json`。
> 如果你要改进市场站点、脚本或文档，请改为向 `main` 提交普通 PR。

<!-- 标题建议：market: 新增 <插件名> / market: 更新 <插件名> 到 vX.Y.Z / market: 下架 <插件名> -->

### 变更类型

- [ ] 新增插件条目
- [ ] 更新插件版本 / 元数据
- [ ] 下架 / 删除插件条目
- [ ] 市场站点、脚本或文档改进（目标分支应为 `main`）

### 插件信息（新增/更新时填写）

- 插件 ID：
- 插件名（与 `plugin.json` 的 `Name` 一致）：
- 版本：
- 分类：
- 条目文件：`market/plugins/<id>.json`
- 插件包下载地址（建议 GitHub Releases）：
- 插件包 SHA-256：
- 源码仓库 / 主页：

### 提交前检查

- [ ] PR 目标分支是 `plugin-submissions`，且只修改了 `market/plugins/<id>.json`（未夹带站点、脚本或工作流改动）
- [ ] 本地已运行 `node market/scripts/build.mjs --check` 且全部通过
- [ ] 条目文件名与 `id` 一致，`id` 与 `name` 均未与现有插件重复
- [ ] `downloadUrl` 为 `https://` 且指向 `.vsp`/`.zip`，并同时填写了 `sha256` 与 `fileName`
- [ ] `sha256` 由实际发布的插件包计算（`tools/pack-plugin.ps1` 会输出 SHA-256）
- [ ] 权限声明与 `plugin.json` 一致，遵循最小权限原则
- [ ] 未将 `.vsp`/`.zip` 等二进制插件包提交进仓库（下载包放在 GitHub Releases 或外部 HTTPS 地址）
- [ ] 已确认插件不包含恶意代码、后门、远程下载执行、窃取存档或破坏性行为
- [ ] 已阅读并同意 `market/CONTRIBUTING.md` 与仓库 `LICENSE` / `NOTICE`

### 更新说明 / 测试记录

<!-- 简述插件功能、更新内容、测试服务器版本与结果；新增插件可附上功能亮点。 -->
