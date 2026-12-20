param(
    [string]$Configuration = 'Release',
    [switch]$SkipNative
)

$ErrorActionPreference = 'Stop'

function Resolve-DotNetSdk {
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $candidates += (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramW6432)) {
        $candidates += (Join-Path $env:ProgramW6432 'dotnet')
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidates += (Join-Path $env:ProgramFiles 'dotnet')
    }

    foreach ($root in ($candidates | Select-Object -Unique)) {
        $exe = Join-Path $root 'dotnet.exe'
        if (Test-Path -LiteralPath $exe -PathType Leaf) {
            return @{
                Root = $root
                Exe  = $exe
            }
        }
    }

    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        return @{
            Root = (Split-Path -Parent $cmd.Source)
            Exe  = $cmd.Source
        }
    }

    throw "Could not locate dotnet.exe under %LOCALAPPDATA%\Microsoft\dotnet, %ProgramFiles%\dotnet, or PATH."
}

function Resolve-MsvcBuildToolsPath {
    $vswhereCandidates = @()
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
        $vswhereCandidates += (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe')
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $vswhereCandidates += (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\Installer\vswhere.exe')
    }

    $vswhereExe = $vswhereCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if ($null -eq $vswhereExe) {
        throw "Could not locate vswhere.exe to discover MSVC BuildTools."
    }

    $installPath = & $vswhereExe -all -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Select-Object -First 1
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($installPath)) {
        throw "vswhere.exe did not find a Visual Studio / BuildTools installation with Microsoft.VisualStudio.Component.VC.Tools.x86.x64."
    }

    return $installPath.Trim()
}

