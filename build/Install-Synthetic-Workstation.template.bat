@echo off
setlocal EnableExtensions

if not defined UNC_SERVER_PATH set "UNC_SERVER_PATH=[UNC_SERVER_PATH]"
if not defined NO_PAUSE set "NO_PAUSE=1"
if not defined PROGRAMDATA_ROOT set "PROGRAMDATA_ROOT=C:\ProgramData"
if not defined PROGRAMFILES_ROOT set "PROGRAMFILES_ROOT=C:\Program Files"
if not defined REVIT_INSTALL_ROOT set "REVIT_INSTALL_ROOT=C:\Program Files\Autodesk"

if "%UNC_SERVER_PATH:~-1%"=="\" if not "%UNC_SERVER_PATH:~-2%"==":\" set "UNC_SERVER_PATH=%UNC_SERVER_PATH:~0,-1%"
if "%PROGRAMDATA_ROOT:~-1%"=="\" if not "%PROGRAMDATA_ROOT:~-2%"==":\" set "PROGRAMDATA_ROOT=%PROGRAMDATA_ROOT:~0,-1%"
if "%PROGRAMFILES_ROOT:~-1%"=="\" if not "%PROGRAMFILES_ROOT:~-2%"==":\" set "PROGRAMFILES_ROOT=%PROGRAMFILES_ROOT:~0,-1%"
if "%REVIT_INSTALL_ROOT:~-1%"=="\" if not "%REVIT_INSTALL_ROOT:~-2%"==":\" set "REVIT_INSTALL_ROOT=%REVIT_INSTALL_ROOT:~0,-1%"

if not exist "%UNC_SERVER_PATH%\Synthetic\Payload\" (
    echo ERROR: Staged UNC payload directory not found: "%UNC_SERVER_PATH%\Synthetic\Payload"
    exit /b 16
)

REM 1. Purge retired Revit 2022 manifest and legacy flat ProgramData\...\Synthetic root artifacts
set "LEGACY_ADDIN_2022=%PROGRAMDATA_ROOT%\Autodesk\Revit\Addins\2022\Synthetic2022.addin"
if exist "%LEGACY_ADDIN_2022%" del /f /q "%LEGACY_ADDIN_2022%"

set "LEGACY_SYNTHETIC_ROOT=%PROGRAMDATA_ROOT%\Autodesk\Revit\Addins\Synthetic"
if exist "%LEGACY_SYNTHETIC_ROOT%\" (
    if exist "%LEGACY_SYNTHETIC_ROOT%\Synthetic202*.*" del /f /q "%LEGACY_SYNTHETIC_ROOT%\Synthetic202*.*"
    if exist "%LEGACY_SYNTHETIC_ROOT%\Newtonsoft.Json.*" del /f /q "%LEGACY_SYNTHETIC_ROOT%\Newtonsoft.Json.*"
    if exist "%LEGACY_SYNTHETIC_ROOT%\SyntheticSettings*.json" del /f /q "%LEGACY_SYNTHETIC_ROOT%\SyntheticSettings*.json"
    if exist "%LEGACY_SYNTHETIC_ROOT%\SyntheticWorksets.xlsx" del /f /q "%LEGACY_SYNTHETIC_ROOT%\SyntheticWorksets.xlsx"
    if exist "%LEGACY_SYNTHETIC_ROOT%\INC Worksets.xlsx" del /f /q "%LEGACY_SYNTHETIC_ROOT%\INC Worksets.xlsx"
    if exist "%LEGACY_SYNTHETIC_ROOT%\MergeDuplicates_Step6_ExecutionResult.json" del /f /q "%LEGACY_SYNTHETIC_ROOT%\MergeDuplicates_Step6_ExecutionResult.json"
    if exist "%LEGACY_SYNTHETIC_ROOT%\Assets\" rmdir /s /q "%LEGACY_SYNTHETIC_ROOT%\Assets"
)

REM 2. Stage Bootstrap/v1, Payload/<Year>, and .addin manifests for installed Revit versions
set "STAGED_PROGRAMDATA="
set "STAGED_PROGRAMFILES="
for /d %%D in ("%UNC_SERVER_PATH%\Synthetic\Payload\*") do (
    call :install_year "%%~nxD"
    if errorlevel 8 goto :fail
)

REM 3. Stage Payload/Shared/3DTilesViewer under each active installation root (<2027 ProgramData, 2027+ Program Files)
if exist "%UNC_SERVER_PATH%\Synthetic\Payload\Shared\3DTilesViewer\" (
    if defined STAGED_PROGRAMDATA (
        robocopy "%UNC_SERVER_PATH%\Synthetic\Payload\Shared\3DTilesViewer" "%PROGRAMDATA_ROOT%\Autodesk\Revit\Addins\Synthetic\Payload\Shared\3DTilesViewer" /MIR /R:3 /W:2 /NP
        if errorlevel 8 goto :fail
    )
    if defined STAGED_PROGRAMFILES (
        robocopy "%UNC_SERVER_PATH%\Synthetic\Payload\Shared\3DTilesViewer" "%PROGRAMFILES_ROOT%\Autodesk\Revit\Addins\Synthetic\Payload\Shared\3DTilesViewer" /MIR /R:3 /W:2 /NP
        if errorlevel 8 goto :fail
    )
)

