param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

# Clear inherited MSBuildSdksPath from older host tooling so .NET 10 SDK resolves its own SDKs
Remove-Item Env:MSBuildSdksPath -ErrorAction SilentlyContinue
Remove-Item Env:MSBuildExtensionsPath -ErrorAction SilentlyContinue

$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnetExe = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
if (-not (Test-Path $dotnetExe)) {
    $dotnetExe = "dotnet"
}

$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("Synthetic Signing Test " + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$stagingRoot = Join-Path $testRoot "staging with spaces"
$harvestRoot = Join-Path $stagingRoot "harvest with spaces"
$signerDir = Join-Path $testRoot "signer dir with spaces"
$logFile = Join-Path $testRoot "signed-files.log"
$mockSignerOk = Join-Path $signerDir "mock sign ok.ps1"
$mockSignerFail = Join-Path $signerDir "mock sign fail.ps1"

try {
    New-Item -ItemType Directory -Path $stagingRoot, $harvestRoot, $signerDir -Force | Out-Null

    @'
param([Parameter(Mandatory = $true)][string]$TargetPath)
$logPath = $env:SYNTHETIC_SIGN_TEST_LOG
if (-not (Test-Path -LiteralPath $TargetPath)) {
    Write-Error "TargetPath does not exist (possible broken quoting): '$TargetPath'"
    exit 3
}
$mtx = New-Object System.Threading.Mutex($false, "Local\SyntheticSignTestLog")
$null = $mtx.WaitOne([TimeSpan]::FromSeconds(30))
try {
    Add-Content -LiteralPath $logPath -Value $TargetPath
} finally {
    $mtx.ReleaseMutex()
    $mtx.Dispose()
}
exit 0
'@ | Set-Content -LiteralPath $mockSignerOk -Encoding UTF8

    @'
param([Parameter(Mandatory = $true)][string]$TargetPath)
exit 42
'@ | Set-Content -LiteralPath $mockSignerFail -Encoding UTF8

    $synthetic2023Proj = Join-Path $repoRoot "src\Synthetic2023\Synthetic2023.csproj"
    $installerProj = Join-Path $PSScriptRoot "Synthetic.Installer\Synthetic.Installer.wixproj"
    $runId = "signtest"

    # 1. Default build (SyntheticSignEnabled unset/false) must succeed and leave outputs unsigned
    Write-Host "[1/4] Verifying default no-op unsigned build..." -ForegroundColor Cyan
    & $dotnetExe build $synthetic2023Proj `
        -c $Configuration `
        -p:Platform=x64 `
        "-p:SyntheticIsolatedBuildRoot=$stagingRoot" `
        "-p:SyntheticRunId=$runId" `
        -p:SkipDeployAddin=true `
        -p:IncludeLocalFirmSettings=false `
        --disable-build-servers `
        --nologo -v:q
    if ($LASTEXITCODE -ne 0) {
        throw "Default Synthetic2023 build failed with exit code $LASTEXITCODE."
    }

    $payloadBinDir = Join-Path $stagingRoot "bin\Synthetic2023_$runId"
    $bootstrapBinDir = Join-Path $stagingRoot "bin\Synthetic.Bootstrap2023_$runId"
    $defaultDll = Join-Path $payloadBinDir "Synthetic2023.dll"
    $sig = Get-AuthenticodeSignature -LiteralPath $defaultDll
    if ($sig.Status -ne [System.Management.Automation.SignatureStatus]::NotSigned) {
        throw "Expected default Release DLL '$defaultDll' to be NotSigned, got $($sig.Status)."
    }

    # Prepare minimal harvest layout for Synthetic.Installer.wixproj tests
    foreach ($yr in @("2023", "2024", "2025", "2026", "2027")) {
        $yrDir = Join-Path $harvestRoot $yr
        $addinDir = Join-Path $yrDir "Addin"
        $bootDir = Join-Path $yrDir "Bootstrap"
        $payDir = Join-Path $yrDir "Payload"
        New-Item -ItemType Directory -Path $addinDir, $bootDir, $payDir -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $payloadBinDir "Synthetic2023.addin") -Destination (Join-Path $addinDir "Synthetic$yr.addin") -Force
        Copy-Item -LiteralPath (Join-Path $bootstrapBinDir "Synthetic.Bootstrap2023.dll") -Destination (Join-Path $bootDir "Synthetic.Bootstrap$yr.dll") -Force
        if ([int]$yr -ge 2025) {
            "{}" | Set-Content -LiteralPath (Join-Path $bootDir "Synthetic.Bootstrap$yr.deps.json") -Encoding UTF8
        }
        Copy-Item -LiteralPath $defaultDll -Destination (Join-Path $payDir "Synthetic$yr.dll") -Force
        Copy-Item -LiteralPath (Join-Path $payloadBinDir "SyntheticSettings.json") -Destination (Join-Path $payDir "SyntheticSettings.json") -Force
    }

    # 2. Fail-closed when SyntheticSignEnabled=true without SyntheticSignCommand
    Write-Host "[2/4] Verifying fail-closed when enabled without SyntheticSignCommand..." -ForegroundColor Cyan
    $env:SyntheticSignEnabled = "true"
    Remove-Item Env:SyntheticSignCommand -ErrorAction SilentlyContinue

    & $dotnetExe build $synthetic2023Proj `
        -c $Configuration `
        -p:Platform=x64 `
        "-p:SyntheticIsolatedBuildRoot=$stagingRoot" `
        "-p:SyntheticRunId=${runId}_unconfigured" `
        -p:SkipDeployAddin=true `
        -p:IncludeLocalFirmSettings=false `
        --disable-build-servers `
        --nologo -v:q | Out-Null
    if ($LASTEXITCODE -eq 0) {
        throw "Expected Synthetic2023 build to fail closed when SyntheticSignEnabled=true without SyntheticSignCommand."
    }

    & $dotnetExe build $installerProj `
        -c $Configuration `
        -p:Platform=x64 `
        "-p:SyntheticStagingRoot=$stagingRoot" `
        "-p:SyntheticHarvestRoot=$harvestRoot" `
        --disable-build-servers `
        --nologo -v:q | Out-Null
    if ($LASTEXITCODE -eq 0) {
        throw "Expected Synthetic.Installer build to fail closed when SyntheticSignEnabled=true without SyntheticSignCommand."
    }

    # 3. Fail-closed when signer command exits non-zero
    Write-Host "[3/4] Verifying fail-closed on non-zero signer exit code..." -ForegroundColor Cyan
    $env:SyntheticSignEnabled = "true"
    $env:SyntheticSignCommand = "powershell -NoProfile -ExecutionPolicy Bypass -File `"$mockSignerFail`""

    & $dotnetExe build $synthetic2023Proj `
        -c $Configuration `
        -p:Platform=x64 `
        "-p:SyntheticIsolatedBuildRoot=$stagingRoot" `
        "-p:SyntheticRunId=${runId}_fail" `
        -p:SkipDeployAddin=true `
        -p:IncludeLocalFirmSettings=false `
        --disable-build-servers `
        --nologo -v:q | Out-Null
    if ($LASTEXITCODE -eq 0) {
        throw "Expected Synthetic2023 build to fail closed when signer exits non-zero."
    }

    & $dotnetExe build $installerProj `
        -c $Configuration `
        -p:Platform=x64 `
        "-p:SyntheticStagingRoot=$stagingRoot" `
        "-p:SyntheticHarvestRoot=$harvestRoot" `
        --disable-build-servers `
        --nologo -v:q | Out-Null
    if ($LASTEXITCODE -eq 0) {
        throw "Expected Synthetic.Installer build to fail closed when signer exits non-zero."
    }

    # 4. Space-safe quoting + strict scoping (first-party Synthetic*.dll and .msi only, never Newtonsoft.Json.dll)
    Write-Host "[4/4] Verifying space-safe quoting and strict first-party scoping..." -ForegroundColor Cyan
    $env:SYNTHETIC_SIGN_TEST_LOG = $logFile
    $env:SyntheticSignEnabled = "true"
    $env:SyntheticSignCommand = "powershell -NoProfile -ExecutionPolicy Bypass -File `"$mockSignerOk`""

    & $dotnetExe build $synthetic2023Proj `
        -c $Configuration `
        -p:Platform=x64 `
        "-p:SyntheticIsolatedBuildRoot=$stagingRoot" `
        "-p:SyntheticRunId=${runId}_ok" `
        -p:SkipDeployAddin=true `
        -p:IncludeLocalFirmSettings=false `
        --disable-build-servers `
        --nologo -v:q
    if ($LASTEXITCODE -ne 0) {
        throw "Signed Synthetic2023 build failed with exit code $LASTEXITCODE."
    }

    $msiOutDir = Join-Path $stagingRoot "msi out with spaces"
    & $dotnetExe build $installerProj `
        -c $Configuration `
        -p:Platform=x64 `
        "-p:SyntheticStagingRoot=$stagingRoot" `
        "-p:SyntheticHarvestRoot=$harvestRoot" `
        "-p:OutDir=$msiOutDir\\" `
        --disable-build-servers `
        --nologo -v:q
    if ($LASTEXITCODE -ne 0) {
        throw "Signed Synthetic.Installer build failed with exit code $LASTEXITCODE."
    }

    if (-not (Test-Path -LiteralPath $logFile)) {
        throw "Mock signer log file was not created at '$logFile'."
    }

    $signedEntries = @(Get-Content -LiteralPath $logFile)
    $signedNames = $signedEntries | ForEach-Object { Split-Path -Leaf $_ }

    foreach ($expectedName in @("Synthetic.Core.dll", "Synthetic.Bootstrap2023.dll", "Synthetic2023.dll", "Synthetic.msi")) {
        if ($signedNames -notcontains $expectedName) {
            throw "Expected '$expectedName' to be passed to signer, but signed list was: $($signedNames -join ', ')"
        }
    }

    $thirdPartyLeaks = @($signedNames | Where-Object { $_ -like "*Newtonsoft*" -or ($_ -notlike "Synthetic*.dll" -and $_ -notlike "*.msi" -and $_ -notlike "*.cab") })
    if ($thirdPartyLeaks.Count -gt 0) {
        throw "Third-party or unexpected files were passed to signer: $($thirdPartyLeaks -join ', ')"
    }

    Write-Host "SIGNING HOOK VERIFICATION PASSED ($($signedEntries.Count) artifacts signed, 0 third-party leaks)." -ForegroundColor Green
    exit 0
}
finally {
    Remove-Item Env:SyntheticSignEnabled -ErrorAction SilentlyContinue
    Remove-Item Env:SyntheticSignCommand -ErrorAction SilentlyContinue
    Remove-Item Env:SYNTHETIC_SIGN_TEST_LOG -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
