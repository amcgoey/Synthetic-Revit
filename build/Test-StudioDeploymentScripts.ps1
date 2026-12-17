param()

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$deployTemplateBat = Join-Path $PSScriptRoot "Deploy-To-INC-Server.template.bat"
$installTemplateBat = Join-Path $PSScriptRoot "Install-Synthetic-Workstation.template.bat"
$installLiveBat = Join-Path $PSScriptRoot "Install-Synthetic-Workstation.bat"

$failures = [System.Collections.Generic.List[string]]::new()
$passed = 0

function Assert-True {
    param(
        [bool]$Condition,
        [string]$Message
    )
    if (-not $Condition) {
        throw "Assertion failed: $Message"
    }
}

function Assert-Equal {
    param(
        [object]$Expected,
        [object]$Actual,
        [string]$Message
    )
    if ($Expected -cne $Actual) {
        throw "Assertion failed: $Message (Expected: '$Expected', Actual: '$Actual')"
    }
}

function Write-TestFile {
    param(
        [string]$Path,
        [string]$Content = "TEST"
    )
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($Path, $Content, [System.Text.Encoding]::ASCII)
}

function Invoke-BatScript {
    param(
        [string]$BatPath,
        [string]$WorkingDirectory,
        [hashtable]$EnvOverrides = @{},
        [string[]]$RemoveEnvVars = @(),
        [int]$TimeoutMs = 15000
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "cmd.exe"
    $psi.Arguments = "/d /c `"$BatPath`""
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    foreach ($varName in $RemoveEnvVars) {
        if ($psi.EnvironmentVariables.ContainsKey($varName)) {
            $psi.EnvironmentVariables.Remove($varName)
        }
    }

    foreach ($entry in $EnvOverrides.GetEnumerator()) {
        if ($null -eq $entry.Value) {
            if ($psi.EnvironmentVariables.ContainsKey($entry.Key)) {
                $psi.EnvironmentVariables.Remove($entry.Key)
            }
        } else {
            $psi.EnvironmentVariables[$entry.Key] = [string]$entry.Value
        }
    }

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    [void]$process.Start()

    # Close stdin immediately so any accidental 'pause' finishes immediately with prompt text rather than hanging.
    $process.StandardInput.Close()

    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()

    if (-not $process.WaitForExit($TimeoutMs)) {
        try { $process.Kill() } catch {}
        throw "Batch script '$BatPath' timed out after ${TimeoutMs}ms."
    }

    $stdout = $stdoutTask.GetAwaiter().GetResult()
    $stderr = $stderrTask.GetAwaiter().GetResult()

    return [pscustomobject]@{
        ExitCode = $process.ExitCode
        Stdout   = $stdout
        Stderr   = $stderr
    }
}

function Invoke-TestCase {
    param(
        [string]$Name,
        [scriptblock]$Body
    )

    $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("SyntheticDeployTest_" + [System.Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

    try {
        & $Body $tempRoot
        $script:passed++
        Write-Host "[PASS] $Name"
    }
    catch {
        $script:failures.Add("${Name}: $($_.Exception.Message)")
        Write-Host "[FAIL] ${Name}: $($_.Exception.Message)"
    }
    finally {
        if (Test-Path -LiteralPath $tempRoot) {
            Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function New-ValidLocalDeployOutput {
    param(
        [string]$LocalOutputPath,
        [switch]$OmitIndexHtml,
        [switch]$OmitCesiumJs
    )

    Write-TestFile -Path (Join-Path $LocalOutputPath "Synthetic\Bootstrap\v1\Synthetic.Bootstrap2026.dll") -Content "BOOT"
    Write-TestFile -Path (Join-Path $LocalOutputPath "Synthetic\Payload\2026\Synthetic2026.dll") -Content "PAY"
    Write-TestFile -Path (Join-Path $LocalOutputPath "Manifest for Deploy\Synthetic2026.addin") -Content "<Addin />"
    Write-TestFile -Path (Join-Path $LocalOutputPath "INC Settings\SyntheticSettings.json") -Content "{}"

    if (-not $OmitIndexHtml) {
        Write-TestFile -Path (Join-Path $LocalOutputPath "Synthetic\Payload\Shared\3DTilesViewer\index.html") -Content "<html></html>"
    }
    if (-not $OmitCesiumJs) {
        Write-TestFile -Path (Join-Path $LocalOutputPath "Synthetic\Payload\Shared\3DTilesViewer\Cesium\Cesium.js") -Content "/*cesium*/"
    }
}

function New-ValidWorkstationUncFixture {
    param([string]$TempRoot)

    $uncRoot = Join-Path $TempRoot "unc"
    $progData = Join-Path $TempRoot "ProgramData"
    $progFiles = Join-Path $TempRoot "Program Files"
    $revitRoot = Join-Path $TempRoot "Autodesk"
    New-Item -ItemType Directory -Path (Join-Path $revitRoot "Revit 2026") -Force | Out-Null

    Write-TestFile -Path (Join-Path $uncRoot "Synthetic\Bootstrap\v1\Synthetic.Bootstrap2026.dll") -Content "BOOT2026"
    Write-TestFile -Path (Join-Path $uncRoot "Synthetic\Payload\2026\Synthetic2026.dll") -Content "PAY2026"
    Write-TestFile -Path (Join-Path $uncRoot "Synthetic\Payload\Shared\3DTilesViewer\index.html") -Content "<html>v1</html>"
    Write-TestFile -Path (Join-Path $uncRoot "Synthetic\Payload\Shared\3DTilesViewer\Cesium\Cesium.js") -Content "/*cesium*/"
    Write-TestFile -Path (Join-Path $uncRoot "Manifest for Deploy\Synthetic2026.addin") -Content "<Addin>2026</Addin>"

    return [pscustomobject]@{
        UncRoot    = $uncRoot
        ProgData   = $progData
        ProgFiles  = $progFiles
        RevitRoot  = $revitRoot
    }
}

# --- Test 1: Deploy-To-INC-Server fails fast when 3DTilesViewer\index.html is missing ---
Invoke-TestCase -Name "Deploy-To-INC-Server fails fast when 3DTilesViewer index.html is missing" -Body {
    param($tempRoot)
    $localOut = Join-Path $tempRoot "output"
    $uncRoot = Join-Path $tempRoot "unc"
    New-ValidLocalDeployOutput -LocalOutputPath $localOut -OmitIndexHtml

    $res = Invoke-BatScript -BatPath $deployTemplateBat -WorkingDirectory $tempRoot -EnvOverrides @{
        LOCAL_OUTPUT_PATH = $localOut
        UNC_SERVER_PATH   = $uncRoot
        NO_PAUSE          = "1"
    }

    Assert-True ($res.ExitCode -ne 0) "Expected non-zero exit code when index.html is missing, got $($res.ExitCode)."
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $uncRoot "Synthetic\Payload\2026\Synthetic2026.dll"))) "UNC share must not be mirrored when preflight fails."
}

# --- Test 2: Deploy-To-INC-Server fails fast when 3DTilesViewer\Cesium\Cesium.js is missing ---
Invoke-TestCase -Name "Deploy-To-INC-Server fails fast when 3DTilesViewer Cesium.js is missing" -Body {
    param($tempRoot)
    $localOut = Join-Path $tempRoot "output"
    $uncRoot = Join-Path $tempRoot "unc"
    New-ValidLocalDeployOutput -LocalOutputPath $localOut -OmitCesiumJs

    $res = Invoke-BatScript -BatPath $deployTemplateBat -WorkingDirectory $tempRoot -EnvOverrides @{
        LOCAL_OUTPUT_PATH = $localOut
        UNC_SERVER_PATH   = $uncRoot
        NO_PAUSE          = "1"
    }

    Assert-True ($res.ExitCode -ne 0) "Expected non-zero exit code when Cesium.js is missing, got $($res.ExitCode)."
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $uncRoot "Synthetic\Payload\2026\Synthetic2026.dll"))) "UNC share must not be mirrored when preflight fails."
}

# --- Test 3: Deploy-To-INC-Server succeeds when both 3DTilesViewer assets exist ---
Invoke-TestCase -Name "Deploy-To-INC-Server succeeds when 3DTilesViewer assets exist" -Body {
    param($tempRoot)
    $localOut = Join-Path $tempRoot "output"
    $uncRoot = Join-Path $tempRoot "unc"
    New-ValidLocalDeployOutput -LocalOutputPath $localOut

    $res = Invoke-BatScript -BatPath $deployTemplateBat -WorkingDirectory $tempRoot -EnvOverrides @{
        LOCAL_OUTPUT_PATH = $localOut
        UNC_SERVER_PATH   = $uncRoot
        NO_PAUSE          = "1"
    }

    Assert-Equal 0 $res.ExitCode "Expected exit code 0. Output: $($res.Stdout) $($res.Stderr)"
    Assert-True (Test-Path -LiteralPath (Join-Path $uncRoot "Synthetic\Payload\Shared\3DTilesViewer\index.html")) "index.html must be mirrored to UNC."
    Assert-True (Test-Path -LiteralPath (Join-Path $uncRoot "Synthetic\Payload\Shared\3DTilesViewer\Cesium\Cesium.js")) "Cesium.js must be mirrored to UNC."
}

# --- Test 4: Install-Synthetic-Workstation template defaults NO_PAUSE=1 when unset ---
Invoke-TestCase -Name "Install-Synthetic-Workstation template defaults NO_PAUSE=1 when unset" -Body {
    param($tempRoot)
    $fixture = New-ValidWorkstationUncFixture -TempRoot $tempRoot

    $res = Invoke-BatScript -BatPath $installTemplateBat -WorkingDirectory $tempRoot -RemoveEnvVars @("NO_PAUSE", "GOOGLE_MAPS_API_KEY", "SYNTHETIC_GOOGLE_MAPS_REG_KEY") -EnvOverrides @{
        UNC_SERVER_PATH    = $fixture.UncRoot
        PROGRAMDATA_ROOT   = $fixture.ProgData
        PROGRAMFILES_ROOT  = $fixture.ProgFiles
        REVIT_INSTALL_ROOT = $fixture.RevitRoot
    }

    Assert-Equal 0 $res.ExitCode "Expected exit code 0. Output: $($res.Stdout) $($res.Stderr)"
    Assert-True ($res.Stdout -notmatch 'Press any key to continue') "Template must default NO_PAUSE=1 and never execute pause when NO_PAUSE is unset."
    Assert-True (Test-Path -LiteralPath (Join-Path $fixture.ProgData "Autodesk\Revit\Addins\Synthetic\Payload\Shared\3DTilesViewer\index.html")) "3DTilesViewer index.html must be staged."
}

# --- Test 5: Workstation thin-wrapper parity and NO_PAUSE=1 delegation ---
Invoke-TestCase -Name "Install-Synthetic-Workstation thin wrapper delegates cleanly with NO_PAUSE=1 parity" -Body {
    param($tempRoot)
    $fixture = New-ValidWorkstationUncFixture -TempRoot $tempRoot

    if (Test-Path -LiteralPath $installLiveBat) {
        $liveContent = [System.IO.File]::ReadAllText($installLiveBat)
        Assert-True ($liveContent -match 'Install-Synthetic-Workstation\.template\.bat') "Live wrapper must delegate to Install-Synthetic-Workstation.template.bat."
        Assert-True ($liveContent -match 'if not defined NO_PAUSE set "NO_PAUSE=1"') "Live wrapper must default NO_PAUSE=1."
        Assert-True ($liveContent -notmatch '(?i)\brobocopy\b') "Live wrapper must not duplicate robocopy deployment logic."
        $wrapperToRun = $installLiveBat
    } else {
        $wrapperDir = Join-Path $tempRoot "wrapper_bin"
        New-Item -ItemType Directory -Path $wrapperDir -Force | Out-Null
        Copy-Item -LiteralPath $installTemplateBat -Destination (Join-Path $wrapperDir "Install-Synthetic-Workstation.template.bat") -Force
        $wrapperToRun = Join-Path $wrapperDir "Install-Synthetic-Workstation.bat"
        $wrapperBody = @(
            '@echo off'
            'setlocal EnableExtensions'
            ''
            'if not defined UNC_SERVER_PATH set "UNC_SERVER_PATH=\\STUDIO\Synthetic"'
            'if not defined NO_PAUSE set "NO_PAUSE=1"'
            ''
            'call "%~dp0Install-Synthetic-Workstation.template.bat" %*'
            'exit /b %ERRORLEVEL%'
        ) -join "`r`n"
        Write-TestFile -Path $wrapperToRun -Content $wrapperBody
    }

    $res = Invoke-BatScript -BatPath $wrapperToRun -WorkingDirectory $tempRoot -RemoveEnvVars @("NO_PAUSE", "GOOGLE_MAPS_API_KEY", "SYNTHETIC_GOOGLE_MAPS_REG_KEY") -EnvOverrides @{
        UNC_SERVER_PATH    = $fixture.UncRoot
        PROGRAMDATA_ROOT   = $fixture.ProgData
        PROGRAMFILES_ROOT  = $fixture.ProgFiles
        REVIT_INSTALL_ROOT = $fixture.RevitRoot
    }

    Assert-Equal 0 $res.ExitCode "Expected exit code 0 from wrapper. Output: $($res.Stdout) $($res.Stderr)"
    Assert-True ($res.Stdout -notmatch 'Press any key to continue') "Wrapper must enforce NO_PAUSE=1 parity."
    Assert-True (Test-Path -LiteralPath (Join-Path $fixture.ProgData "Autodesk\Revit\Addins\2026\Synthetic2026.addin")) "Addin manifest must be staged via wrapper delegation."
    Assert-True (Test-Path -LiteralPath (Join-Path $fixture.ProgData "Autodesk\Revit\Addins\Synthetic\Payload\Shared\3DTilesViewer\Cesium\Cesium.js")) "3DTilesViewer Cesium.js must be staged via wrapper delegation."
}

function Invoke-HkcuTestCase {
    param(
        [string]$Name,
        [scriptblock]$Body
    )

    $guid = [System.Guid]::NewGuid().ToString("N")
    $testSubKey = "Software\Synthetic\Tests\DeployScript_$guid"
    $fullRegTarget = "HKCU\$testSubKey\GoogleMaps"
    $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("SyntheticDeployTest_" + $guid)
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

    try {
        & $Body $tempRoot $fullRegTarget "$testSubKey\GoogleMaps"
        $script:passed++
        Write-Host "[PASS] $Name"
    }
    catch {
        $script:failures.Add("${Name}: $($_.Exception.Message)")
        Write-Host "[FAIL] ${Name}: $($_.Exception.Message)"
    }
    finally {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
        try {
            $base.DeleteSubKeyTree($testSubKey, $false)
        }
        finally {
            $base.Dispose()
        }
        if (Test-Path -LiteralPath $tempRoot) {
            Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Read-Hkcu64ApiKey {
    param([string]$SubKeyPath)
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $rk = $base.OpenSubKey($SubKeyPath, $false)
        if ($null -eq $rk) { return $null }
        try {
            return $rk.GetValue("ApiKey", $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        }
        finally {
            $rk.Dispose()
        }
    }
    finally {
        $base.Dispose()
    }
}

function Write-Hkcu64ApiKey {
    param(
        [string]$SubKeyPath,
        [string]$Value
    )
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $rk = $base.CreateSubKey($SubKeyPath, $true)
        try {
            $rk.SetValue("ApiKey", $Value, [Microsoft.Win32.RegistryValueKind]::String)
        }
        finally {
            $rk.Dispose()
        }
    }
    finally {
        $base.Dispose()
    }
}

# --- Test 6: GOOGLE_MAPS_API_KEY with cmd metacharacters (& ) " %) writes verbatim with zero secret output ---
Invoke-HkcuTestCase -Name "Install-Synthetic-Workstation writes metacharacter GOOGLE_MAPS_API_KEY via in-process PowerShell without console leakage" -Body {
    param($tempRoot, $regTarget, $subKeyPath)
    $fixture = New-ValidWorkstationUncFixture -TempRoot $tempRoot
    $secretKey = 'AIza_Test&Key)With"Quotes%TEMP%End'

    $res = Invoke-BatScript -BatPath $installTemplateBat -WorkingDirectory $tempRoot -RemoveEnvVars @("NO_PAUSE") -EnvOverrides @{
        UNC_SERVER_PATH               = $fixture.UncRoot
        PROGRAMDATA_ROOT              = $fixture.ProgData
        PROGRAMFILES_ROOT             = $fixture.ProgFiles
        REVIT_INSTALL_ROOT            = $fixture.RevitRoot
        GOOGLE_MAPS_API_KEY           = $secretKey
        SYNTHETIC_GOOGLE_MAPS_REG_KEY = $regTarget
    }

    Assert-Equal 0 $res.ExitCode "Expected exit code 0. Output: $($res.Stdout) $($res.Stderr)"
    $actual = Read-Hkcu64ApiKey -SubKeyPath $subKeyPath
    Assert-Equal $secretKey $actual "Metacharacter API key must round-trip verbatim through Registry64."

    $combinedOutput = $res.Stdout + "`n" + $res.Stderr
    Assert-True (-not $combinedOutput.Contains($secretKey)) "Secret API key must never appear in stdout/stderr."
    Assert-True (-not $combinedOutput.Contains("AIza_Test")) "Partial secret API key must never appear in stdout/stderr."
}

# --- Test 7: Whitespace-only preserves existing key; padded key trims leading/trailing whitespace ---
Invoke-HkcuTestCase -Name "Install-Synthetic-Workstation preserves existing key on whitespace-only input and trims padded input" -Body {
    param($tempRoot, $regTarget, $subKeyPath)
    $fixture = New-ValidWorkstationUncFixture -TempRoot $tempRoot
    Write-Hkcu64ApiKey -SubKeyPath $subKeyPath -Value "ExistingStudioKey_01"

    $resBlank = Invoke-BatScript -BatPath $installTemplateBat -WorkingDirectory $tempRoot -RemoveEnvVars @("NO_PAUSE") -EnvOverrides @{
        UNC_SERVER_PATH               = $fixture.UncRoot
        PROGRAMDATA_ROOT              = $fixture.ProgData
        PROGRAMFILES_ROOT             = $fixture.ProgFiles
        REVIT_INSTALL_ROOT            = $fixture.RevitRoot
        GOOGLE_MAPS_API_KEY           = "   `t  "
        SYNTHETIC_GOOGLE_MAPS_REG_KEY = $regTarget
    }

    Assert-Equal 0 $resBlank.ExitCode "Expected exit code 0 for whitespace-only key. Output: $($resBlank.Stdout) $($resBlank.Stderr)"
    Assert-Equal "ExistingStudioKey_01" (Read-Hkcu64ApiKey -SubKeyPath $subKeyPath) "Whitespace-only input must preserve existing registry ApiKey."

    $resPadded = Invoke-BatScript -BatPath $installTemplateBat -WorkingDirectory $tempRoot -RemoveEnvVars @("NO_PAUSE") -EnvOverrides @{
        UNC_SERVER_PATH               = $fixture.UncRoot
        PROGRAMDATA_ROOT              = $fixture.ProgData
        PROGRAMFILES_ROOT             = $fixture.ProgFiles
        REVIT_INSTALL_ROOT            = $fixture.RevitRoot
        GOOGLE_MAPS_API_KEY           = "  RotatedStudioKey_02  "
        SYNTHETIC_GOOGLE_MAPS_REG_KEY = $regTarget
    }

    Assert-Equal 0 $resPadded.ExitCode "Expected exit code 0 for padded key. Output: $($resPadded.Stdout) $($resPadded.Stderr)"
    Assert-Equal "RotatedStudioKey_02" (Read-Hkcu64ApiKey -SubKeyPath $subKeyPath) "Padded input must trim leading/trailing whitespace."
    Assert-True (-not ($resPadded.Stdout + $resPadded.Stderr).Contains("RotatedStudioKey_02")) "Rotated secret key must never appear in stdout/stderr."
}

# --- Test 8: Unset GOOGLE_MAPS_API_KEY leaves registry untouched ---
Invoke-HkcuTestCase -Name "Install-Synthetic-Workstation skips registry write when GOOGLE_MAPS_API_KEY is unset" -Body {
    param($tempRoot, $regTarget, $subKeyPath)
    $fixture = New-ValidWorkstationUncFixture -TempRoot $tempRoot

    $res = Invoke-BatScript -BatPath $installTemplateBat -WorkingDirectory $tempRoot -RemoveEnvVars @("NO_PAUSE", "GOOGLE_MAPS_API_KEY") -EnvOverrides @{
        UNC_SERVER_PATH               = $fixture.UncRoot
        PROGRAMDATA_ROOT              = $fixture.ProgData
        PROGRAMFILES_ROOT             = $fixture.ProgFiles
        REVIT_INSTALL_ROOT            = $fixture.RevitRoot
        SYNTHETIC_GOOGLE_MAPS_REG_KEY = $regTarget
    }

    Assert-Equal 0 $res.ExitCode "Expected exit code 0 when GOOGLE_MAPS_API_KEY is unset."
    Assert-True ($null -eq (Read-Hkcu64ApiKey -SubKeyPath $subKeyPath)) "Registry key must not be created when GOOGLE_MAPS_API_KEY is unset."
}

# --- Test 9: Registry provisioning failure propagates non-zero exit code without secret leakage ---
Invoke-HkcuTestCase -Name "Install-Synthetic-Workstation propagates non-zero exit code on registry provisioning error" -Body {
    param($tempRoot, $regTarget, $subKeyPath)
    $fixture = New-ValidWorkstationUncFixture -TempRoot $tempRoot
    $secretKey = "SecretShouldNotLeakOnError_999"

    $res = Invoke-BatScript -BatPath $installTemplateBat -WorkingDirectory $tempRoot -RemoveEnvVars @("NO_PAUSE") -EnvOverrides @{
        UNC_SERVER_PATH               = $fixture.UncRoot
        PROGRAMDATA_ROOT              = $fixture.ProgData
        PROGRAMFILES_ROOT             = $fixture.ProgFiles
        REVIT_INSTALL_ROOT            = $fixture.RevitRoot
        GOOGLE_MAPS_API_KEY           = $secretKey
        SYNTHETIC_GOOGLE_MAPS_REG_KEY = "INVALID_HIVE\Software\Synthetic\Bad"
    }

    Assert-True ($res.ExitCode -ne 0) "Expected non-zero exit code when registry hive override is invalid."
    $combinedOutput = $res.Stdout + "`n" + $res.Stderr
    Assert-True (-not $combinedOutput.Contains($secretKey)) "Secret key must never leak on error."
}

# --- Test 10: Template reads $env:GOOGLE_MAPS_API_KEY in-process with Registry64 and never expands %GOOGLE_MAPS_API_KEY% ---
Invoke-TestCase -Name "Install-Synthetic-Workstation template uses in-process Registry64 and never expands secret on CLI" -Body {
    param($tempRoot)
    $content = [System.IO.File]::ReadAllText($installTemplateBat)
    Assert-True ($content -notmatch '%GOOGLE_MAPS_API_KEY%') "Template must never expand %GOOGLE_MAPS_API_KEY% in cmd.exe."
    Assert-True ($content.Contains('$env:GOOGLE_MAPS_API_KEY')) "Template must read `$env:GOOGLE_MAPS_API_KEY in-process in PowerShell."
    Assert-True ($content.Contains('RegistryView]::Registry64')) "Template must open 64-bit registry via RegistryView::Registry64."
    Assert-True ($content.Contains('HKLM\SOFTWARE\Synthetic\GoogleMaps')) "Template must default to HKLM\SOFTWARE\Synthetic\GoogleMaps."
}

Write-Host ""
Write-Host "Summary: $passed passed, $($failures.Count) failed."
if ($failures.Count -gt 0) {
    foreach ($f in $failures) {
        Write-Host "  - $f"
    }
    exit 1
}
exit 0
