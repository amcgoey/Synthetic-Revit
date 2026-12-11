param(
    [Parameter(Mandatory = $true)]
    [string]$MsiPath,

    [Parameter(Mandatory = $false)]
    [string]$ExpectedVersion = "",

    [Parameter(Mandatory = $false)]
    [string]$ExpectedGenericSettingsPath = ""
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $MsiPath)) {
    throw "MSI file not found at '$MsiPath'."
}

$resolvedMsiPath = (Resolve-Path -LiteralPath $MsiPath).Path

$installer = New-Object -ComObject WindowsInstaller.Installer
$msiOpenDatabaseModeReadOnly = 0
$database = $installer.GetType().InvokeMember(
    "OpenDatabase",
    "InvokeMethod",
    $null,
    $installer,
    @($resolvedMsiPath, $msiOpenDatabaseModeReadOnly)
)

function Get-MsiTableRows {
    param(
        [object]$Db,
        [string]$TableName
    )

    $rows = @()
    $tableCheckView = $Db.GetType().InvokeMember(
        "OpenView",
        "InvokeMethod",
        $null,
        $Db,
        @("SELECT `Name` FROM `_Tables` WHERE `Name` = '$TableName'")
    )
    $tableCheckView.GetType().InvokeMember("Execute", "InvokeMethod", $null, $tableCheckView, $null) | Out-Null
    $existsRecord = $tableCheckView.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $tableCheckView, $null)
    $tableCheckView.GetType().InvokeMember("Close", "InvokeMethod", $null, $tableCheckView, $null) | Out-Null
    if ($null -eq $existsRecord) {
        return $rows
    }

    $selectSql = 'SELECT * FROM `' + $TableName + '`'
    $view = $Db.GetType().InvokeMember(
        "OpenView",
        "InvokeMethod",
        $null,
        $Db,
        @($selectSql)
    )
    $view.GetType().InvokeMember("Execute", "InvokeMethod", $null, $view, $null) | Out-Null

    $colNamesRecord = $view.GetType().InvokeMember("ColumnInfo", "GetProperty", $null, $view, @(0))
    $colCount = $colNamesRecord.GetType().InvokeMember("FieldCount", "GetProperty", $null, $colNamesRecord, $null)
    $colNames = @()
    for ($i = 1; $i -le $colCount; $i++) {
        $colNames += $colNamesRecord.GetType().InvokeMember("StringData", "GetProperty", $null, $colNamesRecord, @($i))
    }

    while ($true) {
        $record = $view.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $view, $null)
        if ($null -eq $record) {
            break
        }
        $row = [ordered]@{}
        for ($i = 1; $i -le $colCount; $i++) {
            $val = $record.GetType().InvokeMember("StringData", "GetProperty", $null, $record, @($i))
            $row[$colNames[$i - 1]] = $val
        }
        $rows += [pscustomobject]$row
    }

    $view.GetType().InvokeMember("Close", "InvokeMethod", $null, $view, $null) | Out-Null
    return $rows
}

$failures = [System.Collections.Generic.List[string]]::new()
function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) {
        $failures.Add($Message)
    }
}

# 1. Inspect Property table
$properties = @{}
foreach ($r in (Get-MsiTableRows -Db $database -TableName "Property")) {
    $properties[$r.Property] = $r.Value
}

Assert-True ($properties["ProductName"] -eq "Synthetic for Revit") "Property ProductName must be 'Synthetic for Revit', got '$($properties['ProductName'])'."
Assert-True ($properties["Manufacturer"] -eq "Synthetic BIM") "Property Manufacturer must be 'Synthetic BIM', got '$($properties['Manufacturer'])'."
Assert-True (-not [string]::IsNullOrWhiteSpace($properties["UpgradeCode"])) "Property UpgradeCode must be present."
Assert-True ($properties["INSTALLLEVEL"] -eq "1") "Property INSTALLLEVEL must be '1', got '$($properties['INSTALLLEVEL'])'."
if (-not [string]::IsNullOrWhiteSpace($ExpectedVersion)) {
    Assert-True ($properties["ProductVersion"] -eq $ExpectedVersion) "Property ProductVersion must match '$ExpectedVersion', got '$($properties['ProductVersion'])'."
}

# 2. Inspect Directory table (split-root layout + C:\ProgramData\Synthetic)
$directories = @{}
foreach ($r in (Get-MsiTableRows -Db $database -TableName "Directory")) {
    $directories[$r.Directory] = $r
}

