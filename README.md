<div align="center">

<h1>ValleyRain</h1>

<p>
  <strong>Move Stardew Valley onto a server</strong> — the farm stays online and joinable anytime, even when the host is away.<br/>
  <sub>No Steam account or client required · Free and open source forever · Please support the official game</sub>
</p>

<p>
  <a href="https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/releases?q=v0."><b>Server Releases</b></a>
  &nbsp;·&nbsp;
  <a href="docs/project-overview.md">Documentation</a>
  &nbsp;·&nbsp;
  <a href="docs/plugin-api.md">Plugin API</a>
  &nbsp;·&nbsp;
  <a href="docs/plugin-capabilities.md">Capabilities</a>
  &nbsp;·&nbsp;
  <a href="docs/plugin-development-guide.md">Dev Guide</a>
  &nbsp;·&nbsp;
  <a href="docs/wiki/plugins.html">Plugin Wiki</a>
  &nbsp;·&nbsp;
  <a href="NOTICE">Legal Notice</a>
</p>

<p>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-6B4423?style=flat-square" alt="License" /></a>
  <a href="README_zh.md"><img src="https://img.shields.io/badge/Lang-%E7%AE%80%E4%BD%93%E4%B8%AD%E6%96%87-2F363D?style=flat-square" alt="简体中文" /></a>
</p>

</div>

---

### Features

<div align="center">

<table>
  <tr>
    <th align="left">
      0.7.x · Native Headless Server &nbsp;
      <img src="https://img.shields.io/badge/Active%20Dev-Experimental-4F7942?style=flat-square" valign="middle" alt="Experimental" />
    </th>
  </tr>
  <tr>
    <td valign="top">
      <p><b>Run Stardew Valley as a pure console application with no game GUI.</b></p>
      <ul>
        <li><b>Lighter &amp; leaner</b>: strips GUI and rendering for low memory usage, automatically pausing game time when nobody is online</li>
        <li><b>Windows only</b>: Windows Server Core and desktop Windows, x64 / ARM64</li>
        <li><b>Easy to start</b>: build or publish following the <a href="docs/project-overview.md">project overview</a>, then run it; listens on <code>24642/udp</code> by default</li>
        <li><b>Best for</b>: trying out lightweight hosting, studying the multiplayer protocol, or contributing to development</li>
      </ul>
      <p>
        <a href="docs/project-overview.md"><b>Project Overview &amp; Build Docs →</b></a>
      </p>
    </td>
  </tr>
</table>

</div>

---

### Feedback

Issues and pull requests are welcome in this repository; this tree maintains only the headless server itself.

---

### Credits, License & Support

Thanks to [Stardew Valley](https://www.stardewvalley.net) for creating such a wonderful game, and to [SMAPI](https://github.com/Pathoschild/StardewModdingAPI) for inspiration.

This project is open source under the [Apache License 2.0](LICENSE).

ValleyRain is based on [Lixeer/ValleyServer](https://github.com/Lixeer/ValleyServer) and is distributed under the [Apache License 2.0](LICENSE). The original code remains copyright Lixeer and its contributors; see [NOTICE](NOTICE) for the list of changes.

The Stardew Valley game assemblies and third-party binaries under `src/ValleyRain/deps/` remain the property of their respective owners and are not covered by the Apache License 2.0. They are included only to build and run this project; make sure you hold a valid game license where required.
