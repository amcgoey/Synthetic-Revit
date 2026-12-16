param(
    [string]$OutputDir = "",
    [switch]$SkipInstall
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$webDir = Join-Path $repoRoot "web\3d-tiles-viewer"
$distDir = Join-Path $webDir "dist"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "output\Synthetic\Payload\Shared\3DTilesViewer"
}

if (-not (Test-Path $webDir)) {
    throw "3D Tiles viewer source directory not found at '$webDir'."
}

$npmCmd = Get-Command "npm" -ErrorAction SilentlyContinue
if (-not $npmCmd) {
    throw "Node.js / npm is required to build web/3d-tiles-viewer but 'npm' was not found on PATH."
}

Push-Location $webDir
try {
    $nodeModules = Join-Path $webDir "node_modules"
    if (-not $SkipInstall -and -not (Test-Path $nodeModules)) {
        if (Test-Path (Join-Path $webDir "package-lock.json")) {
            & npm ci
        } else {
            & npm install
        }
        if ($LASTEXITCODE -ne 0) {
            throw "npm install/ci failed with exit code $LASTEXITCODE."
        }
    }

    & npm run build
    if ($LASTEXITCODE -ne 0) {
        throw "npm run build failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

if (-not (Test-Path (Join-Path $distDir "index.html"))) {
    throw "Expected built viewer entry point at '$(Join-Path $distDir "index.html")'."
}

if (Test-Path $OutputDir) {
    Remove-Item -Path $OutputDir -Recurse -Force
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

Copy-Item -Path (Join-Path $distDir "*") -Destination $OutputDir -Recurse -Force

$stagedIndex = Join-Path $OutputDir "index.html"
$stagedCesium = Join-Path $OutputDir "Cesium\Cesium.js"
if (-not (Test-Path $stagedIndex) -or -not (Test-Path $stagedCesium)) {
    throw "Staging verification failed: missing index.html or Cesium\Cesium.js in '$OutputDir'."
}

Write-Host "Staged 3D Tiles viewer to '$OutputDir'."
