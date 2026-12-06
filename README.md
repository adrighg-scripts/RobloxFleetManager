<div align="center">
  <img src="Assets/app.png" alt="Roblox Fleet Studio Icon" width="88" />
  <h1>Roblox Fleet &amp; Instance Studio</h1>
  <p>
    <strong>Multi-Account Orchestrator, Live DWM Viewport Grid, Universal Executor Studio &amp; Smart Watchdog for Windows</strong>
  </p>
  <p>
    <img src="https://img.shields.io/badge/.NET-10.0%20Windows-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
    <img src="https://img.shields.io/badge/UI-WPF%20%2B%20WebView2-0078D4?style=for-the-badge&logo=windows&logoColor=white" alt="WPF WebView2" />
    <img src="https://img.shields.io/badge/Automation-HTTP%20API%20%2B%20MCP-10B981?style=for-the-badge" alt="HTTP API + MCP" />
    <img src="https://img.shields.io/badge/Versions-WEAO%20%2B%20RDD-F59E0B?style=for-the-badge" alt="WEAO + RDD" />
  </p>
</div>

---

## Overview

**Roblox Fleet & Instance Studio** (`RobloxFleetManager`) is a native Windows WPF control center designed to launch, isolate, monitor, and interact with multiple Roblox instances side-by-side without desktop clutter, wasted CPU/RAM, or manual cookie juggling.

Whether you are running AFK farm accounts in ultra-lightweight offscreen containers or playing normally on your main account with zero throttling, Fleet Studio gives each account and group exact control over **window behavior**, **executor isolation**, **Roblox build versions**, and **automatic crash/outage recovery**.

---

## Key Features

### 1. Multi-Account & Group Management
- **DPAPI-Encrypted Cookie Storage** — `.ROBLOSECURITY` tokens are encrypted at rest per Windows user via DPAPI inside `%LOCALAPPDATA%\RobloxFleetManager\config.json`.
- **Single & Bulk Browser Auto-Login** — Embedded WebView2 login window with automatic credential fill, cookie capture, and tiled multi-login windows.
- **Account Groups & Startup Auto-Launch** — Assign accounts to custom groups (`Default`, `Farm`, `Snipe`, etc.), filter by group, and configure **Auto-Launch Group on Start**.
- **Privacy Mode (`Censor Names`)** — Masks account usernames across tables, Mini-Tiles, Focus banner, Executor target dropdown, Console, and Watchdog logs (`••••••`) with **click-to-reveal** per account.
- **Marquee Drag Selection** — Drag a selection box across rows (or use `Ctrl` / `Shift`) in both **Dashboard** and **Telemetry & PIDs** for instant bulk actions.

