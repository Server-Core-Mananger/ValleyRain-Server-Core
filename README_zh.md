<div align="center">

<table>
  <tr>
    <td width="132" align="center" valign="middle">
      <img src="icon-round.png" width="108" alt="ValleyRain" />
    </td>
    <td valign="middle">
      <h1 style="margin: 0 0 6px 0;">ValleyRain</h1>
      <p style="margin: 0 0 10px 0;">
        <strong>把星露谷搬到服务器上</strong> — 房主下线，农场照常运转，随时连入。<br/>
        <sub>无需 Steam 账号或客户端 · 永久开源免费 · 喜欢游戏请支持正版</sub>
      </p>
      <p style="margin: 0;">
        <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-6B4423?style=flat-square" alt="License" /></a>
        <a href="README.md"><img src="https://img.shields.io/badge/Lang-English-2F363D?style=flat-square" alt="English" /></a>
      </p>
    </td>
  </tr>
</table>

<br/>

<img src="docs/img/cli-preview.svg" width="760" alt="ValleyRain CLI Startup" />

</div>

---

### 两条主线

<div align="center">

<table>
  <tr>
    <th width="50%" align="left">
      3.x · 原生无头服务端 &nbsp;
      <img src="https://img.shields.io/badge/活跃开发-实验性-4F7942?style=flat-square" valign="middle" alt="实验性" />
    </th>
    <th width="50%" align="left">
      2.x · MOD + Docker &nbsp;
      <img src="https://img.shields.io/badge/维护模式-已冻结-6B7280?style=flat-square" valign="middle" alt="维护模式" />
    </th>
  </tr>
  <tr>
    <td valign="top">
      <p><b>不跑游戏画面，直接把星露谷跑成一个纯控制台程序。</b></p>
      <ul>
        <li><b>更轻更省</b>：剥离 GUI 与渲染，低内存占用，无人在线时自动暂停游戏时间</li>
        <li><b>上手简单</b>：按 <a href="docs/v3/README_zh.md">3.x 文档</a> 构建或发布后直接运行，默认监听 <code>24642/udp</code></li>
        <li><b>适合人群</b>：想尝鲜轻量化开服、研究多人联机协议或一起参与开发</li>
      </ul>
      <p>
        <a href="docs/v3/README_zh.md"><b>3.x 使用与构建文档 →</b></a>
      </p>
    </td>
    <td valign="top">
      <p><b>在真实游戏里挂自动化 MOD，打包进容器 24 小时值守。</b></p>
      <ul>
        <li><b>完整原版</b>：通过 <code>SMAPI</code> 加载自动睡觉、跳过剧情、关闭弹窗等 MOD 托管房主</li>
        <li><b>容器部署</b>：执行 <code>cd oneclick-script && bash ./run.sh</code>，浏览器访问 <code>5800</code> 端口（VNC 密码 <code>041041</code>）</li>
        <li><b>当前状态</b>：仅保留崩溃与兼容性修复；新开长期服也可评估 <a href="https://github.com/stardew-valley-dedicated-server/server">JunimoServer</a></li>
      </ul>
      <p>
        <a href="docs/v2/README_zh.md"><b>2.x 文档</b></a> &nbsp;·&nbsp;
        <a href="docs/v2/cookbook_zh.md"><b>Docker 部署手册 →</b></a>
      </p>
    </td>
  </tr>
</table>

<sub>
  拿不准用哪条线？看 <a href="docs/version-guide_zh.md"><b>版本选型指南</b></a> &nbsp;·&nbsp;
  各 MOD 说明见 <code>Mods/*/README_zh.md</code>
</sub>

</div>

---

### 反馈

这是一个独立项目。Issue、PR 和发布信息请以新仓库为准；本仓库只关注服务端与 MOD 本体。

---

### 致谢、协议与支持

感谢 [Stardew Valley](https://www.stardewvalley.net) 带来的好游戏，以及 [SMAPI](https://github.com/Pathoschild/StardewModdingAPI)、[stardew-multiplayer-docker](https://github.com/printfuck/stardew-multiplayer-docker)、[JunimoServer](https://github.com/stardew-valley-dedicated-server/server) 社区的启发与生态支持。

项目基于 [Apache License 2.0](LICENSE) 开源。`Mods/` 下部分二次开发作品遵循原协议（如 [`ALOS`](Mods/ALOS/README_zh.md) 基于 [perkmi/Always-On-Server-for-Multiplayer](https://github.com/perkmi/Always-On-Server-for-Multiplayer)，商用需署名原仓库），第三方 MOD 版权归原作者所有。

ValleyRain 是 ValleyServer 的独立分支，原始代码版权归 Lixeer 及贡献者所有；本仓库不再跟踪上游仓库。
