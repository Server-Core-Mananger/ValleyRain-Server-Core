# 0.6.x — Decompiled / Mock Protocol Server (Experimental)

**English** | [简体中文](README_zh.md)

Instead of launching the real game client, 0.6.x loads decompiled game assemblies directly, uses reflection and mocks to construct a GUI-less native headless server, and implements Stardew Valley's multiplayer messaging layer directly over `Lidgren.Network`.

> [!WARNING]
> 0.6.x is experimental and **not recommended for production use**. It relies on internal game implementation details that can easily break across game updates, and it lacks complete gameplay logic (farming, seasons, NPCs, quests, festivals, etc.).

## How It Works

- Mocks graphical assets such as `Texture2D` and `SpriteFont` via `HeadlessContentManager`
- Bypasses constructors and XNA graphics-context checks using `FormatterServices.GetUninitializedObject`
- Injects `Game1` static fields, `Multiplayer`, `NullSDKHelper`, and other internals via reflection
- Implements Stardew Valley's messaging protocol (handshakes, warps, broadcasts, etc.) directly on top of `Lidgren.Network`
- Runs completely without a GUI and fits comfortably on a 1 vCPU / 512 MB machine

## Quick Start

Build or publish the archive for your platform using this page's build section, extract it, and run the executable directly — the .NET runtime is bundled, so nothing needs to be installed on the target machine:

| Platform | Archive |
| :--- | :--- |
| Windows x64 | `ValleyRain-win-x64.zip` |
| Linux x64 | `ValleyRain-linux-x64.zip` |

- A `config.json` file is generated beside the executable on first run and can be edited as needed; specify the game assets folder via `VALLEY_CONTENT_PATH`.
- Listens on `24642/udp` by default; override with `--port`.
- Type `help` in the console to list commands. `stop` (aliases: `shutdown`, `quit`) saves all farmhands, disconnects clients, and exits gracefully.
- On a real terminal the server opens a full-screen dashboard by default: status bar (online players / date / uptime / TPS / memory), player list on the left, scrolling log on the right, and a command line at the bottom. Pass `--no-tui` or set `"Console": { "Tui": false }` in `config.json` for plain scrolling logs; `--tui` forces it on.

Dashboard keys:

| Key | Action |
| :--- | :--- |
| `Enter` / `Tab` / `↑↓` | Run a command / complete its name / command history |
| `F6` | Cycle focus: input line → players → logs |
| `F1` | Help overlay with every shortcut |
| `↑↓` / `PgUp` `PgDn` / `Home` `End` | Scroll, page and jump through logs (log focus) |
| `f` | Cycle the log level filter: INFO → WARN → ERROR → DEBUG |
| Mouse | Click a panel to focus it, click a player row to select, wheel to scroll logs |
| `Ctrl+C` | Save and shut down |

## Building from Source

> [!NOTE]
> Regular users do not need `Content.zip`: download the latest package from [server releases](https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/releases?q=v0.) instead — release packages already bundle `Content`. `Content.zip` is only for developers building from source.

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). This repository does not ship game assets; download the `Content.zip` matching your game version from a `content-*` release (currently `1.6.15`):

```sh
mkdir -p src/ValleyRain/Content
curl -L -o content.zip https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/releases/download/content-G1.6.15/Content.zip
unzip -q content.zip -d src/ValleyRain/Content
rm content.zip
```

Server releases use `v*` tags; asset packages use `content-*` tags. Mark asset releases as pre-releases so they never appear as Latest or in the server release navigation.

Publish a self-contained build (bundles the .NET runtime so the target machine needs no separate installation):

```sh
# Windows x64
dotnet publish src/ValleyRain/ValleyRain.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64

# Linux x64
dotnet publish src/ValleyRain/ValleyRain.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64
```

The `.csproj` copies native dependencies from `deps/` into the output directory, so published builds do not depend on a local game installation path. See [`.github/workflows/build-server.yml`](../../.github/workflows/build-server.yml) for the exact CI build steps.

