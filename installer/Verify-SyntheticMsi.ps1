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

$resolvedMsiPath = (Resolve-Path -LiteralPath $MsiPath).ProviderPath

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
$secureProps = @($properties["SecureCustomProperties"] -split ';')
Assert-True ($secureProps -contains "FIRMWIDE_SETTINGS_FILE") "SecureCustomProperties must include 'FIRMWIDE_SETTINGS_FILE', got '$($properties['SecureCustomProperties'])'."
Assert-True ($secureProps -contains "KEEP_FIRMWIDE_SETTINGS") "SecureCustomProperties must include 'KEEP_FIRMWIDE_SETTINGS', got '$($properties['SecureCustomProperties'])'."
foreach ($gmapsSecureProp in @("GOOGLE_MAPS_API_KEY", "EXISTING_GOOGLE_MAPS_API_KEY", "EFFECTIVE_GOOGLE_MAPS_API_KEY")) {
    Assert-True ($secureProps -contains $gmapsSecureProp) "SecureCustomProperties must include '$gmapsSecureProp', got '$($properties['SecureCustomProperties'])'."
}
$hiddenProps = @($properties["MsiHiddenProperties"] -split ';')
foreach ($gmapsHiddenProp in @("GOOGLE_MAPS_API_KEY", "EXISTING_GOOGLE_MAPS_API_KEY", "EFFECTIVE_GOOGLE_MAPS_API_KEY", "WriteGoogleMapsApiKey")) {
    Assert-True ($hiddenProps -contains $gmapsHiddenProp) "MsiHiddenProperties must include '$gmapsHiddenProp', got '$($properties['MsiHiddenProperties'])'."
}
$regLocators = Get-MsiTableRows -Db $database -TableName "RegLocator"
$gmapsRegLocator = $regLocators | Where-Object { $_.Signature_ -eq "SearchExistingGoogleMapsApiKey" } | Select-Object -First 1
Assert-True ($null -ne $gmapsRegLocator) "RegLocator table must define 'SearchExistingGoogleMapsApiKey'."
if ($null -ne $gmapsRegLocator) {
    Assert-True ($gmapsRegLocator.Root -eq "2") "SearchExistingGoogleMapsApiKey must search HKLM (Root=2), got '$($gmapsRegLocator.Root)'."
    Assert-True ($gmapsRegLocator.Key -eq "SOFTWARE\Synthetic\GoogleMaps") "SearchExistingGoogleMapsApiKey must search 'SOFTWARE\Synthetic\GoogleMaps', got '$($gmapsRegLocator.Key)'."
    Assert-True ($gmapsRegLocator.Name -eq "ApiKey") "SearchExistingGoogleMapsApiKey must search value 'ApiKey', got '$($gmapsRegLocator.Name)'."
    $regType = [int]$gmapsRegLocator.Type
    Assert-True (($regType -band 16) -ne 0) "SearchExistingGoogleMapsApiKey must use 64-bit registry view (bit 16), Type=$regType."
}
$appSearches = Get-MsiTableRows -Db $database -TableName "AppSearch"
$gmapsAppSearch = $appSearches | Where-Object { $_.Property -eq "EXISTING_GOOGLE_MAPS_API_KEY" -and $_.Signature_ -eq "SearchExistingGoogleMapsApiKey" } | Select-Object -First 1
Assert-True ($null -ne $gmapsAppSearch) "AppSearch table must map EXISTING_GOOGLE_MAPS_API_KEY to SearchExistingGoogleMapsApiKey."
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