REM 4. Optional silent 64-bit registry provisioning of GOOGLE_MAPS_API_KEY
if not defined GOOGLE_MAPS_API_KEY goto :after_google_maps_key
powershell.exe -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; try { $k=$env:GOOGLE_MAPS_API_KEY; if ($null -eq $k) { exit 0 }; $k=$k.Trim(); if ([string]::IsNullOrEmpty($k)) { exit 0 }; $p=$env:SYNTHETIC_GOOGLE_MAPS_REG_KEY; if ([string]::IsNullOrWhiteSpace($p)) { $p='HKLM\SOFTWARE\Synthetic\GoogleMaps' }; $i=$p.IndexOf('\'); if ($i -le 0 -or $i -eq ($p.Length - 1)) { [Console]::Error.WriteLine('ERROR: Invalid SYNTHETIC_GOOGLE_MAPS_REG_KEY.'); exit 2 }; $hName=$p.Substring(0,$i).ToUpperInvariant(); $sub=$p.Substring($i+1); $hive=switch ($hName) { 'HKLM' { [Microsoft.Win32.RegistryHive]::LocalMachine } 'HKEY_LOCAL_MACHINE' { [Microsoft.Win32.RegistryHive]::LocalMachine } 'HKCU' { [Microsoft.Win32.RegistryHive]::CurrentUser } 'HKEY_CURRENT_USER' { [Microsoft.Win32.RegistryHive]::CurrentUser } default { [Console]::Error.WriteLine('ERROR: Unsupported registry hive.'); exit 2 } }; $base=[Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,[Microsoft.Win32.RegistryView]::Registry64); try { $rk=$base.CreateSubKey($sub,$true); if ($null -eq $rk) { [Console]::Error.WriteLine('ERROR: Failed to open registry subkey.'); exit 3 }; try { $rk.SetValue('ApiKey',$k,[Microsoft.Win32.RegistryValueKind]::String) } finally { $rk.Dispose() } } finally { $base.Dispose() } } catch { [Console]::Error.WriteLine('ERROR: Failed to write Google Maps API key to registry (' + $_.Exception.GetType().Name + ').'); exit 1 }"
if errorlevel 1 exit /b %ERRORLEVEL%
:after_google_maps_key

if not defined NO_PAUSE pause
exit /b 0

:install_year
set "YEAR=%~1"
echo %YEAR%| findstr /r "^[0-9][0-9][0-9][0-9]$" >nul
if errorlevel 1 exit /b 0

if not exist "%REVIT_INSTALL_ROOT%\Revit %YEAR%\" exit /b 0

if %YEAR% LSS 2027 (
    set "TARGET_ADDINS_ROOT=%PROGRAMDATA_ROOT%\Autodesk\Revit\Addins"
    set "STAGED_PROGRAMDATA=1"
) else (
    set "TARGET_ADDINS_ROOT=%PROGRAMFILES_ROOT%\Autodesk\Revit\Addins"
    set "STAGED_PROGRAMFILES=1"
)

REM Copy Release .addin manifest
robocopy "%UNC_SERVER_PATH%\Manifest for Deploy" "%TARGET_ADDINS_ROOT%\%YEAR%" "Synthetic%YEAR%.addin" /R:3 /W:2 /NP
if errorlevel 8 exit /b %ERRORLEVEL%

REM Seed Bootstrap/v1 with skip-existing flags so active locked binaries are never overwritten
robocopy "%UNC_SERVER_PATH%\Synthetic\Bootstrap\v1" "%TARGET_ADDINS_ROOT%\Synthetic\Bootstrap\v1" "Synthetic.Bootstrap%YEAR%.*" /XC /XN /XO /R:3 /W:2 /NP
if errorlevel 8 exit /b %ERRORLEVEL%

REM Mirror Payload/<Year> for Stage-While-Open updates
robocopy "%UNC_SERVER_PATH%\Synthetic\Payload\%YEAR%" "%TARGET_ADDINS_ROOT%\Synthetic\Payload\%YEAR%" /MIR /R:3 /W:2 /NP
if errorlevel 8 exit /b %ERRORLEVEL%

REM Refresh or clear shared ProgramData firmwide override so stale MSI settings do not shadow hot-patches
if exist "%UNC_SERVER_PATH%\Synthetic\Payload\%YEAR%\SyntheticSettings.json" (
    if not exist "%PROGRAMDATA_ROOT%\Synthetic\" mkdir "%PROGRAMDATA_ROOT%\Synthetic"
    copy /y "%UNC_SERVER_PATH%\Synthetic\Payload\%YEAR%\SyntheticSettings.json" "%PROGRAMDATA_ROOT%\Synthetic\SyntheticSettings.json" >nul
    if errorlevel 1 exit /b 8
) else (
    if exist "%PROGRAMDATA_ROOT%\Synthetic\SyntheticSettings.json" del /f /q "%PROGRAMDATA_ROOT%\Synthetic\SyntheticSettings.json"
)

exit /b 0

:fail
exit /b %ERRORLEVEL%
