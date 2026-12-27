# Upstream Autodesk Bug Report: `Utility!FileUtil::TextFile::detectEncoding` Opens Static Install Files Exclusively (`dwShareMode = 0`)

**Date:** 2026-12-26  
**Internal Tracking:** GitHub Issues `#434` and `#442`  
**Local Mitigation:** [ADR 0030 — Install-Directory Read-Share Coercion and Pool Cap Tuning Addendum](../adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md)

---

## Copy-Pasteable Bug Report

### Summary
In Autodesk Revit `2023–2027`, `Utility!FileUtil::TextFile::detectEncoding` opens static read-only installation files with `mfc140u!CFile::CFile(path, 0x8000)`, which omits `CFile::shareDenyNone` and maps to `CreateFileW` with `GENERIC_READ` and **`dwShareMode = 0` (exclusive lock)**. When two same-version `Revit.exe` processes open the same install file concurrently, the second process fails with `ERROR_SHARING_VIOLATION (32)` / `STATUS_SHARING_VIOLATION (0xC0000043)` and throws `CFileException(m_cause = 11, m_lOsError = 32)`, causing fatal process crashes in two distinct call sites:

1. **Startup crash (`Revit 2027`):** `cloudfeatures.json` inside `DesktopMFCApp::InitNativeInstance+0x724` throws an uncaught `CFileException` and aborts via `ucrtbase!abort` (`0xC0000409`, `FAST_FAIL_FATAL_APP_EXIT`).
2. **Document-creation crash (`Revit 2025/2026/2027`, latently `2023/2024`):** `en-US\SiteAndWeatherStationName.txt` inside `EssentialsDB!CitiesList::initialize+0x174` during `Application.NewProjectDocument` triggers a secondary null-pointer dereference (`0xC0000005`) in `RevitDBCore!DocContextMgr::getDocContext+0x15` while unwinding `ADocument`.

### Affected Versions & Static Binary Audit

| Revit Version | Crash 1 (`cloudfeatures.json`) | Crash 2 (`SiteAndWeatherStationName.txt`) | `Utility!FileUtil::TextFile::detectEncoding` RVA | `nOpenFlags` (`mov r8d`) | `cloudfeatures.json` Present | `en-US\SiteAndWeatherStationName.txt` Present |
| :--- | :--- | :--- | :--- | :--- | :---: | :---: |
| **2023** | Not present | Latent (static disassembly only) | `0x96700` | `0x8000` | No | Yes (`82,484` B) |
| **2024** | Not present | Latent (static disassembly only) | `0x101760` | `0x8000` | No | Yes (`82,484` B) |
| **2025** | Not present | Observed runtime crash | `0x10C550` | `0x8000` | No | Yes (`82,484` B) |
| **2026** | Not present | Observed runtime crash | `0x12FF60` | `0x8000` | No | Yes (`82,484` B) |
| **2027** | Observed runtime crash | Observed runtime crash | `0x138F40` | `0x8000` | Yes (`5,933` B) | Yes (`82,484` B) |

### Root Cause Disassembly

#### 1. `Utility!FileUtil::TextFile::detectEncoding` (identical across `2023–2027`)
Revit `2027` (`Utility.dll`, RVA `0x138F40` region):
```asm
00007ffc`38438fb6 41b800800000    mov     r8d,8000h            ; modeRead | shareCompat | typeBinary (no shareDenyNone!)
00007ffc`38438fbc 488d8c2480000000 lea    rcx,[rsp+80h]
00007ffc`38438fc4 e81fb73500      call    Utility!dumpObjectYAML+0x34a8  ; CFile::CFile(path, 0x8000)
```
Revit `2026` (`Utility.dll`, RVA `0x12FF60` region):
```asm
00007ffc`3c54ffd6 41b800800000    mov     r8d,8000h
```

#### 2. `mfc140u!CFile::Open` flag mapping (`mfc140u.dll` `14.52.37029.0`, private PDB)
Verified via `cdb.exe` disassembly of `mfc140u!CFile::Open` for `nOpenFlags = 0x8000` (`r12d = 0x8000`, `r13d = 0`):

