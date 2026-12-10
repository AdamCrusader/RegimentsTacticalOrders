# Regiments Tactical Orders — Installable Mod & Public Distribution Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Turn `RegimentsTacticalOrders` (`v2.2.1`) into an open-source GitHub repository with a single-command release pipeline producing both a 1-click offline `.NET 4.7.2` Windows GUI installer/uninstaller (`Setup.exe`, Option A) and a single drop-in all-in-one archive (`AllInOne.zip`, Option B), plus `PluginOnly.zip`, `SHA256SUMS.txt`, showcase screenshots, and ready-to-paste portal listings.

**Architecture:** We keep the existing `net472` BepInEx mod assembly intact while making `RegimentsTacticalOrders.csproj` portable across machines, and add an offline zero-NuGet `net472` WinForms installer (`installer/`) backed by pure C# locator/service classes (`GameLocator`, `ModInstallerService`, `CliRunner`) verified by a zero-dependency `net472` test runner (`tests/`). A deterministic PowerShell release script (`scripts/build-release.ps1`) verifies `BepInEx_win_x64_5.4.23.6.zip` by SHA-256, embeds the all-in-one payload into `Setup.exe`, builds the zip archives and checksums, and smoke-tests the compiled installer binary end-to-end.

**Tech Stack:** C# / `.NET Framework 4.7.2` (`Microsoft.NET.Sdk`, inbox WinForms + `System.IO.Compression`), BepInEx `5.4.23.6` (`win_x64`), PowerShell 5.1, Git / GitHub CLI (`gh`).

**Spec:** `docs/superpowers/specs/2026-12-10-installable-mod-distribution-design.md`

## Global Constraints

- Target framework for mod, installer, and test runner: `net472` with **zero external NuGet `<PackageReference>` dependencies** (`NuGet.config` uses `<clear />` for offline local builds).
- Pinned BepInEx archive: `BepInEx_win_x64_5.4.23.6.zip`, SHA-256 `6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755`.
- Never commit proprietary *Regiments* or Unity binaries (`MainAssembly.dll`, `UnityEngine*.dll`, `Sirenix.Serialization.dll`), decompiled game C#, `vendor/`, or built `Release/*.exe` / `Release/*.zip` binaries to Git.
- Mod & installer source license: `MIT` (`LICENSE`); bundled third-party redistribution notice: `THIRD_PARTY_LICENSES.txt` (LGPL-2.1 BepInEx 5.4.23.6 + MIT UnityDoorstop / HarmonyX / MonoMod / Mono.Cecil + upstream repository links).
- Valid *Regiments* root directory signature: both `Regiments.exe` and `Regiments_Data\Managed\MainAssembly.dll` must exist.
- `Setup.exe` manifest execution level: `asInvoker` (no UAC prompt unless `ProbeWriteAccess` fails on the selected directory), with `PerMonitorV2` / `SystemAware` DPI awareness.
- Never overwrite `BepInEx\config\com.regiments.tacticalorders.cfg` during install/update, never delete `BepInEx` on uninstall if any other plugin/patcher `.dll` exists, and never touch player save files.

## Review Focus

1. **Steam `libraryfolders.vdf` escaped backslashes, unmounted drives, and custom `appmanifest_1109680.acf` `installdir`:** Unescape `\\` to `\`, skip non-existent drives without throwing `IOException`, and resolve custom `installdir` values from `appmanifest_1109680.acf`.
2. **User selects `Regiments.exe`, `Regiments_Data\Managed`, or `BepInEx\plugins`—or selects a different Unity game folder:** Walk up to 3 parent directories to snap to `Regiments\`, while rejecting any folder lacking both `Regiments.exe` and `Regiments_Data\Managed\MainAssembly.dll`.
3. **Existing user configs (`BepInEx.cfg`, `com.regiments.tacticalorders.cfg`) and non-BepInEx `changelog.txt` in game root:** Preserve existing `.cfg` files across updates and only delete root `changelog.txt` on full uninstall if its text begins with `BepInEx`.
4. **Third-party mods installed in nested subfolders (`BepInEx\plugins\SomeMod\SomeMod.dll` or `BepInEx\patchers\SomePatcher.dll`):** Scan `BepInEx\plugins` and `BepInEx\patchers` recursively (`SearchOption.AllDirectories`) so shared BepInEx installations are never removed.
5. **UAC elevation relaunch quoting when `--dir` has spaces and a trailing backslash (`C:\Program Files (x86)\...\Regiments\`):** Strip trailing directory separators before quoting arguments so `\"` never corrupts `CommandLineToArgvW`, and treat `--dir "<path>"` without `--install`/`--uninstall`/`--status` as GUI prefill mode rather than headless CLI exit.

---

