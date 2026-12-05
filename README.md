<div align="center">

<table>
  <tr>
    <td width="132" align="center" valign="middle">
      <img src="icon-round.png" width="108" alt="ValleyRain" />
    </td>
    <td valign="middle">
      <h1 style="margin: 0 0 6px 0;">ValleyRain</h1>
      <p style="margin: 0 0 10px 0;">
        <strong>Move Stardew Valley onto a server</strong> — the farm stays online and joinable anytime, even when the host is away.<br/>
        <sub>No Steam account or client required · Free and open source forever · Please support the official game</sub>
      </p>
      <p style="margin: 0;">
        <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-6B4423?style=flat-square" alt="License" /></a>
        <a href="README_zh.md"><img src="https://img.shields.io/badge/Lang-%E7%AE%80%E4%BD%93%E4%B8%AD%E6%96%87-2F363D?style=flat-square" alt="简体中文" /></a>
      </p>
    </td>
  </tr>
</table>

<br/>

<img src="docs/img/cli-preview.svg" width="760" alt="ValleyRain CLI Startup" />

</div>

---

### Two Mainlines

<div align="center">

<table>
  <tr>
    <th width="50%" align="left">
      3.x · Native Headless Server &nbsp;
      <img src="https://img.shields.io/badge/Active%20Dev-Experimental-4F7942?style=flat-square" valign="middle" alt="Experimental" />
    </th>
    <th width="50%" align="left">
      2.x · MOD + Docker &nbsp;
      <img src="https://img.shields.io/badge/Maintenance-Frozen-6B7280?style=flat-square" valign="middle" alt="Maintenance Mode" />
    </th>
  </tr>
  <tr>
    <td valign="top">
      <p><b>Run Stardew Valley as a pure console application with no game GUI.</b></p>
      <ul>
        <li><b>Lighter &amp; leaner</b>: strips GUI and rendering for low memory usage, automatically pausing game time when nobody is online</li>
        <li><b>Easy to start</b>: build or publish following the <a href="docs/v3/README.md">3.x docs</a>, then run it; listens on <code>24642/udp</code> by default</li>
        <li><b>Best for</b>: trying out lightweight hosting, studying the multiplayer protocol, or contributing to development</li>
      </ul>
      <p>
        <a href="docs/v3/README.md"><b>3.x Usage &amp; Build Docs →</b></a>
      </p>
    </td>
    <td valign="top">
      <p><b>Run automation MODs inside the real game client, packaged in Docker for 24/7 hosting.</b></p>
      <ul>
        <li><b>Full vanilla</b>: loads auto-sleep, cutscene-skip, and dialog-dismiss MODs via <code>SMAPI</code> to manage the host</li>
        <li><b>Container deployment</b>: run <code>cd oneclick-script && bash ./run.sh</code>, then open port <code>5800</code> in your browser (VNC password <code>041041</code>)</li>
        <li><b>Current status</b>: crash and compatibility fixes only; for new long-term servers, also consider <a href="https://github.com/stardew-valley-dedicated-server/server">JunimoServer</a></li>
      </ul>
      <p>
        <a href="docs/v2/README.md"><b>2.x Docs</b></a> &nbsp;·&nbsp;
        <a href="docs/v2/cookbook.md"><b>Docker Cookbook →</b></a>
      </p>
    </td>
  </tr>
</table>

<sub>
  Not sure which mainline to pick? See the <a href="docs/version-guide.md"><b>Version Guide</b></a> &nbsp;·&nbsp;
  Individual MOD docs are in <code>Mods/*/README.md</code>
</sub>

</div>

---

### Feedback

This is an independent project. Please use the new repository for issues, pull requests, and release announcements; this tree focuses only on the server and MODs.

---

### Credits, License & Support

Thanks to [Stardew Valley](https://www.stardewvalley.net) for creating such a wonderful game, and to [SMAPI](https://github.com/Pathoschild/StardewModdingAPI), [stardew-multiplayer-docker](https://github.com/printfuck/stardew-multiplayer-docker), and [JunimoServer](https://github.com/stardew-valley-dedicated-server/server) for inspiration and ecosystem support.

This project is open source under the [Apache License 2.0](LICENSE). Some derivative works under `Mods/` follow their original licenses (for instance, [`ALOS`](Mods/ALOS/README.md) is based on [perkmi/Always-On-Server-for-Multiplayer](https://github.com/perkmi/Always-On-Server-for-Multiplayer) and requires attributing the original repository for commercial use). Third-party MODs remain the copyright of their respective authors.

ValleyRain is an independent fork of ValleyServer. The original code remains copyright Lixeer and its contributors; this repository no longer tracks the upstream repository.