function Import-VcVars64 {
    param([string]$InstallPath)

    $vcvars = Join-Path $InstallPath 'VC\Auxiliary\Build\vcvars64.bat'
    if (-not (Test-Path -LiteralPath $vcvars -PathType Leaf)) {
        throw "vcvars64.bat not found at '$vcvars'."
    }

    Write-Host "[build] Loading MSVC x64 environment from $vcvars..."
    $envOutput = cmd.exe /d /c "call `"$vcvars`" >nul 2>&1 && set"
    if ($LASTEXITCODE -ne 0) {
        throw "vcvars64.bat failed with exit code $LASTEXITCODE."
    }

    foreach ($line in $envOutput) {
        if ($line -match '^([^=]+)=(.*)$') {
            [Environment]::SetEnvironmentVariable($matches[1], $matches[2], 'Process')
        }
    }
}

function Resolve-SignToolExe {
    $kitRoots = @()
    foreach ($regPath in @(
        'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots'
    )) {
        if (Test-Path -LiteralPath $regPath) {
            try {
                $props = Get-ItemProperty -LiteralPath $regPath -ErrorAction Stop
                if (-not [string]::IsNullOrWhiteSpace($props.KitsRoot10)) {
                    $kitRoots += $props.KitsRoot10
                }
            }
            catch {
                # Continue probing fallback locations.
            }
        }
    }

    $kitRoots += 'C:\Program Files (x86)\Windows Kits\10\'
    $candidates = @()

    foreach ($root in ($kitRoots | Select-Object -Unique)) {
        $trimmed = $root.TrimEnd('\')
        $binDir = Join-Path $trimmed 'bin'
        if (-not (Test-Path -LiteralPath $binDir -PathType Container)) {
            continue
        }

        $versioned = Get-ChildItem -Path $binDir -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
            Sort-Object {
                $v = $null
                if ([version]::TryParse($_.Name, [ref]$v)) { $v } else { [version]'0.0.0.0' }
            } -Descending

        foreach ($dir in $versioned) {
            $exe = Join-Path $dir.FullName 'x64\signtool.exe'
            if (Test-Path -LiteralPath $exe -PathType Leaf) {
                $candidates += $exe
            }
        }

        $directExe = Join-Path $binDir 'x64\signtool.exe'
        if (Test-Path -LiteralPath $directExe -PathType Leaf) {
            $candidates += $directExe
        }
    }

    $resolved = $candidates | Select-Object -First 1
    if ($null -eq $resolved) {
        throw "Could not locate x64 signtool.exe under KitsRoot10 or C:\Program Files (x86)\Windows Kits\10\bin\10.*\x64."
    }

    return $resolved
}

function Invoke-AuthenticodeSign {
    param(
        [string]$SignToolExe,
        [string]$FilePath
    )

    if (-not (Test-Path -LiteralPath $FilePath -PathType Leaf)) {
        throw "Cannot sign missing artifact: '$FilePath'."
    }

    Write-Host "[build] Signing $FilePath (CN=Synthetic, SHA256)..."
    & $SignToolExe sign /n "Synthetic" /fd SHA256 /a $FilePath
    if ($LASTEXITCODE -ne 0) {
        throw "signtool.exe failed for '$FilePath' with exit code $LASTEXITCODE."
    }

    $sig = Get-AuthenticodeSignature -FilePath $FilePath
    if ($sig.Status -ne 'Valid') {
        throw "Authenticode signature verification failed for '$FilePath': Status=$($sig.Status) ($($sig.StatusMessage))."
    }
}

function Stop-IdleWorkerPoolSupervisorBeforeClean {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PoolExePath
    )

    if (-not (Test-Path -LiteralPath $PoolExePath -PathType Leaf)) {
        return
    }

    Write-Host "[build] Checking Worker Pool supervisor state via $PoolExePath..."
    $statusOutput = & $PoolExePath status --json 2>&1
    $statusExit = $LASTEXITCODE
    if ($statusExit -ne 0) {
        $detail = ($statusOutput | Out-String).Trim()
        throw "Failed to query Worker Pool status via '$PoolExePath' before removing output binaries (exitCode=$statusExit): $detail"
    }

    $statusJsonLine = ($statusOutput | ForEach-Object { $_.ToString().Trim() } | Where-Object { $_.StartsWith('{') } | Select-Object -Last 1)
    if ([string]::IsNullOrWhiteSpace($statusJsonLine)) {
        throw "Worker Pool status command returned invalid JSON from '$PoolExePath'."
    }

    $statusObj = $statusJsonLine | ConvertFrom-Json
    if ($statusObj.running) {
        $activeCount = [int]$statusObj.active
        $queuedCount = [int]$statusObj.queuedRuns
        $activeRunsCount = if ($null -ne $statusObj.PSObject.Properties['activeRuns']) { [int]$statusObj.activeRuns } else { 0 }
        $activeWarmCount = if ($null -ne $statusObj.PSObject.Properties['activeWarmCalls']) { [int]$statusObj.activeWarmCalls } else { 0 }
        $drainingWhenIdle = if ($null -ne $statusObj.PSObject.Properties['drainingWhenIdle']) { [bool]$statusObj.drainingWhenIdle } else { $false }
        if ($activeCount -gt 0 -or $queuedCount -gt 0 -or $activeRunsCount -gt 0 -or $activeWarmCount -gt 0 -or $drainingWhenIdle) {
            throw "Refusing to delete Worker Pool output binaries while supervisor PID=$($statusObj.supervisorPid) has active work (active=$activeCount, activeRuns=$activeRunsCount, queuedRuns=$queuedCount, activeWarmCalls=$activeWarmCount, drainingWhenIdle=$drainingWhenIdle). Wait for tests to finish or run 'RevitWorkerPool drain --when-idle' first."
        }

        Write-Host "[build] Draining idle Worker Pool supervisor PID=$($statusObj.supervisorPid) before cleaning output binaries..."
    }

    $drainOutput = & $PoolExePath drain --json 2>&1
    $drainExit = $LASTEXITCODE
    $drainJsonLine = ($drainOutput | ForEach-Object { $_.ToString().Trim() } | Where-Object { $_.StartsWith('{') } | Select-Object -Last 1)
    $drainObj = $null
    if (-not [string]::IsNullOrWhiteSpace($drainJsonLine)) {
        try {
            $drainObj = $drainJsonLine | ConvertFrom-Json
        }
        catch {
            $drainObj = $null
        }
    }

    if ($drainExit -ne 0) {
        if ($null -ne $drainObj) {
            $errMsg = if (-not [string]::IsNullOrWhiteSpace($drainObj.error)) { $drainObj.error } else { "exitCode=$drainExit" }
            throw "Refusing to delete Worker Pool output binaries: Worker Pool drain failed (exitCode=$drainExit, activeRuns=$($drainObj.activeRuns), queuedRuns=$($drainObj.queuedRuns), activeWarmCalls=$($drainObj.activeWarmCalls)): $errMsg"
        }

        $detail = ($drainOutput | Out-String).Trim()
        throw "Refusing to delete Worker Pool output binaries: Worker Pool drain failed (exitCode=$drainExit): $detail"
    }

    $supPid = 0
    if ($null -ne $drainObj -and $null -ne $drainObj.status -and $null -ne $drainObj.status.supervisorPid) {
        $supPid = [int]$drainObj.status.supervisorPid
    }
    elseif ($null -ne $statusObj -and $statusObj.running -and $null -ne $statusObj.supervisorPid) {
        $supPid = [int]$statusObj.supervisorPid
    }

    if ($supPid -gt 0) {
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline) {
            $proc = Get-Process -Id $supPid -ErrorAction SilentlyContinue
            if ($null -eq $proc -or $proc.HasExited) {
                break
            }
            Start-Sleep -Milliseconds 50
        }
    }
}

function Complete-StagedDirectorySwap {
    param(
        [Parameter(Mandatory = $true)]
        [string]$StageDir,
        [Parameter(Mandatory = $true)]
        [string]$TargetDir
    )

    $fullStage = [System.IO.Path]::GetFullPath($StageDir).TrimEnd('\')
    $fullTarget = [System.IO.Path]::GetFullPath($TargetDir).TrimEnd('\')
    if (-not (Test-Path -LiteralPath $fullStage -PathType Container)) {
        throw "Cannot swap missing staging directory: '$fullStage'."
    }

    $parentDir = Split-Path -Parent $fullTarget
    if (-not (Test-Path -LiteralPath $parentDir -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $parentDir | Out-Null
    }

    $backupDir = Join-Path $parentDir ((Split-Path -Leaf $fullTarget) + ".backup." + [guid]::NewGuid().ToString("N"))
    $movedTargetToBackup = $false
    try {
        if (Test-Path -LiteralPath $fullTarget) {
            [System.IO.Directory]::Move($fullTarget, $backupDir)
            $movedTargetToBackup = $true
        }

        [System.IO.Directory]::Move($fullStage, $fullTarget)
    }
    catch {
        if ($movedTargetToBackup -and -not (Test-Path -LiteralPath $fullTarget) -and (Test-Path -LiteralPath $backupDir)) {
            try {
                [System.IO.Directory]::Move($backupDir, $fullTarget)
            }
            catch {
                Write-Warning "[build] Failed to roll back '$backupDir' to '$fullTarget': $($_.Exception.Message)"
            }
        }
        throw
    }

    if ($movedTargetToBackup -and (Test-Path -LiteralPath $backupDir)) {
        Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($MyInvocation.InvocationName -eq '.') {
    return
}

$dotnet = Resolve-DotNetSdk
$env:DOTNET_ROOT = $dotnet.Root
$pathEntries = @($env:PATH -split ';')
if ($pathEntries.Count -eq 0 -or ($pathEntries[0].TrimEnd('\') -ine $dotnet.Root.TrimEnd('\'))) {
    $env:PATH = "$($dotnet.Root);$env:PATH"
}

$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$solutionPath = Join-Path $toolsDir 'RevitWorkerPool.sln'
$poolProjectPath = Join-Path $toolsDir 'RevitWorkerPool\RevitWorkerPool.csproj'
$poolOutDir = Join-Path $toolsDir 'bin\RevitWorkerPool'
$poolExe = Join-Path $poolOutDir 'RevitWorkerPool.exe'
$probeProjectPath = Join-Path $toolsDir 'RevitCleanShim.Probes\Net48Probe\Net48Probe.csproj'
$probeOutDir = Join-Path $toolsDir 'bin\Probes\Net48Probe'
$net8ProbeProjectPath = Join-Path $toolsDir 'RevitCleanShim.Probes\Net8Probe\Net8Probe.csproj'
$net8ProbeOutDir = Join-Path $toolsDir 'bin\Probes\Net8Probe'

Stop-IdleWorkerPoolSupervisorBeforeClean -PoolExePath $poolExe

Write-Host "[build] Using dotnet: $($dotnet.Exe) (DOTNET_ROOT=$($env:DOTNET_ROOT))"
Write-Host "[build] Building $solutionPath ($Configuration)..."

& $dotnet.Exe build $solutionPath -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "[build] Publishing RevitWorkerPool via atomic staging for $poolOutDir..."
$poolBinParent = Split-Path -Parent $poolOutDir
if (-not (Test-Path -LiteralPath $poolBinParent -PathType Container)) {
    New-Item -ItemType Directory -Force -Path $poolBinParent | Out-Null
}
$poolStageDir = Join-Path $poolBinParent ("RevitWorkerPool.staging." + [guid]::NewGuid().ToString("N"))
$stagePoolExe = Join-Path $poolStageDir 'RevitWorkerPool.exe'

$nativeProjectDir = Join-Path $toolsDir 'RevitCleanShim'
$detoursSrcDir = Join-Path $toolsDir 'third_party\detours\src'

try {
    & $dotnet.Exe publish $poolProjectPath -c $Configuration --no-restore --self-contained false -o $poolStageDir --nologo
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    if (-not (Test-Path -LiteralPath $stagePoolExe -PathType Leaf)) {
        throw "Expected staged output executable was not produced: $stagePoolExe"
    }

    if (Test-Path -LiteralPath $probeProjectPath -PathType Leaf) {
        Write-Host "[build] Building Net48Probe ($Configuration) to $probeOutDir..."
        if (Test-Path -LiteralPath $probeOutDir) {
            Remove-Item -LiteralPath $probeOutDir -Recurse -Force
        }

        & $dotnet.Exe build $probeProjectPath -c $Configuration -o $probeOutDir --nologo
        if ($LASTEXITCODE -ne 0) {
            exit $LASTEXITCODE
        }

        $probeExe = Join-Path $probeOutDir 'Net48Probe.exe'
        if (-not (Test-Path -LiteralPath $probeExe -PathType Leaf)) {
            throw "Expected Net48Probe executable was not produced: $probeExe"
        }
    }

    if (Test-Path -LiteralPath $net8ProbeProjectPath -PathType Leaf) {
        Write-Host "[build] Building Net8Probe ($Configuration) to $net8ProbeOutDir..."
        if (Test-Path -LiteralPath $net8ProbeOutDir) {
            Remove-Item -LiteralPath $net8ProbeOutDir -Recurse -Force
        }

        & $dotnet.Exe build $net8ProbeProjectPath -c $Configuration -o $net8ProbeOutDir --nologo
        if ($LASTEXITCODE -ne 0) {
            exit $LASTEXITCODE
        }

        $net8ProbeExe = Join-Path $net8ProbeOutDir 'Net8Probe.exe'
        if (-not (Test-Path -LiteralPath $net8ProbeExe -PathType Leaf)) {
            throw "Expected Net8Probe executable was not produced: $net8ProbeExe"
        }
    }

    if (-not $SkipNative) {
        if (-not (Test-Path -LiteralPath $nativeProjectDir -PathType Container)) {
            throw "Native shim directory not found: $nativeProjectDir"
        }
        if (-not (Test-Path -LiteralPath $detoursSrcDir -PathType Container)) {
            throw "Vendored Detours source directory not found: $detoursSrcDir"
        }

        $msvcInstallPath = Resolve-MsvcBuildToolsPath
        Import-VcVars64 -InstallPath $msvcInstallPath

        $nativeObjRoot = Join-Path $toolsDir 'bin\obj\RevitCleanShim'
        $detoursObjDir = Join-Path $nativeObjRoot 'detours'
        $shimObjDir = Join-Path $nativeObjRoot 'shim'
        $launcherObjDir = Join-Path $nativeObjRoot 'launcher'
        New-Item -ItemType Directory -Force -Path $detoursObjDir, $shimObjDir, $launcherObjDir | Out-Null

        $detoursLib = Join-Path $detoursObjDir 'detours.lib'
        Write-Host "[build] Compiling Detours static library (x64 /MT)..."
        & cl.exe /nologo /W4 /WX /we4777 /we4800 /O2 /MT /Gy /DWIN32_LEAN_AND_MEAN /D_WIN32_WINNT=0x0601 /DDETOUR_DEBUG=0 `
            "/I$detoursSrcDir" "/Fo$detoursObjDir/" /c `
            (Join-Path $detoursSrcDir 'detours.cpp') `
            (Join-Path $detoursSrcDir 'disasm.cpp') `
            (Join-Path $detoursSrcDir 'modules.cpp') `
            (Join-Path $detoursSrcDir 'image.cpp') `
            (Join-Path $detoursSrcDir 'creatwth.cpp')
        if ($LASTEXITCODE -ne 0) {
            throw "Detours compilation failed with exit code $LASTEXITCODE."
        }

        & lib.exe /nologo "/OUT:$detoursLib" `
            (Join-Path $detoursObjDir 'detours.obj') `
            (Join-Path $detoursObjDir 'disasm.obj') `
            (Join-Path $detoursObjDir 'modules.obj') `
            (Join-Path $detoursObjDir 'image.obj') `
            (Join-Path $detoursObjDir 'creatwth.obj')
        if ($LASTEXITCODE -ne 0) {
            throw "Detours static library link failed with exit code $LASTEXITCODE."
        }

        $stageShimDllOut = Join-Path $poolStageDir 'RevitCleanShim.dll'
        $shimDefPath = Join-Path $nativeProjectDir 'RevitCleanShim.def'
        Write-Host "[build] Compiling RevitCleanShim.dll (x64 /O2 /MT /EHsc /LD)..."
        & cl.exe /nologo /O2 /MT /EHsc /LD /std:c++17 /W4 /WX /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /D_WIN32_WINNT=0x0601 `
            "/I$detoursSrcDir" "/I$nativeProjectDir" "/Fo$shimObjDir/" `
            (Join-Path $nativeProjectDir 'PathFilter.cpp') `
            (Join-Path $nativeProjectDir 'RevitCleanShim.cpp') `
            /link "/DEF:$shimDefPath" "/OUT:$stageShimDllOut" "/IMPLIB:$(Join-Path $shimObjDir 'RevitCleanShim.lib')" "/PDB:$(Join-Path $shimObjDir 'RevitCleanShim.pdb')" `
            $detoursLib kernel32.lib shell32.lib ole32.lib
        if ($LASTEXITCODE -ne 0) {
            throw "RevitCleanShim.dll build failed with exit code $LASTEXITCODE."
        }

        $stageLauncherDllOut = Join-Path $poolStageDir 'RevitCleanLauncher.dll'
        Write-Host "[build] Compiling RevitCleanLauncher.dll (x64 /O2 /MT /EHsc /LD)..."
        & cl.exe /nologo /O2 /MT /EHsc /LD /std:c++17 /W4 /WX /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /D_WIN32_WINNT=0x0601 `
            "/I$detoursSrcDir" "/Fo$launcherObjDir/" `
            (Join-Path $nativeProjectDir 'RevitCleanLauncher.cpp') `
            /link "/OUT:$stageLauncherDllOut" "/IMPLIB:$(Join-Path $launcherObjDir 'RevitCleanLauncher.lib')" "/PDB:$(Join-Path $launcherObjDir 'RevitCleanLauncher.pdb')" `
            $detoursLib kernel32.lib
        if ($LASTEXITCODE -ne 0) {
            throw "RevitCleanLauncher.dll build failed with exit code $LASTEXITCODE."
        }

        $signToolExe = Resolve-SignToolExe
        Write-Host "[build] Using signtool: $signToolExe"
        Invoke-AuthenticodeSign -SignToolExe $signToolExe -FilePath $stageShimDllOut
        Invoke-AuthenticodeSign -SignToolExe $signToolExe -FilePath $stageLauncherDllOut
        Invoke-AuthenticodeSign -SignToolExe $signToolExe -FilePath $stagePoolExe
    }
    else {
        Write-Host "[build] -SkipNative specified; skipping native shim build and signing."
    }

    Stop-IdleWorkerPoolSupervisorBeforeClean -PoolExePath $poolExe
    Write-Host "[build] Atomically swapping staged outputs into $poolOutDir..."
    Complete-StagedDirectorySwap -StageDir $poolStageDir -TargetDir $poolOutDir
}
finally {
    if (Test-Path -LiteralPath $poolStageDir) {
        Remove-Item -LiteralPath $poolStageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not $SkipNative) {
    $shimDllOut = Join-Path $poolOutDir 'RevitCleanShim.dll'
    $launcherDllOut = Join-Path $poolOutDir 'RevitCleanLauncher.dll'
    $testsBinDir = Join-Path $toolsDir "RevitWorkerPool.Tests\bin\$Configuration\net8.0-windows"
    if (Test-Path -LiteralPath $testsBinDir -PathType Container) {
        Copy-Item -LiteralPath $shimDllOut, $launcherDllOut -Destination $testsBinDir -Force
    }
}

Write-Host "[build] Output ready: $poolExe"