```asm
; dwDesiredAccess -> r15d = 0x80000000 (GENERIC_READ)
00000001`80234120 418bc4          mov     eax,r12d
00000001`80234123 bb03000000      mov     ebx,3                 ; dwCreationDisposition = OPEN_EXISTING (3)
00000001`80234128 23c3            and     eax,ebx               ; 0x8000 & 3 == 0 (CFile::modeRead)
00000001`8023412a 7463            je      mfc140u!CFile::Open+0x2ef (00000001`8023418f)
00000001`8023418f 41bf00000080    mov     r15d,80000000h        ; GENERIC_READ

; dwShareMode -> r14d = 0 (exclusive lock; omits FILE_SHARE_READ)
00000001`80234195 418bc4          mov     eax,r12d
00000001`80234198 83e070          and     eax,70h               ; 0x8000 & 0x70 == 0 (CFile::shareCompat)
00000001`8023419b a9efffffff      test    eax,0FFFFFFEFh
00000001`802341a0 7424            je      mfc140u!CFile::Open+0x326 (00000001`802341c6)
00000001`802341c6 458bf5          mov     r14d,r13d             ; dwShareMode = 0

; dwCreationDisposition stays OPEN_EXISTING (3) because modeCreate (0x1000, bit 12) is unset
00000001`802341e2 410fbae40c      bt      r12d,0Ch
00000001`802341e7 7312            jae     mfc140u!CFile::Open+0x35b (00000001`802341fb)