foreach ($viewerRootSpec in @(
    @{ DirId = "ProgramDataPayload3DTilesViewerDir"; ExpectedRoot = "CommonAppDataFolder"; Label = "ProgramData" },
    @{ DirId = "ProgramFilesPayload3DTilesViewerDir"; ExpectedRoot = "ProgramFiles64Folder"; Label = "Program Files" }
)) {
    $vDirId = $viewerRootSpec.DirId
    Assert-True ($directories.ContainsKey($vDirId)) "Directory table must define '$vDirId' ($($viewerRootSpec.Label) Payload\Shared\3DTilesViewer)."
    if ($directories.ContainsKey($vDirId)) {
        $vChain = Get-DirectoryChain -DirId $vDirId
        Assert-True ($vChain -contains $viewerRootSpec.ExpectedRoot) "$vDirId must root under $($viewerRootSpec.ExpectedRoot), chain: $($vChain -join ' -> ')."
        $parentDir = $directories[$vDirId].Directory_Parent
        $parentName = if ($directories.ContainsKey($parentDir)) { ($directories[$parentDir].DefaultDir -split '\|')[-1] } else { "" }
        $selfName = ($directories[$vDirId].DefaultDir -split '\|')[-1]
        Assert-True ($selfName -eq "3DTilesViewer" -and $parentName -eq "Shared") "$vDirId must resolve to Shared\3DTilesViewer, got '$parentName\$selfName'."
    }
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

$isViewerComponent = @{}
foreach ($cid in $components.Keys) {
    $chain = Get-DirectoryChain -DirId $components[$cid].Directory_
    $isViewerComponent[$cid] = ($chain -contains "ProgramDataPayload3DTilesViewerDir") -or ($chain -contains "ProgramFilesPayload3DTilesViewerDir")
}

foreach ($f in $files) {
    $fileName = ($f.FileName -split '\|')[-1]
    Assert-True ($fileName -notlike "*.pdb") "File table must not contain PDB '$fileName'."
    if (-not $isViewerComponent[$f.Component_]) {
        Assert-True ($fileName -notlike "*.xml") "File table must not contain XML doc '$fileName'."
    }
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

# 4b. Inspect dual-root Payload/Shared/3DTilesViewer/ assets under ProgramData (<2027) and Program Files (2027+)
foreach ($viewerCheck in @(
    @{
        RootDirId = "ProgramDataPayload3DTilesViewerDir"
        ExpectedRoot = "CommonAppDataFolder"
        Features = @("Revit2023", "Revit2024", "Revit2025", "Revit2026")
        Label = "ProgramData"
    },
    @{
        RootDirId = "ProgramFilesPayload3DTilesViewerDir"
        ExpectedRoot = "ProgramFiles64Folder"
        Features = @("Revit2027")
        Label = "Program Files"
    }
)) {
    $vRootId = $viewerCheck.RootDirId
    $viewerCompIds = @(
        $components.Keys | Where-Object {
            $chain = Get-DirectoryChain -DirId $components[$_].Directory_
            $chain -contains $vRootId
        }
    )
    Assert-True ($viewerCompIds.Count -gt 0) "No components found under $vRootId ($($viewerCheck.Label))."

    $viewerFiles = @($files | Where-Object { $viewerCompIds -contains $_.Component_ })
    $viewerFileNames = @($viewerFiles | ForEach-Object { ($_.FileName -split '\|')[-1] })
    Assert-True ($viewerFileNames -contains "index.html") "$($viewerCheck.Label) Payload/Shared/3DTilesViewer/ must contain 'index.html'."
    Assert-True ($viewerFileNames -contains "Cesium.js") "$($viewerCheck.Label) Payload/Shared/3DTilesViewer/ must contain Cesium static asset 'Cesium.js'."

    $viewerSubdirNames = @(
        $viewerCompIds | ForEach-Object {
            $dirRow = $directories[$components[$_].Directory_]
            ($dirRow.DefaultDir -split '\|')[-1]
        }
    )
    foreach ($cesiumDir in @("Cesium", "Workers", "Assets", "Widgets")) {
        Assert-True ($viewerSubdirNames -contains $cesiumDir) "$($viewerCheck.Label) Payload/Shared/3DTilesViewer/ must contain Cesium static asset directory '$cesiumDir'."
    }

    foreach ($featId in $viewerCheck.Features) {
        $featCompIds = @($featureComponents | Where-Object { $_.Feature_ -eq $featId } | ForEach-Object { $_.Component_ })
        $missingViewerComps = @($viewerCompIds | Where-Object { $featCompIds -notcontains $_ })
        Assert-True ($missingViewerComps.Count -eq 0) "Feature '$featId' is missing $($viewerCheck.Label) Payload/Shared/3DTilesViewer/ components (missing $($missingViewerComps.Count) of $($viewerCompIds.Count))."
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

# 8. Inspect CustomAction & InstallExecuteSequence tables (#350)
$customActions = @{}
foreach ($r in (Get-MsiTableRows -Db $database -TableName "CustomAction")) {
    $customActions[$r.Action] = $r
}

$inScriptFlag = 0x0400
$rollbackFlag = 0x0100
$commitFlag = 0x0200
$noImpersonateFlag = 0x0800
$hideTargetFlag = 0x2000

foreach ($caName in @("StageFirmwideSettings", "WriteFirmwideSettings", "RollbackFirmwideSettings", "CommitFirmwideSettings", "RemoveFirmwideSettings", "ZeroFeatureGuard", "BrowseFirmwideSettings", "ValidateFirmwideSettings", "CheckRevitFeaturesSelected", "NormalizeGoogleMapsApiKey", "SetEffectiveGoogleMapsApiKeyFromInput", "SetEffectiveGoogleMapsApiKeyFromExisting", "WriteGoogleMapsApiKey", "RemoveGoogleMapsRegistry")) {
    Assert-True ($customActions.ContainsKey($caName)) "CustomAction '$caName' missing from CustomAction table."
}

foreach ($uiCa in @("BrowseFirmwideSettings", "ValidateFirmwideSettings", "CheckRevitFeaturesSelected", "NormalizeGoogleMapsApiKey")) {
    if ($customActions.ContainsKey($uiCa)) {
        $t = [int]$customActions[$uiCa].Type
        Assert-True (($t -band $inScriptFlag) -eq 0) "$uiCa must be immediate (not InScript), Type=$t."
        Assert-True (($t -band $noImpersonateFlag) -eq 0) "$uiCa must run in caller context (Impersonate=yes), Type=$t."
    }
}

if ($customActions.ContainsKey("StageFirmwideSettings")) {
    $t = [int]$customActions["StageFirmwideSettings"].Type
    Assert-True (($t -band $inScriptFlag) -eq 0) "StageFirmwideSettings must be immediate (not InScript), Type=$t."
    Assert-True (($t -band $noImpersonateFlag) -eq 0) "StageFirmwideSettings must run in caller context (Impersonate=yes), Type=$t."
}
if ($customActions.ContainsKey("WriteFirmwideSettings")) {
    $t = [int]$customActions["WriteFirmwideSettings"].Type
    Assert-True (($t -band $inScriptFlag) -ne 0) "WriteFirmwideSettings must be deferred (InScript), Type=$t."
    Assert-True (($t -band $noImpersonateFlag) -ne 0) "WriteFirmwideSettings must have Impersonate=no, Type=$t."
}
if ($customActions.ContainsKey("RollbackFirmwideSettings")) {
    $t = [int]$customActions["RollbackFirmwideSettings"].Type
    Assert-True (($t -band ($inScriptFlag -bor $rollbackFlag)) -eq ($inScriptFlag -bor $rollbackFlag)) "RollbackFirmwideSettings must be deferred rollback, Type=$t."
    Assert-True (($t -band $noImpersonateFlag) -ne 0) "RollbackFirmwideSettings must have Impersonate=no, Type=$t."
}
if ($customActions.ContainsKey("CommitFirmwideSettings")) {
    $t = [int]$customActions["CommitFirmwideSettings"].Type
    Assert-True (($t -band ($inScriptFlag -bor $commitFlag)) -eq ($inScriptFlag -bor $commitFlag)) "CommitFirmwideSettings must be deferred commit, Type=$t."
    Assert-True (($t -band $noImpersonateFlag) -ne 0) "CommitFirmwideSettings must have Impersonate=no, Type=$t."
}
if ($customActions.ContainsKey("RemoveFirmwideSettings")) {
    $t = [int]$customActions["RemoveFirmwideSettings"].Type
    Assert-True (($t -band $inScriptFlag) -ne 0) "RemoveFirmwideSettings must be deferred (InScript), Type=$t."
    Assert-True (($t -band $noImpersonateFlag) -ne 0) "RemoveFirmwideSettings must have Impersonate=no, Type=$t."
}
if ($customActions.ContainsKey("ZeroFeatureGuard")) {
    $t = [int]$customActions["ZeroFeatureGuard"].Type
    Assert-True (($t -band 0x3F) -eq 19) "ZeroFeatureGuard must be Type 19 Error custom action, Type=$t."
}
if ($customActions.ContainsKey("WriteGoogleMapsApiKey")) {
    $t = [int]$customActions["WriteGoogleMapsApiKey"].Type
    Assert-True (($t -band $inScriptFlag) -ne 0) "WriteGoogleMapsApiKey must be deferred (InScript), Type=$t."
    Assert-True (($t -band $noImpersonateFlag) -ne 0) "WriteGoogleMapsApiKey must have Impersonate=no, Type=$t."
    Assert-True (($t -band $hideTargetFlag) -ne 0) "WriteGoogleMapsApiKey must have HideTarget=yes (0x2000), Type=$t."
}
if ($customActions.ContainsKey("RemoveGoogleMapsRegistry")) {
    $t = [int]$customActions["RemoveGoogleMapsRegistry"].Type
    Assert-True (($t -band $inScriptFlag) -ne 0) "RemoveGoogleMapsRegistry must be deferred (InScript), Type=$t."
    Assert-True (($t -band $noImpersonateFlag) -ne 0) "RemoveGoogleMapsRegistry must have Impersonate=no, Type=$t."
}

$caBinaryView = $database.GetType().InvokeMember(
    "OpenView",
    "InvokeMethod",
    $null,
    $database,
    @("SELECT `Name`, `Data` FROM `Binary` WHERE `Name` = 'SyntheticCustomActionsDll'")
)
$caBinaryView.GetType().InvokeMember("Execute", "InvokeMethod", $null, $caBinaryView, $null) | Out-Null
$caBinaryRecord = $caBinaryView.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $caBinaryView, $null)
Assert-True ($null -ne $caBinaryRecord) "Binary table must contain 'SyntheticCustomActionsDll'."
if ($null -ne $caBinaryRecord) {
    $caBinarySize = [int]$caBinaryRecord.GetType().InvokeMember("DataSize", "GetProperty", $null, $caBinaryRecord, @(2))
    Assert-True ($caBinarySize -gt 250000) "Binary/SyntheticCustomActionsDll must include embedded CAB payload (>250000 bytes), got $caBinarySize bytes."
    $caStream = $caBinaryRecord.GetType().InvokeMember("ReadStream", "InvokeMethod", $null, $caBinaryRecord, @(2, $caBinarySize, 1))
    Assert-True ($null -ne $caStream -and $caStream.StartsWith("MZ")) "Binary/SyntheticCustomActionsDll stream must start with PE header 'MZ'."
    Assert-True ($null -ne $caStream -and $caStream.IndexOf("MSCF", [System.StringComparison]::Ordinal) -gt 0) "Binary/SyntheticCustomActionsDll stream must contain embedded 'MSCF' cabinet header."
    Assert-True ($null -ne $caStream -and $caStream.IndexOf("CustomAction.config", [System.StringComparison]::OrdinalIgnoreCase) -gt 0) "Binary/SyntheticCustomActionsDll CAB must contain 'CustomAction.config' for CLR v4.0 activation."
}
$caBinaryView.GetType().InvokeMember("Close", "InvokeMethod", $null, $caBinaryView, $null) | Out-Null

$execSeq = @{}
foreach ($r in (Get-MsiTableRows -Db $database -TableName "InstallExecuteSequence")) {
    $execSeq[$r.Action] = $r
}

foreach ($seqAction in @("CostFinalize", "InstallInitialize", "RemoveFolders", "ZeroFeatureGuard", "StageFirmwideSettings", "RollbackFirmwideSettings", "WriteFirmwideSettings", "CommitFirmwideSettings", "RemoveFirmwideSettings", "NormalizeGoogleMapsApiKey", "SetEffectiveGoogleMapsApiKeyFromInput", "SetEffectiveGoogleMapsApiKeyFromExisting", "WriteGoogleMapsApiKey", "RemoveGoogleMapsRegistry")) {
    Assert-True ($execSeq.ContainsKey($seqAction)) "InstallExecuteSequence missing '$seqAction'."
}

Assert-True ($execSeq.ContainsKey("SetLEGACY_ASSETS_DIR")) "InstallExecuteSequence missing 'SetLEGACY_ASSETS_DIR'."
$removeFoldersExKey = $execSeq.Keys | Where-Object { $_ -like 'Wix*RemoveFoldersEx*' } | Select-Object -First 1
Assert-True ($null -ne $removeFoldersExKey) "InstallExecuteSequence missing Wix*RemoveFoldersEx* action."
if ($execSeq.ContainsKey("SetLEGACY_ASSETS_DIR") -and $null -ne $removeFoldersExKey) {
    $laSeq = [int]$execSeq["SetLEGACY_ASSETS_DIR"].Sequence
    $rfExSeq = [int]$execSeq[$removeFoldersExKey].Sequence
    Assert-True ($laSeq -lt $rfExSeq) "SetLEGACY_ASSETS_DIR ($laSeq) must run before $removeFoldersExKey ($rfExSeq)."
}
Assert-True ($customActions.ContainsKey("SetLEGACY_ASSETS_DIR")) "CustomAction table missing 'SetLEGACY_ASSETS_DIR'."
if ($customActions.ContainsKey("SetLEGACY_ASSETS_DIR")) {
    $laTarget = $customActions["SetLEGACY_ASSETS_DIR"].Target
    Assert-True ($laTarget -match '\[CommonAppDataFolder\]') "SetLEGACY_ASSETS_DIR Target must use '[CommonAppDataFolder]', got '$laTarget'."
    Assert-True ($laTarget -notmatch '\[ProgramDataSyntheticDir\]') "SetLEGACY_ASSETS_DIR Target must not use '[ProgramDataSyntheticDir]' (unresolved before CostFinalize), got '$laTarget'."
}

if ($execSeq.ContainsKey("ZeroFeatureGuard") -and $execSeq.ContainsKey("CostFinalize") -and $execSeq.ContainsKey("InstallInitialize")) {
    $zSeq = [int]$execSeq["ZeroFeatureGuard"].Sequence
    $cfSeq = [int]$execSeq["CostFinalize"].Sequence
    $iiSeq = [int]$execSeq["InstallInitialize"].Sequence
    Assert-True ($zSeq -gt $cfSeq -and $zSeq -lt $iiSeq) "ZeroFeatureGuard ($zSeq) must be scheduled after CostFinalize ($cfSeq) and before InstallInitialize ($iiSeq)."
    $zCond = $execSeq["ZeroFeatureGuard"].Condition
    foreach ($yr in $revitYears) {
        Assert-True ($zCond -match "&Revit$yr<>3") "ZeroFeatureGuard condition must guard '&Revit$yr<>3', got '$zCond'."
    }
}

if ($execSeq.ContainsKey("StageFirmwideSettings") -and $execSeq.ContainsKey("InstallInitialize")) {
    $sSeq = [int]$execSeq["StageFirmwideSettings"].Sequence
    $iiSeq = [int]$execSeq["InstallInitialize"].Sequence
    Assert-True ($sSeq -lt $iiSeq) "StageFirmwideSettings ($sSeq) must run before InstallInitialize ($iiSeq)."
}

if ($execSeq.ContainsKey("RollbackFirmwideSettings") -and $execSeq.ContainsKey("WriteFirmwideSettings") -and $execSeq.ContainsKey("CommitFirmwideSettings")) {
    $rSeq = [int]$execSeq["RollbackFirmwideSettings"].Sequence
    $wSeq = [int]$execSeq["WriteFirmwideSettings"].Sequence
    $cSeq = [int]$execSeq["CommitFirmwideSettings"].Sequence
    Assert-True ($rSeq -lt $wSeq -and $wSeq -lt $cSeq) "Sequence order must be Rollback ($rSeq) < Write ($wSeq) < Commit ($cSeq)."
}

if ($execSeq.ContainsKey("RemoveFirmwideSettings") -and $execSeq.ContainsKey("RemoveFolders")) {
    $rmSeq = [int]$execSeq["RemoveFirmwideSettings"].Sequence
    $rfSeq = [int]$execSeq["RemoveFolders"].Sequence
    Assert-True ($rmSeq -lt $rfSeq) "RemoveFirmwideSettings ($rmSeq) must run before RemoveFolders ($rfSeq)."
    $rmCond = $execSeq["RemoveFirmwideSettings"].Condition
    Assert-True ($rmCond -match 'REMOVE="ALL"') "RemoveFirmwideSettings condition must require REMOVE=`"ALL`", got '$rmCond'."
    Assert-True ($rmCond -match 'NOT UPGRADINGPRODUCTCODE') "RemoveFirmwideSettings condition must guard 'NOT UPGRADINGPRODUCTCODE', got '$rmCond'."
    Assert-True ($rmCond -match 'KEEP_FIRMWIDE_SETTINGS<>"1"') "RemoveFirmwideSettings condition must guard 'KEEP_FIRMWIDE_SETTINGS<>`"1`"', got '$rmCond'."
}

if ($execSeq.ContainsKey("NormalizeGoogleMapsApiKey") -and $execSeq.ContainsKey("SetEffectiveGoogleMapsApiKeyFromInput") -and $execSeq.ContainsKey("SetEffectiveGoogleMapsApiKeyFromExisting") -and $execSeq.ContainsKey("WriteGoogleMapsApiKey")) {
    $nSeq = [int]$execSeq["NormalizeGoogleMapsApiKey"].Sequence
    $iSeq = [int]$execSeq["SetEffectiveGoogleMapsApiKeyFromInput"].Sequence
    $eSeq = [int]$execSeq["SetEffectiveGoogleMapsApiKeyFromExisting"].Sequence
    $wSeq = [int]$execSeq["WriteGoogleMapsApiKey"].Sequence
    Assert-True ($nSeq -lt $iSeq -and $iSeq -lt $eSeq -and $eSeq -lt $wSeq) "GoogleMaps sequence order must be Normalize ($nSeq) < FromInput ($iSeq) < FromExisting ($eSeq) < Write ($wSeq)."
}

if ($execSeq.ContainsKey("RemoveGoogleMapsRegistry") -and $execSeq.ContainsKey("RemoveFolders")) {
    $rgSeq = [int]$execSeq["RemoveGoogleMapsRegistry"].Sequence
    $rfSeq = [int]$execSeq["RemoveFolders"].Sequence
    Assert-True ($rgSeq -lt $rfSeq) "RemoveGoogleMapsRegistry ($rgSeq) must run before RemoveFolders ($rfSeq)."
    $rgCond = $execSeq["RemoveGoogleMapsRegistry"].Condition
    Assert-True ($rgCond -match 'REMOVE="ALL"') "RemoveGoogleMapsRegistry condition must require REMOVE=`"ALL`", got '$rgCond'."
    Assert-True ($rgCond -match 'NOT UPGRADINGPRODUCTCODE') "RemoveGoogleMapsRegistry condition must guard 'NOT UPGRADINGPRODUCTCODE', got '$rgCond'."
    Assert-True ($rgCond -notmatch 'KEEP_FIRMWIDE_SETTINGS') "RemoveGoogleMapsRegistry must NOT be gated by KEEP_FIRMWIDE_SETTINGS, got '$rgCond'."
}

# 9. Inspect Interactive Wizard UI tables (#352): Dialog, Control, ControlCondition, ControlEvent
$dialogs = @{}
foreach ($r in (Get-MsiTableRows -Db $database -TableName "Dialog")) {
    $dialogs[$r.Dialog] = $r
}

foreach ($dlgName in @("WelcomeDlg", "CustomizeDlg", "FirmwideSettingsDlg", "FirmwideSettingsErrorDlg", "GoogleMapsApiKeyDlg", "NoRevitFeatureDlg", "VerifyReadyDlg", "MaintenanceWelcomeDlg", "MaintenanceTypeDlg", "ExitDialog", "ProgressDlg", "FatalError", "UserExit", "CancelDlg")) {
    Assert-True ($dialogs.ContainsKey($dlgName)) "Dialog table missing '$dlgName'."
}

$controls = Get-MsiTableRows -Db $database -TableName "Control"
$findControl = {
    param([string]$Dlg, [string]$Ctrl)
    $controls | Where-Object { $_.Dialog_ -eq $Dlg -and $_.Control -eq $Ctrl } | Select-Object -First 1
}

$treeCtrl = & $findControl "CustomizeDlg" "Tree"
Assert-True ($null -ne $treeCtrl -and $treeCtrl.Type -eq "SelectionTree") "CustomizeDlg must contain SelectionTree control 'Tree'."

$pathEdit = & $findControl "FirmwideSettingsDlg" "FirmwideSettingsPathEdit"
Assert-True ($null -ne $pathEdit -and $pathEdit.Type -eq "Edit" -and $pathEdit.Property -eq "FIRMWIDE_SETTINGS_FILE") "FirmwideSettingsDlg must contain Edit control 'FirmwideSettingsPathEdit' bound to FIRMWIDE_SETTINGS_FILE."

$browseBtn = & $findControl "FirmwideSettingsDlg" "BrowseButton"
Assert-True ($null -ne $browseBtn -and $browseBtn.Type -eq "PushButton") "FirmwideSettingsDlg must contain PushButton 'BrowseButton'."

$errText = & $findControl "FirmwideSettingsDlg" "ValidationErrorText"
Assert-True ($null -ne $errText -and $errText.Type -eq "Text") "FirmwideSettingsDlg must contain Text control 'ValidationErrorText'."

$gmapsEdit = & $findControl "GoogleMapsApiKeyDlg" "GoogleMapsApiKeyEdit"
Assert-True ($null -ne $gmapsEdit -and $gmapsEdit.Type -eq "Edit" -and $gmapsEdit.Property -eq "GOOGLE_MAPS_API_KEY") "GoogleMapsApiKeyDlg must contain Edit control 'GoogleMapsApiKeyEdit' bound to GOOGLE_MAPS_API_KEY."
if ($null -ne $gmapsEdit) {
    $gmapsAttr = [int]$gmapsEdit.Attributes
    Assert-True (($gmapsAttr -band 0x200000) -ne 0) "GoogleMapsApiKeyEdit must have Password attribute (0x200000), Attributes=$gmapsAttr."
}

$controlConditions = Get-MsiTableRows -Db $database -TableName "ControlCondition"
$showErrCond = $controlConditions | Where-Object { $_.Dialog_ -eq "FirmwideSettingsDlg" -and $_.Control_ -eq "ValidationErrorText" -and $_.Action -eq "show" }
Assert-True ($null -ne $showErrCond -and $showErrCond.Condition -match 'FIRMWIDE_SETTINGS_VALID\s*=\s*"0"') "ValidationErrorText must have show ControlCondition on FIRMWIDE_SETTINGS_VALID = `"0`"."

$controlEvents = Get-MsiTableRows -Db $database -TableName "ControlEvent"
$hasEvent = {
    param([string]$Dlg, [string]$Ctrl, [string]$Ev, [string]$Arg)
    $match = $controlEvents | Where-Object { $_.Dialog_ -eq $Dlg -and $_.Control_ -eq $Ctrl -and $_.Event -eq $Ev -and $_.Argument -eq $Arg }
    return ($null -ne $match)
}

Assert-True (& $hasEvent "WelcomeDlg" "Next" "NewDialog" "CustomizeDlg") "WelcomeDlg.Next must navigate to CustomizeDlg."
Assert-True (& $hasEvent "CustomizeDlg" "Next" "DoAction" "CheckRevitFeaturesSelected") "CustomizeDlg.Next must invoke CheckRevitFeaturesSelected."
Assert-True (& $hasEvent "CustomizeDlg" "Next" "SpawnDialog" "NoRevitFeatureDlg") "CustomizeDlg.Next must spawn NoRevitFeatureDlg when zero features selected."
Assert-True (& $hasEvent "CustomizeDlg" "Next" "NewDialog" "FirmwideSettingsDlg") "CustomizeDlg.Next must navigate to FirmwideSettingsDlg."
Assert-True (& $hasEvent "FirmwideSettingsDlg" "BrowseButton" "DoAction" "BrowseFirmwideSettings") "FirmwideSettingsDlg.BrowseButton must invoke BrowseFirmwideSettings."
Assert-True (& $hasEvent "FirmwideSettingsDlg" "Next" "DoAction" "ValidateFirmwideSettings") "FirmwideSettingsDlg.Next must invoke ValidateFirmwideSettings."
Assert-True (& $hasEvent "FirmwideSettingsDlg" "Next" "SpawnDialog" "FirmwideSettingsErrorDlg") "FirmwideSettingsDlg.Next must spawn FirmwideSettingsErrorDlg on invalid input."
Assert-True (& $hasEvent "FirmwideSettingsDlg" "Next" "NewDialog" "GoogleMapsApiKeyDlg") "FirmwideSettingsDlg.Next must navigate to GoogleMapsApiKeyDlg on valid input."
Assert-True (& $hasEvent "FirmwideSettingsDlg" "Back" "NewDialog" "CustomizeDlg") "FirmwideSettingsDlg.Back must navigate to CustomizeDlg."
Assert-True (& $hasEvent "GoogleMapsApiKeyDlg" "Back" "NewDialog" "FirmwideSettingsDlg") "GoogleMapsApiKeyDlg.Back must navigate to FirmwideSettingsDlg."
Assert-True (& $hasEvent "GoogleMapsApiKeyDlg" "Next" "DoAction" "NormalizeGoogleMapsApiKey") "GoogleMapsApiKeyDlg.Next must invoke NormalizeGoogleMapsApiKey."
Assert-True (& $hasEvent "GoogleMapsApiKeyDlg" "Next" "NewDialog" "VerifyReadyDlg") "GoogleMapsApiKeyDlg.Next must navigate to VerifyReadyDlg."
Assert-True (& $hasEvent "VerifyReadyDlg" "Back" "NewDialog" "GoogleMapsApiKeyDlg") "VerifyReadyDlg.Back must navigate to GoogleMapsApiKeyDlg."

# 10. Optional Generic SyntheticSettings.json content verification via extracted CAB or staging path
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
