<#
.SYNOPSIS
    Opt-in end-to-end msiexec smoke harness for the Synthetic Windows MSI installer.

.DESCRIPTION
    Exercises real per-machine msiexec installs, MajorUpgrade (1.0.0 -> 1.0.1),
    negative FIRMWIDE_SETTINGS_FILE rollback cases, single-feature REMOVE,
    legacy 2022/Assets cleanup, ProgramData ACL hardening, and full uninstall
    (with and without KEEP_FIRMWIDE_SETTINGS=1).

    SAFETY: By default this script runs in non-destructive Dry-Run mode and does
    NOT invoke msiexec or touch C:\ProgramData or C:\Program Files. Pass -Execute
    in an elevated (Administrator) sandbox/VM session to run live msiexec tests.

.PARAMETER Execute
    Opt-in switch to execute live msiexec scenarios on the current machine.
    Requires Administrator elevation. Aliased as -ExecuteLive.

.PARAMETER WorkDir
    Optional directory for staging 1.0.0/1.0.1 MSIs, fixtures, and msiexec logs.
    Defaults to a unique folder under $env:TEMP.

.PARAMETER MsiV1Path
    Optional path to a pre-built 1.0.0 Synthetic.msi (used with -SkipBuild).

.PARAMETER MsiV2Path
    Optional path to a pre-built 1.0.1 Synthetic.msi (used with -SkipBuild).

.PARAMETER SkipBuild
    Skip calling Build-SyntheticMsi.ps1 and use -MsiV1Path / -MsiV2Path directly.

.PARAMETER AllowOnHostWithExistingSynthetic
    Allow -Execute even if Synthetic is already installed in ProgramData,
    Program Files, or Windows Uninstall registry.

.PARAMETER KeepWorkDir
    Preserve $WorkDir (including msiexec verbose logs) after execution.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File installer\SmokeTest-SyntheticMsi.ps1
    Runs non-destructive dry-run validation and prints the full test plan.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File installer\SmokeTest-SyntheticMsi.ps1 -Execute
    Builds 1.0.0 and 1.0.1 MSIs and runs all live msiexec scenarios in an elevated VM/sandbox.
#>
[CmdletBinding()]
param(
    [Alias("ExecuteLive")]
    [switch]$Execute,

    [string]$WorkDir = "",

    [string]$MsiV1Path = "",

    [string]$MsiV2Path = "",

    [switch]$SkipBuild,

    [switch]$AllowOnHostWithExistingSynthetic,

    [switch]$KeepWorkDir
)

$ErrorActionPreference = "Stop"

$scriptDir = $PSScriptRoot
$buildScript = Join-Path $scriptDir "Build-SyntheticMsi.ps1"
$verifyScript = Join-Path $scriptDir "Verify-SyntheticMsi.ps1"

if (-not (Test-Path -LiteralPath $buildScript)) {
    throw "Required script not found: '$buildScript'."
}
if (-not (Test-Path -LiteralPath $verifyScript)) {
    throw "Required script not found: '$verifyScript'."
}

$programDataSyntheticRoot = "C:\ProgramData\Synthetic"
$programDataOverrideJson = Join-Path $programDataSyntheticRoot "SyntheticSettings.json"
$programDataAddinsRoot = "C:\ProgramData\Autodesk\Revit\Addins"
$programDataAddinSynthetic = Join-Path $programDataAddinsRoot "Synthetic"
$programFilesAddinsRoot = "C:\Program Files\Autodesk\Revit\Addins"
$programFilesAddinSynthetic = Join-Path $programFilesAddinsRoot "Synthetic"
$revit2027ExePath = "C:\Program Files\Autodesk\Revit 2027\Revit.exe"
$googleMapsSubKeyPath = "SOFTWARE\Synthetic\GoogleMaps"

function Test-GoogleMapsRegistryExists {
    $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $subKey = $baseKey.OpenSubKey($googleMapsSubKeyPath, $false)
        if ($null -ne $subKey) {
            $subKey.Dispose()
            return $true
        }
        return $false
    }
    finally {
        $baseKey.Dispose()
    }
}

function Get-GoogleMapsRegistryValue {
    param([string]$ValueName)
    $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $subKey = $baseKey.OpenSubKey($googleMapsSubKeyPath, $false)
        if ($null -eq $subKey) {
            return $null
        }
        try {
            return $subKey.GetValue($ValueName, $null)
        }
        finally {
            $subKey.Dispose()
        }
    }
    finally {
        $baseKey.Dispose()
    }
}

function Set-GoogleMapsRegistryDword {
    param([string]$ValueName, [int]$Value)
    $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $subKey = $baseKey.CreateSubKey($googleMapsSubKeyPath, $true)
        try {
            $subKey.SetValue($ValueName, $Value, [Microsoft.Win32.RegistryValueKind]::DWord)
        }
        finally {
            $subKey.Dispose()
        }
    }
    finally {
        $baseKey.Dispose()
    }
}