## Source Structure

Source code lives in [`src/ValleyRain`](../../src/ValleyRain) alongside the headless automated test client [`src/ValleyClient`](../../src/ValleyClient):

| File / Directory | Purpose |
| :--- | :--- |
| `Program.cs` | Minimal entry point: configuration loading, environment initialization, world selection, server startup, and shutdown hooks |
| `HeadlessRuntime.cs` | Centralized reflection bridge (`GameInternals`) and GUI-less `Game1` host initialization (audio / input / fade / LZ4 native library) |
| `WorldManager.cs` | Authoritative world construction (initializes all maps, farmhouse, 4 pre-allocated cabins with starter furniture gift boxes in vanilla order) and debris pickup tests |
| `SaveManager.cs` | Single-track atomic Stardew Valley standard XML save read/write (saved directly to local server `saves/` without polluting `%APPDATA%`) |
| `SaveSelection.cs` | Enumerates or interactively selects a world save from `Paths.SavesDirectory` at startup |
| `HeadlessGameServer.cs` | Authenticated session-registry `GameServer` implementation (lobby isolation, concurrent slot-claim protection, standard handshake sequence, chat, cross-map warping, `FarmerTeam` sync) |
| `SimulationLoop.cs` | Deterministic single-threaded 60Hz main simulation loop (including `FarmerTeam.Update()` mutex arbitration and instant warp completion for the headless host) |
| `OvernightCoordinator.cs` | Single-threaded lock-free overnight settlement (pumps the network directly inside the `NewDaySynchronizer` barrier with zero background-thread races) |
| `Protocol.cs` | Multiplayer protocol message type constants and packet diagnostic descriptions |
| `ServerConfig.cs`, `ConfigLoader.cs` | Hierarchical config model and `config.json` / CLI / environment variable parsing |
| `Program.Commands.cs`, `ConsoleCommandReader.cs`, `ServerCommand.cs` | Console command framework and built-in commands (`help`, `status`, `saves`, `save`, `world`, `resync`, `stop`) |
| `Cli/`, `Cli/Tui/` | Coloured logging/layout helpers and the full-screen dashboard (alternate-screen diff renderer, VT input parser, mouse click/wheel, rolling log buffer) |
| `Program.Shutdown.cs` | Graceful shutdown and auto-save sequence |
| `HeadlessContentManager.cs`, `HeadlessDisplayDevice.cs` | GUI-less texture / font mocks and `xTile` display device implementation |
| `MockLidgrenMessageUtils.cs` | Network message construction helpers |
| `../ValleyClient/` | Real-protocol-stack headless automation client: connect / join / chat / sleep / debris sync probe |
| `deps/` | Core game assemblies and native compression libraries (`Stardew Valley.dll`, `MonoGame.Framework.dll`, `Lidgren.Network.dll`, `xTile.dll`, `liblwjgl_lz4`, etc.) |
| `Content/` | Game data assets, **not tracked in git**; download from a `content-*` release or set via environment variable |

## Configuration

Any omitted fields in `config.json` fall back to built-in defaults, so you only need to specify values you want to change. See [`ServerConfig.cs`](../../src/ValleyRain/ServerConfig.cs) for the full list of defaults:

| Section | Key Options | Default |
| :--- | :--- | :--- |
| `Network` | `Port` / `MaxConnections` / `ConnectionTimeoutSeconds` | `24642` / `16` / `30` |
| `World` | `FarmType` / `FarmName` / `HostName` / `StartingCabins` / `MaxFarmhands` | `0` / `HeadlessFarm` / `Host` / `4` / `4` |
| `Simulation` | `MillisecondsPerTenMinutes`: real-world milliseconds per 10 in-game minutes | `7000` |
| `Paths` | `ContentPath`: game assets directory (auto-detected if empty); `SavesDirectory`: root directory for server world saves; `WorldSave`: save folder name to load at startup (or `new`) | empty / `saves` / empty |
| `Console` | `Tui`: enable the full-screen dashboard on an interactive terminal; `false` is equivalent to `--no-tui` | `true` |
| `Plugins` | `RequireExplicitPermissions` / `AutoReload` / `CommandsPerMinute` / `ChatsPerMinute` | `false` / `false` / `0` / `0` |

