# BoxSync Plugin (LaunchBox)

[![CI](https://github.com/capt-cucumbers/launchbox-boxsync-plugin/actions/workflows/ci.yml/badge.svg)](https://github.com/capt-cucumbers/launchbox-boxsync-plugin/actions/workflows/ci.yml)
[![Release](https://github.com/capt-cucumbers/launchbox-boxsync-plugin/actions/workflows/release.yml/badge.svg)](https://github.com/capt-cucumbers/launchbox-boxsync-plugin/actions/workflows/release.yml)
[![.NET 9.0](https://img.shields.io/badge/.NET-9.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D6.svg)](https://www.microsoft.com/windows)

C# WPF plugin for LaunchBox (`BoxSync Plugin`) that unifies standalone JSON manifest syncing and an optional localhost HTTP push bridge for companion apps (`game-box`, `rom-box`, `exo-unpacker`, or custom scripts).

## What It Does

- **Local Manifest Pull (`manifests`):** Sync game metadata, additional apps, and artwork from local JSON manifest files (`config.json`) via **Tools > BoxSync Plugin** or the **BoxSync** dialog — works 100% standalone with no external apps required.
- **Optional Live Push Bridge (`bridge`):** Disabled by default. When enabled, listens on `http://127.0.0.1:58100` for live push updates (`GET /health`, `POST /sync/direct`, `POST /sync/manifest`, `POST /sync/all`, `POST /reload-config`) with optional `X-Bridge-Token` / `Authorization: Bearer` authentication.
- **Optional Companion Status:** Configure any companion apps (`GameBox`, `RomBox`, etc.) under `bridge.companions` to show live `Connected / Offline` status pills and quick **Open** buttons inside the BoxSync dialog.
- **Context Menu:** Adds right-click **BoxSync Plugin** actions (`Sync Game Data`, `Sync Game Media`, `Sync Game Data & Media`) on games with a `Game ID` custom field when local manifests are configured.

---

## Requirements

- Windows 10/11 (64-bit), LaunchBox 13.x or higher
- [.NET SDK 9.0+](https://dotnet.microsoft.com/download/dotnet/9.0) to build from source

## Installation

1. Build from source or extract the release zip (`launchbox-boxsync-plugin.zip`):
   ```powershell
   dotnet build tests\LaunchBoxBoxSyncPlugin.sln -c Release
   dotnet test tests\LaunchBoxBoxSyncPlugin.sln -c Release
   ```
2. Copy `releases\BoxSync Plugin\` into `C:\LaunchBox\Plugins\`.
3. Run `setup.bat` inside `C:\LaunchBox\Plugins\BoxSync Plugin\` (or let first launch initialize `config.json` from `config.dist.json`).

---

## Configuration (`config.json`)

```json
{
  "bridge": {
    "enabled": false,
    "host": "127.0.0.1",
    "port": 58100,
    "token": "",
    "companions": [
      {
        "name": "GameBox",
        "url": "http://127.0.0.1:58000",
        "health_path": "/health"
      }
    ]
  },
  "manifests": {
    "ms-dos_exodos": {
      "manifest_name": "MS-DOS - eXoDOS",
      "manifest_path": "C:\\Path\\To\\eXo\\manifests\\exodos.json",
      "platform_id": "ms-dos",
      "platform_name": "MS-DOS",
      "source_id": "exodos",
      "source_name": "eXoDOS"
    }
  }
}
```

Legacy flat `config.json` files (containing only manifest entries at the top level) are still loaded automatically with the bridge disabled.

## Related Projects

- **[`game-box`](https://github.com/capt-cucumbers/game-box)** — Desktop/web PC game library manager pushing live updates over the BoxSync bridge.
- **[`playnite-boxsync-plugin`](https://github.com/capt-cucumbers/playnite-boxsync-plugin)** — Playnite 11 companion plugin sharing the same manifest schema and push bridge protocol.
- **[`exo-unpacker`](https://github.com/capt-cucumbers/exo-unpacker)** — Extracts eXo retro collections and writes compatible manifests.
