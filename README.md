# SC Settings Keeper 3.6.1

Keeper is an independent Windows x64 utility for Star Citizen LIVE and PTU. It keeps versioned local backups, manages named profiles, and can correct the controller slot order in actionmaps.xml during a guarded startup window. The desktop notifications are separate, non-activating Windows forms.

## Download and install

1. Open **Releases** in this GitHub repository. Download **SCSettingsKeeper-3.6.1-Setup.exe** and **SHA256SUMS.txt** from the same release. Windows x64 is required. The installer includes .NET.
2. Compare the SHA-256 digest of the downloaded file with the corresponding line in SHA256SUMS.txt. In PowerShell, run `Get-FileHash .\SCSettingsKeeper-3.6.1-Setup.exe -Algorithm SHA256` from the download folder.
3. Exit any previous Keeper instance from the tray. Run Setup as your own user. Choose Desktop and Start Menu shortcuts, and optionally select **Launch Keeper after installation**. Setup installs into `%LOCALAPPDATA%\SC Settings Keeper\Versions\3.6.1`. It leaves older version directories and Windows Startup alone.
4. To remove Keeper, exit it and use **Settings → Apps → Installed apps → SC Settings Keeper → Uninstall**. Installer-managed shortcuts and unchanged application files are removed. Profiles, backups, settings and previous versions remain available.

For portable use, download and verify the **portable.zip** instead. Extract the whole ZIP into an empty directory and keep **Interface** next to **SCSettingsKeeper.exe**. Portable mode shares the same per-user settings and backup folder.

## In-app updates

Keeper checks the latest stable GitHub release about 12 seconds after startup and every six hours while idle. Turn off **Auto-check for updates** in Settings to use manual checks only. You can check from Settings or the tray. Dismissing an update banner leaves the available version there for later.

Choose **Update Now** to download the installer and its release checksum. Keeper verifies the SHA-256 digest before launching Setup. Both assets come from the same release, so this check relies on the security of the publishing account. Background failures are logged quietly. A failed verification leaves Keeper open.

Setup installs for the current Windows user, updates shortcuts and the uninstall entry, and starts the new version after waiting up to ten seconds for the previous process. Older versions, profiles and backups stay in place. Updating a portable copy through the app also uses the standard per-user installation location.

## First launch

- Connect all sticks and pedals before opening Keeper. If no profile exists, configure the controllers in the game, exit, and reopen Keeper. Keeper can establish trust automatically from a matching LIVE or PTU slot list with unique product IDs. For manual setup, open **Controller Hub**, check the displayed order, and choose **Register Connected Set** with the game closed. Confirm any replacement. Friendly labels are local to Keeper.
- Keeper checks the saved library override, RSI settings and logs, uninstall locations and standard fixed-drive folders. Use **Settings → Library Folder** to select a library containing StarCitizen or the StarCitizen directory itself. The override is stored in `library-folder.txt` under the Keeper data folder. A disconnected override stays selected.
- Choose LIVE or PTU to view its profile. **Play** opens the official RSI Launcher. Choose the game channel in that launcher. The tray keeps monitoring after the dashboard closes. Exit Keeper from the tray to stop.
- The automatic repair uses on-disk controller bindings and a fresh game log. **Keybinds applied** means the file was updated and verified. Check controls in game before flying. It cannot confirm when the game consumed that file. Turn off Binding Guard in Settings for backup-only operation. Resolve pending repairs using Recovery before making changes.
- **Save** adds a verified named revision. **Load** requires the game closed and creates a verified safety backup before restoring that channel and shared graphics. The Backups tab supports full snapshot restore. Loading also rotates **Backup before install** for that channel. Safety slots are marked **Safety** in the profile library and are separate from any user profile with the same name.
- Local ZIPs are in `%LOCALAPPDATA%\SC Settings Keeper\Backups`. Optional sync copies verified ZIPs to a folder outside Keeper. Your sync provider handles upload. A successful copy only confirms local delivery.

Keeper does not inject into game processes, read game memory, intercept traffic or automate gameplay. No affiliation with or endorsement by RSI or Easy Anti-Cheat is claimed.

## Sessions and transfers

- If Keeper joins an existing session after the repair window closes, or no fresh controller order arrives, Keeper logs the result quietly and continues automatic backups. A confirmed Binding Guard lock still shows a warning. The next normal launch checks controller order again.
- When Keeper detects a launch it reads the active channel and shared graphics separately from repair. It reuses the original bindings captured by repair when available. The ZIP is verified after the launch check. A passive watcher cannot guarantee capture before the game first accesses its files.
- At exit Keeper waits for stable files and silently backs up changes. **Profile change notifications** is on by default. The banner pauses while hovered and closes after about 14 seconds. Only **Save Profile** opens the naming dialog. Disabling the banner leaves backups and optional cloud-folder copies enabled.
- With both channels initialized and the game closed, use **Settings → Transfer Settings**. Check the direction and controller warning. Transfer copies channel files, preserves target-only files and shared graphics, and saves the previous target in its **Autosave** slot.
- Each channel has one rolling slot of each safety type. Keeper verifies a replacement ZIP before swapping it into place. User-named revisions are retained indefinitely. Local retention keeps the newest 20 automatic ZIPs and 10 Binding Guard snapshot folders, plus any still needed by active locks. Cloud copies are managed separately.

## Binding Guard

Binding Guard defaults to on for new users. An existing pause from 3.3.0 is honored. The master switch controls both options below.

- **Auto-Rebinding** checks the launch order against the registered controllers. When the evidence is sufficient, Keeper updates affected LIVE and PTU bindings together using verified file replacements and a recovery journal. Identical products use distinct DirectInput instance IDs. If the XML or game log cannot identify the individual sticks, Keeper refuses to guess.
- **Lock Bindings on Mismatch** saves a copy under Backups/BindingGuard and marks each affected actionmaps.xml read-only. This blocks ordinary writes. It cannot prevent a program from removing the attribute or guarantee protection before the first game read. Keeper releases its own locks on game exit, at idle startup, or on reconnect while idle. Use **Unlock Bindings** to release them manually. Keep guard-locks.json until the locks are cleared.

**Restore Previous Binds** in Settings reverts the most recent eligible change after confirmation with the game closed. Repeating it steps back through earlier changes. Backups/Snapshots retains the earliest and 24 most recent groups per channel, keeping paired revisions together.

## Build and test

Use PowerShell on Windows x64 with the .NET 10 SDK and NuGet access. From the repository root run

```powershell
dotnet build src/Keeper.csproj -c Release --no-incremental
dotnet build installer/Setup.csproj -c Release --no-incremental
dotnet run --project tests/KeeperTests.csproj -c Release
```

Use `.\sdk\dotnet.exe` in place of `dotnet` if using a local SDK. Building Setup stages a self-contained application and embeds its portable ZIP. The test build publishes Setup locally to `artifacts/setup` and exercises a silent install and uninstall in a disposable directory. Tests use generic XML from `tests/fixtures`. No live game install or personal bindings are required. Preview PNGs go into `renders/v361`.

To package directly, run `dotnet publish installer/Setup.csproj -c Release -o artifacts/setup`. The single-file installer is `artifacts/setup/SCSettingsKeeper-Setup.exe`. The portable ZIP is under `artifacts`. The isolated installer switches are `--install-dir <empty-directory> --no-shortcuts --no-registry --quiet`. Repeat with `--uninstall` to remove the same files.

The release workflow tests both packages and produces SHA256SUMS.txt. A matching version tag such as `v3.6.1` publishes assets to the GitHub release. Manual runs from branches create draft releases.