CLI flags and environment variables:

- `--port <1024-65535>`: overrides the listening port (invalid values are ignored and fall back to config).
- `--save <folder|new>`: specifies the save directory name to load on startup, or `new` to create a new world.
- `--saves-dir <path>` / `VALLEY_SAVES_PATH`: overrides the root server saves directory (default `./saves`).
- `VALLEY_CONTENT_PATH`: specifies the `Content` assets directory, taking precedence over `config.json`.
- `VALLEY_GAME_PATH`: specifies a local Stardew Valley installation directory as a fallback for native dependencies and asset detection.
- `--tui` / `--no-tui`: force the full-screen dashboard on or off; by default `Console.Tui` decides and it only starts on an interactive terminal.

## Automated Headless Client

The repository includes [`src/ValleyClient`](../../src/ValleyClient), which reuses the server's GUI-less bootstrap and content manager and acts as a real-protocol-stack client for integration work:

```sh
# Connect to a local server and run the debris sync probe
dotnet run --project src/ValleyClient/ValleyClient.csproj -- --server 127.0.0.1

# Common options
#   --server <host[:port]>   --content <path>   --item (O)388
#   --chunks 4               --timeout 20       --no-spawn
#   --chat <text>            --sleep <seconds>  --keep-alive <seconds>
#   --name <name>            --spawn-client
```

The client is a composable integration/probe tool rather than a fixed numbered regression suite; multi-client scenarios can be exercised by launching several instances from a script.

## Current Progress

Features already working include client discovery / connection / handshake, farmhand listing and creation, player introductions (`ServerIntroduction` / `PlayerIntroduction` / `LocationIntroduction`), warping and location-root sync, partial message broadcast forwarding, day/night transitions via `NewDaySync` / `NetReady`, and farmhand save persistence.

Not yet complete: full gameplay simulation (farming, seasonal progression, NPCs, quests, festivals, etc.). Refer to the codebase for the latest status, and feel free to get involved via issues or pull requests in this repository.

## Known Limitations

- Still requires `Content` assets (obtained from a `content-*` release).
- Lacks full gameplay logic, so many in-game mechanics are not yet functional.
- Relies heavily on reflection and mocking to bypass constructors and graphics checks, meaning **game updates can easily break compatibility**.
- `Content` is auto-detected across the server folder, user folder, ProgramData, Steam libraries and the registry; override custom installs via `VALLEY_CONTENT_PATH` / `VALLEY_GAME_PATH`.

## FAQ

**Why does 0.6.x lack farming, seasons, NPCs, and festivals?**
0.6.x currently mocks only the minimal game state required to run the server; full gameplay logic is not implemented yet. See "Current Progress" above for what works today.

**Why does 0.6.x still need `Content` assets?**
This repository does not ship the game's textures or data assets; download the `Content.zip` matching your game version from a `content-*` release.

**Do I need a Steam account or an owned copy of the game?**
Building does not require a Steam account or the Steam client. Release packages already bundle `Content` and run as-is; source builds fetch the assets from a `content-*` release as described above.

**How heavy is the server resource usage?**
Even with all map coordinate states loaded, memory stays under 1 GB; in testing it runs smoothly on a 1-core N150 with 500 MB of RAM.

**Can it load SMAPI MODs?**
Architecturally `SMAPI` could serve as an entry point for modifications, but embracing the full SMAPI ecosystem isn't realistic — fortunately many MODs are client-only (`Only Client`), and the server does not load SMAPI MODs today.

## Related Documentation

- [Plugin API](../plugin-api.md): lifecycle, events, and command registration for `.vsp` plugins