### Task 1: Git Repository Initialization, Licensing, and Portable Solution Scaffolding

**Files:**
- Modify: `.gitignore`
- Create: `LICENSE`
- Create: `THIRD_PARTY_LICENSES.txt`
- Modify: `RegimentsTacticalOrders.csproj`
- Create: `RegimentsTacticalOrders.sln`
- Create: `installer/RegimentsTacticalOrders.Installer.csproj`
- Create: `installer/app.manifest`
- Create: `installer/Program.cs`
- Create: `tests/RegimentsTacticalOrders.Installer.Tests/RegimentsTacticalOrders.Installer.Tests.csproj`
- Create: `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs`

**Interfaces:**
- Produces:
  - Solution `RegimentsTacticalOrders.sln` compiling all 3 projects offline (`dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false`).
  - Portable MSBuild properties in `RegimentsTacticalOrders.csproj`: `<Version>2.2.1</Version>`, `<DeployToGame Condition="'$(DeployToGame)' == ''">true</DeployToGame>`, `<GameDir>` resolution order (`-p:GameDir` -> `$(REGIMENTS_DIR)` -> optional `Directory.Build.props.user` -> existing fallback among `C:\Program Files (x86)\Steam\steamapps\common\Regiments`, `D:\SteamLibrary\steamapps\common\Regiments`, `E:\SteamLibrary\steamapps\common\Regiments`, `C:\GOG Games\Regiments`).
  - Test runner `Assert` helper in `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs` returning exit code `0` when all registered test delegates pass and `1` on first/collected failure.

- [ ] **Step 1: Initialize Git repository (`main`) and update `.gitignore`**

Run `git init -b main` in `c:\Antigravity\RegimentsTacticalOrders` and update `.gitignore` to ignore `bin/`, `obj/`, `.vs/`, `vendor/`, `decompiled/`, `Release/`, `*.user`, `*.suo`, `*.log`, and `Directory.Build.props.user`.

- [ ] **Step 2: Create `LICENSE` (MIT) and `THIRD_PARTY_LICENSES.txt`**

Create standard MIT `LICENSE` (`Copyright (c) 2026 AdamCrusader`) and `THIRD_PARTY_LICENSES.txt` documenting:
- `BepInEx 5.4.23.6` — LGPL-2.1 (`https://github.com/BepInEx/BepInEx`, including LGPL-2.1 redistribution & relinking notice for unmodified binaries).
- `UnityDoorstop 4.x` (`winhttp.dll`, `doorstop_config.ini`) — MIT / CC0 (`https://github.com/NeighTools/UnityDoorstop`).
- `HarmonyX` (`0Harmony.dll`), `MonoMod`, and `Mono.Cecil` — MIT (`https://github.com/BepInEx/HarmonyX`, `https://github.com/MonoMod/MonoMod`, `https://github.com/jbevain/cecil`).

- [ ] **Step 3: Make `RegimentsTacticalOrders.csproj` portable**

Update `RegimentsTacticalOrders.csproj` to:
- Import `Directory.Build.props.user` if `Exists('Directory.Build.props.user')`.
- Resolve `<GameDir>` only when `'$(GameDir)' == ''` from `$(REGIMENTS_DIR)` or the first existing fallback path (`C:\Program Files (x86)\Steam\steamapps\common\Regiments`, `D:\SteamLibrary\steamapps\common\Regiments`, `E:\SteamLibrary\steamapps\common\Regiments`, `C:\GOG Games\Regiments`).
- Set `<FileVersion>2.2.1.0</FileVersion>` and `<AssemblyVersion>2.2.1.0</AssemblyVersion>`.
- Condition `DeployToPlugins` target on `'$(DeployToGame)' != 'false' and Exists('$(GameDir)\Regiments.exe')`.

- [ ] **Step 4: Scaffold `installer/` (`net472` WinForms) and `tests/` (`net472` Exe) + `RegimentsTacticalOrders.sln`**

Create:
- `installer/app.manifest` (`requestedExecutionLevel level="asInvoker" uiAccess="false"`, Win10/11 `<supportedOS>`, `PerMonitorV2` + `SystemAware` DPI awareness).
- `installer/RegimentsTacticalOrders.Installer.csproj`: `<TargetFramework>net472</TargetFramework>`, `<OutputType>WinExe</OutputType>`, `<RootNamespace>RegimentsTacticalOrders.Installer</RootNamespace>`, `<AssemblyName>RegimentsTacticalOrders_Setup</AssemblyName>`, `<Version>2.2.1</Version>`, `<ApplicationManifest>app.manifest</ApplicationManifest>`, references `System`, `System.Core`, `System.Drawing`, `System.Windows.Forms`, `System.IO.Compression`, `System.IO.Compression.FileSystem`, plus conditional embedded resource:
  ```xml
  <ItemGroup Condition="'$(PayloadZipPath)' != '' and Exists('$(PayloadZipPath)')">
    <EmbeddedResource Include="$(PayloadZipPath)">
      <LogicalName>RegimentsTacticalOrders.Installer.payload.zip</LogicalName>
    </EmbeddedResource>
  </ItemGroup>
  ```
