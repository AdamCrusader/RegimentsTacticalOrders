# Regiments Tactical Orders — Installable Mod & Public Distribution Design

**Date:** 2026-12-10  
**Target Mod Version:** `v2.2.1` (and all subsequent releases)  
**Author / GitHub Account:** `AdamCrusader`

---

## 1. Intent & Why

*Regiments* (Steam AppID `1109680`, also sold on GOG; Bird's Eye Games / MicroProse) has no Steam Workshop, no built-in mod loader, and no active Thunderstore community. Today, `Release/RegimentsTacticalOrders_v2.2.1.zip` only contains `BepInEx/plugins/RegimentsTacticalOrders.dll` and `README.md`. A regular player has to figure out which BepInEx release to download (`5.x` vs `6.x`, Mono vs IL2CPP, `x64` vs `x86`), hunt down their Steam or GOG install directory across drives, merge two archives into the right root folder, and guess which files to delete to uninstall.

The goal of this project is to make **Regiments Tactical Orders** effortlessly installable (and cleanly removable) by **any player**—both casual players who want a 1-click setup/uninstall tool and cautious PC/Steam Deck players who prefer extracting a single self-contained `.zip`—backed by an open-source **GitHub repository** and ready-to-publish release packages for **GitHub Releases, Nexus Mods, ModDB, and Steam Community Guides**.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
1. **Option A — 1-Click Windows GUI Installer & Uninstaller (`RegimentsTacticalOrders_v<ver>_Setup.exe`):**
   - Zero runtime prerequisites on Windows 10/11 (targets `.NET Framework 4.7.2`, preinstalled on every modern Windows PC, matching the mod itself).
   - Single standalone `.exe` (~750 KB) embedding both `BepInEx 5.4.23.6 (x64)` and `RegimentsTacticalOrders.dll`—works 100% offline.
   - Automatically finds *Regiments* across all Steam libraries (`libraryfolders.vdf` + `appmanifest_1109680.acf` + Steam Registry) and GOG installs, with a foolproof manual file/folder picker that auto-corrects common subfolder mistakes (`Regiments_Data`, `BepInEx`, `plugins`).
   - 1-click **Install / Update** and 1-click **Uninstall** that never touches player save files and respects other BepInEx plugins if present.
2. **Option B — Single Drop-In All-in-One Archive (`RegimentsTacticalOrders_v<ver>_AllInOne.zip`):**
   - Single `.zip` (~680 KB) containing verbatim `BepInEx 5.4.23.6 (win_x64)` + `BepInEx/plugins/RegimentsTacticalOrders.dll` + `README.md` + `THIRD_PARTY_LICENSES.txt`.
   - Any player on Windows or Steam Deck/Linux can extract **one** archive directly into their `Regiments` folder and play immediately—no `.exe` required.
3. **Plugin-Only Update Archive (`RegimentsTacticalOrders_v<ver>_PluginOnly.zip`) + `SHA256SUMS.txt`:**
   - Kept alongside Options A and B (~60 KB) for existing BepInEx / Vortex users updating only the plugin DLL, plus SHA-256 checksums for transparency.
4. **Open-Source Public GitHub Repository & Reproducible Build (`scripts/build-release.ps1`):**
   - Clean, portable repository (`AdamCrusader/RegimentsTacticalOrders`) with MIT license for mod source code, full LGPL-2.1 / MIT attribution for bundled BepInEx / Doorstop / Harmony in release packages, zero proprietary game DLLs committed to Git, in-game screenshots under `docs/images/`, player-friendly `README.md`, and ready-to-paste portal descriptions (`docs/listings/`) for Nexus Mods, ModDB, and Steam Guides.

### Non-Goals
- Building a multi-mod manager, background auto-updater daemon, or custom modding SDK for *Regiments*.
- Code-signing the `.exe` with a paid EV certificate (instead, we keep the repo 100% open-source, publish `SHA256SUMS.txt`, document the standard Windows SmartScreen *"More info -> Run anyway"* prompt, and provide Option B's `.zip` right alongside it).
- Automated CI compilation of the mod DLL in GitHub Actions (since compiling against `MainAssembly.dll` requires a local legal copy of *Regiments*, releases are built reproducibly via `scripts/build-release.ps1` on the maintainer's machine and uploaded to GitHub Releases).

### Anti-Goals (Failure Conditions Even If It Technically Works)
- **Never commit proprietary *Regiments* or Unity binaries** (`MainAssembly.dll`, `UnityEngine*.dll`, `Sirenix.Serialization.dll`, or raw decompiled game source) to the Git repository.
- **Never corrupt or touch player save files** during install, update, or uninstall.
- **Never blind-extract into an unvalidated directory** or delete `BepInEx/` on uninstall when another third-party plugin is installed in `BepInEx/plugins/`.
- **Never require an internet connection at install time** for the player running `Setup.exe` or extracting `AllInOne.zip`.

---

## 3. Constraints

1. **Redistribution Licensing:**
   - **BepInEx 5.4.23.6** is licensed under **LGPL-2.1**; **UnityDoorstop 4.x** (`winhttp.dll`, `doorstop_config.ini`) is **MIT / CC0**; **HarmonyX (`0Harmony.dll`)** and **MonoMod / Mono.Cecil** are **MIT**.
   - Unmodified binaries of BepInEx 5.4.23.6 may be freely bundled in both `AllInOne.zip` and `Setup.exe` provided `THIRD_PARTY_LICENSES.txt` (with license texts and links to upstream source repositories at `https://github.com/BepInEx/BepInEx`) is included in every distributed archive and extracted/accessible alongside the install.
2. **Target OS & Runtime:**
   - *Regiments* is a 64-bit Windows Unity Mono title (also playable on Steam Deck / Linux via Proton).
   - Both `RegimentsTacticalOrders.dll` and `RegimentsTacticalOrders_Setup.exe` target `net472`, which ships inbox on Windows 10 (1803+) and Windows 11.
   - Steam Deck / Linux Proton users use Option B (`AllInOne.zip`) plus Steam Launch Option: `WINEDLLOVERRIDES="winhttp=n,b" %command%`.
3. **UAC & `Program Files (x86)` Permissions:**
   - Steam typically grants current-user write ACLs on `steamapps\common`, whereas GOG installs under `C:\Program Files (x86)\GOG Galaxy\Games\Regiments` may require Administrator elevation.
   - `Setup.exe` runs `asInvoker` (no UAC popup when not needed) and probes write access to the target folder before modifying files; only if Windows denies write access does it prompt to relaunch itself elevated (`runas`) with `--dir "<path>"` pre-filled.
4. **File Locking While Game Is Running:**
   - Windows locks `winhttp.dll`, `BepInEx/core/*.dll`, and `RegimentsTacticalOrders.dll` while `Regiments.exe` is running. `Setup.exe` checks for running `Regiments` processes touching the target path (or any `Regiments` process) before install/uninstall and prompts the user to close the game first.

---

## 4. Approaches Considered

| Approach | Summary | Trade-offs | Verdict |
|---|---|---|---|
| **Option A + Option B Dual Release *(Selected)*** | Ship **both** a 1-click offline `.NET 4.7.2` WinForms `Setup.exe` (with auto-detection + 1-click uninstall) **and** a single drop-in `AllInOne.zip` bundling BepInEx 5 x64 + the mod (plus a tiny `PluginOnly.zip` for existing BepInEx users), hosted in an open-source GitHub repo. | Slightly larger build script (~150 lines of PowerShell + a small WinForms installer project), ~1.5 MB total release assets per version. Covers 100% of casual Windows players, cautious zip-only PC players, and Steam Deck players. | **Chosen by user** (`Option A` + `Option B` + GitHub repo). |
| **Option B Only (All-in-One `.zip` Only)** | Ship only a single zip bundling BepInEx 5 + the mod DLL. | Avoids Windows SmartScreen completely and has zero installer code to maintain, **but** non-technical players still struggle to locate non-default Steam library folders and have no clean 1-click uninstaller. | Included as one of the two primary release downloads, not the sole option. |
| **Option C (Online Downloader `.exe` + Plugin-Only `.zip`)** | Small installer that downloads BepInEx from GitHub at install time. | Smallest `.exe` size, **but** fails offline/firewalled, breaks if GitHub rate-limits or changes asset URLs, and still hits SmartScreen without giving manual users an all-in-one offline zip. | **Rejected.** |

---

## 5. Architecture & Detailed Design

### 5.1 Repository Layout
```text
RegimentsTacticalOrders/
├── .gitignore                        # Ignores bin/, obj/, .vs/, vendor/, decompiled/, *.user, Release/*.zip, Release/*.exe
├── LICENSE                           # MIT License (for RegimentsTacticalOrders & Installer source code)
├── THIRD_PARTY_LICENSES.txt          # LGPL-2.1 & MIT notices + source links for BepInEx 5.4.23.6, Doorstop, HarmonyX, MonoMod, Cecil
├── NuGet.config                      # Offline-capable local restore config
├── README.md                         # Player-first showcase, Option A & Option B install guide, Steam Deck guide, controls, build guide
├── RegimentsTacticalOrders.sln       # Solution containing mod project + installer project
├── RegimentsTacticalOrders.csproj    # Portable mod project (auto-resolves GameDir or uses REGIMENTS_DIR / -p:GameDir)
├── Plugin.cs                         # Existing mod source files (unchanged behavior for v2.2.1)
├── CommandPanelInjector.cs
├── LOSToolRangeCarrier.cs
├── TacticalCommands.cs
├── TacticalMath.cs
├── TacticalUserActions.cs
├── TacticalVisionOverlay.cs
├── installer/
│   ├── RegimentsTacticalOrders.Installer.csproj
│   ├── app.manifest                  # asInvoker + PerMonitorV2/SystemAware DPI + Win10/11 compatibility
│   ├── Program.cs                    # Entry point: GUI default + headless CLI mode (--install / --uninstall / --status)
│   ├── GameLocator.cs                # Steam VDF/ACF + Registry + GOG Registry + common drives + smart path normalizer
│   ├── ModInstallerService.cs        # Payload extraction, version inspection, safe uninstall, write-probe, running-process guard
│   └── InstallerForm.cs              # Clean NATO dark-slate WinForms UI (zero external UI libraries)
├── scripts/
│   └── build-release.ps1             # Verifies/fetches BepInEx 5.4.23.6, builds mod + payload + Setup.exe + zips + SHA256SUMS + smoke tests
└── docs/
    ├── images/                       # Optimized PNG/JPG showcase screenshots for README & mod portals
    ├── listings/                     # Ready-to-paste descriptions: nexusmods.bbcode, moddb.md, steam_guide.bbcode
    └── superpowers/specs/
        └── 2026-12-10-installable-mod-distribution-design.md
```

*(Note: `vendor/BepInEx_win_x64_5.4.23.6.zip` is cached locally in gitignored `vendor/`—seeded from the already-downloaded `BepInEx_win_x64_5.4.23.6.zip` and auto-fetched by `scripts/build-release.ps1` with a pinned SHA-256 check on fresh clones.)*

### 5.2 Portable `RegimentsTacticalOrders.csproj`
- Replaces the single hardcoded `<GameDir>` with a resolution chain:
  1. Explicit MSBuild property `-p:GameDir="..."` or environment variable `$(REGIMENTS_DIR)`.
  2. Optional gitignored `Directory.Build.props.user` override.
  3. Common default paths (`C:\Program Files (x86)\Steam\steamapps\common\Regiments`, `D:\SteamLibrary\steamapps\common\Regiments`, `E:\SteamLibrary\steamapps\common\Regiments`, `C:\GOG Games\Regiments`).
- `DeployToPlugins` post-build copy runs **only** when `$(DeployToGame)` defaults to `true` **and** `Exists('$(GameDir)\Regiments.exe')`. Passing `-p:DeployToGame=false` (used by `scripts/build-release.ps1`) builds cleanly into `bin/Release/net472/` without mutating the developer's live game folder mid-package.
- Reads `<Version>` from one single source of truth (kept synchronized with `Plugin.PluginVersion`).

### 5.3 Game Folder Auto-Detection & Validation (`GameLocator.cs`)
1. **Detection Priority Order:**
   - CLI override `--dir "<path>"` (if passed, e.g. after UAC elevation relaunch).
   - **Steam Registry + Library VDF:**
     - Read `HKCU\Software\Valve\Steam\SteamPath` and `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath`.
     - Parse `<Steam>\steamapps\libraryfolders.vdf` via lightweight regex for `"path"\s+"([^"]+)"` (handles escaped backslashes `\\`).
     - In each library folder, check `steamapps\appmanifest_1109680.acf` (`"installdir"`) and `steamapps\common\Regiments`.
   - **Steam Windows Uninstall Registry:** `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1109680` -> `InstallLocation`.
   - **GOG Registry:** `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\*` (`path` where `gameName` contains `Regiments` or `exe` ends with `Regiments.exe`) and `Uninstall\*_is1`.
   - **Common Drive Fallbacks:** `<Drive>:\SteamLibrary\steamapps\common\Regiments`, `<Drive>:\Program Files (x86)\Steam\steamapps\common\Regiments`, `<Drive>:\GOG Games\Regiments` across fixed drives.
2. **Smart Subfolder Normalization:**
   - If a user clicks **Browse...** and selects `Regiments.exe` (file), `Regiments_Data`, `BepInEx`, or `BepInEx\plugins`, `GameLocator.NormalizeCandidatePath` walks up to 3 parent levels to snap automatically to the root folder containing `Regiments.exe`.
3. **Strict Game Root Validation:**
   - A directory is valid **if and only if** both `Regiments.exe` and `Regiments_Data\Managed\MainAssembly.dll` exist inside it. Invalid paths disable the Install button and show a clear inline message explaining what file was expected.

### 5.4 Install, Update & Uninstall Rules (`ModInstallerService.cs`)
1. **Embedded Payload:**
   - During `scripts/build-release.ps1`, an uncompressed/deflated `payload.zip` is staged into `installer/obj/payload.zip` and embedded as a `.NET` manifest resource inside `RegimentsTacticalOrders_v<ver>_Setup.exe`.
   - `payload.zip` contains the exact same root-relative structure as `AllInOne.zip`:
     - `.doorstop_version`, `doorstop_config.ini`, `winhttp.dll`
     - `BepInEx/core/*` (verbatim `BepInEx 5.4.23.6` x64 core files)
     - `BepInEx/plugins/RegimentsTacticalOrders.dll`
     - `BepInEx/plugins/RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt`
2. **State Inspection (`InspectInstallState`):**
   - Checks whether `winhttp.dll` + `BepInEx\core\BepInEx.dll` exist (`HasBepInEx`).
   - Checks whether `BepInEx\plugins\RegimentsTacticalOrders.dll` exists (`HasMod`) and reads its `FileVersionInfo` / assembly version (`InstalledModVersion`).
   - Enumerates any *other* `.dll` files under `BepInEx\plugins\` or `BepInEx\patchers\` (`OtherPlugins`) so uninstall knows whether BepInEx is shared with other mods.
3. **Install / Update Flow:**
   - Verify `Regiments` is not currently running (`Process.GetProcessesByName("Regiments")`).
   - Probe write permission by creating & deleting a temporary `.rto_write_test_<guid>.tmp` file in the game root; if `UnauthorizedAccessException`, offer 1-click UAC elevation relaunch.
   - If `HasBepInEx` is already `true` and `doorstop_config.ini` + `BepInEx\core\BepInEx.dll` (`>= 5.4.x`) are already present, preserve any user customizations to `BepInEx\config\*` and overwrite/extract core files only if missing or outdated; always write/overwrite `BepInEx\plugins\RegimentsTacticalOrders.dll` and license file. Never overwrite `BepInEx\config\com.regiments.tacticalorders.cfg` so existing user hotkeys/visual presets survive updates!
   - Post-install verification confirms `winhttp.dll`, `doorstop_config.ini`, `BepInEx\core\BepInEx.dll`, and `BepInEx\plugins\RegimentsTacticalOrders.dll` exist and match expected byte sizes.
4. **Uninstall Flow:**
   - Verify `Regiments` is not running and probe write access (with UAC relaunch support if needed).
   - Always delete `BepInEx\plugins\RegimentsTacticalOrders.dll` and `BepInEx\plugins\RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt`.
   - If *"Also remove saved mod settings (`com.regiments.tacticalorders.cfg`)"* checkbox is checked (default: **unchecked**), delete `BepInEx\config\com.regiments.tacticalorders.cfg`.
   - **Shared-BepInEx Guard:**
     - If **other plugins** exist in `BepInEx\plugins\` or `BepInEx\patchers\`, keep `BepInEx` and `winhttp.dll` intact and inform the user: *"Removed Regiments Tactical Orders. Kept BepInEx because other plugins are installed."*
     - If **no other plugins** exist (and user did not uncheck *"Remove BepInEx mod loader if unused"*, default: **checked** when no other plugins exist), remove `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `changelog.txt` (only if matching BepInEx's changelog hash/header), `BepInEx\core\`, `BepInEx\cache\`, `BepInEx\LogOutput.log`, and remove empty `BepInEx\plugins\`, `BepInEx\patchers\`, `BepInEx\config\` (if empty), and `BepInEx\` (if empty)—restoring a 100% clean vanilla game directory.

### 5.5 Installer GUI (`InstallerForm.cs`) & CLI Mode
- **Visual layout (compact ~`560x390` DPI-aware window, Cold War NATO dark-slate palette `#161B22` / `#21262D`, crisp Segoe UI typography):**
  ```text
  ┌──────────────────────────────────────────────────────────────────┐
  │ REGIMENTS TACTICAL ORDERS                        v2.2.1          │
  │ NATO Vision & Threat Overlay • Shoot & Scoot • Firing Crest      │
  ├──────────────────────────────────────────────────────────────────┤
  │ Regiments Game Folder:                                           │
  │ [ C:\Program Files (x86)\Steam\steamapps\common\Regiments ] [..] │
  │ ✓ Valid Regiments installation detected (Steam)                  │
  │                                                                  │
  │ Current Status:  ● Installed (v2.2.1) — Up to date               │
  │ Bundled Loader:  BepInEx 5.4.23.6 (x64) — Offline All-in-One     │
  │                                                                  │
  │ [ ] Remove saved settings & hotkeys on uninstall                 │
  │                                                                  │
  │  [  Reinstall / Update Mod  ]   [  Uninstall Mod  ]   [ Close ]  │
  └──────────────────────────────────────────────────────────────────┘
  ```
  *(Primary action button text adapts dynamically: `Install Mod`, `Update to v2.2.1`, or `Reinstall Mod`; `Uninstall Mod` is enabled whenever the mod is installed.)*
- **Headless CLI mode (for automated smoke tests & power users):**
  - `RegimentsTacticalOrders_Setup.exe --status --dir "<path>"`
  - `RegimentsTacticalOrders_Setup.exe --install --dir "<path>"`
  - `RegimentsTacticalOrders_Setup.exe --uninstall [--remove-config] --dir "<path>"`
  - Returns exit code `0` on success, non-zero with clear error message on invalid folder / running game / permission error.

### 5.6 Release Packaging Script (`scripts/build-release.ps1`)
Single deterministic command (`powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1`) that:
1. Reads `<Version>` from `RegimentsTacticalOrders.csproj` and verifies it matches `Plugin.PluginVersion` in `Plugin.cs` (fails fast on version mismatch).
2. Verifies `vendor/BepInEx_win_x64_5.4.23.6.zip` against its pinned SHA-256 hash (downloading from official BepInEx GitHub release `v5.4.23.6` if missing).
3. Builds `RegimentsTacticalOrders.csproj` (`-c Release -p:DeployToGame=false`).
4. Stages the all-in-one file tree and packs:
   - `installer/obj/payload.zip` (embedded into `Setup.exe`)
   - `Release/RegimentsTacticalOrders_v<ver>_AllInOne.zip` (Option B)
   - `Release/RegimentsTacticalOrders_v<ver>_PluginOnly.zip`
5. Builds `installer/RegimentsTacticalOrders.Installer.csproj` (`-c Release`) -> outputs `Release/RegimentsTacticalOrders_v<ver>_Setup.exe` (Option A).
6. Generates `Release/SHA256SUMS.txt` covering all three release artifacts.
7. Runs an **automated end-to-end smoke test** against a temporary mock `Regiments` directory (`Regiments.exe` + `Regiments_Data/Managed/MainAssembly.dll` stub):
   - Verifies `--install` creates all expected BepInEx + mod files.
   - Verifies `--uninstall` restores a clean vanilla directory when no other plugins exist, and preserves BepInEx + `dummy_other_mod.dll` when another plugin exists.
   - Verifies `AllInOne.zip` contains the exact required entries at root level (`winhttp.dll`, `doorstop_config.ini`, `BepInEx/core/BepInEx.dll`, `BepInEx/plugins/RegimentsTacticalOrders.dll`, `README.md`, `THIRD_PARTY_LICENSES.txt`).

### 5.7 GitHub Repo & Multi-Portal Publishing Readiness
- Initialize Git repo in `c:\Antigravity\RegimentsTacticalOrders` (`main` branch), include 3–4 curated in-game showcase screenshots in `docs/images/` (from the existing `v2.2` NATO overlay benchmark captures, resized/optimized to crisp `<600 KB` PNG/JPEG so Git stays lightweight), rewrite `README.md` for `v2.2.1` with visual preview + 2-step **Option A** / **Option B** instructions + Steam Deck instructions + troubleshooting.
- Generate ready-to-paste portal pages in `docs/listings/`:
  - `nexusmods.bbcode` (formatted for Nexus Mods *"Add a new game: Regiments"* upload)
  - `moddb.md` (formatted for `moddb.com/games/regiments/mods`)
  - `steam_guide.bbcode` (formatted for Steam Community Guides -> *Modding or Configuration*)
- Create the public GitHub repository `AdamCrusader/RegimentsTacticalOrders` and publish GitHub Release `v2.2.1` attaching `Setup.exe`, `AllInOne.zip`, `PluginOnly.zip`, and `SHA256SUMS.txt` once confirmed by the user.

---

## 6. What Is Left to the Builder

- Exact WinForms control coordinates, colors, and icon generation (can generate a crisp procedural NATO vector `.ico` at build time so `Setup.exe` has a custom tactical icon in Windows Explorer).
- Exact helper method breakdown inside `GameLocator.cs`, `ModInstallerService.cs`, and `InstallerForm.cs`.
- Choosing the 3–4 clearest screenshots from the existing `in_game_captures` set (`01_baseline_off`, `02_blind_spots_wide`, `03_enemy_killzones`, `04_combined_closeup`) and optimizing them for `docs/images/`.
