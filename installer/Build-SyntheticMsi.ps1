param(
    [string]$Configuration = "Release",
    [string]$StagingRoot = "",
    [string]$RunId = "msi",
    [string]$SyntheticVersion = "",
    [switch]$SkipVerify,
    [switch]$Sign,
    [string]$SignCommand = "",
    [switch]$BuildWebViewer,
    [string]$WebViewerDir = ""
)

$ErrorActionPreference = "Stop"

# Clear inherited MSBuildSdksPath from older host tooling so .NET 10 SDK resolves its own SDKs
Remove-Item Env:MSBuildSdksPath -ErrorAction SilentlyContinue
Remove-Item Env:MSBuildExtensionsPath -ErrorAction SilentlyContinue

$repoRoot = Split-Path -Parent $PSScriptRoot
$installerProj = Join-Path $PSScriptRoot "Synthetic.Installer\Synthetic.Installer.wixproj"
$verifyScript = Join-Path $PSScriptRoot "Verify-SyntheticMsi.ps1"
$buildWebViewerScript = Join-Path $repoRoot "build\Build-WebViewer.ps1"

if ([string]::IsNullOrWhiteSpace($StagingRoot)) {
    $StagingRoot = Join-Path ([System.IO.Path]::GetTempPath()) "SyntheticInstallerStaging"
}
$StagingRoot = [System.IO.Path]::GetFullPath($StagingRoot)
$harvestRoot = Join-Path $StagingRoot "harvest"

if (Test-Path -LiteralPath $harvestRoot) {
    $removed = $false
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            Remove-Item -LiteralPath $harvestRoot -Recurse -Force -ErrorAction Stop
            $removed = $true
            break
        }
        catch {
            if ($attempt -lt 4) {
                Start-Sleep -Milliseconds 500
            }
        }
    }
    if (-not $removed -and (Test-Path -LiteralPath $harvestRoot)) {
        $fallbackName = "harvest-" + [Guid]::NewGuid().ToString("N").Substring(0, 8)
        Write-Warning "Could not remove locked harvest directory '$harvestRoot'; falling back to '$fallbackName'."
        $harvestRoot = Join-Path $StagingRoot $fallbackName
    }
}
New-Item -ItemType Directory -Path $harvestRoot -Force | Out-Null

$dotnetExe = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
if (-not (Test-Path $dotnetExe)) {
    $dotnetExe = "dotnet"
}

$years = @("2023", "2024", "2025", "2026", "2027")