- Minimal `installer/Program.cs` (`static int Main(string[] args) => 0;`) and minimal `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs` test harness with `True`, `Equal`, `Throws` helpers and a smoke assertion.
- `RegimentsTacticalOrders.sln` referencing all three `.csproj` files.

- [ ] **Step 5: Verify offline build and test runner execution**

Run:
```powershell
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false
.\tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe
```
Expected: `0 Warning(s)`, `0 Error(s)`, and test runner exits with code `0`.

- [ ] **Step 6: Commit scaffolding**

```powershell
git add .gitignore NuGet.config LICENSE THIRD_PARTY_LICENSES.txt RegimentsTacticalOrders.sln RegimentsTacticalOrders.csproj Plugin.cs CommandPanelInjector.cs LOSToolRangeCarrier.cs TacticalCommands.cs TacticalMath.cs TacticalUserActions.cs TacticalVisionOverlay.cs README.md installer/ tests/ docs/superpowers/specs/2026-12-10-installable-mod-distribution-design.md
git commit -m "chore: initialize portable solution, licenses, and offline installer test harness"
```

---

### Task 2: Game Folder Auto-Detection & Smart Path Validation (`GameLocator`)

**Files:**
- Create: `installer/GameLocator.cs`
- Modify: `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs`

**Interfaces:**
- Produces in `namespace RegimentsTacticalOrders.Installer`:
  - `public enum DetectionSource { None, ManualOrCli, SteamLibrary, SteamRegistry, GogRegistry, CommonDrive }`
  - `public sealed class GameLocationResult { public string RootPath { get; } public bool IsValid { get; } public DetectionSource Source { get; } public string ValidationMessage { get; } }`
  - `public static class GameLocator`:
    - `public const int SteamAppId = 1109680;`
    - `public static string NormalizeCandidatePath(string rawPath)` — handles quotes, `Regiments.exe` file paths, and walks up to 3 parent directories if a user selected `Regiments_Data`, `Managed`, `BepInEx`, or `plugins`.
    - `public static GameLocationResult ValidateGameRoot(string candidatePath, DetectionSource source = DetectionSource.ManualOrCli)` — valid iff `Regiments.exe` and `Regiments_Data\Managed\MainAssembly.dll` exist.
    - `public static IReadOnlyList<string> ParseSteamLibraryPaths(string vdfContent)` — extracts unescaped `"path"` values from Steam `libraryfolders.vdf`.
    - `public static string ParseAcfInstallDir(string acfContent)` — extracts `"installdir"` from `appmanifest_1109680.acf`.
    - `public static string ResolveFromSteamLibraries(IEnumerable<string> steamLibraryRoots)` — checks `<lib>\steamapps\appmanifest_1109680.acf` (`installdir`) then `<lib>\steamapps\common\Regiments`, returning first valid game root or `null`.
    - `public static GameLocationResult AutoDetect(string cliDirOverride = null)` — checks `cliDirOverride`, Steam Registry + `libraryfolders.vdf`, Steam Uninstall Registry (`Steam App 1109680`), GOG Registry (`SOFTWARE\WOW6432Node\GOG.com\Games`), and fixed-drive fallbacks.

- [ ] **Step 1: Write failing `GameLocator` unit tests in `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs`**

Add tests with temp directories covering:
- `Test_ParseSteamLibraries_HandlesEscapedPathsMissingDrivesAndCustomAcfInstallDir`: VDF with `"C:\\Program Files (x86)\\Steam"`, unmounted `"Z:\\MissingSteamLibrary"`, and second library with `appmanifest_1109680.acf` setting `"installdir" "Regiments Custom"` containing `Regiments.exe` + `Regiments_Data\Managed\MainAssembly.dll` -> resolves exact custom directory without throwing on `Z:\`.
- `Test_NormalizeAndValidate_SnapsNestedPathsAndRejectsOtherUnityGames`:
  - Passing `<root>\Regiments.exe`, `<root>\Regiments_Data\Managed`, or `<root>\BepInEx\plugins` snaps to `<root>` and `IsValid == true`.
  - Passing another Unity game folder (`OtherGame.exe` + `OtherGame_Data\Managed\Assembly-CSharp.dll`) or `<root>` missing `Regiments_Data\Managed\MainAssembly.dll` returns `IsValid == false` with a clear `ValidationMessage`.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet build tests/RegimentsTacticalOrders.Installer.Tests/RegimentsTacticalOrders.Installer.Tests.csproj -c Release`
