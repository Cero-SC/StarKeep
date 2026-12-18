# SC Settings Keeper

Windows desktop app (C# / WinForms, .NET 10) that keeps Star Citizen LIVE and PTU control bindings and settings profiles intact, including flight-stick instance order.

Current version: **3.2.3**

## What it does

- **Passive `Game.log` watch.** Reads the game log as a normal file to notice launch and menu state. It does not modify the game.
- **WMI process events.** Subscribes to Windows process start/exit events for the launcher and game, with a polling fallback if WMI is unavailable.
- **Read-only device inventory.** Enumerates DirectInput / HID controllers to identify the connected sticks and pedals and their instance order.
- **Local XML/CFG repair.** Before Star Citizen loads its bindings, checks `actionmaps.xml` and related config, backs them up, and restores the saved binding order when the controller instance order has shifted. Writes are staged, verified by SHA-256, and committed transactionally.
- **Named profiles.** Saves and loads named local profiles ("sticky" per channel) for LIVE and PTU, with backups kept under `%LOCALAPPDATA%\SC Settings Keeper`.
- **PerMonitorV2 DPI HUD.** Dark HUD dashboard that lays out correctly across monitors with different DPI scaling.
- **`--check`.** Read-only status check of controllers and profiles; writes a log line and returns exit code 0 or 1.

## RSI Terms of Service / EAC

Keeper is designed to stay within the Star Citizen Terms of Service and Easy Anti-Cheat rules: no code injection, no memory reading, no packet interception, no input or gameplay automation, and no gameplay advantage. It only reads files and OS device/process information and manages local configuration backups.

## Layout

```
src/         Application source (Keeper.csproj)
Interface/   UI code (KeeperUI.cs), icon (Keeper.ico), logo (logo.png), backdrop (orbit.jpg)
tests/       KeeperTests console test suite (KeeperTests.csproj)
```

## Build

Requires the .NET 10 SDK on Windows.

```powershell
dotnet build src/Keeper.csproj -c Release
dotnet publish src/Keeper.csproj -c Release -r win-x64 --self-contained false
```

The published `SCSettingsKeeper.exe` is framework-dependent and needs the .NET 10 Desktop Runtime.

## Tests

```powershell
dotnet build tests/KeeperTests.csproj -c Release
dotnet run --project tests/KeeperTests.csproj -c Release
```

Run the tests from the repository root. The suite copies `LIVE-original.xml` and `PTU-original.xml` from the repository root into a disposable fixture folder under `tests/`. Those captures are personal game data and are **not** included in this repository, so they must be supplied locally before running the suite. Set `KEEPER_RENDER_DIR` to export UI render PNGs.