function Remove-GoogleMapsRegistryCleanup {
    $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $baseKey.DeleteSubKeyTree($googleMapsSubKeyPath, $false)
        $parent = $baseKey.OpenSubKey("SOFTWARE\Synthetic", $false)
        if ($null -ne $parent) {
            $isEmpty = ($parent.SubKeyCount -eq 0 -and $parent.ValueCount -eq 0)
            $parent.Dispose()
            if ($isEmpty) {
                $baseKey.DeleteSubKey("SOFTWARE\Synthetic", $false)
            }
        }
    }
    finally {
        $baseKey.Dispose()
    }
}

function Assert-LogRedactsSecrets {
    param(
        [string]$LogPath,
        [string[]]$Secrets
    )
    Assert-Condition (Test-Path -LiteralPath $LogPath) "Expected MSI log file at '$LogPath'."
    $logText = Get-Content -LiteralPath $LogPath -Raw
    foreach ($secret in $Secrets) {
        if (-not [string]::IsNullOrEmpty($secret)) {
            Assert-Condition (-not $logText.Contains($secret)) "SECURITY VIOLATION: MSI verbose log '$LogPath' leaked plaintext secret!"
        }
    }
}

function Test-IsAdministrator {
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object System.Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-Condition {
    param(
        [bool]$Condition,
        [string]$Message
    )
    if (-not $Condition) {
        throw "SMOKE ASSERTION FAILED: $Message"
    }
}

function Get-InstalledSyntheticEntry {
    $uninstallPaths = @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )
    foreach ($path in $uninstallPaths) {
        $match = Get-ItemProperty -Path $path -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -eq "Synthetic for Revit" } |
            Select-Object -First 1
        if ($null -ne $match) {
            return $match
        }
    }
    return $null
}

function Invoke-MsiExec {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments,

        [Parameter(Mandatory = $true)]
        [string]$LogPath,

        [switch]$ExpectFailure
    )

    $allArgs = @($Arguments + @("/l*v", $LogPath))
    Write-Host "  msiexec $($allArgs -join ' ')" -ForegroundColor DarkGray
    $proc = Start-Process -FilePath "msiexec.exe" -ArgumentList $allArgs -Wait -PassThru -NoNewWindow
    $code = $proc.ExitCode

    if ($ExpectFailure) {
        Assert-Condition ($code -ne 0) "Expected msiexec to abort non-zero, but it exited with 0 (log: $LogPath)."
    }
    else {
        Assert-Condition ($code -eq 0 -or $code -eq 3010) "msiexec failed with exit code $code (log: $LogPath)."
    }
    return $code
}

function Assert-ProgramDataHardenedAcl {
    param([string]$TargetDir)

    Assert-Condition (Test-Path -LiteralPath $TargetDir) "Expected directory to exist: '$TargetDir'."

    $acl = Get-Acl -LiteralPath $TargetDir
    Assert-Condition ($acl.AreAccessRulesProtected) "Expected inheritance to be disabled (D:P) on '$TargetDir'."

    $usersSid = New-Object System.Security.Principal.SecurityIdentifier("S-1-5-32-545") # BUILTIN\Users
    $adminsSid = New-Object System.Security.Principal.SecurityIdentifier("S-1-5-32-544") # BUILTIN\Administrators
    $systemSid = New-Object System.Security.Principal.SecurityIdentifier("S-1-5-18")    # NT AUTHORITY\SYSTEM

    $writeRights = [System.Security.AccessControl.FileSystemRights]::Write -bor
        [System.Security.AccessControl.FileSystemRights]::Modify -bor
        [System.Security.AccessControl.FileSystemRights]::FullControl -bor
        [System.Security.AccessControl.FileSystemRights]::Delete -bor
        [System.Security.AccessControl.FileSystemRights]::CreateFiles -bor
        [System.Security.AccessControl.FileSystemRights]::CreateDirectories

    $hasSystemFull = $false
    $hasAdminFull = $false
    $hasUsersReadExec = $false

    foreach ($rule in $acl.Access) {
        $sid = $rule.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier])
        if ($rule.AccessControlType -eq [System.Security.AccessControl.AccessControlType]::Allow) {
            if ($sid.Equals($systemSid) -and (($rule.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]::FullControl) -eq [System.Security.AccessControl.FileSystemRights]::FullControl)) {
                $hasSystemFull = $true
            }
            if ($sid.Equals($adminsSid) -and (($rule.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]::FullControl) -eq [System.Security.AccessControl.FileSystemRights]::FullControl)) {
                $hasAdminFull = $true
            }
            if ($sid.Equals($usersSid)) {
                Assert-Condition (($rule.FileSystemRights -band $writeRights) -eq 0) "BUILTIN\Users must NOT have write/modify/delete rights on '$TargetDir' (found: $($rule.FileSystemRights))."
                if (($rule.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]::ReadAndExecute) -eq [System.Security.AccessControl.FileSystemRights]::ReadAndExecute) {
                    $hasUsersReadExec = $true
                }
            }
        }
    }

    Assert-Condition $hasSystemFull "Expected SYSTEM FullControl rule on '$TargetDir'."
    Assert-Condition $hasAdminFull "Expected Administrators FullControl rule on '$TargetDir'."
    Assert-Condition $hasUsersReadExec "Expected BUILTIN\Users ReadAndExecute rule on '$TargetDir'."

    $icaclsOutput = (& icacls.exe $TargetDir) -join "`n"
    Assert-Condition ($LASTEXITCODE -eq 0) "icacls.exe failed on '$TargetDir'."
    Assert-Condition ($icaclsOutput -match "BUILTIN\\Users:\(OI\)\(CI\)\(RX\)") "Expected icacls BUILTIN\Users:(OI)(CI)(RX) on '$TargetDir'. Output:`n$icaclsOutput"
}