$prevSignEnabled = $env:SyntheticSignEnabled
$prevSignCommand = $env:SyntheticSignCommand
try {
if ($Sign) {
    $env:SyntheticSignEnabled = "true"
    if (-not [string]::IsNullOrWhiteSpace($SignCommand)) {
        $env:SyntheticSignCommand = $SignCommand
    }
}

foreach ($year in $years) {
    $projPath = Join-Path $repoRoot "src\Synthetic$year\Synthetic$year.csproj"
    Write-Host "Staging Release build for Revit $year..." -ForegroundColor Cyan

    $buildArgs = @(
        "build",
        $projPath,
        "-c", $Configuration,
        "-p:Platform=x64",
        "-p:SyntheticIsolatedBuildRoot=$StagingRoot",
        "-p:SyntheticRunId=$RunId",
        "-p:SkipDeployAddin=true",
        "-p:IncludeLocalFirmSettings=false",
        "--nologo",
        "-v:q"
    )
    if (-not [string]::IsNullOrWhiteSpace($SyntheticVersion)) {
        $buildArgs += "-p:SyntheticVersion=$SyntheticVersion"
    }

    & $dotnetExe @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Staging build failed for Synthetic$year with exit code $LASTEXITCODE."
    }

    $bootstrapBinDir = Join-Path $StagingRoot "bin\Synthetic.Bootstrap${year}_$RunId"
    $payloadBinDir = Join-Path $StagingRoot "bin\Synthetic${year}_$RunId"

    $yearHarvestDir = Join-Path $harvestRoot $year
    $addinHarvestDir = Join-Path $yearHarvestDir "Addin"
    $bootstrapHarvestDir = Join-Path $yearHarvestDir "Bootstrap"
    $payloadHarvestDir = Join-Path $yearHarvestDir "Payload"

    New-Item -ItemType Directory -Path $addinHarvestDir, $bootstrapHarvestDir, $payloadHarvestDir -Force | Out-Null

    # 1. Copy .addin manifest
    $addinSrc = Join-Path $payloadBinDir "Synthetic$year.addin"
    if (-not (Test-Path -LiteralPath $addinSrc)) {
        throw "Expected .addin manifest not found at '$addinSrc'."
    }
    Copy-Item -LiteralPath $addinSrc -Destination (Join-Path $addinHarvestDir "Synthetic$year.addin") -Force

    # 2. Copy Bootstrap/v1 year-scoped binaries (exclude .pdb)
    $bootstrapDll = Join-Path $bootstrapBinDir "Synthetic.Bootstrap$year.dll"
    if (-not (Test-Path -LiteralPath $bootstrapDll)) {
        throw "Expected bootstrap DLL not found at '$bootstrapDll'."
    }
    Copy-Item -LiteralPath $bootstrapDll -Destination (Join-Path $bootstrapHarvestDir "Synthetic.Bootstrap$year.dll") -Force

    $bootstrapDeps = Join-Path $bootstrapBinDir "Synthetic.Bootstrap$year.deps.json"
    if (Test-Path -LiteralPath $bootstrapDeps) {
        Copy-Item -LiteralPath $bootstrapDeps -Destination (Join-Path $bootstrapHarvestDir "Synthetic.Bootstrap$year.deps.json") -Force
    }

    # 3. Copy Payload/<Year> excluding *.addin, *.pdb, *.xml
    Get-ChildItem -LiteralPath $payloadBinDir -Recurse -File | ForEach-Object {
        $ext = $_.Extension.ToLowerInvariant()
        if ($ext -in @(".addin", ".pdb", ".xml")) {
            return
        }
        $relPath = $_.FullName.Substring($payloadBinDir.Length).TrimStart('\', '/')
        $destPath = Join-Path $payloadHarvestDir $relPath
        $destDir = Split-Path -Parent $destPath
        if (-not (Test-Path -LiteralPath $destDir)) {
            New-Item -ItemType Directory -Path $destDir -Force | Out-Null
        }
        Copy-Item -LiteralPath $_.FullName -Destination $destPath -Force
    }
}

$sharedViewerProgramDataHarvestDir = Join-Path $harvestRoot "SharedProgramData\3DTilesViewer"
$sharedViewerProgramFilesHarvestDir = Join-Path $harvestRoot "SharedProgramFiles\3DTilesViewer"
if ($BuildWebViewer) {
    if (-not (Test-Path -LiteralPath $buildWebViewerScript)) {
        throw "Build-WebViewer.ps1 not found at '$buildWebViewerScript'."
    }
    Write-Host "Building and staging 3D Tiles web viewer via Build-WebViewer.ps1..." -ForegroundColor Cyan
    & $buildWebViewerScript -OutputDir $sharedViewerProgramDataHarvestDir
    if ($LASTEXITCODE -ne 0) {
        throw "Build-WebViewer.ps1 failed with exit code $LASTEXITCODE."
    }
    New-Item -ItemType Directory -Path $sharedViewerProgramFilesHarvestDir -Force | Out-Null
    Copy-Item -Path (Join-Path $sharedViewerProgramDataHarvestDir "*") -Destination $sharedViewerProgramFilesHarvestDir -Recurse -Force
}
else {
    $candidateViewerDirs = @()
    if (-not [string]::IsNullOrWhiteSpace($WebViewerDir)) {
        $candidateViewerDirs += $WebViewerDir
    }
    else {
        $candidateViewerDirs += (Join-Path $repoRoot "output\Synthetic\Payload\Shared\3DTilesViewer")
        $candidateViewerDirs += (Join-Path $repoRoot "web\3d-tiles-viewer\dist")
    }

    $resolvedViewerDir = $null
    foreach ($candidate in $candidateViewerDirs) {
        if ((Test-Path -LiteralPath (Join-Path $candidate "index.html")) -and (Test-Path -LiteralPath (Join-Path $candidate "Cesium\Cesium.js"))) {
            $resolvedViewerDir = $candidate
            break
        }
    }

    if ($null -eq $resolvedViewerDir) {
        throw "3D Tiles viewer assets (index.html and Cesium\Cesium.js) not found in: $($candidateViewerDirs -join ', '). Run build\Build-WebViewer.ps1 first or pass -BuildWebViewer."
    }

    Write-Host "Copying pre-built 3D Tiles web viewer from '$resolvedViewerDir'..." -ForegroundColor Cyan
    foreach ($targetViewerDir in @($sharedViewerProgramDataHarvestDir, $sharedViewerProgramFilesHarvestDir)) {
        New-Item -ItemType Directory -Path $targetViewerDir -Force | Out-Null
        Copy-Item -Path (Join-Path $resolvedViewerDir "*") -Destination $targetViewerDir -Recurse -Force
    }
}

Write-Host "Building Synthetic.Installer MSI..." -ForegroundColor Cyan
$wixArgs = @(
    "build",
    $installerProj,
    "-c", $Configuration,
    "-p:Platform=x64",
    "-p:SyntheticStagingRoot=$StagingRoot",
    "-p:SyntheticHarvestRoot=$harvestRoot",
    "--no-incremental",
    "--nologo"
)
if (-not [string]::IsNullOrWhiteSpace($SyntheticVersion)) {
    $wixArgs += "-p:SyntheticVersion=$SyntheticVersion"
}

& $dotnetExe @wixArgs
if ($LASTEXITCODE -ne 0) {
    throw "Synthetic.Installer build failed with exit code $LASTEXITCODE."
}

$msiPath = Join-Path $PSScriptRoot "Synthetic.Installer\bin\x64\$Configuration\Synthetic.msi"
if (-not (Test-Path -LiteralPath $msiPath)) {
    throw "Expected MSI output not found at '$msiPath'."
}

Write-Host "Built MSI: $msiPath" -ForegroundColor Green

if (-not $SkipVerify) {
    $sampleGenericSettings = Join-Path $harvestRoot "2023\Payload\SyntheticSettings.json"
    $verifyParams = @{
        MsiPath = $msiPath
        ExpectedGenericSettingsPath = $sampleGenericSettings
    }
    if (-not [string]::IsNullOrWhiteSpace($SyntheticVersion)) {
        $verifyParams["ExpectedVersion"] = $SyntheticVersion
    }
    & $verifyScript @verifyParams
    if ($LASTEXITCODE -ne 0) {
        throw "MSI verification failed with exit code $LASTEXITCODE."
    }
}
}
finally {
    if ($null -eq $prevSignEnabled) {
        Remove-Item Env:SyntheticSignEnabled -ErrorAction SilentlyContinue
    } else {
        $env:SyntheticSignEnabled = $prevSignEnabled
    }
    if ($null -eq $prevSignCommand) {
        Remove-Item Env:SyntheticSignCommand -ErrorAction SilentlyContinue
    } else {
        $env:SyntheticSignCommand = $prevSignCommand
    }
}
