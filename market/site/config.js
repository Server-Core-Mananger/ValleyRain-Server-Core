/* 谷雨插件市场运行配置（纯静态，无密钥）。 */
window.VALLEY_MARKET = {
  repoOwner: "Server-Core-Mananger",
  repoName: "ValleyRain-Server-Core",
  branch: "main",

  // 页面上「提交插件」「贡献指南」「Discussions」等链接
  submitPrUrl:
    "https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/compare/main...?template=market-plugin.md&expand=1",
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
   * 首次启用步骤：
   *   1. 在仓库 Settings → Features 勾选 Discussions，并创建分类 "Plugin Comments"（Announcements 类型或 Open 类型均可）
   *   2. 安装 https://github.com/apps/giscus 并授权本仓库
   *   3. 打开 https://giscus.app ，填入仓库名与分类，复制生成的 repoId / categoryId 到下方
   * 未填写 repoId/categoryId 时，详情页会显示配置提示而不会报错。
   */
  giscus: {
    repo: "Server-Core-Mananger/ValleyRain-Server-Core",
    repoId: "",
    category: "Plugin Comments",
    categoryId: "",
    mapping: "specific",
    reactionsEnabled: "1",
    inputPosition: "top",
    lang: "zh-CN"
  }
};
