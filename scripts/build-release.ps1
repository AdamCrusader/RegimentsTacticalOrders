param(
    [string]$BepInExZipPath = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot

try {
    Write-Host "=== Regiments Tactical Orders Release Builder ===" -ForegroundColor Cyan

    # 1. Verify single-source version match between Directory.Build.props and Plugin.cs
    [xml]$propsXml = Get-Content (Join-Path $RepoRoot "Directory.Build.props")
    $modVerNode = $propsXml.Project.PropertyGroup.ModReleaseVersion | Select-Object -First 1
    $propsVersion = if ($modVerNode -is [System.Xml.XmlElement]) { $modVerNode.InnerText.Trim() } else { ([string]$modVerNode).Trim() }
    $pluginContent = Get-Content (Join-Path $RepoRoot "Plugin.cs") -Raw
    if ($pluginContent -notmatch 'PluginVersion\s*=\s*"([^"]+)"') {
        throw "Could not parse PluginVersion from Plugin.cs"
    }
    $pluginVersion = $Matches[1].Trim()
    if ($propsVersion -ne $pluginVersion) {
        throw "Version mismatch: Directory.Build.props ($propsVersion) != Plugin.cs ($pluginVersion)"
    }
    $Version = $propsVersion
    Write-Host "[1/8] Verified single-source version: v$Version" -ForegroundColor Green

    # 2. Ensure & verify BepInEx 5.4.23.6 (win_x64)
    $ExpectedBepInExSha256 = "6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755"
    $BepInExUrl = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip"
    $VendorDir = Join-Path $RepoRoot "vendor"
    New-Item -ItemType Directory -Force -Path $VendorDir | Out-Null
    $VendorZip = Join-Path $VendorDir "BepInEx_win_x64_5.4.23.6.zip"

    if (-not [string]::IsNullOrWhiteSpace($BepInExZipPath) -and (Test-Path $BepInExZipPath)) {
        Copy-Item -Path $BepInExZipPath -Destination $VendorZip -Force
    }

    if (-not (Test-Path $VendorZip)) {
        Write-Host "Downloading BepInEx 5.4.23.6 from official GitHub release..." -ForegroundColor Yellow
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $BepInExUrl -OutFile $VendorZip -UseBasicParsing
    }

    $actualHash = (Get-FileHash -Path $VendorZip -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($actualHash -ne $ExpectedBepInExSha256) {
        throw "BepInEx SHA-256 mismatch! Expected $ExpectedBepInExSha256, got $actualHash"
    }
    Write-Host "[2/8] Verified BepInEx_win_x64_5.4.23.6.zip SHA-256 ($actualHash)" -ForegroundColor Green

    # 3. Build & run unit test suites (Installer + Mod Suite)
    Write-Host "[3/8] Building and running unit test suites..." -ForegroundColor Cyan
    & dotnet build (Join-Path $RepoRoot "tests\RegimentsTacticalOrders.Installer.Tests\RegimentsTacticalOrders.Installer.Tests.csproj") -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Installer unit test project build failed." }

    $TestExe = Join-Path $RepoRoot "tests\RegimentsTacticalOrders.Installer.Tests\bin\Release\net472\RegimentsTacticalOrders.Installer.Tests.exe"
    & $TestExe
    if ($LASTEXITCODE -ne 0) { throw "Installer unit tests failed." }

    & dotnet build (Join-Path $RepoRoot "tests\RegimentsModSuite.Tests\RegimentsModSuite.Tests.csproj") -c Release -p:DeployToGame=false --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Mod suite unit test project build failed." }

    $SuiteTestExe = Join-Path $RepoRoot "tests\RegimentsModSuite.Tests\bin\Release\net472\RegimentsModSuite.Tests.exe"
    & $SuiteTestExe
    if ($LASTEXITCODE -ne 0) { throw "Mod suite unit tests failed." }

    # 4. Build Mod DLLs (without mutating live game folder)
    Write-Host "[4/8] Building all 5 Winds-of-Change Mod Suite DLLs (Release)..." -ForegroundColor Cyan
    & dotnet build (Join-Path $RepoRoot "RegimentsTacticalOrders.csproj") -c Release -p:DeployToGame=false --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Mod DLL build failed." }

    $ModDllPath = Join-Path $RepoRoot "bin\Release\net472\RegimentsTacticalOrders.dll"
    if (-not (Test-Path $ModDllPath)) { throw "Compiled Mod DLL not found at $ModDllPath" }

    $BlackBoxCsproj = Join-Path $RepoRoot "mods\Regiments.BlackBoxTacView\Regiments.BlackBoxTacView.csproj"
    [xml]$bbXml = Get-Content $BlackBoxCsproj
    $bbVerNode = $bbXml.Project.PropertyGroup.Version | Select-Object -First 1
    $BlackBoxVersion = if ($bbVerNode -is [System.Xml.XmlElement]) { $bbVerNode.InnerText.Trim() } else { ([string]$bbVerNode).Trim() }
    if ([string]::IsNullOrWhiteSpace($BlackBoxVersion)) { $BlackBoxVersion = "1.0.0" }

    & dotnet build $BlackBoxCsproj -c Release -p:DeployToGame=false --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Regiments.BlackBoxTacView.dll build failed." }

    $BlackBoxDllPath = Join-Path $RepoRoot "mods\Regiments.BlackBoxTacView\bin\Release\net472\Regiments.BlackBoxTacView.dll"
    if (-not (Test-Path $BlackBoxDllPath)) { throw "Compiled BlackBox DLL not found at $BlackBoxDllPath" }

    $RadioNetCsproj = Join-Path $RepoRoot "mods\Regiments.RedStormRadioNet\Regiments.RedStormRadioNet.csproj"
    [xml]$rnXml = Get-Content $RadioNetCsproj
    $rnVerNode = $rnXml.Project.PropertyGroup.Version | Select-Object -First 1
    $RadioNetVersion = if ($rnVerNode -is [System.Xml.XmlElement]) { $rnVerNode.InnerText.Trim() } else { ([string]$rnVerNode).Trim() }
    if ([string]::IsNullOrWhiteSpace($RadioNetVersion)) { $RadioNetVersion = "1.0.0" }

    & dotnet build $RadioNetCsproj -c Release -p:DeployToGame=false --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Regiments.RedStormRadioNet.dll build failed." }

    $RadioNetDllPath = Join-Path $RepoRoot "mods\Regiments.RedStormRadioNet\bin\Release\net472\Regiments.RedStormRadioNet.dll"
    if (-not (Test-Path $RadioNetDllPath)) { throw "Compiled RedStormRadioNet DLL not found at $RadioNetDllPath" }

    $XoDoctrineCsproj = Join-Path $RepoRoot "mods\Regiments.XODoctrineAI\Regiments.XODoctrineAI.csproj"
    [xml]$xoXml = Get-Content $XoDoctrineCsproj
    $xoVerNode = $xoXml.Project.PropertyGroup.Version | Select-Object -First 1
    $XoDoctrineVersion = if ($xoVerNode -is [System.Xml.XmlElement]) { $xoVerNode.InnerText.Trim() } else { ([string]$xoVerNode).Trim() }
    if ([string]::IsNullOrWhiteSpace($XoDoctrineVersion)) { $XoDoctrineVersion = "1.0.0" }

    & dotnet build $XoDoctrineCsproj -c Release -p:DeployToGame=false --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Regiments.XODoctrineAI.dll build failed." }

    $XoDoctrineDllPath = Join-Path $RepoRoot "mods\Regiments.XODoctrineAI\bin\Release\net472\Regiments.XODoctrineAI.dll"
    if (-not (Test-Path $XoDoctrineDllPath)) { throw "Compiled XODoctrineAI DLL not found at $XoDoctrineDllPath" }

    $TheaterCsproj = Join-Path $RepoRoot "mods\Regiments.OperationalTheater\Regiments.OperationalTheater.csproj"
    [xml]$otXml = Get-Content $TheaterCsproj
    $otVerNode = $otXml.Project.PropertyGroup.Version | Select-Object -First 1
    $TheaterVersion = if ($otVerNode -is [System.Xml.XmlElement]) { $otVerNode.InnerText.Trim() } else { ([string]$otVerNode).Trim() }
    if ([string]::IsNullOrWhiteSpace($TheaterVersion)) { $TheaterVersion = "1.0.0" }

    & dotnet build $TheaterCsproj -c Release -p:DeployToGame=false --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Regiments.OperationalTheater.dll build failed." }

    $TheaterDllPath = Join-Path $RepoRoot "mods\Regiments.OperationalTheater\bin\Release\net472\Regiments.OperationalTheater.dll"
    if (-not (Test-Path $TheaterDllPath)) { throw "Compiled OperationalTheater DLL not found at $TheaterDllPath" }

    # Helper: write POSIX forward-slash zip archives (Windows + Steam Deck / Linux compatible)
    function New-NormalizedZip {
        param(
            [string]$SourceDir,
            [string]$DestinationZip,
            [System.IO.Compression.CompressionLevel]$CompressionLevel = [System.IO.Compression.CompressionLevel]::Optimal
        )
        if (Test-Path $DestinationZip) { Remove-Item $DestinationZip -Force }
        $parent = Split-Path -Parent $DestinationZip
        if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }

        $baseFull = [System.IO.Path]::GetFullPath($SourceDir).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
        $fs = [System.IO.File]::Open($DestinationZip, [System.IO.FileMode]::Create, [System.IO.FileAccess]::ReadWrite)
        try {
            $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create, $false)
            try {
                $files = Get-ChildItem -Path $SourceDir -Recurse -File | Sort-Object FullName
                foreach ($f in $files) {
                    $rel = $f.FullName.Substring($baseFull.Length).Replace('\', '/')
                    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                        $zip,
                        $f.FullName,
                        $rel,
                        $CompressionLevel) | Out-Null
                }
            } finally {
                $zip.Dispose()
            }
        } finally {
            $fs.Dispose()
        }
    }

    # Helper: generate crisp 32x32 + 48x48 PNG-encoded .ico for Setup.exe in Windows Explorer
    function New-TacticalIconFile {
        param([string]$OutIcoPath)
        $parent = Split-Path -Parent $OutIcoPath
        if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }

        $sizes = @(32, 48)
        $pngPayloads = New-Object System.Collections.Generic.List[byte[]]

        foreach ($sz in $sizes) {
            $bmp = New-Object System.Drawing.Bitmap($sz, $sz)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            try {
                $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
                $g.Clear([System.Drawing.Color]::FromArgb(18, 25, 34))
                $scale = $sz / 32.0

                $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(72, 149, 239), [float](2.0 * $scale))
                $threatPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(248, 81, 73), [float](1.8 * $scale))
                $tickPen   = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(121, 192, 255), [float](1.5 * $scale))
                try {
                    $g.DrawRectangle($borderPen, [float](2 * $scale), [float](2 * $scale), [float](27 * $scale), [float](27 * $scale))
                    $g.DrawEllipse($borderPen, [float](6 * $scale), [float](8 * $scale), [float](19 * $scale), [float](15 * $scale))
                    $g.DrawArc($threatPen, [float](4 * $scale), [float](4 * $scale), [float](23 * $scale), [float](23 * $scale), 200, 110)
                    $g.DrawLine($tickPen, [float](16 * $scale), [float](4 * $scale), [float](16 * $scale), [float](9 * $scale))
                    $g.DrawLine($tickPen, [float](16 * $scale), [float](23 * $scale), [float](16 * $scale), [float](28 * $scale))
                    $g.DrawLine($tickPen, [float](4 * $scale), [float](16 * $scale), [float](9 * $scale), [float](16 * $scale))
                    $g.DrawLine($tickPen, [float](23 * $scale), [float](16 * $scale), [float](28 * $scale), [float](16 * $scale))
                } finally {
                    $borderPen.Dispose()
                    $threatPen.Dispose()
                    $tickPen.Dispose()
                }

                $ms = New-Object System.IO.MemoryStream
                $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
                $pngPayloads.Add($ms.ToArray())
                $ms.Dispose()
            } finally {
                $g.Dispose()
                $bmp.Dispose()
            }
        }

        $icoStream = [System.IO.File]::Open($OutIcoPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
        $bw = New-Object System.IO.BinaryWriter($icoStream)
        try {
            # ICONDIR header
            $bw.Write([uint16]0)
            $bw.Write([uint16]1)
            $bw.Write([uint16]$sizes.Count)

            $offset = 6 + (16 * $sizes.Count)
            for ($i = 0; $i -lt $sizes.Count; $i++) {
                $sz = [byte]$sizes[$i]
                $bytes = $pngPayloads[$i]
                $bw.Write($sz)                 # width
                $bw.Write($sz)                 # height
                $bw.Write([byte]0)             # palette
                $bw.Write([byte]0)             # reserved
                $bw.Write([uint16]1)           # color planes
                $bw.Write([uint16]32)          # bpp
                $bw.Write([uint32]$bytes.Length)
                $bw.Write([uint32]$offset)
                $offset += $bytes.Length
            }

            for ($i = 0; $i -lt $sizes.Count; $i++) {
                $bw.Write($pngPayloads[$i])
            }
        } finally {
            $bw.Dispose()
            $icoStream.Dispose()
        }
    }

    # 5. Stage & build payload.zip, AllInOne.zip (Option B), and PluginOnly.zip
    Write-Host "[5/8] Staging release archives (AllInOne.zip, PluginOnly.zip, embedded payload.zip)..." -ForegroundColor Cyan
    $StageRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("rto_release_stage_" + [guid]::NewGuid().ToString("N"))
    $PayloadStage = Join-Path $StageRoot "payload"
    $AllInOneStage = Join-Path $StageRoot "allinone"
    $PluginOnlyStage = Join-Path $StageRoot "pluginonly"
    $BbAllInOneStage = Join-Path $StageRoot "bb_allinone"
    $BbPluginOnlyStage = Join-Path $StageRoot "bb_pluginonly"
    $RnAllInOneStage = Join-Path $StageRoot "rn_allinone"
    $RnPluginOnlyStage = Join-Path $StageRoot "rn_pluginonly"
    $XoAllInOneStage = Join-Path $StageRoot "xo_allinone"
    $XoPluginOnlyStage = Join-Path $StageRoot "xo_pluginonly"
    $OtAllInOneStage = Join-Path $StageRoot "ot_allinone"
    $OtPluginOnlyStage = Join-Path $StageRoot "ot_pluginonly"

    $ReleaseDir = Join-Path $RepoRoot "Release"
    New-Item -ItemType Directory -Force -Path $ReleaseDir | Out-Null

    try {
        # Extract verbatim BepInEx 5.4.23.6 into PayloadStage, AllInOneStage, BbAllInOneStage, RnAllInOneStage & XoAllInOneStage
        [System.IO.Compression.ZipFile]::ExtractToDirectory($VendorZip, $PayloadStage)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($VendorZip, $AllInOneStage)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($VendorZip, $BbAllInOneStage)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($VendorZip, $RnAllInOneStage)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($VendorZip, $XoAllInOneStage)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($VendorZip, $OtAllInOneStage)

        foreach ($dir in @($PayloadStage, $AllInOneStage, $PluginOnlyStage)) {
            $pDir = Join-Path $dir "BepInEx\plugins"
            New-Item -ItemType Directory -Force -Path $pDir | Out-Null
            Copy-Item -Path $ModDllPath -Destination (Join-Path $pDir "RegimentsTacticalOrders.dll") -Force
        }

        # Bundle all 4 optional companion DLLs inside Setup.exe payload.zip for checkbox selection
        $PayloadPluginsDir = Join-Path $PayloadStage "BepInEx\plugins"
        Copy-Item -Path $BlackBoxDllPath -Destination (Join-Path $PayloadPluginsDir "Regiments.BlackBoxTacView.dll") -Force
        Copy-Item -Path $RadioNetDllPath -Destination (Join-Path $PayloadPluginsDir "Regiments.RedStormRadioNet.dll") -Force
        Copy-Item -Path $XoDoctrineDllPath -Destination (Join-Path $PayloadPluginsDir "Regiments.XODoctrineAI.dll") -Force
        Copy-Item -Path $TheaterDllPath -Destination (Join-Path $PayloadPluginsDir "Regiments.OperationalTheater.dll") -Force

        foreach ($dir in @($BbAllInOneStage, $BbPluginOnlyStage)) {
            $pDir = Join-Path $dir "BepInEx\plugins"
            New-Item -ItemType Directory -Force -Path $pDir | Out-Null
            Copy-Item -Path $BlackBoxDllPath -Destination (Join-Path $pDir "Regiments.BlackBoxTacView.dll") -Force
        }

        foreach ($dir in @($RnAllInOneStage, $RnPluginOnlyStage)) {
            $pDir = Join-Path $dir "BepInEx\plugins"
            New-Item -ItemType Directory -Force -Path $pDir | Out-Null
            Copy-Item -Path $RadioNetDllPath -Destination (Join-Path $pDir "Regiments.RedStormRadioNet.dll") -Force
        }

        # Include synthesized Cold War VHF voice packs if generated under build/radio_vo/packs/
        $RadioVoPacksSource = Join-Path $RepoRoot "build\radio_vo\packs"
        $HasVoicePack = (Test-Path $RadioVoPacksSource) -and (@(Get-ChildItem -Path $RadioVoPacksSource -Recurse -File -Filter "*.ogg" -ErrorAction SilentlyContinue).Count -gt 0)
        $RnVoicePackStage = Join-Path $StageRoot "rn_voicepack"
        $RnVoicePackZip = Join-Path $ReleaseDir "RegimentsRedStormRadioNet_v${RadioNetVersion}_VoicePack.zip"
        if ($HasVoicePack) {
            $rnAllPacksDst = Join-Path $RnAllInOneStage "BepInEx\plugins\RedStormRadioNet\packs"
            New-Item -ItemType Directory -Force -Path $rnAllPacksDst | Out-Null
            Copy-Item -Path (Join-Path $RadioVoPacksSource "*") -Destination $rnAllPacksDst -Recurse -Force

            $rnVpPacksDst = Join-Path $RnVoicePackStage "BepInEx\plugins\RedStormRadioNet\packs"
            New-Item -ItemType Directory -Force -Path $rnVpPacksDst | Out-Null
            Copy-Item -Path (Join-Path $RadioVoPacksSource "*") -Destination $rnVpPacksDst -Recurse -Force
        }

        foreach ($dir in @($XoAllInOneStage, $XoPluginOnlyStage)) {
            $pDir = Join-Path $dir "BepInEx\plugins"
            New-Item -ItemType Directory -Force -Path $pDir | Out-Null
            Copy-Item -Path $XoDoctrineDllPath -Destination (Join-Path $pDir "Regiments.XODoctrineAI.dll") -Force
        }

        foreach ($dir in @($OtAllInOneStage, $OtPluginOnlyStage)) {
            $pDir = Join-Path $dir "BepInEx\plugins"
            New-Item -ItemType Directory -Force -Path $pDir | Out-Null
            Copy-Item -Path $TheaterDllPath -Destination (Join-Path $pDir "Regiments.OperationalTheater.dll") -Force
        }

        # Embedded payload gets license beside plugin DLL
        Copy-Item -Path (Join-Path $RepoRoot "THIRD_PARTY_LICENSES.txt") `
                  -Destination (Join-Path $PayloadStage "BepInEx\plugins\RegimentsTacticalOrders.THIRD_PARTY_LICENSES.txt") -Force

        # Zip distributions get README.md, LICENSE, and THIRD_PARTY_LICENSES.txt at archive root
        foreach ($zipStage in @($AllInOneStage, $PluginOnlyStage, $BbAllInOneStage, $BbPluginOnlyStage, $RnAllInOneStage, $RnPluginOnlyStage, $XoAllInOneStage, $XoPluginOnlyStage, $OtAllInOneStage, $OtPluginOnlyStage)) {
            Copy-Item -Path (Join-Path $RepoRoot "README.md") -Destination (Join-Path $zipStage "README.md") -Force
            Copy-Item -Path (Join-Path $RepoRoot "LICENSE") -Destination (Join-Path $zipStage "LICENSE.txt") -Force
            Copy-Item -Path (Join-Path $RepoRoot "THIRD_PARTY_LICENSES.txt") -Destination (Join-Path $zipStage "THIRD_PARTY_LICENSES.txt") -Force
        }

        $InstallerObjDir = Join-Path $RepoRoot "installer\obj"
        New-Item -ItemType Directory -Force -Path $InstallerObjDir | Out-Null
        $PayloadZipPath = Join-Path $InstallerObjDir "payload.zip"
        $AppIconPath = Join-Path $InstallerObjDir "tactical.ico"

        New-NormalizedZip -SourceDir $PayloadStage -DestinationZip $PayloadZipPath -CompressionLevel ([System.IO.Compression.CompressionLevel]::NoCompression)
        New-TacticalIconFile -OutIcoPath $AppIconPath

        $AllInOneZip = Join-Path $ReleaseDir "RegimentsTacticalOrders_v${Version}_AllInOne.zip"
        $PluginOnlyZip = Join-Path $ReleaseDir "RegimentsTacticalOrders_v${Version}_PluginOnly.zip"
        $SetupExe = Join-Path $ReleaseDir "RegimentsTacticalOrders_v${Version}_Setup.exe"
        $BbAllInOneZip = Join-Path $ReleaseDir "RegimentsBlackBoxTacView_v${BlackBoxVersion}_AllInOne.zip"
        $BbPluginOnlyZip = Join-Path $ReleaseDir "RegimentsBlackBoxTacView_v${BlackBoxVersion}_PluginOnly.zip"
        $RnAllInOneZip = Join-Path $ReleaseDir "RegimentsRedStormRadioNet_v${RadioNetVersion}_AllInOne.zip"
        $RnPluginOnlyZip = Join-Path $ReleaseDir "RegimentsRedStormRadioNet_v${RadioNetVersion}_PluginOnly.zip"
        $XoAllInOneZip = Join-Path $ReleaseDir "RegimentsXODoctrineAI_v${XoDoctrineVersion}_AllInOne.zip"
        $XoPluginOnlyZip = Join-Path $ReleaseDir "RegimentsXODoctrineAI_v${XoDoctrineVersion}_PluginOnly.zip"
        $OtAllInOneZip = Join-Path $ReleaseDir "RegimentsOperationalTheater_v${TheaterVersion}_AllInOne.zip"
        $OtPluginOnlyZip = Join-Path $ReleaseDir "RegimentsOperationalTheater_v${TheaterVersion}_PluginOnly.zip"

        New-NormalizedZip -SourceDir $AllInOneStage -DestinationZip $AllInOneZip
        New-NormalizedZip -SourceDir $PluginOnlyStage -DestinationZip $PluginOnlyZip
        New-NormalizedZip -SourceDir $BbAllInOneStage -DestinationZip $BbAllInOneZip
        New-NormalizedZip -SourceDir $BbPluginOnlyStage -DestinationZip $BbPluginOnlyZip
        New-NormalizedZip -SourceDir $RnAllInOneStage -DestinationZip $RnAllInOneZip
        New-NormalizedZip -SourceDir $RnPluginOnlyStage -DestinationZip $RnPluginOnlyZip
        New-NormalizedZip -SourceDir $XoAllInOneStage -DestinationZip $XoAllInOneZip
        New-NormalizedZip -SourceDir $XoPluginOnlyStage -DestinationZip $XoPluginOnlyZip
        New-NormalizedZip -SourceDir $OtAllInOneStage -DestinationZip $OtAllInOneZip
        New-NormalizedZip -SourceDir $OtPluginOnlyStage -DestinationZip $OtPluginOnlyZip
        if ($HasVoicePack) {
            New-NormalizedZip -SourceDir $RnVoicePackStage -DestinationZip $RnVoicePackZip
        } elseif (Test-Path $RnVoicePackZip) {
            Remove-Item $RnVoicePackZip -Force
        }

        # 6. Build standalone Setup.exe with embedded payload.zip + custom icon
        Write-Host "[6/8] Building standalone Setup.exe (Option A)..." -ForegroundColor Cyan
        & dotnet build (Join-Path $RepoRoot "installer\RegimentsTacticalOrders.Installer.csproj") `
            -c Release `
            -p:PayloadZipPath="$PayloadZipPath" `
            -p:AppIconPath="$AppIconPath" `
            --no-incremental `
            --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { throw "Setup.exe build failed." }

        $BuiltSetupExe = Join-Path $RepoRoot "installer\bin\Release\net472\RegimentsTacticalOrders_Setup.exe"
        Copy-Item -Path $BuiltSetupExe -Destination $SetupExe -Force

        # Verify Setup.exe PE FileVersion matches Directory.Build.props Version
        $setupPeVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($SetupExe).FileVersion
        if ($setupPeVer -notlike "$Version*") {
            throw "Setup.exe PE FileVersion ($setupPeVer) does not match Directory.Build.props version ($Version)."
        }

        # Remove legacy pre-packaging zip if present
        $LegacyZip = Join-Path $ReleaseDir "RegimentsTacticalOrders_v${Version}.zip"
        if (Test-Path $LegacyZip) { Remove-Item $LegacyZip -Force }

        # 7. Generate SHA256SUMS.txt & release_notes_v<Version>.md
        Write-Host "[7/8] Generating SHA256SUMS.txt and GitHub release notes..." -ForegroundColor Cyan
        $Artifacts = @($SetupExe, $AllInOneZip, $PluginOnlyZip, $BbAllInOneZip, $BbPluginOnlyZip, $RnAllInOneZip, $RnPluginOnlyZip, $XoAllInOneZip, $XoPluginOnlyZip, $OtAllInOneZip, $OtPluginOnlyZip)
        if ($HasVoicePack) { $Artifacts += $RnVoicePackZip }
        $ShaLines = foreach ($art in $Artifacts) {
            $h = (Get-FileHash -Path $art -Algorithm SHA256).Hash.ToLowerInvariant()
            $n = Split-Path -Leaf $art
            "$h  $n"
        }
        $ShaFile = Join-Path $ReleaseDir "SHA256SUMS.txt"
        [System.IO.File]::WriteAllLines($ShaFile, $ShaLines, (New-Object System.Text.UTF8Encoding($false)))

        $SetupHash = (Get-FileHash -Path $SetupExe -Algorithm SHA256).Hash.ToLowerInvariant()
        $AllInOneHash = (Get-FileHash -Path $AllInOneZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $PluginOnlyHash = (Get-FileHash -Path $PluginOnlyZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $BbAllInOneHash = (Get-FileHash -Path $BbAllInOneZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $BbPluginOnlyHash = (Get-FileHash -Path $BbPluginOnlyZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $RnAllInOneHash = (Get-FileHash -Path $RnAllInOneZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $RnPluginOnlyHash = (Get-FileHash -Path $RnPluginOnlyZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $XoAllInOneHash = (Get-FileHash -Path $XoAllInOneZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $XoPluginOnlyHash = (Get-FileHash -Path $XoPluginOnlyZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $OtAllInOneHash = (Get-FileHash -Path $OtAllInOneZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $OtPluginOnlyHash = (Get-FileHash -Path $OtPluginOnlyZip -Algorithm SHA256).Hash.ToLowerInvariant()

        $ReleaseNotesPath = Join-Path $ReleaseDir "release_notes_v${Version}.md"
        $ReleaseNotesTemplate = @'
## Regiments Tactical Orders `v__VERSION__` (AirLand Battle) & Winds-of-Change Mod Suite

### Pick How You Want to Install (No Mod Manager or Separate BepInEx Download Needed!)

1. **Option A — 1-Click Windows Installer & Uninstaller *(Easiest)***
   - Download **`RegimentsTacticalOrders_v__VERSION___Setup.exe`** and run it.
   - *(If Windows SmartScreen appears on the unsigned open-source `.exe`, click **More info -> Run anyway**—or use Option B's `.zip` below!)*
   - Setup auto-detects your Steam or GOG *Regiments* folder across all drives and sets up everything in one click. Run it again anytime to **Update** or **Uninstall** cleanly.

2. **Option B — Single All-in-One `.zip` *(No `.exe` / Manual / Steam Deck)***
   - Download **`RegimentsTacticalOrders_v__VERSION___AllInOne.zip`** and extract its contents directly into your `Regiments` game folder (the folder containing `Regiments.exe`).
   - `BepInEx 5.4.23.6 (x64)` is already bundled inside—just launch **Regiments** and play!
   - **Steam Deck / Linux Proton:** Add `WINEDLLOVERRIDES="winhttp=n,b" %command%` to *Regiments -> Properties -> Launch Options*.

3. **Existing BepInEx Users (Update Only):**
   - Download **`RegimentsTacticalOrders_v__VERSION___PluginOnly.zip`** and extract into `Regiments\`.

---

### Quick In-Game Controls — `RegimentsTacticalOrders v__VERSION__` (AirLand Battle)
- **`N` (or Right-Click Unload Button):** **Helicopter Air-Assault NOE Insertion** — plots a treetop nap-of-the-earth route around spotted AA kill-zones to a defilade LZ, supports optional smoke-bloom sync, hot-aborts on surprise AA (`>=45%` suppression), auto-launches dismounted infantry onto the objective, and splices masked NOE egress into `HeloRetreatCommand`.
- **`;` (Semicolon):** **300m Road-March Convoy & Under-Actual-Fire Scatter** — spaces multi-platoon columns at `300m` intervals along leader breadcrumbs and triggers immediate `+/-135m` off-road flank scatter facing incoming fire on real hits or `underFireStatus`.
- **`M` (Toggle / `Alt` on Illumination TacAid):** **Night / Fog / Flare-Aware 3D Vision Contours & Backlight Flare Aim-Snap** — attenuates dark vision, expands backlit sight into active flare pools, and offsets Illumination flares `~200m` behind spotted enemies while protecting friendly stealth.
- **`Y` (Dedicated AA Batteries):** **AA No-Escape Ambush Discipline (`78%` WEZ / `105%` Re-Hold)** — automatically holds fire on pure SHORAD/SPAAG/SAM selections until hostile aircraft/helicopters enter the no-escape envelope (or ground threats close within `900m`).
- **`U` (Tap / Hold):** Cycle NATO Tactical Vision & Threat Map (`Off -> Friendly Blind Spots -> Enemy Kill-Zones -> Combined Map`), or **Hold `U`** while Off to momentarily peek.
- **`Shift + U` / `F8` / Right-Click Overlay Button:** Live Visual, Style & Tactical UX Options Panel (`Subtle`, `Bold NATO`, `Lines+Ticks`, `Soft Wash`) + live Keybinds tab & native `Esc -> Settings -> Controls` integration.
- **`G` / `J` (or Right-Click `G` Button):** **Spot & Pull Back (`G`)** or **Masked Move (`J`)** dead-ground/forest route plotter around spotted enemy kill-zones (`Alt+Click` = Attack-Move).
- **`Y` / `H` / `Alt + Y` (or Right-Click `Y` Button):** **Shoot & Scoot (`Y`)** for combat units; **Fire & Displace (`Y`)** auto-scoot toggle for indirect artillery; **Multi-Platoon Bounding Overwatch (`H` / `Alt+Y` / Right-Click `Y`)** for `2+` combat platoons.
- **`Alt + Click` (while plotting `Y` or `G`):** Snap destination to the exact Hull-Down Military Firing Crest.
- **`L` (or `Alt` with Attack-Move near active strike ring):** **Time-on-Target (TOT) Sync** — holds assault units in cover to hit Smoke bloom (`T_impact + 4s`) or cross the HE Blast Safe Line after friendly shells finish (`T_salvoEnd + 2s`).
- **`K` (or Right-Click Retreat Button):** **Resupply & Return** — saves frontline post, safely disengages to nearest active on-map `RefitZone`, tracks moving Supply Trucks, and pops a 1-click Return Pill when refitted.
- **`[` / `]` / `\` & `` ` `` (Tilde):** Tactical Slow-Mo (`0.50x` / `0.75x`, `\` 1-key toggle) and clickable **Off-Screen Crisis Alert Pills**.
- **Click / `Alt+Hover` Enemy, Passive Recon & `C` (LOS Tool):** Single-enemy 3D Gun/ATGM/AA threat envelopes + range-delta badge, unspotted Counter-Battery CEP ellipses & `1,600m` ATGM bearing wedges, and selected unit ranges carried onto `C`.

---

### Standalone Companion Mods — Winds-of-Change Suite (100% Binary-Independent)
Each companion mod can be installed independently (either `AllInOne.zip` with BepInEx bundled, or `PluginOnly.zip` into an existing `BepInEx\plugins\` folder):

1. **`RegimentsBlackBoxTacView` (`v__BB_VERSION__`) — `F7` 3D Black-Box TacView & `Shift+F7` 1989 VHS Newsreel**
   - 10 Hz chunked `.rbb` tactical battle recorder, mid-battle FoW-safe & post-battle two-sided 3D timeline scrubber, ballistic arc replay, and automated 1989 VHS combat highlight reel.
2. **`RegimentsRedStormRadioNet` (`v__RN_VERSION__`) — `F9` VHF Radio Net Settings & `Shift+F9` Instant Mute**
   - 11-nationality Cold War brevity radio net with anti-fatigue priority scheduler (`4.5s` silence gap, `25s` cooldown), 60 Hz SmoothStep music/ambience ducking, green-phosphor VHF Comms Ticker, and optional external voice pack streaming (`BepInEx/plugins/RedStormRadioNet/packs/`).
3. **`RegimentsXODoctrineAI` (`v__XO_VERSION__`) — `F6` Flank Screen & Survive SOP + `Shift+F6` Enemy SkitterAI Doctrine**
   - Hands-free FoW-safe flank screen SOP (3D 120-degree teal forward arcs, auto-smoke & `180m` defilade reverse, sole cap-zone hold guard, instant detach on manual orders) plus toggleable **Soviet Deep Battle** / **NATO Active Defense** / **Vanilla** enemy AI doctrines.
4. **`RegimentsOperationalTheater` (`v__OT_VERSION__`) — `Tab` (War Paths Menu) 1989 Operational Theater Map**
   - 18-sector connected Autobahn theater map for War Paths (ProcOp) campaigns, biome-synced phase sectors, anti-snowball 1-card battle modifiers (`0.80x–1.20x` supply), and persistent 11-nationality platoon commander dossiers in non-invasive sidecar JSON saves.

---

### SHA-256 Checksums
| File | SHA-256 |
|---|---|
| `RegimentsTacticalOrders_v__VERSION___Setup.exe` | `__SETUP_HASH__` |
| `RegimentsTacticalOrders_v__VERSION___AllInOne.zip` | `__ALLINONE_HASH__` |
| `RegimentsTacticalOrders_v__VERSION___PluginOnly.zip` | `__PLUGINONLY_HASH__` |
| `RegimentsBlackBoxTacView_v__BB_VERSION___AllInOne.zip` | `__BB_ALLINONE_HASH__` |
| `RegimentsBlackBoxTacView_v__BB_VERSION___PluginOnly.zip` | `__BB_PLUGINONLY_HASH__` |
| `RegimentsRedStormRadioNet_v__RN_VERSION___AllInOne.zip` | `__RN_ALLINONE_HASH__` |
| `RegimentsRedStormRadioNet_v__RN_VERSION___PluginOnly.zip` | `__RN_PLUGINONLY_HASH__` |
| `RegimentsXODoctrineAI_v__XO_VERSION___AllInOne.zip` | `__XO_ALLINONE_HASH__` |
| `RegimentsXODoctrineAI_v__XO_VERSION___PluginOnly.zip` | `__XO_PLUGINONLY_HASH__` |
| `RegimentsOperationalTheater_v__OT_VERSION___AllInOne.zip` | `__OT_ALLINONE_HASH__` |
| `RegimentsOperationalTheater_v__OT_VERSION___PluginOnly.zip` | `__OT_PLUGINONLY_HASH__` |
'@
        $ReleaseNotes = $ReleaseNotesTemplate.
            Replace('__VERSION__', $Version).
            Replace('__BB_VERSION__', $BlackBoxVersion).
            Replace('__RN_VERSION__', $RadioNetVersion).
            Replace('__XO_VERSION__', $XoDoctrineVersion).
            Replace('__OT_VERSION__', $TheaterVersion).
            Replace('__SETUP_HASH__', $SetupHash).
            Replace('__ALLINONE_HASH__', $AllInOneHash).
            Replace('__PLUGINONLY_HASH__', $PluginOnlyHash).
            Replace('__BB_ALLINONE_HASH__', $BbAllInOneHash).
            Replace('__BB_PLUGINONLY_HASH__', $BbPluginOnlyHash).
            Replace('__RN_ALLINONE_HASH__', $RnAllInOneHash).
            Replace('__RN_PLUGINONLY_HASH__', $RnPluginOnlyHash).
            Replace('__XO_ALLINONE_HASH__', $XoAllInOneHash).
            Replace('__XO_PLUGINONLY_HASH__', $XoPluginOnlyHash).
            Replace('__OT_ALLINONE_HASH__', $OtAllInOneHash).
            Replace('__OT_PLUGINONLY_HASH__', $OtPluginOnlyHash)
        [System.IO.File]::WriteAllText($ReleaseNotesPath, $ReleaseNotes, (New-Object System.Text.UTF8Encoding($false)))

        # 8. End-to-End Binary Smoke Verification
        Write-Host "[8/8] Running end-to-end smoke verification on built Setup.exe and zip archives..." -ForegroundColor Cyan

        function Invoke-SetupCli {
            param([string]$ExePath, [string]$Arguments)
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $ExePath
            $psi.Arguments = $Arguments
            $psi.UseShellExecute = $false
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $proc = [System.Diagnostics.Process]::Start($psi)
            $stdOut = $proc.StandardOutput.ReadToEnd()
            $stdErr = $proc.StandardError.ReadToEnd()
            $proc.WaitForExit()
            return [PSCustomObject]@{
                ExitCode = $proc.ExitCode
                Output   = ($stdOut + "`n" + $stdErr).Trim()
            }
        }

        $SmokeDir = Join-Path $StageRoot "mock_regiments\Regiments"
        New-Item -ItemType Directory -Force -Path (Join-Path $SmokeDir "Regiments_Data\Managed") | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $SmokeDir "Regiments.exe"), "MZ-MOCK")
        [System.IO.File]::WriteAllText((Join-Path $SmokeDir "Regiments_Data\Managed\MainAssembly.dll"), "MZ-MOCK")

        $installRun = Invoke-SetupCli -ExePath $SetupExe -Arguments "--install --dir `"$SmokeDir`""
        if ($installRun.ExitCode -ne 0) { throw "Smoke test --install failed ($($installRun.ExitCode)): $($installRun.Output)" }

        foreach ($relReq in @("winhttp.dll", "doorstop_config.ini", "BepInEx\core\BepInEx.dll", "BepInEx\plugins\RegimentsTacticalOrders.dll")) {
            if (-not (Test-Path (Join-Path $SmokeDir $relReq))) {
                throw "Smoke test missing expected installed file: $relReq"
            }
        }

        $statusRun = Invoke-SetupCli -ExePath $SetupExe -Arguments "--status --dir `"$SmokeDir`""
        if ($statusRun.ExitCode -ne 0 -or $statusRun.Output -notmatch "ModVersion:\s*$([regex]::Escape($Version))") {
            throw "Smoke test --status did not report ModVersion $Version. Output:`n$($statusRun.Output)"
        }

        # Verify shared-BepInEx protection when another mod exists
        $OtherPlugin = Join-Path $SmokeDir "BepInEx\plugins\OtherMod\OtherMod.dll"
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OtherPlugin) | Out-Null
        [System.IO.File]::WriteAllText($OtherPlugin, "MZ-OTHER")
        $sharedUninstallRun = Invoke-SetupCli -ExePath $SetupExe -Arguments "--uninstall --dir `"$SmokeDir`""
        if ($sharedUninstallRun.ExitCode -ne 0) { throw "Smoke test shared --uninstall failed: $($sharedUninstallRun.Output)" }
        if (Test-Path (Join-Path $SmokeDir "BepInEx\plugins\RegimentsTacticalOrders.dll")) { throw "Mod DLL remained after shared uninstall." }
        if (-not (Test-Path $OtherPlugin) -or -not (Test-Path (Join-Path $SmokeDir "winhttp.dll"))) {
            throw "Shared BepInEx or OtherMod.dll was unexpectedly deleted."
        }

        # Reinstall, remove OtherMod, and verify full clean return to vanilla
        Remove-Item (Split-Path -Parent $OtherPlugin) -Recurse -Force
        $reinstallRun = Invoke-SetupCli -ExePath $SetupExe -Arguments "--install --dir `"$SmokeDir`""
        if ($reinstallRun.ExitCode -ne 0) { throw "Smoke test reinstall failed: $($reinstallRun.Output)" }
        $cleanUninstallRun = Invoke-SetupCli -ExePath $SetupExe -Arguments "--uninstall --remove-config --dir `"$SmokeDir`""
        if ($cleanUninstallRun.ExitCode -ne 0) { throw "Smoke test clean --uninstall failed: $($cleanUninstallRun.Output)" }
        foreach ($leftover in @("winhttp.dll", "doorstop_config.ini", ".doorstop_version", "changelog.txt", "BepInEx")) {
            if (Test-Path (Join-Path $SmokeDir $leftover)) {
                throw "Clean uninstall left '$leftover' behind in mock game root."
            }
        }

        # Verify release notes markdown has no escaped control characters (e.g. 0x0B vertical tab) and preserves backticks
        $rnText = [System.IO.File]::ReadAllText($ReleaseNotesPath)
        if ($rnText.IndexOf([char]0x0B) -ge 0 -or $rnText -notmatch "``v$([regex]::Escape($Version))``") {
            throw "Release notes markdown formatting validation failed in $ReleaseNotesPath"
        }

        # Verify POSIX forward slashes and required entries in AllInOne.zip
        $zCheck = [System.IO.Compression.ZipFile]::OpenRead($AllInOneZip)
        try {
            $entryNames = @($zCheck.Entries | ForEach-Object { $_.FullName })
            foreach ($backslashed in ($entryNames | Where-Object { $_ -match '\\' })) {
                throw "Found Windows backslash in zip entry '$backslashed' (breaks Linux/Steam Deck unzip)."
            }
            foreach ($expectedEntry in @(
                "winhttp.dll",
                "doorstop_config.ini",
                "BepInEx/core/BepInEx.dll",
                "BepInEx/plugins/RegimentsTacticalOrders.dll",
                "README.md",
                "LICENSE.txt",
                "THIRD_PARTY_LICENSES.txt"
            )) {
                if ($entryNames -notcontains $expectedEntry) {
                    throw "AllInOne.zip is missing required entry: $expectedEntry"
                }
            }
        } finally {
            $zCheck.Dispose()
        }

        # Verify POSIX forward slashes and required entries in RegimentsBlackBoxTacView archives
        foreach ($bbZip in @($BbPluginOnlyZip, $BbAllInOneZip)) {
            $bbCheck = [System.IO.Compression.ZipFile]::OpenRead($bbZip)
            try {
                $bbEntries = @($bbCheck.Entries | ForEach-Object { $_.FullName })
                foreach ($backslashed in ($bbEntries | Where-Object { $_ -match '\\' })) {
                    throw "Found Windows backslash in zip entry '$backslashed' inside $(Split-Path -Leaf $bbZip)."
                }
                foreach ($req in @("BepInEx/plugins/Regiments.BlackBoxTacView.dll", "README.md", "LICENSE.txt", "THIRD_PARTY_LICENSES.txt")) {
                    if ($bbEntries -notcontains $req) {
                        throw "$(Split-Path -Leaf $bbZip) is missing required entry: $req"
                    }
                }
            } finally {
                $bbCheck.Dispose()
            }
        }

        # Verify POSIX forward slashes and required entries in RegimentsRedStormRadioNet archives
        foreach ($rnZip in @($RnPluginOnlyZip, $RnAllInOneZip)) {
            $rnCheck = [System.IO.Compression.ZipFile]::OpenRead($rnZip)
            try {
                $rnEntries = @($rnCheck.Entries | ForEach-Object { $_.FullName })
                foreach ($backslashed in ($rnEntries | Where-Object { $_ -match '\\' })) {
                    throw "Found Windows backslash in zip entry '$backslashed' inside $(Split-Path -Leaf $rnZip)."
                }
                foreach ($req in @("BepInEx/plugins/Regiments.RedStormRadioNet.dll", "README.md", "LICENSE.txt", "THIRD_PARTY_LICENSES.txt")) {
                    if ($rnEntries -notcontains $req) {
                        throw "$(Split-Path -Leaf $rnZip) is missing required entry: $req"
                    }
                }
            } finally {
                $rnCheck.Dispose()
            }
        }

        # Verify POSIX forward slashes and required entries in RegimentsXODoctrineAI archives
        foreach ($xoZip in @($XoPluginOnlyZip, $XoAllInOneZip)) {
            $xoCheck = [System.IO.Compression.ZipFile]::OpenRead($xoZip)
            try {
                $xoEntries = @($xoCheck.Entries | ForEach-Object { $_.FullName })
                foreach ($backslashed in ($xoEntries | Where-Object { $_ -match '\\' })) {
                    throw "Found Windows backslash in zip entry '$backslashed' inside $(Split-Path -Leaf $xoZip)."
                }
                foreach ($req in @("BepInEx/plugins/Regiments.XODoctrineAI.dll", "README.md", "LICENSE.txt", "THIRD_PARTY_LICENSES.txt")) {
                    if ($xoEntries -notcontains $req) {
                        throw "$(Split-Path -Leaf $xoZip) is missing required entry: $req"
                    }
                }
            } finally {
                $xoCheck.Dispose()
            }
        }

        # Verify POSIX forward slashes and required entries in RegimentsOperationalTheater archives
        foreach ($otZip in @($OtPluginOnlyZip, $OtAllInOneZip)) {
            $otCheck = [System.IO.Compression.ZipFile]::OpenRead($otZip)
            try {
                $otEntries = @($otCheck.Entries | ForEach-Object { $_.FullName })
                foreach ($backslashed in ($otEntries | Where-Object { $_ -match '\\' })) {
                    throw "Found Windows backslash in zip entry '$backslashed' inside $(Split-Path -Leaf $otZip)."
                }
                foreach ($req in @("BepInEx/plugins/Regiments.OperationalTheater.dll", "README.md", "LICENSE.txt", "THIRD_PARTY_LICENSES.txt")) {
                    if ($otEntries -notcontains $req) {
                        throw "$(Split-Path -Leaf $otZip) is missing required entry: $req"
                    }
                }
            } finally {
                $otCheck.Dispose()
            }
        }

        Write-Host ""
        Write-Host "Release build & verification SUCCEEDED!" -ForegroundColor Green
        Get-ChildItem $ReleaseDir | Select-Object Name, @{Name="SizeKB";Expression={[math]::Round($_.Length / 1KB, 1)}} | Format-Table -AutoSize
    }
    finally {
        if (Test-Path $StageRoot) {
            Remove-Item $StageRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
finally {
    Pop-Location
}
