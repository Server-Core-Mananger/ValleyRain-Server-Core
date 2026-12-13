<div align="center">

<h1>ValleyRain · 谷雨端</h1>

<p>
  <strong>把星露谷搬到服务器上</strong> — 房主下线，农场照常运转，随时连入。<br/>
  <sub>无需 Steam 账号或客户端 · 永久开源免费 · 喜欢游戏请支持正版</sub>
</p>

<p>
  <a href="https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/releases?q=v0."><b>服务端发行版</b></a>
  &nbsp;·&nbsp;
  <a href="docs/project-overview.md">使用文档</a>
  &nbsp;·&nbsp;
  <a href="docs/plugin-api.md">插件 API</a>
  &nbsp;·&nbsp;
  <a href="docs/plugin-capabilities.md">插件能力</a>
  &nbsp;·&nbsp;
  <a href="docs/plugin-development-guide.md">开发规范</a>
  &nbsp;·&nbsp;
  <a href="docs/wiki/plugins.html">插件 Wiki</a>
  &nbsp;·&nbsp;
  <a href="NOTICE">版权说明</a>
</p>

<p>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-6B4423?style=flat-square" alt="License" /></a>
  <a href="README.md"><img src="https://img.shields.io/badge/Lang-English-2F363D?style=flat-square" alt="English" /></a>
</p>

</div>

---

### 特性

<div align="center">

<table>
  <tr>
    <th align="left">
      0.7.x · 原生无头服务端 &nbsp;
      <img src="https://img.shields.io/badge/活跃开发-实验性-4F7942?style=flat-square" valign="middle" alt="实验性" />
    </th>
  </tr>
  <tr>
    <td valign="top">
      <p><b>不跑游戏画面，直接把星露谷跑成一个纯控制台程序。</b></p>
      <ul>
        <li><b>更轻更省</b>：剥离 GUI 与渲染，低内存占用，无人在线时自动暂停游戏时间</li>
        <li><b>仅支持 Windows</b>：Windows Server Core 与普通 Windows，x64 / ARM64</li>
        <li><b>上手简单</b>：按 <a href="docs/project-overview.md">项目总览</a> 构建或发布后直接运行，默认监听 <code>24642/udp</code></li>
        <li><b>适合人群</b>：想尝鲜轻量化开服、研究多人联机协议或一起参与开发</li>
      </ul>
      <p>
        <a href="docs/project-overview.md"><b>项目总览与构建文档 →</b></a>
      </p>
    </td>
  </tr>
</table>

</div>

---

### 反馈

欢迎在本仓库提交 Issue 和 Pull Request；本仓库只维护无头服务端本身。

---

### 致谢、协议与支持

感谢 [Stardew Valley](https://www.stardewvalley.net) 带来的好游戏，以及 [SMAPI](https://github.com/Pathoschild/StardewModdingAPI) 社区的启发。

项目基于 [Apache License 2.0](LICENSE) 开源。

本项目基于 [Lixeer/ValleyServer](https://github.com/Lixeer/ValleyServer) 修改，遵循 [Apache License 2.0](LICENSE) 开源；原始代码版权归 Lixeer 及贡献者所有，修改说明见 [NOTICE](NOTICE)。

`src/ValleyRain/deps/` 下的 `Stardew Valley.dll` 等游戏程序集与第三方二进制版权归各自所有者所有，不属于 Apache-2.0 授权范围，仅用于构建与运行本项目；请自行确保拥有合法的游戏副本。