$smokePlan = @(
    [pscustomobject]@{
        Step = "1. Fresh silent install (no FIRMWIDE_SETTINGS_FILE, no GOOGLE_MAPS_API_KEY)"
        Command = 'msiexec /i Synthetic-1.0.0.msi /qn /norestart ADDLOCAL=Revit2023'
        Checks = 'C:\ProgramData\Synthetic hardened ACLs (Users RX only, no write), no override file, no HKLM\SOFTWARE\Synthetic\GoogleMaps, sanitized generic Payload\2023\SyntheticSettings.json'
    },
    [pscustomobject]@{
        Step = "2a. Negative FIRMWIDE_SETTINGS_FILE rollback checks"
        Command = 'msiexec /i Synthetic-1.0.0.msi /qn /norestart ADDLOCAL=Revit2023 FIRMWIDE_SETTINGS_FILE=<missing|dir|malformed>'
        Checks = 'Non-zero exit code for missing file, directory path, and malformed JSON; rollback leaves override absent'
    },
    [pscustomobject]@{
        Step = "2b. Positive FIRMWIDE_SETTINGS_FILE + GOOGLE_MAPS_API_KEY install"
        Command = 'msiexec /i Synthetic-1.0.0.msi /qn /norestart ADDLOCAL=Revit2023 FIRMWIDE_SETTINGS_FILE=<firm-v1.json> GOOGLE_MAPS_API_KEY=<redacted>'
        Checks = 'Exit code 0; C:\ProgramData\Synthetic\SyntheticSettings.json matches firm-v1.json; 64-bit HKLM\SOFTWARE\Synthetic\GoogleMaps\ApiKey written; zero plaintext key in /l*v log'
    },
    [pscustomobject]@{
        Step = "3a. MajorUpgrade 1.0.0 -> 1.0.1 (omit FIRMWIDE_SETTINGS_FILE & GOOGLE_MAPS_API_KEY + newly added Revit 2027)"
        Command = 'msiexec /i Synthetic-1.0.1.msi /qn /norestart'
        Checks = 'DisplayVersion == 1.0.1; firm-v1.json, existing ApiKey, and REG_DWORD guardrails preserved; Revit2027 auto-detected (MigrateFeatureStates="no")'
    },
    [pscustomobject]@{
        Step = "3b. MajorUpgrade 1.0.0 -> 1.0.1 (supply new FIRMWIDE_SETTINGS_FILE + rotated GOOGLE_MAPS_API_KEY)"
        Command = 'msiexec /i Synthetic-1.0.1.msi /qn /norestart FIRMWIDE_SETTINGS_FILE=<firm-v2.json> GOOGLE_MAPS_API_KEY=<redacted>'
        Checks = 'DisplayVersion == 1.0.1; firm-v2.json overwritten; ApiKey rotated; REG_DWORD guardrails preserved; zero plaintext key in /l*v log'
    },
    [pscustomobject]@{
        Step = "3c. Maintenance Change (whitespace-only GOOGLE_MAPS_API_KEY preserves, new key rotates)"
        Command = 'msiexec /i Synthetic-1.0.1.msi /qn /norestart REINSTALL=Revit2027 GOOGLE_MAPS_API_KEY="   " | <rotated>'
        Checks = 'Whitespace-only input preserves existing ApiKey; new key rotates ApiKey with zero log leakage'
    },
    [pscustomobject]@{
        Step = "4a. Single-feature removal (REMOVE=Revit2023)"
        Command = 'msiexec /i Synthetic-1.0.1.msi /qn /norestart REMOVE=Revit2023'
        Checks = 'Revit 2023 manifest/payload removed; Revit 2027, SyntheticSettings.json, and HKLM\SOFTWARE\Synthetic\GoogleMaps\ApiKey remain intact'
    },
    [pscustomobject]@{
        Step = "4b. Legacy 2022 & recursive Assets cleanup on Revit2027-only host"
        Command = 'msiexec /i Synthetic-1.0.1.msi /qn /norestart ADDLOCAL=Revit2027 FIRMWIDE_SETTINGS_FILE=<firm-v2.json> GOOGLE_MAPS_API_KEY=<redacted>'
        Checks = 'Synthetic2022.addin, nested Assets\Templates\, and flat ProgramData\...\Synthetic\ artifacts removed'
    },
    [pscustomobject]@{
        Step = "4c. Full uninstall with KEEP_FIRMWIDE_SETTINGS=1"
        Command = 'msiexec /x Synthetic-1.0.1.msi /qn /norestart KEEP_FIRMWIDE_SETTINGS=1'
        Checks = 'Binaries/manifests removed; SyntheticSettings.json preserved; HKLM\SOFTWARE\Synthetic\GoogleMaps deleted'
    },
    [pscustomobject]@{
        Step = "4d. Full uninstall without KEEP_FIRMWIDE_SETTINGS"
        Command = 'msiexec /x Synthetic-1.0.1.msi /qn /norestart'
        Checks = 'Binaries, manifests, override file, empty C:\ProgramData\Synthetic\, and HKLM\SOFTWARE\Synthetic\GoogleMaps removed'
    }
)