### 2. Managed Live Viewports vs. Normal Desktop Windows
- **Hardware DWM Live Mini-Grid & Focus View** — Background instances render cleanly offscreen (`-16000, -16000`) hidden from the taskbar while displaying hardware-accelerated DWM live thumbnails inside Fleet Studio. Click any tile to enlarge it interactively.
- **Normal Mode (Account, Live Window & Group)** —
  - **Per-Account**: Mark accounts as **Always Launch Normally** in Account Settings or via the `Start (Click)` column.
  - **Live Toggle**: Switch any running window on the fly between **Normal** (standalone resizable window on your desktop with taskbar icon, full FPS, sound, 3D rendering, and zero CPU/RAM throttling) and **Embed** (back into Fleet's managed grid).
  - **Per-Group**: Check **Always Launch Group Normally** or click **Group Normal** to detach/re-embed an entire group cleanly cascaded on screen.

### 3. Universal Auto-Detecting Executor Studio & Isolation
- **Auto-Detection & Custom Profiles** — Automatically detects installed or running executors (`Potassium`, `Wave`, `Seliware`, `Solara`, `Xeno`, `Velocity`, `Swift`, `Bunni`, `Volcano`, `Zenith`, `AWP`, `SirHurt`, or generic folders containing `autoexec` + `.exe`), or lets you add any **Custom Executor** (`+ Custom`) with its `.exe`, process name, `autoexec` folder, `scripts` folder, and optional WEAO slug.
- **Unified Workspace** — Adapts the sidebar tab, Start page, Settings, `scripts` / `autoexec` file explorer, Luau multi-tab editor (`F5` / `Ctrl+Enter` execute, `Ctrl+S` save), **ScriptBlox** search, live console drawer, and background window hiding to whichever executor you select.
- **Bridge Integration (`RobloxFleetBridge_Auto.lua`)** — Automatically deploys into the active executor's `autoexec` folder for real-time in-game heartbeats, remote script execution, soft server rejoin, console streaming, and per-instance FPS/3D/audio control.
- **Strict Clean Isolation (`CLEAN / NO EXEC`)** — Accounts marked Strict Clean are actively rejected (`HTTP 403`) by the bridge gate, never receive scripts or injection touches, and are monitored purely via OS telemetry and passive Roblox log parsing.

### 4. Games Explorer, Favorites & Public Server Browser
- **Live Omni-Search** — Search all of Roblox directly by **game name**, **Place ID**, or `roblox.com/games/...` URL with paginated **`Load More`** support (`apis.roblox.com/search-api/omni-search` & `explore-api`).
- **Favorites & Saved Presets** — Star games into Favorites (card grid or list view with live game icons) or save Place presets for 1-click joining.
- **Public Server Browser & Follow User** — Inspect live public server player counts, ping, FPS, and Job IDs, or join/follow any Roblox username straight into their active server.

### 5. Smart Watchdog, Telemetry & Resource Optimizer
- **Multi-Roblox Mutexes** — Holds `ROBLOX_singletonMutex` and `ROBLOX_singletonEvent` automatically on startup.
- **Smart Recovery** — Detects crashes, unresponsive bridge heartbeats, disconnects (`267/268/277/279`), Home-Menu join stalls, and internet outages (with soft rejoin upon reconnect while respecting manual game exits).
- **Resource Controls** — Staggered launches, background/focus FPS caps, optional EcoQoS efficiency mode, below-normal CPU priority, periodic working-set RAM trimming, and background audio mute (automatically bypassed for focused and Normal-mode windows).
- **Bulk Telemetry Actions** — Multi-select running instances in **Telemetry & PIDs** to run **Restart Selected** or **Stop Selected**.

### 6. WEAO & RDD Version Deployment + 20 Themes
- **WEAO Live Tracker & RDD Downloader** — Tracks Windows `current` / `past` Roblox hashes alongside your active executor's WEAO status, downloads and extracts any version hash directly from Roblox CDNs (`rdd.weao.gg` package layout), and supports global default or per-account pinned versions.
- **Theming Engine** — Includes **20 built-in themes** plus hot-reloaded custom `.json` themes from `%LOCALAPPDATA%\RobloxFleetManager\Themes`.

### 7. Built-in REST API, Self-Hosted Remote Portal & Antigravity MCP Server
- **Self-Hosted Web & Mobile Remote Control ([`RemotePortal/`](RemotePortal/README.md))** — Run `RemotePortal\Start-RemotePortal.bat` (requires Node.js LTS) to host your own password-protected web dashboard & installable PWA on LAN, your own reverse proxy/domain, or a free Cloudflare Quick Tunnel (`trycloudflare.com`). Supports launching/stopping accounts, executing Luau scripts, live HD viewport streaming, touch joystick/tap-to-click, and background input without moving your desktop cursor.
- **Local HTTP API** (`http://127.0.0.1:48910/`):
  - `GET /api/status`, `GET /api/instances`, `GET /api/weao`, `GET /api/logs`, `GET /api/themes`
  - `POST /api/launch`, `POST /api/stop`, `POST /api/restart`, `POST /api/focus`, `POST /api/normal`, `POST /api/execute`, `POST /api/weao/download`, `POST /api/themes`
- **Stdio MCP Mode** — Launch with `RobloxFleetManager.exe --mcp [port]` to expose Fleet Studio directly as an MCP server (snippet generator included in **Themes & Settings**).

---

## Project Structure

```text
RobloxFleetManager/
├── Assets/                     # App icon & branding assets
├── Controls/
│   ├── EmbeddedRobloxHost.cs   # Hardware DWM thumbnail viewport host
│   └── PotassiumReplicaView.*  # Universal Executor Studio (Start, Luau Editor, Explorer, ScriptBlox, Console, Settings)
├── Models/
│   ├── AppConfig.cs            # Account, Group, ExecutorProfile & Performance configuration models
│   ├── InstanceState.cs        # Observable per-instance runtime telemetry & state
│   └── ThemeDefinition.cs      # JSON-serializable theme schema
├── Native/
│   ├── DpapiHelper.cs          # Windows DPAPI encryption wrapper for cookies
│   └── Win32Interop.cs         # P/Invoke window positioning, taskbar tabs, EcoQoS, trimming & DWM APIs
├── Services/
│   ├── BridgeServer.cs         # Local HTTP bridge + REST automation server
│   ├── ConfigStore.cs          # Persistent config & AppData directory layout
│   ├── ExecutorDiscoveryService.cs # Auto-detection & profile sync for installed/custom executors
│   ├── InstanceManager.cs      # Lifecycle, staggered launch, telemetry & window mode orchestration
│   ├── McpStdioServer.cs       # Stdio JSON-RPC MCP server bridge (--mcp)
│   ├── PotassiumBridgeDeployer.cs # Deploys RobloxFleetBridge_Auto.lua to active executor autoexec
│   ├── RobloxAuthService.cs    # Auth ticket, cookie validation, place lookup & FollowUser resolver
│   ├── ThemeManager.cs         # 20 built-in themes + custom JSON loader
│   ├── WatchdogService.cs      # Outage recovery, log parser & stall detection
│   └── WeaoRddService.cs       # WEAO status polling & Roblox CDN package installer
├── UI/
│   ├── AccountDialog.*         # Per-account config, cookie login & Strict Clean / Normal Mode setup
│   ├── BulkBrowserLoginDialog.*# Multi-account browser auto-login importer
│   ├── BrowserLoginWindow.*    # Embedded WebView2 Roblox login & cookie capture
│   ├── ExecutorDialog.*        # Custom / installed executor profile editor
│   └── GamesBrowserWindow.*    # Live Roblox game search, favorites & public server browser
├── MainWindow.xaml(.cs)        # Main Studio shell, Dashboard, Live Viewports, Telemetry, Versions & Settings
└── Program.cs                  # GUI / --mcp CLI entry point
```

---

## Requirements & Quick Start

### Option 1: Download Prebuilt Release (Recommended)
1. Download the latest ZIP from **[GitHub Releases](https://github.com/adrighg-scripts/RobloxFleetManager/releases)** and extract it.
2. Run **`RobloxFleetManager.exe`**.
3. **Zero manual setup required:**
   - Fleet Studio automatically scans your PC (including `%LOCALAPPDATA%`, `AppData\Roaming`, `Documents\Executors`, `Desktop`, and `Downloads`) for installed or running executors (`Potassium`, `Wave`, `Seliware`, `Solara`, `Xeno`, etc.).
   - `RobloxFleetBridge_Auto.lua` is automatically deployed into every detected executor `autoexec` folder on startup and before launching accounts (also included as a standalone fallback in [`AutoExec/RobloxFleetBridge_Auto.lua`](AutoExec/RobloxFleetBridge_Auto.lua)).
   - Out-of-the-box defaults include staggered launches (`15s`), background audio muting, background 3D rendering reduction, automatic session re-login prompt memory, and startup adoption of already-running Roblox windows.

### Option 2: Build from Source
- **Windows 10 / 11** (x64)
- **[.NET 10 SDK](https://dotnet.microsoft.com/download)** (`net10.0-windows`)
- **Microsoft Edge WebView2 Runtime** (pre-installed on Windows 10/11)

```powershell
# Clone repository
git clone https://github.com/adrighg-scripts/RobloxFleetManager.git
cd RobloxFleetManager

# One-click build & run:
.\Start-Fleet.bat

# Or manually via dotnet CLI:
dotnet build RobloxFleetManager.csproj -c Release
.\bin\Release\net10.0-windows\RobloxFleetManager.exe
```

> **Note on Hidden Executor Windows:** Launching and moving elevated executor windows completely offscreen requires running `RobloxFleetManager.exe` with the same elevation level (Administrator) due to Windows UIPI restrictions.

---

## Privacy & Security

- Account cookies are stored **only locally** inside `%LOCALAPPDATA%\RobloxFleetManager\config.json` and protected with **Windows DPAPI** (`CurrentUser` scope).
- Runtime user data (`config.json`, `Logs/`, `Versions/`, `IsolatedProfiles/`) is excluded via `.gitignore`.
- Accounts set to **`CLEAN / NO EXEC`** are completely isolated from executor scripts and bridge heartbeats.