Expected: FAIL (`GameLocator` does not exist).

- [ ] **Step 3: Implement `installer/GameLocator.cs`**

Implement the exact `GameLocator` signatures above using `Microsoft.Win32.Registry`, `System.Text.RegularExpressions.Regex`, and safe `try/catch` guards around registry/drive enumeration so inaccessible drives or missing registry keys never throw.

- [ ] **Step 4: Build and run tests to verify pass**

Run:
```powershell
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false
.\tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe
```
Expected: PASS (exit code `0`).

- [ ] **Step 5: Commit `GameLocator`**

```powershell
git add installer/GameLocator.cs tests/RegimentsTacticalOrders.Installer.Tests/Program.cs
git commit -m "feat(installer): add Steam/GOG game locator and subfolder path normalizer"
```

---

### Task 3: Payload Extraction, Safe Update, and Shared-BepInEx Uninstaller (`ModInstallerService`)

**Files:**
- Create: `installer/ModInstallerService.cs`
- Modify: `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs`

**Interfaces:**
- Consumes: `GameLocator.ValidateGameRoot` from Task 2.
- Produces in `namespace RegimentsTacticalOrders.Installer`:
  - `public sealed class InstallState`:
    - `public bool IsValidGameDir { get; set; }`
    - `public bool HasBepInEx { get; set; }`
    - `public bool HasMod { get; set; }`
    - `public string InstalledModVersion { get; set; }`
    - `public bool HasModConfig { get; set; }`
    - `public IReadOnlyList<string> OtherPluginFiles { get; set; }`
  - `public sealed class OperationResult { public bool Success { get; set; } public bool RequiresElevation { get; set; } public bool GameIsRunning { get; set; } public string Message { get; set; } }`
  - `public sealed class ModInstallerService`:
    - `public const string EmbeddedPayloadResourceName = "RegimentsTacticalOrders.Installer.payload.zip";`
    - `public const string BundledModVersion = "2.2.1";`
    - `public const string BundledBepInExVersion = "5.4.23.6";`
    - `public ModInstallerService(Func<Stream> payloadStreamFactory = null, Func<string, bool> isGameRunningCheck = null)` (defaults to reading `EmbeddedPayloadResourceName` from `Assembly.GetExecutingAssembly()` and checking `Process.GetProcessesByName("Regiments").Any()`).
    - `public InstallState InspectInstallState(string gameRoot)`
    - `public bool ProbeWriteAccess(string gameRoot)`
    - `public OperationResult InstallOrUpdate(string gameRoot)`
    - `public OperationResult Uninstall(string gameRoot, bool removeModConfig = false, bool removeUnusedBepInEx = true)`

- [ ] **Step 1: Write failing `ModInstallerService` unit tests in `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs`**