; dwFlagsAndAttributes -> r13d = 0x80 (FILE_ATTRIBUTE_NORMAL; FILE_FLAG_BACKUP_SEMANTICS == 0)
00000001`802341fb 418bcc          mov     ecx,r12d
00000001`802341fe 81e100000100    and     ecx,10000h            ; osNoBuffer (0)
00000001`80234204 8bc1            mov     eax,ecx
00000001`80234206 f7d8            neg     eax
00000001`80234208 1bd2            sbb     edx,edx               ; edx = 0
00000001`8023420a b800000020      mov     eax,20000000h
00000001`8023420f 23d0            and     edx,eax
00000001`80234211 83ea80          sub     edx,0FFFFFF80h        ; edx = 0x80 (FILE_ATTRIBUTE_NORMAL)
00000001`80234214 410fbae411      bt      r12d,11h              ; osWriteThrough (0)
00000001`80234219 730c            jae     mfc140u!CFile::Open+0x387 (00000001`80234227)
00000001`80234227 8bca            mov     ecx,edx               ; ecx = 0x80
00000001`80234229 0fbae91c        bts     ecx,1Ch               ; FILE_FLAG_RANDOM_ACCESS candidate
00000001`8023422d 410fbae412      bt      r12d,12h              ; osRandomAccess (0)
00000001`80234232 0f43ca          cmovae  ecx,edx               ; ecx = 0x80
00000001`80234235 448be9          mov     r13d,ecx
00000001`80234238 410fbaed1b      bts     r13d,1Bh              ; FILE_FLAG_SEQUENTIAL_SCAN candidate
00000001`8023423d 33d2            xor     edx,edx
00000001`8023423f 410fbae413      bt      r12d,13h              ; osSequentialScan (0)
00000001`80234244 440f43e9        cmovae  r13d,ecx              ; r13d = 0x80 (bit 25 FILE_FLAG_BACKUP_SEMANTICS = 0)

; CreateFileW call site (transactional branch at +0x420 passes identical flags)
00000001`802342cf 4889542430      mov     qword ptr [rsp+30h],rdx
00000001`802342d4 44896c2428      mov     dword ptr [rsp+28h],r13d  ; dwFlagsAndAttributes = 0x80
00000001`802342d9 895c2420        mov     dword ptr [rsp+20h],ebx   ; dwCreationDisposition = 3 (OPEN_EXISTING)
00000001`802342dd 4c8d4d88        lea     r9,[rbp-78h]
00000001`802342e1 458bc6          mov     r8d,r14d                  ; dwShareMode = 0
00000001`802342e4 418bd7          mov     edx,r15d                  ; dwDesiredAccess = GENERIC_READ
00000001`802342e7 488bce          mov     rcx,rsi
00000001`802342ea ff15a8150a00    call    qword ptr [mfc140u!_imp_CreateFileW]
```

Resulting `CreateFileW` arguments for `nOpenFlags = 0x8000`:
- `dwDesiredAccess`: `GENERIC_READ` (`0x80000000`)
- `dwShareMode`: `0` (exclusive; neither `FILE_SHARE_READ` nor `FILE_SHARE_WRITE` nor `FILE_SHARE_DELETE`)
- `dwCreationDisposition`: `OPEN_EXISTING` (`3`)
- `dwFlagsAndAttributes`: `FILE_ATTRIBUTE_NORMAL` (`0x80`, `(dwFlagsAndAttributes & FILE_FLAG_BACKUP_SEMANTICS) == 0`)

### Native Call Stacks

#### Crash 1 (`#434` — Revit `2027`, `cloudfeatures.json`, `0xC0000409`)
- **Exception:** `0xC0000409`, subcode `0x7` (`FAST_FAIL_FATAL_APP_EXIT`) at `ucrtbase!abort+0x4e`
- **Last Error / Status:** Win32 `32` (`ERROR_SHARING_VIOLATION`) / `0xC0000043` (`STATUS_SHARING_VIOLATION`)
- **`CFileException`:** `m_cause = 11` (`sharingViolation`), `m_lOsError = 32`, `m_strFileName = "<Revit 2027>\cloudfeatures.json"` (verified across 4/4 full-memory dumps)

```text
00 ucrtbase!abort+0x4e
01 ucrtbase!terminate+0x1e
02 Revit_exe+0x18f2
03 KERNELBASE!UnhandledExceptionFilter+0x1f3
...
09 KERNELBASE!RaiseException+0x8a
0a VCRUNTIME140!_CxxThrowException+0xa2
0b mfc140u!AfxThrowFileException+0x51
0c mfc140u!CFile::CommonInit+0xbd
0d mfc140u!CFile::CFile+0x58
0e Utility!FileUtil::TextFile::detectEncoding+0x89
0f Utility!FileUtil::TextFile::open+0x8e
10 DesktopMFC!ATableGridSection::updating+0xc4fc    ; export-symbol nearest label
11 DesktopMFC!ATableGridSection::updating+0xe446
12 DesktopMFC!ATableGridSection::updating+0xcbf7
13 DesktopMFC!DesktopMFCApp::InitNativeInstance+0x724
14 RevitDB!MFCApp::InitInstance+0x30
15 mfc140u!AfxWinMain+0x76
16 Revit_exe+0x125a
```

#### Crash 2 (`#442` — Revit `2026`, `en-US\SiteAndWeatherStationName.txt`, `0xC0000005`)
- **Primary exception:** `CFileException(m_cause = 11, m_lOsError = 32)` on `<Revit 2026>\en-US\SiteAndWeatherStationName.txt`
- **Fatal secondary exception:** `0xC0000005` (access violation) at `RevitDBCore!DocContextMgr::getDocContext+0x15` (`rcx = 0`, `rsi = 0x8`, `mov rax, qword ptr [rsi]`), terminating via `coreclr!ProcessCLRException+0x13f` (`coreclr.dll+0x35948f`, `vm\exceptionhandling.cpp:621`) → `RaiseFailFastException`

```text
--- Phase 2: Secondary AV during C++ stack unwind ---
00 KERNELBASE!RaiseFailFastException+0x188
01 coreclr!WatsonLastChance+0x1b6
02 coreclr!EEPolicy::LogFatalError+0x65c
03 coreclr!EEPolicy::HandleFatalError+0x129
04 coreclr!ProcessCLRException+0x161
05 ntdll!RtlpExecuteHandlerForException+0xf
06 ntdll!RtlDispatchException+0x5f5
07 ntdll!KiUserExceptionDispatch+0x2e
08 RevitDBCore!DocContextMgr::getDocContext+0x15         <-- null this pointer (0xC0000005)
09 RevitDB!ADocument::isReadOnly_+0x1d
0a RevitDB!ADocument::isReadOnly+0x14
0b RevitDB!ADocument::cleanupSecondaryData_+0x1f
...
0e RevitDB!UndoMgr::~UndoMgr+0xfa
0f RevitDB!UndoMgr::~UndoMgr+0x423
10 RevitDB!TrueNorth::TrueNorth+0xcac
...
1a coreclr!ClrUnwindEx+0x1b
1b coreclr!ProcessCLRException+0x18a

--- Phase 1: Primary CFileException triggering unwind ---
20 VCRUNTIME140!_CxxThrowException+0xa2
21 mfc140u!AfxThrowFileException(cause=11, lOsError=32, "<Revit 2026>\en-US\SiteAndWeatherStationName.txt")+0x51
22 mfc140u!CFile::CommonInit("<Revit 2026>\en-US\SiteAndWeatherStationName.txt", 0x8000)+0xbd
23 mfc140u!CFile::CFile("<Revit 2026>\en-US\SiteAndWeatherStationName.txt", 0x8000)+0x58
24 Utility!FileUtil::TextFile::detectEncoding+0x89
25 Utility!FileUtil::TextFile::open+0x8e
26 EssentialsDB!CitiesList::initialize+0x174
27 EssentialsDB!getCityForLocation+0x490
28 EssentialsDB!CitiesList::appendTheActiveSiteData+0x253
...
30 RevitDB!ADocument::onNewDocument+0x7e0
31 RevitDB!ADocument::commonConstruct+0x86a
32 RevitDB!ADocument::ADocument+0x223
33 RevitDB!ADocument::createADocument+0x52
...
3d RevitDB!RevitApplication::newProjectDocument+0x31
3f RevitDBAPI!Autodesk.Revit.Proxy.ApplicationServices.ApplicationProxy.NewProjectDocument+0x219
40 RevitAPI!Autodesk.Revit.ApplicationServices.Application.NewProjectDocument+0x1b0
```

### Minimal Reproduction
The failure requires only two concurrent read handles opened with `mfc140u!CFile::Open`'s translated `CreateFileW` flags (`dwShareMode = 0`) on the same static install file:

```cpp
#include <windows.h>

// Mirrors Utility!FileUtil::TextFile::detectEncoding calling CFile::CFile(path, 0x8000).
// Second call fails deterministically with GetLastError() == ERROR_SHARING_VIOLATION (32).
HANDLE h1 = CreateFileW(
    L"<RevitInstallDir>\\en-US\\SiteAndWeatherStationName.txt",
    GENERIC_READ,
    0,              // dwShareMode = 0 (missing FILE_SHARE_READ)
    nullptr,
    OPEN_EXISTING,
    FILE_ATTRIBUTE_NORMAL,
    nullptr);

HANDLE h2 = CreateFileW(
    L"<RevitInstallDir>\\en-US\\SiteAndWeatherStationName.txt",
    GENERIC_READ,
    0,
    nullptr,
    OPEN_EXISTING,
    FILE_ATTRIBUTE_NORMAL,
    nullptr);
// h2 == INVALID_HANDLE_VALUE, GetLastError() == 32 (ERROR_SHARING_VIOLATION)
```

In Revit, this reproduces naturally when:
1. **Crash 1 (`#434`):** Launch 2+ instances of Revit `2027` simultaneously so `DesktopMFCApp::InitNativeInstance` reads `cloudfeatures.json` at the same millisecond.
2. **Crash 2 (`#442`):** Call `Application.NewProjectDocument(...)` concurrently from 2+ instances of the same Revit version (`2025/2026/2027`; latently `2023/2024`) so `EssentialsDB!CitiesList::initialize` reads `en-US\SiteAndWeatherStationName.txt` simultaneously. (In historical and live logs, 12/12 crashes aligned within `2–27 ms` of a same-version sibling.)

### Recommended Fix
1. **Primary (`Utility.dll`):** Pass `CFile::shareDenyNone` (or `CFile::shareDenyWrite`, translating to `FILE_SHARE_READ`) in `Utility!FileUtil::TextFile::detectEncoding` instead of `0x8000` (`shareCompat` -> `dwShareMode = 0`). Audit any other read-only `CFile` opens of static install files that omit sharing flags.
2. **Secondary unwind hardening (`RevitDBCore.dll` / `RevitDB.dll`):** Guard `DocContextMgr::getDocContext` (or `ADocument::cleanupSecondaryData_` during partial-construction unwind) against a null `DocContextMgr*` so a thrown `CFileException` from `ADocument::onNewDocument` does not escalate into a fail-fast `0xC0000005`.
3. **Startup exception handling (`DesktopMFC.dll`):** Handle `CFileException` when probing optional/read-only `cloudfeatures.json` during `DesktopMFCApp::InitNativeInstance` instead of terminating via `ucrtbase!abort`.