if (-not $Execute) {
    Write-Host "DRY-RUN MODE (non-destructive): SmokeTest-SyntheticMsi.ps1 validated." -ForegroundColor Cyan
    Write-Host "Pass -Execute in an elevated VM/sandbox to run live msiexec scenarios." -ForegroundColor Yellow
    Write-Host ""
    foreach ($item in $smokePlan) {
        Write-Host "[$($item.Step)]" -ForegroundColor Green
        Write-Host "  Cmd:    $($item.Command)"
        Write-Host "  Verify: $($item.Checks)"
    }
    exit 0
}

if (-not (Test-IsAdministrator)) {
    throw "Live -Execute mode requires an elevated (Administrator) PowerShell session."
}

if (-not $AllowOnHostWithExistingSynthetic) {
    $existingInstall = Get-InstalledSyntheticEntry
    if ($null -ne $existingInstall) {
        throw "Synthetic for Revit ($($existingInstall.DisplayVersion)) is already installed. Aborting to protect host state (pass -AllowOnHostWithExistingSynthetic to override)."
    }
    foreach ($guardPath in @($programDataSyntheticRoot, $programDataAddinSynthetic, $programFilesAddinSynthetic)) {
        if (Test-Path -LiteralPath $guardPath) {
            throw "Existing Synthetic host folder detected at '$guardPath'. Aborting to protect host state (pass -AllowOnHostWithExistingSynthetic to override)."
        }
    }
    if (Test-GoogleMapsRegistryExists) {
        throw "Existing 64-bit HKLM:\SOFTWARE\Synthetic\GoogleMaps registry key detected. Aborting to protect host state (pass -AllowOnHostWithExistingSynthetic to override)."
    }
}

if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    $WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ("SyntheticMsiSmoke_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
}
$WorkDir = [System.IO.Path]::GetFullPath($WorkDir)
New-Item -ItemType Directory -Path $WorkDir -Force | Out-Null

$logsDir = Join-Path $WorkDir "logs"
$fixturesDir = Join-Path $WorkDir "fixtures"
New-Item -ItemType Directory -Path $logsDir, $fixturesDir -Force | Out-Null

$createdMockRevit2027 = $false
$createdMockRevit2027Dir = $false
$activeMsiForCleanup = $null