Build an in-memory synthetic `payload.zip` stream (`winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `changelog.txt` starting with `"BepInEx 5.4.23.6"`, `BepInEx/core/BepInEx.dll`, `BepInEx/plugins/RegimentsTacticalOrders.dll`, `BepInEx/plugins/RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt`) and add tests:
- `Test_InstallAndFullUninstall_CleanVanillaRoundTrip`: Fresh valid game root -> `InstallOrUpdate` creates all files and `InspectInstallState` reports `HasBepInEx && HasMod` -> `Uninstall(removeModConfig: false)` removes mod, `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, BepInEx `changelog.txt`, and `BepInEx/` completely, leaving `Regiments.exe` and `Regiments_Data` untouched.
- `Test_InstallAndUninstall_PreservesUserConfigsAndNonBepInExChangelog`: Pre-populate `BepInEx\config\BepInEx.cfg` (`custom=true`), `BepInEx\config\com.regiments.tacticalorders.cfg` (`hotkey=H`), and root `changelog.txt` (`Regiments Patch 1.1.8`) -> `InstallOrUpdate` does not overwrite either `.cfg` or non-BepInEx `changelog.txt` -> `Uninstall(removeModConfig: false)` preserves `com.regiments.tacticalorders.cfg` and root `changelog.txt`; `Uninstall(removeModConfig: true)` removes `com.regiments.tacticalorders.cfg` while still preserving root `changelog.txt`.
- `Test_Uninstall_KeepsBepInExWhenNestedThirdPartyPluginOrPatcherExists`: Add `BepInEx\plugins\OtherMod\OtherMod.dll` (and test `BepInEx\patchers\OtherPatcher.dll`) -> `InspectInstallState` lists it in `OtherPluginFiles` -> `Uninstall` deletes `RegimentsTacticalOrders.dll` and its license file, but keeps `winhttp.dll`, `doorstop_config.ini`, `BepInEx\core\BepInEx.dll`, and `OtherMod.dll`.
- `Test_InstallAndUninstall_RefusesWhenGameIsRunning`: Inject `isGameRunningCheck: _ => true` -> both `InstallOrUpdate` and `Uninstall` return `Success == false`, `GameIsRunning == true`, and modify zero files.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet build tests/RegimentsTacticalOrders.Installer.Tests/RegimentsTacticalOrders.Installer.Tests.csproj -c Release`
Expected: FAIL (`ModInstallerService` not defined).

- [ ] **Step 3: Implement `installer/ModInstallerService.cs`**

Implement `ModInstallerService`:
- `InspectInstallState` recursively scans `BepInEx\plugins` and `BepInEx\patchers` for `*.dll` excluding `RegimentsTacticalOrders.dll` (case-insensitive), reads `FileVersionInfo.GetVersionInfo` on `RegimentsTacticalOrders.dll` when present, and checks `BepInEx\config\com.regiments.tacticalorders.cfg`.
- `InstallOrUpdate` validates game root, checks `isGameRunningCheck`, calls `ProbeWriteAccess` (sets `RequiresElevation = true` on `UnauthorizedAccessException`), extracts `payload.zip` entries safely (rejecting path traversal, skipping `BepInEx/config/*` if target file exists, and not overwriting a non-BepInEx `changelog.txt`), and verifies `winhttp.dll`, `doorstop_config.ini`, `BepInEx\core\BepInEx.dll`, and `BepInEx\plugins\RegimentsTacticalOrders.dll` exist post-write.
- `Uninstall` removes `RegimentsTacticalOrders.dll` + `RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt`, optionally removes `com.regiments.tacticalorders.cfg`, and only removes Doorstop + `BepInEx\core` + `BepInEx\cache` + `BepInEx\LogOutput.log` + BepInEx-header `changelog.txt` + empty `BepInEx` directories when `OtherPluginFiles.Count == 0 && removeUnusedBepInEx`.

- [ ] **Step 4: Build and run tests to verify pass**

Run:
```powershell
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false
.\tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe
```
Expected: PASS (exit code `0`).

- [ ] **Step 5: Commit `ModInstallerService`**

```powershell
git add installer/ModInstallerService.cs tests/RegimentsTacticalOrders.Installer.Tests/Program.cs
git commit -m "feat(installer): implement payload installer, config preservation, and safe uninstaller"
```

---

### Task 4: CLI Runner, UAC Argument Quoting, and NATO Dark-Slate WinForms GUI

**Files:**
- Create: `installer/CliRunner.cs`
- Create: `installer/InstallerForm.cs`
- Modify: `installer/Program.cs`
- Modify: `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs`

**Interfaces:**
- Consumes: `GameLocator` (Task 2) and `ModInstallerService` (Task 3).
- Produces in `namespace RegimentsTacticalOrders.Installer`:
  - `public enum CliAction { LaunchGui, Status, Install, Uninstall, Help }`
  - `public sealed class ParsedArgs { public CliAction Action { get; set; } public string TargetDir { get; set; } public bool RemoveConfig { get; set; } }`
  - `public static class CliRunner`:
    - `public static ParsedArgs ParseArgs(string[] args)` — `--install`, `--uninstall`, `--status`, `--help`, `--remove-config`, `--dir <path>`; when only `--dir <path>` (or no args) is supplied, `Action == CliAction.LaunchGui` with `TargetDir` populated.
    - `public static string FormatElevatedArguments(string targetDir, CliAction pendingAction = CliAction.LaunchGui, bool removeConfig = false)` — trims trailing `\` / `/` (except root `C:\`) and safely quotes `--dir "<cleanPath>"` so Windows `CommandLineToArgvW` never eats the closing quote.
    - `public static int ExecuteHeadless(ParsedArgs parsed, ModInstallerService service, TextWriter stdout, TextWriter stderr)` — returns `0` on success, `2` on invalid directory, `3` when game is running, `4` when elevation is required, `1` on other errors.
  - `public sealed class InstallerForm : Form` — compact `580x410` DPI-aware NATO dark-slate dialog (`#161B22` background, `#21262D` card, `#58A6FF` / `#3FB950` / `#F85149` status accents) with procedural tactical vector `Icon`, folder textbox, `Browse...` (`OpenFileDialog` accepting `Regiments.exe` with `CheckFileExists = false` fallback + folder normalization so users can pick `Regiments.exe` or paste/select any folder), live status badge, `"Remove saved settings & hotkeys on uninstall"` checkbox, primary `Install Mod` / `Update to v2.2.1` / `Reinstall Mod` button, `Uninstall Mod` button, `Close` button, and 1-click UAC `runas` relaunch prompt when `OperationResult.RequiresElevation` is `true`.

- [ ] **Step 1: Write failing `CliRunner` & argument quoting tests in `tests/RegimentsTacticalOrders.Installer.Tests/Program.cs`**

Add tests:
- `Test_CliArgs_FormatsQuotedPathsWithTrailingBackslashAndDistinguishesGuiDirPreloadFromHeadless`:
  - `FormatElevatedArguments(@"C:\Program Files (x86)\GOG Galaxy\Games\Regiments\")` produces `--dir "C:\Program Files (x86)\GOG Galaxy\Games\Regiments"` (no `\"` escape hazard) and round-trips through a Windows argv splitter back to `Action == CliAction.LaunchGui` and `TargetDir == @"C:\Program Files (x86)\GOG Galaxy\Games\Regiments"`.
  - `ParseArgs(new[] { "--uninstall", "--remove-config", "--dir", @"D:\SteamLibrary\steamapps\common\Regiments" })` sets `Action == CliAction.Uninstall`, `RemoveConfig == true`, and `ExecuteHeadless` against a temp install returns `0`.
  - `ExecuteHeadless` with an invalid folder returns exit code `2`.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet build tests/RegimentsTacticalOrders.Installer.Tests/RegimentsTacticalOrders.Installer.Tests.csproj -c Release`
Expected: FAIL (`CliRunner` not defined).

- [ ] **Step 3: Implement `installer/CliRunner.cs`, `installer/InstallerForm.cs`, and `installer/Program.cs`**

- In `Program.cs`, mark `[STAThread]`, parse `args` via `CliRunner.ParseArgs(args)`. If `Action != CliAction.LaunchGui`, attach to parent console (`AttachConsole(-1)`) if available and run `CliRunner.ExecuteHeadless(...)`; otherwise enable visual styles and run `new InstallerForm(parsed.TargetDir)`.
- In `InstallerForm.cs`, build the dark-slate UI purely in C# (no fragile `.Designer.cs`), generate a crisp 32x32 NATO crosshair/contour `Icon` via `System.Drawing` on startup, update status immediately on load and whenever the path textbox changes, and wire `Install`, `Uninstall`, `Browse...`, and UAC `ProcessStartInfo { FileName = Application.ExecutablePath, Arguments = CliRunner.FormatElevatedArguments(...), Verb = "runas", UseShellExecute = true }` relaunch.

- [ ] **Step 4: Build and run tests to verify pass**

Run:
```powershell
dotnet build RegimentsTacticalOrders.sln -c Release -p:DeployToGame=false
.\tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe
```
Expected: PASS (exit code `0`).

- [ ] **Step 5: Commit CLI runner and WinForms GUI**

```powershell
git add installer/CliRunner.cs installer/InstallerForm.cs installer/Program.cs tests/RegimentsTacticalOrders.Installer.Tests/Program.cs
git commit -m "feat(installer): add NATO dark-slate WinForms GUI, headless CLI, and safe UAC relaunch"
```

---

### Task 5: Reproducible Release Packaging Pipeline & End-to-End Smoke Verification (`scripts/build-release.ps1`)

**Files:**
- Create: `scripts/build-release.ps1`

**Interfaces:**
- Consumes: `RegimentsTacticalOrders.csproj`, `Plugin.cs`, `RegimentsTacticalOrders.Installer.csproj`, `RegimentsTacticalOrders.Installer.Tests.csproj`, `README.md`, `THIRD_PARTY_LICENSES.txt`.
- Produces in `Release/` (gitignored release outputs):
  - `Release/RegimentsTacticalOrders_v2.2.1_Setup.exe` (Option A — standalone installer with embedded `payload.zip`)
  - `Release/RegimentsTacticalOrders_v2.2.1_AllInOne.zip` (Option B — `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `changelog.txt`, `BepInEx/core/*`, `BepInEx/plugins/RegimentsTacticalOrders.dll`, `README.md`, `THIRD_PARTY_LICENSES.txt`)
  - `Release/RegimentsTacticalOrders_v2.2.1_PluginOnly.zip` (`BepInEx/plugins/RegimentsTacticalOrders.dll`, `README.md`, `THIRD_PARTY_LICENSES.txt`)
  - `Release/SHA256SUMS.txt`
  - `Release/release_notes_v2.2.1.md`

- [ ] **Step 1: Implement `scripts/build-release.ps1`**

Write `scripts/build-release.ps1` (strict `$ErrorActionPreference = 'Stop'`) that:
1. Parses `<Version>` from `RegimentsTacticalOrders.csproj` and `PluginVersion` from `Plugin.cs`; throws if they differ.
2. Ensures `vendor/BepInEx_win_x64_5.4.23.6.zip` exists (copies from `-BepInExZipPath` parameter if provided, or downloads from `https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip` if missing) and verifies SHA-256 equals `6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755`.
3. Builds and runs `RegimentsTacticalOrders.Installer.Tests.exe` (fails build if any unit test fails).
4. Builds `RegimentsTacticalOrders.csproj` (`-c Release -p:DeployToGame=false`).
5. Stages clean zip trees (using forward-slash zip entry paths for Windows + Linux/Steam Deck compatibility!) and creates:
   - `installer/obj/payload.zip`
   - `Release/RegimentsTacticalOrders_v<ver>_AllInOne.zip`
   - `Release/RegimentsTacticalOrders_v<ver>_PluginOnly.zip`
6. Builds `installer/RegimentsTacticalOrders.Installer.csproj` (`-c Release -p:PayloadZipPath="<abs>/installer/obj/payload.zip"`) and copies the resulting `.exe` to `Release/RegimentsTacticalOrders_v<ver>_Setup.exe`.
7. Removes stale `Release/RegimentsTacticalOrders_v2.2.1.zip` if present, writes `Release/SHA256SUMS.txt` for `_Setup.exe`, `_AllInOne.zip`, and `_PluginOnly.zip`, and writes `Release/release_notes_v<ver>.md` (download guide + embedded SHA-256 table ready for `gh release create --notes-file`).
8. Runs a live end-to-end binary smoke test executing `Release/RegimentsTacticalOrders_v<ver>_Setup.exe` against a temporary mock `Regiments` folder (`--install`, `--status`, `--uninstall` clean, and `--uninstall` with `OtherMod.dll` present) plus zip-entry inspection on `AllInOne.zip` and `PluginOnly.zip`.

- [ ] **Step 2: Seed `vendor/BepInEx_win_x64_5.4.23.6.zip` and execute `scripts/build-release.ps1`**

Run:
```powershell
New-Item -ItemType Directory -Force -Path vendor | Out-Null
Copy-Item "C:\Users\horva\.gemini\antigravity\brain\3d97963d-e94d-4f35-9f5f-89380c73d5e1\scratch\BepInEx_win_x64_5.4.23.6.zip" "vendor\BepInEx_win_x64_5.4.23.6.zip" -Force
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```
Expected: All unit tests pass, all 3 artifacts + `SHA256SUMS.txt` generated in `Release/`, and end-to-end `Setup.exe` binary smoke test passes with exit code `0`.

- [ ] **Step 3: Commit release pipeline**

```powershell
git add scripts/build-release.ps1
git commit -m "build: add reproducible release packager and end-to-end Setup.exe smoke test"
```

---

### Task 6: Showcase Screenshots, Player-First `README.md`, Portal Listings, and Final Release Re-Package

**Files:**
- Create: `docs/images/01_combined_nato_map.jpg`
- Create: `docs/images/02_combined_closeup.jpg`
- Create: `docs/images/03_enemy_killzones.jpg`
- Create: `docs/images/04_friendly_blindspots.jpg`
- Modify: `README.md`
- Create: `docs/listings/nexusmods.bbcode`
- Create: `docs/listings/moddb.md`
- Create: `docs/listings/steam_guide.bbcode`

**Interfaces:**
- Consumes: Release artifact filenames & `SHA256SUMS.txt` conventions from Task 5.
- Produces: Public-ready `README.md` (`v2.2.1`), optimized `<500 KB` 1920x1080 JPEG showcase screenshots in `docs/images/`, portal copy in `docs/listings/`, and freshly rebuilt `Release/` packages bundling the updated `README.md`.

- [ ] **Step 1: Export optimized 1080p JPEG showcase images into `docs/images/`**

Use `.NET` `System.Drawing` in PowerShell to resize/compress the 4 in-game captures from `C:\Users\horva\.gemini\antigravity\brain\3d97963d-e94d-4f35-9f5f-89380c73d5e1\scratch\in_game_captures\` (`04_combined_wide.png` -> `01_combined_nato_map.jpg`, `05_combined_closeup.png` -> `02_combined_closeup.jpg`, `03_enemy_killzones.png` -> `03_enemy_killzones.jpg`, `02_blind_spots_wide.png` -> `04_friendly_blindspots.jpg`) at 1920px width, JPEG quality `85` (`<500 KB` each).

- [ ] **Step 2: Update `README.md` for `v2.2.1` public players & contributors**

Update `README.md` to lead with:
- Header (`v2.2.1`), visual screenshot gallery (`docs/images/01..04`), and 30-second **Installation** section showing **both**:
  - **Option A (Easiest — 1-Click Windows Installer & Uninstaller):** Download `RegimentsTacticalOrders_v2.2.1_Setup.exe`, run it (note standard Windows SmartScreen *"More info -> Run anyway"* for open-source unsigned binaries), verify auto-detected *Regiments* path, click **Install Mod**. Run again anytime to **Update** or **Uninstall**.
  - **Option B (Manual / No-EXE / Steam Deck — Single All-in-One `.zip`):** Download `RegimentsTacticalOrders_v2.2.1_AllInOne.zip` and extract directly into your `Regiments` game folder (where `Regiments.exe` sits)—BepInEx 5 x64 is already bundled inside! Includes the 1-line **Steam Deck / Linux Proton** launch option: `WINEDLLOVERRIDES="winhttp=n,b" %command%`.
  - **Existing BepInEx Users:** `RegimentsTacticalOrders_v2.2.1_PluginOnly.zip`.
- Full feature guide (`U` / `Shift+U` / `F8` NATO Vision & Threat Map, `Y` Shoot & Scoot + Silent Scoot, `G` Spot & Pull Back, `Alt` Hull-Down Firing Crest snap, `C` LOS Tool unit range rings), Uninstallation, Building from Source (`dotnet build` + `.\scripts\build-release.ps1`), and Credits & Licenses.

- [ ] **Step 3: Create ready-to-paste listings in `docs/listings/`**

Create:
- `docs/listings/nexusmods.bbcode` (formatted with Nexus `[heading]`, `[b]`, `[list]`, `[code]` BBCode + instructions at top for submitting *"Regiments"* via Nexus's new-game upload form).
- `docs/listings/moddb.md` (formatted for `moddb.com/games/regiments/mods`).
- `docs/listings/steam_guide.bbcode` (formatted with Steam Guide `[h1]`, `[list]`, `[code]` BBCode for *Modding or Configuration*).

- [ ] **Step 4: Re-run `scripts/build-release.ps1` so `AllInOne.zip`, `PluginOnly.zip`, and `SHA256SUMS.txt` include the final `README.md`**

Run: `powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1`
Expected: PASS; `AllInOne.zip`, `PluginOnly.zip`, `Setup.exe`, and `SHA256SUMS.txt` regenerated and verified.

- [ ] **Step 5: Commit documentation, screenshots, and portal listings**

```powershell
git add README.md docs/images/ docs/listings/ docs/superpowers/plans/2026-12-10-installable-mod-distribution.md
git commit -m "docs: add player installation guide, screenshots, and Nexus/ModDB/Steam listings"
```

---

### Task 7: Public GitHub Repository & Release `v2.2.1` Publication (Gated on User Confirmation)

**Files:**
- Remote only: `https://github.com/AdamCrusader/RegimentsTacticalOrders` + Release tag `v2.2.1`

**Interfaces:**
- Consumes: Clean `main` git history (Tasks 1–6) and verified `Release/` artifacts (`RegimentsTacticalOrders_v2.2.1_Setup.exe`, `RegimentsTacticalOrders_v2.2.1_AllInOne.zip`, `RegimentsTacticalOrders_v2.2.1_PluginOnly.zip`, `SHA256SUMS.txt`).
- Produces: Live GitHub repository and `v2.2.1` GitHub Release URLs.

- [ ] **Step 1: Verify git cleanliness (`git status` + zero proprietary DLLs tracked)**

Run:
```powershell
git status
git ls-files
```
Expected: Clean working tree; `git ls-files` contains only mod/installer/test C# source, `.csproj`/`.sln`, `scripts/`, `docs/`, `LICENSE`, `THIRD_PARTY_LICENSES.txt`, `README.md`, `NuGet.config`, `.gitignore`.

- [ ] **Step 2: Confirm with user, then create GitHub repository and publish Release `v2.2.1`**

After user confirms going live:
```powershell
gh repo create AdamCrusader/RegimentsTacticalOrders --public --source . --remote origin --description "Tactical QoL, 3D Vector NATO Vision & Threat Overlay, Shoot & Scoot, and Hull-Down Firing Crest mod for Regiments" --push
gh release create v2.2.1 `
  "Release\RegimentsTacticalOrders_v2.2.1_Setup.exe" `
  "Release\RegimentsTacticalOrders_v2.2.1_AllInOne.zip" `
  "Release\RegimentsTacticalOrders_v2.2.1_PluginOnly.zip" `
  "Release\SHA256SUMS.txt" `
  --title "Regiments Tactical Orders & NATO Vision Overlay v2.2.1" `
  --notes-file Release\release_notes_v2.2.1.md
```
Expected: Repository pushed to `https://github.com/AdamCrusader/RegimentsTacticalOrders` and Release `v2.2.1` live with all 4 downloadable files attached.
