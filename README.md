# SC Settings Keeper 3.3.0

Keeper is an independent Windows x64 utility for Star Citizen LIVE and PTU. It keeps versioned local backups, manages named profiles, and can correct the controller slot order in actionmaps.xml during a guarded startup window. The desktop notifications are separate, non-activating Windows forms.

## Download and install

1. Open **Releases** in this GitHub repository. Download **SCSettingsKeeper-3.3.0-Setup.exe** and **SHA256SUMS.txt** from the same release. Windows x64 is required. The installer includes .NET.
2. Compare the SHA-256 digest of the downloaded file with the corresponding line in SHA256SUMS.txt. In PowerShell, run `Get-FileHash .\SCSettingsKeeper-3.3.0-Setup.exe -Algorithm SHA256` from the download folder.
3. Exit any previous Keeper instance from the tray. Run Setup as your own user. Choose Desktop and Start Menu shortcuts, and optionally select **Launch Keeper after installation**. Setup installs into `%LOCALAPPDATA%\SC Settings Keeper\Versions\3.3.0`. It leaves older version directories and Windows Startup alone.
4. To remove Keeper, exit it and use **Settings → Apps → Installed apps → SC Settings Keeper → Uninstall**. Installer-managed shortcuts and unchanged application files are removed. Profiles, backups, settings and previous versions remain available.

For portable use, download and verify the **portable.zip** instead. Extract the whole ZIP into an empty directory and keep **Interface** next to **SCSettingsKeeper.exe**. Portable mode shares the same per-user settings and backup folder.

## First launch

- Connect all sticks and pedals before opening Keeper. First-run trust requires unique DirectInput product GUIDs and a matching slot list from LIVE or PTU. If no profile exists, launch the game once normally, configure the controllers, and close the game. Reopen Keeper. Duplicate products or changed identities stop automatic correction.
- Keeper checks the saved library override, RSI settings and logs, uninstall locations and standard fixed-drive folders. Use **Settings → Library Folder** to select a library containing StarCitizen or the StarCitizen directory itself. The override is stored in `library-folder.txt` under the Keeper data folder. A disconnected override stays selected.
- Choose LIVE or PTU to view its profile. **Play** opens the official RSI Launcher. Choose the game channel in that launcher. The tray keeps monitoring after the dashboard closes. Exit Keeper from the tray to stop.
- The automatic repair uses on-disk controller bindings and a fresh game log. **Keybinds applied** means the file was updated and verified. Check controls in game before flying. It cannot confirm when the game consumed that file. Turn off automatic repair in Settings for backup-only operation. Resolve pending repairs using Recovery before making changes.
- **Save** adds a verified named revision. **Load** requires the game closed and creates a verified safety backup before restoring that channel and shared graphics. The Backups tab supports full snapshot restore. On game exit Keeper waits for stable files, saves changes locally first, then offers a named profile. Dismissing the prompt keeps the automatic backup.
- Local ZIPs are in `%LOCALAPPDATA%\SC Settings Keeper\Backups`. Optional sync copies verified ZIPs to a folder outside Keeper. Your sync provider handles upload. A successful copy only confirms local delivery.

Keeper does not inject into game processes, read game memory, intercept traffic or automate gameplay. No affiliation with or endorsement by RSI or Easy Anti-Cheat is claimed.

## Build and test

Use PowerShell on Windows x64 with the .NET 10 SDK and NuGet access. From the repository root run

```powershell
dotnet build src/Keeper.csproj -c Release --no-incremental
dotnet build installer/Setup.csproj -c Release --no-incremental
dotnet run --project tests/KeeperTests.csproj -c Release
```

Use `.\sdk\dotnet.exe` in place of `dotnet` if using a local SDK. Building Setup stages a self-contained application and embeds its portable ZIP. The test build publishes Setup locally to `artifacts/setup` and exercises a silent install and uninstall in a disposable directory. Tests use generic XML from `tests/fixtures`. No live game install or personal bindings are required. Preview PNGs go into `renders/v330`.

To package directly, run `dotnet publish installer/Setup.csproj -c Release -o artifacts/setup`. The single-file installer is `artifacts/setup/SCSettingsKeeper-Setup.exe`. The portable ZIP is under `artifacts`. The isolated installer switches are `--install-dir <empty-directory> --no-shortcuts --no-registry --quiet`. Repeat with `--uninstall` to remove the same files.

The release workflow tests both packages and produces SHA256SUMS.txt. A matching version tag such as `v3.3.0` publishes assets to the GitHub release. Manual runs from branches create draft releases.