function Get-DirectoryChain {
    param([string]$DirId)
    $chain = @()
    $curr = $DirId
    $guard = 0
    while (-not [string]::IsNullOrWhiteSpace($curr) -and $directories.ContainsKey($curr) -and $guard -lt 30) {
        $chain += $curr
        $parent = $directories[$curr].Directory_Parent
        if ($parent -eq $curr) { break }
        $curr = $parent
        $guard++
    }
    return $chain
}

Assert-True ($directories.ContainsKey("SyntheticDataDir")) "Directory table must define 'SyntheticDataDir' (C:\ProgramData\Synthetic)."
if ($directories.ContainsKey("SyntheticDataDir")) {
    $chain = Get-DirectoryChain -DirId "SyntheticDataDir"
    Assert-True ($chain -contains "CommonAppDataFolder") "SyntheticDataDir must root under CommonAppDataFolder (ProgramData), chain: $($chain -join ' -> ')."
}

# 3. Inspect Feature table
$features = @{}
foreach ($r in (Get-MsiTableRows -Db $database -TableName "Feature")) {
    $features[$r.Feature] = $r
}

$revitYears = @("2023", "2024", "2025", "2026", "2027")
foreach ($yr in $revitYears) {
    $featId = "Revit$yr"
    Assert-True ($features.ContainsKey($featId)) "Feature '$featId' missing from Feature table."
    if ($features.ContainsKey($featId)) {
        Assert-True ($features[$featId].Level -eq "1000") "Feature '$featId' must default to Level='1000' (not 0), got '$($features[$featId].Level)'."
    }
}

# Check Condition table for Level=1 promotion
$conditions = Get-MsiTableRows -Db $database -TableName "Condition"
foreach ($yr in $revitYears) {
    $featId = "Revit$yr"
    $cond = $conditions | Where-Object { $_.Feature_ -eq $featId -and $_.Level -eq "1" }
    Assert-True ($null -ne $cond) "Condition table must promote '$featId' to Level='1' when Revit $yr is detected."
}

# 4. Inspect Component & FeatureComponents & File tables
$components = @{}
foreach ($r in (Get-MsiTableRows -Db $database -TableName "Component")) {
    $components[$r.Component] = $r
}

$featureComponents = Get-MsiTableRows -Db $database -TableName "FeatureComponents"
$files = Get-MsiTableRows -Db $database -TableName "File"

foreach ($f in $files) {
    $fileName = ($f.FileName -split '\|')[-1]
    Assert-True ($fileName -notlike "*.pdb") "File table must not contain PDB '$fileName'."
    Assert-True ($fileName -notlike "*.xml") "File table must not contain XML doc '$fileName'."
}

foreach ($yr in $revitYears) {
    $featId = "Revit$yr"
    $featCompIds = ($featureComponents | Where-Object { $_.Feature_ -eq $featId } | ForEach-Object { $_.Component_ })
    Assert-True ($featCompIds.Count -gt 0) "Feature '$featId' has no components."

    $expectedRoot = if ([int]$yr -lt 2027) { "CommonAppDataFolder" } else { "ProgramFiles64Folder" }
    foreach ($cid in $featCompIds) {
        $comp = $components[$cid]
        $chain = Get-DirectoryChain -DirId $comp.Directory_
        Assert-True ($chain -contains $expectedRoot) "Component '$cid' in '$featId' must route under '$expectedRoot', chain: $($chain -join ' -> ')."
    }

    $featFiles = $files | Where-Object { $featCompIds -contains $_.Component_ } | ForEach-Object { ($_.FileName -split '\|')[-1] }
    Assert-True ($featFiles -contains "Synthetic$yr.addin") "Feature '$featId' must contain 'Synthetic$yr.addin'."
    Assert-True ($featFiles -contains "Synthetic.Bootstrap$yr.dll") "Feature '$featId' must contain 'Synthetic.Bootstrap$yr.dll'."
    Assert-True ($featFiles -contains "Synthetic$yr.dll") "Feature '$featId' must contain 'Synthetic$yr.dll'."
    Assert-True ($featFiles -contains "SyntheticSettings.json") "Feature '$featId' must contain 'SyntheticSettings.json'."
    if ([int]$yr -ge 2025) {
        Assert-True ($featFiles -contains "Synthetic.Bootstrap$yr.deps.json") "Feature '$featId' (2025+) must contain 'Synthetic.Bootstrap$yr.deps.json'."
    }

    foreach ($otherYr in $revitYears) {
        if ($otherYr -eq $yr) { continue }
        $leaks = $featFiles | Where-Object { $_ -like "*$otherYr*" }
        Assert-True ($leaks.Count -eq 0) "Feature '$featId' leaked sibling-year files for $otherYr`: $($leaks -join ', ')."
    }
}