try {
    if ($SkipBuild) {
        Assert-Condition (-not [string]::IsNullOrWhiteSpace($MsiV1Path) -and (Test-Path -LiteralPath $MsiV1Path)) "Valid -MsiV1Path is required when -SkipBuild is set."
        Assert-Condition (-not [string]::IsNullOrWhiteSpace($MsiV2Path) -and (Test-Path -LiteralPath $MsiV2Path)) "Valid -MsiV2Path is required when -SkipBuild is set."
        $msiV1 = (Resolve-Path -LiteralPath $MsiV1Path).Path
        $msiV2 = (Resolve-Path -LiteralPath $MsiV2Path).Path
    }
    else {
        $stagingV1 = Join-Path $WorkDir "staging-1.0.0"
        $stagingV2 = Join-Path $WorkDir "staging-1.0.1"
        $msiV1 = Join-Path $WorkDir "Synthetic-1.0.0.msi"
        $msiV2 = Join-Path $WorkDir "Synthetic-1.0.1.msi"

        Write-Host "Building 1.0.0 MSI for smoke test..." -ForegroundColor Cyan
        & $buildScript -Configuration "Release" -StagingRoot $stagingV1 -RunId "smoke100" -SyntheticVersion "1.0.0"
        Copy-Item -LiteralPath (Join-Path $scriptDir "Synthetic.Installer\bin\x64\Release\Synthetic.msi") -Destination $msiV1 -Force

        Write-Host "Building 1.0.1 MSI for smoke test..." -ForegroundColor Cyan
        & $buildScript -Configuration "Release" -StagingRoot $stagingV2 -RunId "smoke101" -SyntheticVersion "1.0.1"
        Copy-Item -LiteralPath (Join-Path $scriptDir "Synthetic.Installer\bin\x64\Release\Synthetic.msi") -Destination $msiV2 -Force
    }

    $firmV1Json = Join-Path $fixturesDir "firm-v1.json"
    $firmV2Json = Join-Path $fixturesDir "firm-v2.json"
    $malformedJson = Join-Path $fixturesDir "malformed.json"
    $missingJson = Join-Path $fixturesDir "does-not-exist.json"
    $dirAsFile = Join-Path $fixturesDir "not-a-file-dir"
    New-Item -ItemType Directory -Path $dirAsFile -Force | Out-Null

    '{"Settings":{"Worksets":{"WorksetFile":"FirmV1Worksets.xlsx"}}}' | Set-Content -LiteralPath $firmV1Json -Encoding UTF8
    '{"Settings":{"Worksets":{"WorksetFile":"FirmV2Worksets.xlsx"}}}' | Set-Content -LiteralPath $firmV2Json -Encoding UTF8
    '{ "Settings": [ broken json' | Set-Content -LiteralPath $malformedJson -Encoding UTF8

    $firmV1Hash = (Get-FileHash -LiteralPath $firmV1Json -Algorithm SHA256).Hash
    $firmV2Hash = (Get-FileHash -LiteralPath $firmV2Json -Algorithm SHA256).Hash
    $gmapsKeyV1 = "AIzaSySmokeTestKeyV1_9x8y7z"
    $gmapsKeyV2 = "AIzaSySmokeTestKeyV2_4a5b6c"
    $gmapsKeyV3 = "AIzaSySmokeTestKeyV3_7d8e9f"
    $allTestSecrets = @($gmapsKeyV1, $gmapsKeyV2, $gmapsKeyV3)

    # Scenario 1: Fresh silent install without FIRMWIDE_SETTINGS_FILE or GOOGLE_MAPS_API_KEY
    Write-Host "[1/4] Scenario 1: Silent install (no FIRMWIDE_SETTINGS_FILE, no GOOGLE_MAPS_API_KEY) + ACL & generic defaults..." -ForegroundColor Cyan
    $activeMsiForCleanup = $msiV1
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV1`"", "/qn", "/norestart", "ADDLOCAL=Revit2023") -LogPath (Join-Path $logsDir "01-install-generic.log")
    Assert-ProgramDataHardenedAcl -TargetDir $programDataSyntheticRoot
    Assert-Condition (-not (Test-Path -LiteralPath $programDataOverrideJson)) "Override file must NOT exist when FIRMWIDE_SETTINGS_FILE was omitted."
    Assert-Condition (-not (Test-GoogleMapsRegistryExists)) "HKLM\SOFTWARE\Synthetic\GoogleMaps must NOT exist when GOOGLE_MAPS_API_KEY was omitted."

    $payload2023Settings = Join-Path $programDataAddinSynthetic "Payload\2023\SyntheticSettings.json"
    Assert-Condition (Test-Path -LiteralPath (Join-Path $programDataAddinsRoot "2023\Synthetic2023.addin")) "Expected Synthetic2023.addin to be installed."
    Assert-Condition (Test-Path -LiteralPath (Join-Path $programDataAddinSynthetic "Bootstrap\v1\Synthetic.Bootstrap2023.dll")) "Expected Synthetic.Bootstrap2023.dll to be installed."
    Assert-Condition (Test-Path -LiteralPath $payload2023Settings) "Expected generic Payload\2023\SyntheticSettings.json to be installed."
    $genericRaw = Get-Content -LiteralPath $payload2023Settings -Raw
    $null = $genericRaw | ConvertFrom-Json
    Assert-Condition ($genericRaw -notmatch '\[ENTER_PATH_HERE\]') "Generic SyntheticSettings.json must not contain '[ENTER_PATH_HERE]'."
    Assert-Condition ($genericRaw -notmatch 'INC Worksets\.xlsx') "Generic SyntheticSettings.json must not contain 'INC Worksets.xlsx'."

    $null = Invoke-MsiExec -Arguments @("/x", "`"$msiV1`"", "/qn", "/norestart") -LogPath (Join-Path $logsDir "01b-uninstall.log")
    $activeMsiForCleanup = $null

    # Scenario 2: Negative FIRMWIDE_SETTINGS_FILE cases + positive override write
    Write-Host "[2/4] Scenario 2: FIRMWIDE_SETTINGS_FILE validation & rollback..." -ForegroundColor Cyan
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV1`"", "/qn", "/norestart", "ADDLOCAL=Revit2023", "FIRMWIDE_SETTINGS_FILE=`"$missingJson`"") -LogPath (Join-Path $logsDir "02a-missing.log") -ExpectFailure
    Assert-Condition (-not (Test-Path -LiteralPath $programDataOverrideJson)) "Rollback must leave override file absent after missing FIRMWIDE_SETTINGS_FILE."

    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV1`"", "/qn", "/norestart", "ADDLOCAL=Revit2023", "FIRMWIDE_SETTINGS_FILE=`"$dirAsFile`"") -LogPath (Join-Path $logsDir "02b-directory.log") -ExpectFailure
    Assert-Condition (-not (Test-Path -LiteralPath $programDataOverrideJson)) "Rollback must leave override file absent after directory FIRMWIDE_SETTINGS_FILE."

    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV1`"", "/qn", "/norestart", "ADDLOCAL=Revit2023", "FIRMWIDE_SETTINGS_FILE=`"$malformedJson`"") -LogPath (Join-Path $logsDir "02c-malformed.log") -ExpectFailure
    Assert-Condition (-not (Test-Path -LiteralPath $programDataOverrideJson)) "Rollback must leave override file absent after malformed JSON."

    $activeMsiForCleanup = $msiV1
    $log02d = Join-Path $logsDir "02d-valid.log"
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV1`"", "/qn", "/norestart", "ADDLOCAL=Revit2023", "FIRMWIDE_SETTINGS_FILE=`"$firmV1Json`"", "GOOGLE_MAPS_API_KEY=`"$gmapsKeyV1`"") -LogPath $log02d
    Assert-Condition (Test-Path -LiteralPath $programDataOverrideJson) "Expected override file after valid FIRMWIDE_SETTINGS_FILE."
    Assert-Condition ((Get-FileHash -LiteralPath $programDataOverrideJson -Algorithm SHA256).Hash -eq $firmV1Hash) "Override file content must match firm-v1.json."
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "ApiKey") -eq $gmapsKeyV1) "Expected 64-bit HKLM\SOFTWARE\Synthetic\GoogleMaps\ApiKey to equal v1 key."
    Assert-LogRedactsSecrets -LogPath $log02d -Secrets $allTestSecrets

    # Seed IT REG_DWORD guardrail to verify MajorUpgrade preserves it
    Set-GoogleMapsRegistryDword -ValueName "TileCacheMaxMb" -Value 2048

    # Scenario 3: MajorUpgrade 1.0.0 -> 1.0.1
    Write-Host "[3/4] Scenario 3: MajorUpgrade (1.0.0 -> 1.0.1)..." -ForegroundColor Cyan
    if (-not (Test-Path -LiteralPath $revit2027ExePath)) {
        $revit2027Dir = Split-Path -Parent $revit2027ExePath
        if (-not (Test-Path -LiteralPath $revit2027Dir)) {
            New-Item -ItemType Directory -Path $revit2027Dir -Force | Out-Null
            $createdMockRevit2027Dir = $true
        }
        [System.IO.File]::WriteAllBytes($revit2027ExePath, @())
        $createdMockRevit2027 = $true
    }

    # 3a: Upgrade omitting FIRMWIDE_SETTINGS_FILE & GOOGLE_MAPS_API_KEY -> preserves override, key, and REG_DWORD guardrails, detects newly added Revit 2027
    $activeMsiForCleanup = $msiV2
    $log03a = Join-Path $logsDir "03a-upgrade-preserve.log"
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "ADDLOCAL=Revit2023,Revit2027") -LogPath $log03a
    $installedEntry = Get-InstalledSyntheticEntry
    Assert-Condition ($null -ne $installedEntry -and $installedEntry.DisplayVersion -eq "1.0.1") "Expected DisplayVersion == '1.0.1' after MajorUpgrade."
    Assert-Condition ((Get-FileHash -LiteralPath $programDataOverrideJson -Algorithm SHA256).Hash -eq $firmV1Hash) "Expected MajorUpgrade without FIRMWIDE_SETTINGS_FILE to preserve firm-v1.json."
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "ApiKey") -eq $gmapsKeyV1) "Expected MajorUpgrade without GOOGLE_MAPS_API_KEY to preserve v1 ApiKey."
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "TileCacheMaxMb") -eq 2048) "Expected MajorUpgrade to preserve IT REG_DWORD TileCacheMaxMb guardrail."
    Assert-LogRedactsSecrets -LogPath $log03a -Secrets $allTestSecrets
    Assert-Condition (Test-Path -LiteralPath (Join-Path $programFilesAddinsRoot "2027\Synthetic2027.addin")) "Expected Revit 2027 .addin manifest under Program Files."
    Assert-Condition (Test-Path -LiteralPath (Join-Path $programFilesAddinSynthetic "Bootstrap\v1\Synthetic.Bootstrap2027.dll")) "Expected Synthetic.Bootstrap2027.dll under Program Files."

    # 3b: Fresh 1.0.0 -> 1.0.1 upgrade supplying new FIRMWIDE_SETTINGS_FILE & GOOGLE_MAPS_API_KEY -> overwrites override and rotates key while preserving guardrails
    $null = Invoke-MsiExec -Arguments @("/x", "`"$msiV2`"", "/qn", "/norestart") -LogPath (Join-Path $logsDir "03b-reset-uninstall.log")
    $activeMsiForCleanup = $msiV1
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV1`"", "/qn", "/norestart", "ADDLOCAL=Revit2023", "FIRMWIDE_SETTINGS_FILE=`"$firmV1Json`"", "GOOGLE_MAPS_API_KEY=`"$gmapsKeyV1`"") -LogPath (Join-Path $logsDir "03c-install-v1.log")
    Set-GoogleMapsRegistryDword -ValueName "TileCacheMaxMb" -Value 2048
    $activeMsiForCleanup = $msiV2
    $log03d = Join-Path $logsDir "03d-upgrade-overwrite.log"
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "FIRMWIDE_SETTINGS_FILE=`"$firmV2Json`"", "GOOGLE_MAPS_API_KEY=`"$gmapsKeyV2`"") -LogPath $log03d
    $installedEntry = Get-InstalledSyntheticEntry
    Assert-Condition ($null -ne $installedEntry -and $installedEntry.DisplayVersion -eq "1.0.1") "Expected DisplayVersion == '1.0.1' after second MajorUpgrade."
    Assert-Condition ((Get-FileHash -LiteralPath $programDataOverrideJson -Algorithm SHA256).Hash -eq $firmV2Hash) "Expected MajorUpgrade with FIRMWIDE_SETTINGS_FILE to overwrite override with firm-v2.json."
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "ApiKey") -eq $gmapsKeyV2) "Expected MajorUpgrade with GOOGLE_MAPS_API_KEY to rotate ApiKey to v2."
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "TileCacheMaxMb") -eq 2048) "Expected MajorUpgrade key rotation to preserve IT REG_DWORD TileCacheMaxMb guardrail."
    Assert-LogRedactsSecrets -LogPath $log03d -Secrets $allTestSecrets
    Assert-Condition (Test-Path -LiteralPath (Join-Path $programFilesAddinsRoot "2027\Synthetic2027.addin")) "Expected auto-detected Revit 2027 feature when MigrateFeatureStates='no'."

    # 3c: Maintenance Change (whitespace-only GOOGLE_MAPS_API_KEY preserves v2; new key rotates to v3)
    $log03e = Join-Path $logsDir "03e-change-whitespace.log"
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "REINSTALL=Revit2027", "GOOGLE_MAPS_API_KEY=`"   `"") -LogPath $log03e
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "ApiKey") -eq $gmapsKeyV2) "Expected whitespace-only GOOGLE_MAPS_API_KEY on Maintenance Change to preserve v2 ApiKey."
    $log03f = Join-Path $logsDir "03f-change-rotate.log"
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "REINSTALL=Revit2027", "GOOGLE_MAPS_API_KEY=`"$gmapsKeyV3`"") -LogPath $log03f
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "ApiKey") -eq $gmapsKeyV3) "Expected Maintenance Change with new GOOGLE_MAPS_API_KEY to rotate ApiKey to v3."
    Assert-LogRedactsSecrets -LogPath $log03f -Secrets $allTestSecrets

    # Scenario 4: Single-feature REMOVE, legacy cleanup, and full uninstall (with/without KEEP_FIRMWIDE_SETTINGS)
    Write-Host "[4/4] Scenario 4: Single-feature REMOVE, legacy cleanup, & full uninstall..." -ForegroundColor Cyan
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "ADDLOCAL=Revit2023,Revit2027") -LogPath (Join-Path $logsDir "04a-ensure-2023-2027.log")
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "REMOVE=Revit2023") -LogPath (Join-Path $logsDir "04b-remove-2023.log")
    Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $programDataAddinsRoot "2023\Synthetic2023.addin"))) "Expected Synthetic2023.addin to be removed after REMOVE=Revit2023."
    Assert-Condition (Test-Path -LiteralPath (Join-Path $programFilesAddinsRoot "2027\Synthetic2027.addin")) "Expected Synthetic2027.addin to remain after REMOVE=Revit2023."
    Assert-Condition (Test-Path -LiteralPath $programDataOverrideJson) "Expected Firmwide Settings override to remain intact after single-feature REMOVE=Revit2023."
    Assert-Condition ((Get-GoogleMapsRegistryValue -ValueName "ApiKey") -eq $gmapsKeyV3) "Expected HKLM\SOFTWARE\Synthetic\GoogleMaps\ApiKey to remain intact after single-feature REMOVE=Revit2023."

    # Legacy cleanup on Revit2027-only host
    $null = Invoke-MsiExec -Arguments @("/x", "`"$msiV2`"", "/qn", "/norestart") -LogPath (Join-Path $logsDir "04c-clean-before-legacy.log")
    $activeMsiForCleanup = $null

    $legacy2022Dir = Join-Path $programDataAddinsRoot "2022"
    $legacy2022Addin = Join-Path $legacy2022Dir "Synthetic2022.addin"
    $legacyAssetsNestedDir = Join-Path $programDataAddinSynthetic "Assets\Templates"
    $legacyAssetsNestedFile = Join-Path $legacyAssetsNestedDir "legacy.txt"
    $legacyFlatSettings = Join-Path $programDataAddinSynthetic "SyntheticSettings.json"
    New-Item -ItemType Directory -Path $legacy2022Dir, $legacyAssetsNestedDir -Force | Out-Null
    "<RevitAddIns/>" | Set-Content -LiteralPath $legacy2022Addin -Encoding UTF8
    "legacy" | Set-Content -LiteralPath $legacyAssetsNestedFile -Encoding UTF8
    "{}" | Set-Content -LiteralPath $legacyFlatSettings -Encoding UTF8

    $activeMsiForCleanup = $msiV2
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "ADDLOCAL=Revit2027", "FIRMWIDE_SETTINGS_FILE=`"$firmV2Json`"", "GOOGLE_MAPS_API_KEY=`"$gmapsKeyV2`"") -LogPath (Join-Path $logsDir "04d-legacy-cleanup.log")
    Assert-Condition (-not (Test-Path -LiteralPath $legacy2022Addin)) "Expected legacy Synthetic2022.addin to be removed on Revit2027-only host."
    Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $programDataAddinSynthetic "Assets"))) "Expected legacy Assets\Templates tree to be recursively removed on Revit2027-only host."
    Assert-Condition (-not (Test-Path -LiteralPath $legacyFlatSettings)) "Expected legacy flat SyntheticSettings.json to be removed."

    # Full uninstall with KEEP_FIRMWIDE_SETTINGS=1 (must STILL delete HKLM\SOFTWARE\Synthetic\GoogleMaps)
    $null = Invoke-MsiExec -Arguments @("/x", "`"$msiV2`"", "/qn", "/norestart", "KEEP_FIRMWIDE_SETTINGS=1") -LogPath (Join-Path $logsDir "04e-uninstall-keep.log")
    $activeMsiForCleanup = $null
    Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $programFilesAddinsRoot "2027\Synthetic2027.addin"))) "Expected Synthetic2027.addin to be removed on uninstall."
    Assert-Condition (Test-Path -LiteralPath $programDataOverrideJson) "Expected override file to be preserved when KEEP_FIRMWIDE_SETTINGS=1."
    Assert-Condition (-not (Test-GoogleMapsRegistryExists)) "Expected HKLM\SOFTWARE\Synthetic\GoogleMaps to be removed on full uninstall even when KEEP_FIRMWIDE_SETTINGS=1."

    # Full uninstall without KEEP_FIRMWIDE_SETTINGS
    $activeMsiForCleanup = $msiV2
    $null = Invoke-MsiExec -Arguments @("/i", "`"$msiV2`"", "/qn", "/norestart", "ADDLOCAL=Revit2027", "FIRMWIDE_SETTINGS_FILE=`"$firmV2Json`"", "GOOGLE_MAPS_API_KEY=`"$gmapsKeyV2`"") -LogPath (Join-Path $logsDir "04f-reinstall-for-purge.log")
    $null = Invoke-MsiExec -Arguments @("/x", "`"$msiV2`"", "/qn", "/norestart") -LogPath (Join-Path $logsDir "04g-uninstall-purge.log")
    $activeMsiForCleanup = $null
    Assert-Condition (-not (Test-Path -LiteralPath $programDataOverrideJson)) "Expected override file to be removed on full uninstall."
    Assert-Condition (-not (Test-Path -LiteralPath $programDataSyntheticRoot)) "Expected empty C:\ProgramData\Synthetic directory to be removed on full uninstall."
    Assert-Condition (-not (Test-GoogleMapsRegistryExists)) "Expected HKLM\SOFTWARE\Synthetic\GoogleMaps to be removed on full uninstall."

    Write-Host "ALL MSI SMOKE SCENARIOS PASSED." -ForegroundColor Green
}
finally {
    if ($null -ne $activeMsiForCleanup -and (Test-Path -LiteralPath $activeMsiForCleanup)) {
        try {
            Start-Process -FilePath "msiexec.exe" -ArgumentList @("/x", "`"$activeMsiForCleanup`"", "/qn", "/norestart") -Wait -NoNewWindow | Out-Null
        }
        catch {
            Write-Warning "Best-effort MSI cleanup failed: $_"
        }
    }
    if ($createdMockRevit2027 -and (Test-Path -LiteralPath $revit2027ExePath)) {
        Remove-Item -LiteralPath $revit2027ExePath -Force -ErrorAction SilentlyContinue
    }
    if ($createdMockRevit2027Dir) {
        $revit2027Dir = Split-Path -Parent $revit2027ExePath
        if (Test-Path -LiteralPath $revit2027Dir) {
            Remove-Item -LiteralPath $revit2027Dir -Force -ErrorAction SilentlyContinue
        }
    }
    if (-not $AllowOnHostWithExistingSynthetic) {
        Remove-GoogleMapsRegistryCleanup
    }
    if (-not $KeepWorkDir -and (Test-Path -LiteralPath $WorkDir)) {
        Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
