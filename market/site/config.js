/* 谷雨插件市场运行配置（纯静态，无密钥）。 */
window.VALLEY_MARKET = {
  repoOwner: "Server-Core-Mananger",
  repoName: "ValleyRain-Server-Core",
  branch: "main",

  // 插件投稿专用分支：外部作者只能向该分支提交插件 PR，维护者审核后再合并到 main
  submissionsBranch: "plugin-submissions",

  // 页面上「提交插件」「贡献指南」「Discussions」等链接
  // 投稿步骤见 CONTRIBUTING.md：Fork → 基于 plugin-submissions 建分支 → PR 目标选 plugin-submissions
  submitPrUrl:
    "https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/compare?expand=1&template=market-plugin.md",
  guideUrl:
    "https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/blob/main/docs/plugin-market-guide.md",
  contributingUrl:
    "https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/blob/main/market/CONTRIBUTING.md",
  discussionsUrl:
    "https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/discussions",
  repoUrl: "https://github.com/Server-Core-Mananger/ValleyRain-Server-Core",

  // 可选：填写后页面会显示「从仓库搜索/安装」的当前索引地址
  repositoryIndexUrl:
    "https://server-core-mananger.github.io/ValleyRain-Server-Core/data/index.json",

  /*
   * Giscus 评论（基于 GitHub Discussions，完全免费）。
   * 当前已填入仓库节点 ID 与默认的 "General" 分类 ID（Open 类型，可直接创建讨论）。
   * 还需要仓库管理员在网页上完成一次授权：打开 https://github.com/apps/giscus 安装并授权本仓库。
   * 可选：如果你更想使用独立分类（如 "Plugin Comments"），在 GitHub Discussions 页面手动新建后，
   * 把分类名与分类 ID 替换到下面即可；未填写 repoId/categoryId 时页面会显示配置提示而不会报错。
   */
  giscus: {
    repo: "Server-Core-Mananger/ValleyRain-Server-Core",
    repoId: "R_kgDOWH9ZOg",
    category: "General",
    categoryId: "DIC_kwDOWH9ZOs4DNtyD",
    mapping: "specific",
    reactionsEnabled: "1",
    inputPosition: "top",
    lang: "zh-CN"
  }
};
