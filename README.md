# StarKeep 3.9.1

[StarKeep](https://github.com/Cero-SC/StarKeep) is an independent Windows x64 tray app for Star Citizen LIVE and PTU. It backs up settings, tracks controllers and can repair changed joystick slot assignments during startup. The dashboard and desktop notices use the Starship Delta icon.

## Install or run portably

1. From [StarKeep releases](https://github.com/Cero-SC/StarKeep/releases), download `StarKeep-3.9.1-Setup.exe` or `StarKeep-3.9.1-portable.zip` and the matching `SHA256SUMS.txt`.
2. Run `Get-FileHash .\StarKeep-3.9.1-Setup.exe -Algorithm SHA256` in PowerShell, substituting the ZIP filename for a portable installation. Compare the result with the exact filename in the checksum list before continuing.
3. Exit any previous version using its tray menu. Run Setup as your Windows user. Choose the Desktop and Start Menu shortcuts you want. Setup includes .NET and installs to `%LOCALAPPDATA%\StarKeep\Versions\3.9.1`. Earlier versions stay in place. Setup refreshes an existing Windows Startup shortcut to point to the new version, replacing a legacy `SC Settings Keeper.lnk` with `StarKeep.lnk`. If neither shortcut exists, Setup never creates one. Uninstalling removes the StarKeep Startup shortcut.
4. For portable use, extract the full ZIP to an empty directory. Keep the `Interface` folder beside `StarKeep.exe`. Both editions use the same per-user data folder.

Minimize or close the dashboard to keep StarKeep running in the system tray with no taskbar button. When Star Citizen starts, the dashboard hides to the tray once. Choose **Open StarKeep** from the tray menu or double-click the tray icon to keep the dashboard open for the rest of that session.

**Exit StarKeep** ends monitoring. To uninstall, use **Settings → Apps → Installed apps → StarKeep**. User profiles, backups and previous versions remain available.

## Moving from SC Settings Keeper

Close the game and resolve pending repairs or locked bindings in the previous app before switching. Exit the old tray app. StarKeep checks for the legacy instance before opening its dashboard.

On startup, StarKeep copies missing supported files from `%LOCALAPPDATA%\SC Settings Keeper` until it records completion in `%LOCALAPPDATA%\StarKeep\migration-v1.done`. Upgrading from earlier StarKeep releases triggers this check even if controllers or backups are already present. This includes controller registration and order, active profiles, library and cloud paths, preference flags, backups and adjusted controls. The source stays intact. Existing destination files are preserved.

Installed programs, update downloads, interface files, repair journals, lock records, logs and staging files are excluded. If a file is locked or a folder cannot be read, StarKeep continues with other files and retries missing data on the next normal start. It writes the marker only after a complete pass. Check your profiles and controllers after migration.

## Controller Hub and Binding Guard

- Connect your sticks and pedals. Use **Settings → Library Folder** if automatic detection misses your StarCitizen directory. Initialize each channel's settings in the game before managing it.
- The controller inventory ignores XInput gamepads, such as Xbox controllers, so joystick slots match the game. In **Controller Hub**, review connected, missing, shifted and unregistered devices. With the game closed, select **Register Connected Set** to trust the current Windows order. Friendly labels stay in StarKeep.
- **Binding Guard** controls **Auto-Rebinding** and **Lock Bindings on Mismatch**. Auto-Rebinding checks fresh startup evidence, validates controller IDs, and uses verified replacements and a recovery journal for affected LIVE and PTU files. Identical devices require distinct instance evidence. Ambiguous order is never guessed.
- When hardware differs, StarKeep can back up the affected bindings and set the Windows read-only attribute to block ordinary writes. StarKeep releases its locks at game exit, on idle startup or after a verified idle reconnection. **Unlock Bindings** releases them manually. Use **Recovery** for interrupted repairs.
- **Restore Previous Binds** steps back through eligible changes. Binding history retains the original and 24 recent groups per channel. Pre-lock retention keeps the newest 10 groups and any still needed by active locks.

**Play** opens the official RSI Launcher. Select the game channel there. A late attachment or inconclusive launch check is logged quietly. The next fresh launch checks the order again. A verified file change cannot establish when the game read the file. Check controls before flying.

## Shader Cache Cleaner

With Star Citizen closed, check **Shader cache** on Overview and select **Clear Shaders**, or choose **Clear shader cache** from the tray. This clears both channels' shared caches. Only `shaders` and `vulkanshadercache` inside `%LOCALAPPDATA%\Star Citizen\starcitizen_*` are eligible. Graphics settings, crash reports and linked folders stay in place. Star Citizen rebuilds the cache as you play.

**Settings → Auto-clear shaders on new build** is on by default. At startup and after a session, StarKeep checks each installed channel's `build_manifest.id` while idle. The first check for each channel records its fingerprint in `%LOCALAPPDATA%\StarKeep\shader-builds.json` without clearing anything. A later change to LIVE or PTU triggers one cleanup. If files are locked, close the program using them and run **Clear Shaders** again.

## Named and rolling safety profiles

**Save** records a named revision. **Load** requires the game closed and creates a verified **Backup before install** for the target channel before restoring its settings and shared graphics. Each channel remembers its active named profile independently.

Snapshots include exported characters in `USER\Client\0\CustomCharacters\*.chf` and the channel-root `USER.cfg` when present. Both configuration files must be UTF-8 text without NUL bytes. Only load ZIPs you trust. A checksum verifies consistency but cannot establish who created a profile.

Use **Load → Rename** or **Delete** to manage all revisions of a named profile. **Export** copies a verified ZIP. **Import** validates and saves a separate profile without changing active settings. Name conflicts get a numeric suffix. Safety backups cannot be renamed or deleted here.

**Transfer Settings** supports LIVE ↔ PTU with both channels initialized and the game closed. Confirm the direction and check any controller compatibility warning. StarKeep first saves the target in **Autosave**, then copies the source channel's settings and bindings. Shared graphics and target-only files stay in place.

Each channel keeps the five newest **Backup before install** ZIPs and one rolling **Autosave**. StarKeep verifies every staged ZIP before committing it. Older single-slot backups remain available until they age out. User-named revisions are retained indefinitely. StarKeep keeps the 20 newest automatic ZIPs under `%LOCALAPPDATA%\StarKeep\Backups`.

StarKeep captures launch settings separately from repair and waits for stable files at exit. Click **Save Profile** on the exit notice to preview changes since launch, including before and after values for attributes, configuration keys and graphics settings. Dismissing it or disabling **Profile change notifications** leaves automatic backups enabled. Optional cloud sync copies verified ZIPs to a local folder. Your sync provider handles uploading.

## In-app auto-updates

StarKeep checks the latest stable release of [Cero-SC/StarKeep](https://github.com/Cero-SC/StarKeep) about 12 seconds after startup and every six hours while idle. Disable **Auto-check for updates** to check manually from Settings or the tray.

Choose **Update Now** to download the installer and checksum list. StarKeep validates HTTPS hosts and redirects and checks the installer SHA-256 twice before handing off to Setup. Both files come from the same release and rely on the security of the publishing account. Updating a portable copy installs the new version in the standard per-user location.

## Passive operation and RSI ToS / EAC

StarKeep uses Windows process notifications, DirectInput device enumeration, game logs and local settings files. It does not inject code, read game memory, intercept packets, automate gameplay, install input hooks or draw in-game overlays. Desktop notices are separate Windows forms. StarKeep is independent of RSI and Easy Anti-Cheat. No endorsement, approval or guarantee against anti-cheat flags is implied.

## Build and test

Use PowerShell from the repository root with the local .NET 10 SDK on Windows x64.

```powershell
.\sdk\dotnet.exe build src\Keeper.csproj -c Release --no-incremental
.\sdk\dotnet.exe build installer\Setup.csproj -c Release --no-incremental
.\sdk\dotnet.exe run --project tests\KeeperTests.csproj -c Release
```

The source project retains its internal filename and builds `StarKeep.exe`. Tests use synthetic game files, isolated migration folders, a loopback release server and a disposable installation with registry writes disabled. Setup redirects Desktop, Programs and Startup shortcuts to test subfolders only when `STARKEEP_SETUP_TEST_SHORTCUTS` specifies an absolute directory and both `--install-dir` and `--no-registry` are passed. Tests compare hashes of the real shortcuts before and after the sandbox runs. DPI previews are saved to `renders/v370`, `renders/v380` and `renders/v390`.

The build produces `artifacts/StarKeep-3.9.1-portable.zip`. The test build packages `artifacts/setup/StarKeep-Setup.exe`. The Windows release workflow stages the versioned installer, portable ZIP and SHA-256 checksums in `dist` and uses the artifact name `starkeep-windows`.