# 5. Inspect Core feature & Upgrade table
Assert-True ($features.ContainsKey("Core")) "Feature 'Core' missing from Feature table."
if ($features.ContainsKey("Core")) {
    Assert-True ($features["Core"].Level -eq "1") "Feature 'Core' must have Level='1', got '$($features['Core'].Level)'."
}
$coreCompIds = @($featureComponents | Where-Object { $_.Feature_ -eq "Core" } | ForEach-Object { $_.Component_ })
Assert-True ($coreCompIds -contains "CompSyntheticDataDir") "Feature 'Core' must own CompSyntheticDataDir."
Assert-True ($coreCompIds -contains "CompProgramDataSyntheticDir") "Feature 'Core' must own CompProgramDataSyntheticDir."
Assert-True ($coreCompIds -contains "CompLegacy2022AddinCleanup") "Feature 'Core' must own CompLegacy2022AddinCleanup."

$upgrades = @(Get-MsiTableRows -Db $database -TableName "Upgrade")
Assert-True ($upgrades.Count -ge 1) "Upgrade table must contain MajorUpgrade rows."
$downgradeRow = $upgrades | Where-Object { $_.ActionProperty -eq "WIX_DOWNGRADE_DETECTED" }
Assert-True ($null -ne $downgradeRow) "Upgrade table must contain WIX_DOWNGRADE_DETECTED row (AllowSameVersionUpgrades='no')."

# 6. Inspect RemoveFile table & Wix4RemoveFolderEx (legacy cleanup)
$removeFiles = Get-MsiTableRows -Db $database -TableName "RemoveFile"
$removeFileNames = $removeFiles | ForEach-Object { ($_.FileName -split '\|')[-1] }
Assert-True ($removeFileNames -contains "Synthetic2022.addin") "RemoveFile table must include legacy 'Synthetic2022.addin'."
Assert-True ($removeFileNames -contains "INC Worksets.xlsx") "RemoveFile table must include legacy 'INC Worksets.xlsx'."

$removeFolders = @(Get-MsiTableRows -Db $database -TableName "Wix4RemoveFolderEx")
if ($removeFolders.Count -eq 0) {
    $removeFolders = @(Get-MsiTableRows -Db $database -TableName "RemoveFolderEx")
}
Assert-True ($removeFolders.Count -ge 1) "Wix4RemoveFolderEx table must include recursive legacy Assets cleanup."

# 7. Inspect MsiLockPermissionsEx (hardened ACLs on ProgramData\Synthetic and ProgramData\...\Synthetic)
$lockPerms = @(Get-MsiTableRows -Db $database -TableName "MsiLockPermissionsEx")
Assert-True ($lockPerms.Count -ge 2) "MsiLockPermissionsEx must define hardened SDDL ACLs on ProgramData\Synthetic and ProgramData\...\Synthetic, found $($lockPerms.Count)."
$expectedSddl = "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)"
foreach ($lp in $lockPerms) {
    Assert-True ($lp.SDDLText -eq $expectedSddl) "MsiLockPermissionsEx row '$($lp.LockObject)' must use hardened SDDL '$expectedSddl', got '$($lp.SDDLText)'."
}

# 8. Optional Generic SyntheticSettings.json content verification via extracted CAB or staging path
if (-not [string]::IsNullOrWhiteSpace($ExpectedGenericSettingsPath)) {
    Assert-True (Test-Path -LiteralPath $ExpectedGenericSettingsPath) "ExpectedGenericSettingsPath not found: $ExpectedGenericSettingsPath"
    if (Test-Path -LiteralPath $ExpectedGenericSettingsPath) {
        $content = Get-Content -LiteralPath $ExpectedGenericSettingsPath -Raw
        Assert-True ($content -notmatch '\[ENTER_PATH_HERE\]') "Generic SyntheticSettings.json must not contain '[ENTER_PATH_HERE]'."
        Assert-True ($content -notmatch 'INC Worksets\.xlsx') "Generic SyntheticSettings.json must not contain 'INC Worksets.xlsx'."
    }
}

if ($failures.Count -gt 0) {
    Write-Host "MSI VERIFICATION FAILED ($($failures.Count) issues):" -ForegroundColor Red
    foreach ($f in $failures) {
        Write-Host "  - $f" -ForegroundColor Red
    }
    exit 1
}

Write-Host "MSI VERIFICATION PASSED: $resolvedMsiPath (ProductVersion=$($properties['ProductVersion']))" -ForegroundColor Green
exit 0
