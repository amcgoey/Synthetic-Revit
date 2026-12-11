param(
    [Parameter(Mandatory = $true)]
    [string]$OutputPath,

    [string]$Configuration = "Release",

    [string]$IsolatedBuildRoot = "",

    [string]$RunId = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $PSScriptRoot "GenericSettingsGenerator\GenericSettingsGenerator.csproj"

if (-not [string]::IsNullOrWhiteSpace($IsolatedBuildRoot)) {
    $trimmedRoot = $IsolatedBuildRoot.TrimEnd('\', '/')
    $effectiveRunId = if ([string]::IsNullOrWhiteSpace($RunId)) { "default" } else { $RunId }
    $generatorDll = Join-Path $trimmedRoot "bin\GenericSettingsGenerator_$effectiveRunId\GenericSettingsGenerator.dll"
} else {
    $generatorDll = Join-Path $PSScriptRoot "GenericSettingsGenerator\bin\$Configuration\net10.0-windows8.0\GenericSettingsGenerator.dll"
}

$dotnetExe = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
if (-not (Test-Path $dotnetExe)) {
    $dotnetExe = "dotnet"
}

$mutex = New-Object System.Threading.Mutex($false, "Local\SyntheticGenericSettingsGenerator")
$acquired = $false
try {
    $acquired = $mutex.WaitOne([TimeSpan]::FromMinutes(2))
    if (-not $acquired) {
        throw "Timed out waiting for GenericSettingsGenerator build lock."
    }

    $buildArgs = @(
        "build",
        $projectPath,
        "-c", $Configuration,
        "-p:Platform=x64",
        "--nologo",
        "-v:q"
    )
    if (-not [string]::IsNullOrWhiteSpace($IsolatedBuildRoot)) {
        $buildArgs += "-p:SyntheticIsolatedBuildRoot=$IsolatedBuildRoot"
        if (-not [string]::IsNullOrWhiteSpace($RunId)) {
            $buildArgs += "-p:SyntheticRunId=$RunId"
        }
    }

    & $dotnetExe @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "GenericSettingsGenerator build failed with exit code $LASTEXITCODE."
    }

    if (-not (Test-Path $generatorDll)) {
        throw "Expected GenericSettingsGenerator output not found at '$generatorDll'."
    }
}
finally {
    if ($acquired) {
        $mutex.ReleaseMutex()
    }
    $mutex.Dispose()
}

& $dotnetExe $generatorDll $OutputPath
if ($LASTEXITCODE -ne 0) {
    throw "GenericSettingsGenerator execution failed with exit code $LASTEXITCODE."
}
