import concurrent.futures
import ctypes
from ctypes import wintypes
from dataclasses import dataclass, field
import glob
import hashlib
import io
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
import uuid
import winreg
import xml.etree.ElementTree as ET
import zipfile

_SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
if _SCRIPT_DIR not in sys.path:
    sys.path.insert(0, _SCRIPT_DIR)
import guid_whitelister

BUNDLE_LEASE_MUTEX_NAME = r"Local\Synthetic_RicaunBundleLease"
RICAUN_BUNDLE_FOLDER_NAME = "ricaun.RevitTest.Application.bundle"
STARTUP_GATE_MUTEX_PREFIX = r"Local\Synthetic_RevitStartupGate_"
DEFAULT_STARTUP_GATE_HOLD_SECONDS = 90.0
DEFAULT_STARTUP_GATE_ACQUIRE_TIMEOUT_MS = 300000
DEFAULT_STARTUP_POLL_INTERVAL_SECONDS = 0.5
STARTUP_COMPLETE_JOURNAL_MARKERS = (
    "<-DesktopMFCApp::doStartupWarnings",
    "ricaun.RevitTest: Execute:",
)
STARTUP_FAILURE_DIALOG_ID = "TaskDialog_External_Tools_External_Tool_Failure"
STARTUP_FAILURE_WINDOW_TEXT_MARKERS = (
    "external tools - external tool failure",
    "taskdialog_external_tools_external_tool_failure",
    "revit cannot run the external application",
)
LEGACY_MANIFEST_EXPECTED_CLASS = "Synthetic.Bootstrap.BootstrapApp"
TEST_TEMPLATE_UPGRADE_MUTEX_PREFIX = r"Local\Synthetic_TestTemplateUpgrade_"
DEFAULT_TEMPLATE_UPGRADE_LOCK_TIMEOUT_MS = 1800000
WORKER_POOL_BUILD_MUTEX_NAME = r"Local\Synthetic_WorkerPoolBuild"
DEFAULT_WORKER_POOL_BUILD_LOCK_TIMEOUT_MS = 600000
DEFAULT_WORKER_POOL_BUILD_TIMEOUT_SECONDS = 600.0
DEFAULT_TEST_TIMEOUT_SECONDS = 3600
DEFAULT_INACTIVITY_TIMEOUT_SECONDS = 600
DEFAULT_HEARTBEAT_SECONDS = 60
VALID_SHARD_GRANULARITIES = ("IsolatedDocMethods", "ThresholdMethods", "FixtureOnly")
TEST_TEMPLATE_FILE_RE = re.compile(r"^TestTemplate(20\d{2})?\.rvt$", re.IGNORECASE)
TRAILING_YEAR_RE = re.compile(r"(20\d{2})$")
BASIC_FILE_INFO_FORMAT_MARKER = "Format:".encode("utf-16-le")
BASIC_FILE_INFO_FORMAT_RE = re.compile(r"Format:\s*(20\d{2})")
WARNING_BANNER_MARKER = "\U0001f6a8"
WARNING_BANNER_WIDTH = 72
_PRINT_LOCK = threading.Lock()
_ORIGINAL_SUBPROCESS_RUN = subprocess.run


def format_warning_banner(title, reason, action, width=WARNING_BANNER_WIDTH):
    """Format a standardized bordered warning banner with Reason and Action lines."""
    outer = "=" * width
    inner = "-" * width
    return "\n".join(
        [
            outer,
            f"{WARNING_BANNER_MARKER} WARNING: {str(title).strip()}",
            inner,
            f"Reason: {str(reason).strip()}",
            f"Action: {str(action).strip()}",
            outer,
        ]
    )


def configure_utf8_streams(stdout=None, stderr=None):
    """Reconfigure stdout/stderr to UTF-8 with errors='replace' when supported."""
    for stream in (sys.stdout if stdout is None else stdout, sys.stderr if stderr is None else stderr):
        reconfigure = getattr(stream, "reconfigure", None)
        if not callable(reconfigure):
            continue
        try:
            reconfigure(encoding="utf-8", errors="replace")
        except (AttributeError, OSError, ValueError, io.UnsupportedOperation):
            pass


def emit_warning_banner(title, reason, action, print_fn=None, width=WARNING_BANNER_WIDTH):
    """Emit a bordered warning banner atomically so concurrent threads never interleave lines."""
    banner = format_warning_banner(title=title, reason=reason, action=action, width=width)
    if print_fn is not None:
        print_fn(banner)
    else:
        configure_utf8_streams()
        with _PRINT_LOCK:
            print(banner, flush=True)
    return banner


def _parse_revit_major_version(version):
    """Parse a Revit version value into an integer year, or None if non-numeric."""
    try:
        return int(str(version).strip())
    except (TypeError, ValueError):
        return None


def _resolve_program_files_root(program_files=None, env=None):
    """Resolve 64-bit Program Files root, preferring ProgramW6432 before ProgramFiles."""
    if program_files is not None:
        return program_files
    env_map = os.environ if env is None else env
    return env_map.get("ProgramW6432") or env_map.get("ProgramFiles") or r"C:\Program Files"


def _resolve_program_data_root(program_data=None, env=None):
    """Resolve ProgramData root from explicit override or environment."""
    if program_data is not None:
        return program_data
    env_map = os.environ if env is None else env
    return env_map.get("ProgramData") or r"C:\ProgramData"


def check_legacy_programdata_manifest(version, program_data=None, program_files=None, env=None):
    """
    Read-only preflight check for legacy machine-wide Synthetic*.addin manifests.
    For Revit 2027+, inspects Program Files (primary) and ProgramData (secondary);
    for Revit 2023-2026, inspects ProgramData.
    Warns if any <FullClassName> entry differs from Synthetic.Bootstrap.BootstrapApp due to shadow-loading risk.
    """
    ver_str = str(version)
    ver_num = _parse_revit_major_version(ver_str)
    resolved_pf = _resolve_program_files_root(program_files=program_files, env=env)
    resolved_pd = _resolve_program_data_root(program_data=program_data, env=env)

    candidate_roots = []
    if ver_num is not None and ver_num >= 2027:
        if resolved_pf:
            candidate_roots.append(("Program Files", resolved_pf))
        if resolved_pd:
            candidate_roots.append(("ProgramData", resolved_pd))
    else:
        if resolved_pd:
            candidate_roots.append(("ProgramData", resolved_pd))

    flagged = []
    seen_dirs = set()
    for root_label, root_dir in candidate_roots:
        addins_dir = os.path.join(root_dir, "Autodesk", "Revit", "Addins", ver_str)
        norm_dir = os.path.normcase(os.path.abspath(addins_dir))
        if norm_dir in seen_dirs:
            continue
        seen_dirs.add(norm_dir)
        if not os.path.isdir(addins_dir):
            continue

        try:
            entries = sorted(os.listdir(addins_dir))
        except OSError:
            continue

        for entry in entries:
            lower = entry.lower()
            if not (lower.startswith("synthetic") and lower.endswith(".addin")):
                continue
            manifest_path = os.path.join(addins_dir, entry)
            if not os.path.isfile(manifest_path):
                continue
            try:
                tree = ET.parse(manifest_path)
                root = tree.getroot()
            except (ET.ParseError, OSError) as exc:
                print(f"[WARN] Could not parse {root_label} manifest '{manifest_path}': {exc}")
                continue

            full_classes = [
                (elem.text or "").strip()
                for elem in root.iter()
                if elem.tag.split("}")[-1] == "FullClassName"
            ]
            legacy_classes = [fc for fc in full_classes if fc != LEGACY_MANIFEST_EXPECTED_CLASS]
            if legacy_classes:
                flagged.append(manifest_path)
                classes_desc = ", ".join(legacy_classes)
                print(
                    f"[WARN] Legacy machine-wide manifest detected for Revit {version} at '{manifest_path}' "
                    f"(FullClassName={classes_desc}; expected {LEGACY_MANIFEST_EXPECTED_CLASS}). "
                    "Risk of shadow-loading stale binaries alongside %APPDATA% Debug Manifest "
                    "(read-only warning; file left untouched)."
                )

    return flagged


class TempDisableThirdPartyAddins:
    """Startup self-healing helper to restore any orphaned AddInsSettings.json.bak."""

    def __init__(self, version, appdata=None):
        self.version = version
        resolved_appdata = appdata or os.environ.get("AppData", os.path.expanduser("~\\AppData\\Roaming"))
        self.json_path = os.path.join(
            resolved_appdata, "Autodesk", "Revit", f"Autodesk Revit {version}", "AddinsData", "AddInsSettings.json"
        )
        self.backup_path = self.json_path + ".bak"

    def restore_addins(self):
        if os.path.exists(self.backup_path):
            try:
                if os.path.exists(self.json_path):
                    os.remove(self.json_path)
                shutil.move(self.backup_path, self.json_path)
                print(f"[TESTS] Restored native AddInsSettings.json for Revit {self.version}")
            except Exception as e:
                print(f"[WARN] Failed to restore AddInsSettings.json backup for Revit {self.version}: {e}")


def _extract_embedded_zip(data):
    """Locate and open the trailing/embedded ZIP archive inside a .NET assembly buffer."""
    eocd = data.rfind(b"PK\x05\x06")
    while eocd != -1:
        if eocd + 22 <= len(data):
            cdir_size, cdir_rel_offset, comment_len = struct.unpack_from("<IIH", data, eocd + 12)
            end = eocd + 22 + comment_len
            start = (eocd - cdir_size) - cdir_rel_offset
            if 0 <= start < eocd and end <= len(data) and data[start:start + 4] == b"PK\x03\x04":
                try:
                    return zipfile.ZipFile(io.BytesIO(data[start:end]))
                except zipfile.BadZipFile:
                    pass
        eocd = data.rfind(b"PK\x05\x06", 0, eocd)
    return None


def find_ricaun_testadapter_dll(search_dirs=None, env=None):
    """Locate ricaun.RevitTest.TestAdapter.dll in isolated build outputs or the NuGet cache."""
    for directory in search_dirs or ():
        if not directory:
            continue
        candidate = os.path.join(directory, "ricaun.RevitTest.TestAdapter.dll")
        if os.path.isfile(candidate):
            return candidate

    env_map = os.environ if env is None else env
    nuget_root = env_map.get("NUGET_PACKAGES") or os.path.join(os.path.expanduser("~"), ".nuget", "packages")
    pkg_dir = os.path.join(nuget_root, "ricaun.revittest.testadapter")
    if not os.path.isdir(pkg_dir):
        return None

    tfm_priority = {"net10.0": 4, "net8.0": 3, "net6.0": 2, "net45": 1}
    candidates = []
    for root, _, files in os.walk(pkg_dir):
        if "ricaun.RevitTest.TestAdapter.dll" in files:
            tfm = os.path.basename(root).lower()
            candidates.append((tfm_priority.get(tfm, 0), root, os.path.join(root, "ricaun.RevitTest.TestAdapter.dll")))
    if not candidates:
        return None
    candidates.sort(key=lambda item: (item[0], item[1]), reverse=True)
    return candidates[0][2]


def seed_ricaun_bundle_from_testadapter(testadapter_dll_path, bundle_dir):
    """Extract ricaun.RevitTest.Application.bundle into %APPDATA% ApplicationPlugins from TestAdapter.dll."""
    if not testadapter_dll_path or not os.path.isfile(testadapter_dll_path):
        raise FileNotFoundError(f"Could not locate ricaun.RevitTest.TestAdapter.dll: {testadapter_dll_path}")

    with open(testadapter_dll_path, "rb") as f:
        adapter_bytes = f.read()

    outer_zip = _extract_embedded_zip(adapter_bytes)
    if outer_zip is None:
        raise RuntimeError(f"Embedded ricaun.RevitTest.Console archive not found in {testadapter_dll_path}")

    bundle_zip = None
    outer_names = set(outer_zip.namelist())
    for console_entry in ("ricaun.RevitTest.Console.dll", "ricaun.RevitTest.Console.exe"):
        if console_entry in outer_names:
            candidate_zip = _extract_embedded_zip(outer_zip.read(console_entry))
            if candidate_zip is not None:
                bundle_zip = candidate_zip
                break

    if bundle_zip is None:
        raise RuntimeError(
            f"Embedded bundle archive not found in ricaun.RevitTest.Console(.dll/.exe) from {testadapter_dll_path}"
        )

    prefix = f"{RICAUN_BUNDLE_FOLDER_NAME}/"
    bundle_root_abs = os.path.abspath(bundle_dir)
    os.makedirs(bundle_root_abs, exist_ok=True)
    extracted = 0
    for member in bundle_zip.infolist():
        if member.is_dir():
            continue
        member_name = member.filename.replace("\\", "/")
        if not member_name.startswith(prefix):
            continue
        rel_path = member_name[len(prefix):].lstrip("/")
        if not rel_path:
            continue
        dest_path = os.path.abspath(os.path.join(bundle_root_abs, rel_path))
        if not dest_path.startswith(bundle_root_abs + os.sep):
            continue
        os.makedirs(os.path.dirname(dest_path), exist_ok=True)
        with open(dest_path, "wb") as out_f:
            out_f.write(bundle_zip.read(member.filename))
        extracted += 1

    pkg_xml = os.path.join(bundle_root_abs, "PackageContents.xml")
    if extracted == 0 or not os.path.isfile(pkg_xml):
        raise RuntimeError(f"Failed to seed {pkg_xml} from {testadapter_dll_path}")
    return pkg_xml


class _Win32KernelLease:
    """Win32 mutex and shared-read (no FILE_SHARE_DELETE) handle primitives."""

    GENERIC_READ = 0x80000000
    FILE_SHARE_READ = 0x00000001
    FILE_SHARE_WRITE = 0x00000002
    OPEN_EXISTING = 3
    FILE_ATTRIBUTE_NORMAL = 0x00000080
    INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value
    WAIT_OBJECT_0 = 0x00000000
    WAIT_ABANDONED = 0x00000080

    def __init__(self):
        self._k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        self._k32.CreateMutexW.argtypes = [wintypes.LPVOID, wintypes.BOOL, wintypes.LPCWSTR]
        self._k32.CreateMutexW.restype = wintypes.HANDLE
        self._k32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
        self._k32.WaitForSingleObject.restype = wintypes.DWORD
        self._k32.ReleaseMutex.argtypes = [wintypes.HANDLE]
        self._k32.ReleaseMutex.restype = wintypes.BOOL
        self._k32.CreateFileW.argtypes = [
            wintypes.LPCWSTR,
            wintypes.DWORD,
            wintypes.DWORD,
            wintypes.LPVOID,
            wintypes.DWORD,
            wintypes.DWORD,
            wintypes.HANDLE,
        ]
        self._k32.CreateFileW.restype = wintypes.HANDLE
        self._k32.CloseHandle.argtypes = [wintypes.HANDLE]
        self._k32.CloseHandle.restype = wintypes.BOOL

    def acquire_mutex_with_status(self, name, timeout_ms=30000):
        h_mutex = self._k32.CreateMutexW(None, False, name)
        if not h_mutex:
            raise ctypes.WinError(ctypes.get_last_error())
        wait_res = self._k32.WaitForSingleObject(h_mutex, timeout_ms)
        if wait_res not in (self.WAIT_OBJECT_0, self.WAIT_ABANDONED):
            err = ctypes.get_last_error()
            self._k32.CloseHandle(h_mutex)
            raise TimeoutError(f"Timed out waiting for mutex '{name}' (wait={wait_res}, err={err}).")
        return h_mutex, (wait_res == self.WAIT_ABANDONED)

    def acquire_mutex(self, name, timeout_ms=30000):
        h_mutex, _ = self.acquire_mutex_with_status(name, timeout_ms=timeout_ms)
        return h_mutex

    def release_mutex(self, h_mutex):
        released = False
        err = 0
        try:
            released = bool(self._k32.ReleaseMutex(h_mutex))
            if not released:
                err = ctypes.get_last_error()
        finally:
            self._k32.CloseHandle(h_mutex)
        if not released:
            raise ctypes.WinError(err)

    def open_shared_read_no_delete(self, file_path):
        share_mode = self.FILE_SHARE_READ | self.FILE_SHARE_WRITE
        handle = self._k32.CreateFileW(
            file_path,
            self.GENERIC_READ,
            share_mode,
            None,
            self.OPEN_EXISTING,
            self.FILE_ATTRIBUTE_NORMAL,
            None,
        )
        if not handle or handle == self.INVALID_HANDLE_VALUE:
            raise ctypes.WinError(ctypes.get_last_error())
        return handle

    def close_handle(self, handle):
        self._k32.CloseHandle(handle)


class RicaunBundleLease:
    """
    Coordinates concurrent worker access to %APPDATA%/Autodesk/ApplicationPlugins/ricaun.RevitTest.Application.bundle
    via a Win32 mutex and a shared-read (no FILE_SHARE_DELETE) file handle on PackageContents.xml.
    """

    def __init__(
        self,
        appdata=None,
        testadapter_search_dirs=None,
        testadapter_dll=None,
        mutex_name=BUNDLE_LEASE_MUTEX_NAME,
        env=None,
    ):
        env_map = os.environ if env is None else env
        resolved_appdata = appdata or env_map.get("AppData") or os.path.expanduser("~\\AppData\\Roaming")
        self.bundle_dir = os.path.join(
            resolved_appdata, "Autodesk", "ApplicationPlugins", RICAUN_BUNDLE_FOLDER_NAME
        )
        self.package_contents_path = os.path.join(self.bundle_dir, "PackageContents.xml")
        self.testadapter_search_dirs = list(testadapter_search_dirs or ())
        self.testadapter_dll = testadapter_dll
        self.mutex_name = mutex_name
        self.env = env_map
        self._win32 = _Win32KernelLease()
        self._handle = None

    def __enter__(self):
        h_mutex = self._win32.acquire_mutex(self.mutex_name)
        try:
            if not os.path.isfile(self.package_contents_path):
                adapter_dll = self.testadapter_dll or find_ricaun_testadapter_dll(
                    search_dirs=self.testadapter_search_dirs, env=self.env
                )
                seed_ricaun_bundle_from_testadapter(adapter_dll, self.bundle_dir)
            self._handle = self._win32.open_shared_read_no_delete(self.package_contents_path)
            return self
        finally:
            self._win32.release_mutex(h_mutex)

    def __exit__(self, exc_type, exc_val, exc_tb):
        try:
            if self._handle is not None:
                self._win32.close_handle(self._handle)
                self._handle = None
        except OSError as exc:
            print(f"[WARN] Failed to close bundle lease handle '{self.package_contents_path}': {exc}")
            self._handle = None

        h_mutex = None
        try:
            h_mutex = self._win32.acquire_mutex(self.mutex_name)
        except TimeoutError as exc:
            print(f"[WARN] Timed out acquiring bundle lease mutex '{self.mutex_name}' during cleanup: {exc}")
            return

        try:
            if os.path.exists(self.package_contents_path):
                try:
                    os.remove(self.package_contents_path)
                except PermissionError:
                    # Another active worker still holds a shared-read lease without FILE_SHARE_DELETE
                    return
                except FileNotFoundError:
                    pass

            if os.path.isdir(self.bundle_dir):
                shutil.rmtree(self.bundle_dir, ignore_errors=True)
        finally:
            if h_mutex is not None:
                self._win32.release_mutex(h_mutex)


def get_startup_gate_mutex_name(version):
    """Return the per-Revit-version Win32 Startup Gate named mutex."""
    return f"{STARTUP_GATE_MUTEX_PREFIX}{version}"


class RevitStartupGate:
    """
    Coordinates per-Revit-version startup serialization via Local\\Synthetic_RevitStartupGate_<Year>.
    Enforces Win32 mutex thread affinity: release() must execute on the exact acquiring OS thread.
    """

    def __init__(
        self,
        version,
        mutex_name=None,
        acquire_timeout_ms=DEFAULT_STARTUP_GATE_ACQUIRE_TIMEOUT_MS,
        win32=None,
    ):
        self.version = str(version)
        self.mutex_name = mutex_name or get_startup_gate_mutex_name(self.version)
        self.acquire_timeout_ms = acquire_timeout_ms
        self._win32 = win32 or _Win32KernelLease()
        self._handle = None
        self._owner_thread_id = None

    @property
    def is_held(self):
        return self._handle is not None

    def acquire(self):
        if self._handle is not None:
            raise RuntimeError(f"Startup gate '{self.mutex_name}' is already held by this instance.")
        handle = self._win32.acquire_mutex(self.mutex_name, timeout_ms=self.acquire_timeout_ms)
        self._handle = handle
        self._owner_thread_id = threading.get_ident()
        return self

    def release(self):
        if self._handle is None:
            return False
        current_tid = threading.get_ident()
        if current_tid != self._owner_thread_id:
            raise RuntimeError(
                f"Win32 mutex '{self.mutex_name}' must be released on acquiring thread "
                f"{self._owner_thread_id}, not thread {current_tid}."
            )
        handle = self._handle
        try:
            self._win32.release_mutex(handle)
        finally:
            self._handle = None
            self._owner_thread_id = None
        return True

    def __enter__(self):
        return self.acquire()

    def __exit__(self, exc_type, exc_val, exc_tb):
        self.release()


RUN_DIR_PATTERN = re.compile(r"^\d{8}_\d{6}_\d+_[0-9a-fA-F]+$")
MAX_TEST_RESULT_RUNS = 10
MIN_DOTNET_SDK_VERSION = "10.0.100"


def parse_sdk_version(version_str):
    """Parse a .NET SDK folder name into a semantically comparable tuple, or None if invalid."""
    if not version_str:
        return None
    cleaned = version_str.strip()
    base_part, sep, prerelease = cleaned.partition("-")
    parts = base_part.split(".")
    if len(parts) < 3 or any(not p.isdigit() for p in parts):
        return None
    numeric_tuple = tuple(int(p) for p in parts)
    is_stable = 0 if sep else 1
    pre_tokens = []
    if prerelease:
        for seg in prerelease.split("."):
            if seg.isdigit():
                pre_tokens.append((0, int(seg)))
            else:
                pre_tokens.append((1, seg.lower()))
    return (numeric_tuple, is_stable, tuple(pre_tokens))


def get_default_dotnet_sdk_roots(env=None):
    env = os.environ if env is None else env
    program_files = env.get("ProgramW6432") or env.get("ProgramFiles") or r"C:\Program Files"
    local_appdata = env.get("LOCALAPPDATA", os.path.expanduser("~\\AppData\\Local"))
    return [
        os.path.join(program_files, "dotnet", "sdk"),
        os.path.join(local_appdata, "Microsoft", "dotnet", "sdk"),
    ]


def is_net10_sdk_version(version_str, min_version=MIN_DOTNET_SDK_VERSION):
    """Return True if version_str parses semantically as >= min_version (default 10.0.100)."""
    parsed = parse_sdk_version(version_str)
    min_parsed = parse_sdk_version(min_version)
    return parsed is not None and min_parsed is not None and parsed >= min_parsed


def find_best_dotnet_sdk(sdk_roots=None):
    """Return metadata for the highest semantic .NET SDK across candidate sdk roots."""
    roots = get_default_dotnet_sdk_roots() if sdk_roots is None else sdk_roots
    best_any = None
    best_any_key = None

    for sdk_root in roots:
        if not sdk_root or not os.path.isdir(sdk_root):
            continue
        try:
            entries = os.listdir(sdk_root)
        except OSError:
            continue

        for entry in entries:
            sdk_path = os.path.join(sdk_root, entry)
            if not os.path.isdir(sdk_path):
                continue
            parsed = parse_sdk_version(entry)
            if parsed is None:
                continue
            candidate = {
                "version": entry,
                "sdk_path": sdk_path,
                "dotnet_root": os.path.dirname(sdk_root),
            }
            if best_any_key is None or parsed > best_any_key:
                best_any_key = parsed
                best_any = candidate

    return best_any


def require_net10_sdk(sdk_roots=None, env=None):
    """
    Read-only fail-fast preflight verifying at least one .NET 10.0 SDK (10.0.100+)
    is present across machine Program Files or user LocalAppData SDK roots.
    """
    roots = get_default_dotnet_sdk_roots(env) if sdk_roots is None else sdk_roots
    best = find_best_dotnet_sdk(sdk_roots=roots)
    if best and is_net10_sdk_version(best["version"]):
        return best

    detected = best["version"] if best else "none"
    roots_desc = ", ".join(r for r in roots if r) or "(none)"
    print(
        f"[ERROR] .NET 10.0 SDK ({MIN_DOTNET_SDK_VERSION}+) is required for dotnet build, "
        f"but highest discovered SDK is '{detected}' (scanned: {roots_desc})."
    )
    print("[ERROR] Remediation options:")
    print("  1. Install machine-wide .NET 10.0 SDK (elevated):")
    print("       winget install Microsoft.DotNet.SDK.10")
    print("     If a user-level DOTNET_ROOT shadows Program Files, clear it:")
    print("       Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue")
    print("       [Environment]::SetEnvironmentVariable('DOTNET_ROOT', $null, 'User')")
    print("  2. Or install per-user without elevation via dotnet-install:")
    print("       https://dot.net/v1/dotnet-install.ps1 -Channel 10.0")
    sys.exit(1)


def resolve_dotnet_exe(sdk_info=None):
    """Return path to dotnet.exe under sdk_info['dotnet_root'] if present, else 'dotnet'."""
    if sdk_info:
        candidate = os.path.join(sdk_info["dotnet_root"], "dotnet.exe")
        if os.path.exists(candidate):
            return candidate
    return "dotnet"


def _pop_env_case_insensitive(env, key):
    """Remove all keys matching `key` case-insensitively (handles os.environ.copy() dicts on Windows)."""
    target = key.casefold()
    for existing in [k for k in list(env.keys()) if k.casefold() == target]:
        env.pop(existing, None)


def configure_dotnet_environment(env=None, sdk_roots=None):
    env = os.environ if env is None else env
    _pop_env_case_insensitive(env, "MSBuildSdksPath")
    roots = get_default_dotnet_sdk_roots(env) if sdk_roots is None else sdk_roots
    best = require_net10_sdk(sdk_roots=roots, env=env)
    if best:
        dotnet_root = best["dotnet_root"]
        env["DOTNET_ROOT"] = dotnet_root
        current_path = env.get("PATH", "")
        path_parts = current_path.split(os.pathsep) if current_path else []
        if not path_parts or os.path.normcase(path_parts[0]) != os.path.normcase(dotnet_root):
            env["PATH"] = dotnet_root + (os.pathsep + current_path if current_path else "")

    system_net48 = r"C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8"
    if not os.path.exists(system_net48):
        nuget_net48_root = os.path.join(
            os.path.expanduser("~"),
            ".nuget",
            "packages",
            "microsoft.netframework.referenceassemblies.net48",
        )
        if os.path.exists(nuget_net48_root):
            versions = sorted(
                [d for d in os.listdir(nuget_net48_root) if os.path.isdir(os.path.join(nuget_net48_root, d))]
            )
            if versions:
                build_dir = os.path.join(nuget_net48_root, versions[-1], "build") + os.sep
                if os.path.exists(build_dir):
                    env["TargetFrameworkRootPath"] = build_dir

    return best


TYPED_CATEGORY_ATTRIBUTES = {
    "UnitTest": "Unit",
    "ArchitectureTest": "Architecture",
    "RevitSmokeTest": "RevitSmoke",
    "RevitAdapterTest": "RevitAdapter",
    "RevitIsolatedDocTest": "RevitIsolatedDoc",
    "QuarantineTest": "Quarantine",
}


def _map_projects_dir_key(dir_name):
    if dir_name == "Synthetic.LogicTests":
        return "Logic"
    if dir_name.startswith("Synthetic.RevitTests."):
        return dir_name[len("Synthetic.RevitTests."):]
    if dir_name.startswith("Synthetic.") and dir_name.endswith("Tests") and len(dir_name) > len("Synthetic.Tests"):
        return dir_name[len("Synthetic."):-len("Tests")]
    return dir_name


def discover_test_projects(test_dir):
    """Discover tests/Projects/* heads, mapping target key -> list of csproj paths."""
    test_projects = {}
    if not os.path.exists(test_dir):
        return test_projects

    projects_dir = os.path.join(test_dir, "Projects")
    if os.path.isdir(projects_dir):
        for item in sorted(os.listdir(projects_dir)):
            item_path = os.path.join(projects_dir, item)
            if os.path.isdir(item_path):
                csproj_files = sorted(glob.glob(os.path.join(item_path, "*.csproj")))
                if csproj_files:
                    ver = _map_projects_dir_key(item)
                    test_projects.setdefault(ver, []).append(csproj_files[0])

    return test_projects


def select_run_projects(test_projects, target_version=""):
    """
    Select target test projects for --version.
    Accepts a single target or comma-separated list, trims and deduplicates repeated or
    overlapping tokens while preserving deterministic order, and fails fast on empty or
    unknown tokens. Empty string/None selects all discovered targets.
    """
    if target_version is None or target_version == "":
        ordered = {}
        if "Logic" in test_projects:
            ordered["Logic"] = test_projects["Logic"]
        for key in sorted(test_projects.keys()):
            if key not in ordered:
                ordered[key] = test_projects[key]
        return ordered

    raw_tokens = str(target_version).split(",")
    casefold_map = {key.casefold(): key for key in test_projects}
    selected = {}
    for raw_token in raw_tokens:
        token = raw_token.strip()
        if not token:
            raise ValueError(
                f"Empty target token in --version '{target_version}'. "
                f"Expected one or more of {list(test_projects.keys())}."
            )

        matched_key = token if token in test_projects else casefold_map.get(token.casefold())
        if not matched_key:
            raise ValueError(
                f"Target version '{token}' test project not found in {list(test_projects.keys())}."
            )

        if matched_key not in selected:
            selected[matched_key] = test_projects[matched_key]

    return selected


def get_project_target_frameworks(csproj_path):
    """Parse <TargetFrameworks> or <TargetFramework> from a .csproj, returning (tfms, is_multi_tfm)."""
    try:
        tree = ET.parse(csproj_path)
        root = tree.getroot()
    except (ET.ParseError, OSError):
        return [""], False

    for elem in root.iter():
        tag = elem.tag.split("}")[-1]
        if tag == "TargetFrameworks" and elem.text:
            tfms = [t.strip() for t in elem.text.split(";") if t.strip()]
            if tfms:
                return tfms, True

    for elem in root.iter():
        tag = elem.tag.split("}")[-1]
        if tag == "TargetFramework" and elem.text and elem.text.strip():
            return [elem.text.strip()], False

    return [""], False


def _strip_comments_and_strings(line, in_block_comment):
    """Strip C# comments from a line, returning (code_without_comments, new_in_block_comment)."""
    out = []
    i = 0
    n = len(line)
    in_string = False
    while i < n:
        ch = line[i]
        nxt = line[i + 1] if i + 1 < n else ""
        if in_block_comment:
            if ch == "*" and nxt == "/":
                in_block_comment = False
                i += 2
            else:
                i += 1
            continue
        if in_string:
            out.append(ch)
            if ch == "\\" and i + 1 < n:
                out.append(nxt)
                i += 2
                continue
            if ch == '"':
                in_string = False
            i += 1
            continue
        if ch == "/" and nxt == "/":
            break
        if ch == "/" and nxt == "*":
            in_block_comment = True
            i += 2
            continue
        if ch == '"':
            in_string = True
        out.append(ch)
        i += 1
    return "".join(out), in_block_comment


def _count_braces(code_line):
    """Count opening and closing braces outside string/char literals."""
    opens = 0
    closes = 0
    in_string = False
    in_char = False
    i = 0
    n = len(code_line)
    while i < n:
        ch = code_line[i]
        if in_string:
            if ch == "\\":
                i += 2
                continue
            if ch == '"':
                in_string = False
        elif in_char:
            if ch == "\\":
                i += 2
                continue
            if ch == "'":
                in_char = False
        else:
            if ch == '"':
                in_string = True
            elif ch == "'":
                in_char = True
            elif ch == "{":
                opens += 1
            elif ch == "}":
                closes += 1
        i += 1
    return opens, closes


def _strip_string_and_char_literals(code_line):
    """Replace string and char literal contents with spaces to avoid false keyword/brace matches."""
    out = []
    in_string = False
    in_char = False
    i = 0
    n = len(code_line)
    while i < n:
        ch = code_line[i]
        if in_string:
            if ch == "\\" and i + 1 < n:
                out.append("  ")
                i += 2
                continue
            if ch == '"':
                in_string = False
                out.append('"')
            else:
                out.append(" ")
        elif in_char:
            if ch == "\\" and i + 1 < n:
                out.append("  ")
                i += 2
                continue
            if ch == "'":
                in_char = False
                out.append("'")
            else:
                out.append(" ")
        else:
            if ch == '"':
                in_string = True
            elif ch == "'":
                in_char = True
            out.append(ch)
        i += 1
    return "".join(out)


def _extract_categories_from_line(code_line):
    """Extract normalized category names from [Category(...)] and typed category attributes."""
    cats = set()
    for block in re.findall(r'\[([^\]]*)\]', code_line):
        for cat_match in re.findall(r'\bCategory\s*\(\s*"([^"]+)"\s*\)', block):
            cats.add(cat_match.strip().casefold())
        for typed_match in re.findall(
            r'\b(UnitTest|ArchitectureTest|RevitSmokeTest|RevitAdapterTest|RevitIsolatedDocTest|QuarantineTest)(?:Attribute)?\b',
            block,
        ):
            cats.add(TYPED_CATEGORY_ATTRIBUTES[typed_match].casefold())
    return cats


def _parse_base_types(header_text):
    """Extract base class/interface names from a class header segment up to '{'."""
    no_brace = header_text.split("{", 1)[0]
    if ":" not in no_brace:
        return []
    after_colon = no_brace.split(":", 1)[1]
    after_colon = re.split(r'\bwhere\b', after_colon)[0]
    # Strip generic type argument lists like Base<Foo, Bar>
    cleaned = []
    angle_depth = 0
    for ch in after_colon:
        if ch == "<":
            angle_depth += 1
        elif ch == ">":
            angle_depth = max(0, angle_depth - 1)
        elif angle_depth == 0:
            cleaned.append(ch)
    bases = []
    for part in "".join(cleaned).split(","):
        token = part.strip()
        if token:
            bases.append(token)
    return bases


def _collect_revit_test_cs_files(tests_dir, version=None):
    """Collect C# files belonging to Revit tests and shared/Revit fixtures under tests_dir."""
    source_dirs = []

    if version:
        proj_ver_dir = os.path.join(tests_dir, "Projects", f"Synthetic.RevitTests.{version}")
        if os.path.isdir(proj_ver_dir):
            source_dirs.append(proj_ver_dir)
    else:
        projects_dir = os.path.join(tests_dir, "Projects")
        if os.path.isdir(projects_dir):
            for entry in sorted(os.listdir(projects_dir)):
                if entry.startswith("Synthetic.RevitTests."):
                    full_entry = os.path.join(projects_dir, entry)
                    if os.path.isdir(full_entry):
                        source_dirs.append(full_entry)

    for rel_sub in ("Fixtures", "Platform", "Features", "RevitDOM"):
        sub_dir = os.path.join(tests_dir, rel_sub)
        if os.path.isdir(sub_dir):
            source_dirs.append(sub_dir)

    cs_files = []
    seen_paths = set()
    for src_dir in source_dirs:
        rel_root_name = os.path.basename(src_dir)
        is_partition_root = rel_root_name in ("Platform", "Features", "RevitDOM")
        for root, dirs, files in os.walk(src_dir):
            dirs[:] = [d for d in dirs if d.lower() not in ("bin", "obj")]
            if is_partition_root:
                rel_parts = os.path.relpath(root, src_dir).split(os.sep)
                if "Revit" not in rel_parts:
                    continue
            for fn in sorted(files):
                if fn.endswith(".cs"):
                    full_path = os.path.abspath(os.path.join(root, fn))
                    if full_path not in seen_paths:
                        seen_paths.add(full_path)
                        cs_files.append(full_path)
    return cs_files


def find_tests_by_category(tests_dir, category, version=None):
    """Scan C# test files under tests_dir for NUnit [Category] and typed category attributes."""
    if not category or not os.path.isdir(tests_dir):
        return []

    target_cat = category.strip().casefold()
    cs_files = _collect_revit_test_cs_files(tests_dir, version=version)

    ns_re = re.compile(r'^\s*namespace\s+([A-Za-z_][A-Za-z0-9_\.]*)\s*(;|\{)?')
    class_re = re.compile(r'\bclass\s+([A-Za-z_][A-Za-z0-9_]*)\b')
    method_re = re.compile(
        r'(?:public|internal|protected|private)\s+(?:static\s+|async\s+|virtual\s+|override\s+|new\s+|sealed\s+)*'
        r'[\w<>\[\],\.\?\s]+\s+([A-Za-z_][A-Za-z0-9_]*)\s*\('
    )

    parsed_classes = []

    for cs_path in cs_files:
        try:
            with open(cs_path, "r", encoding="utf-8-sig") as f:
                lines = f.readlines()
        except OSError:
            continue

        in_block_comment = False
        brace_depth = 0
        namespace_stack = []
        file_scoped_ns = None
        pending_ns = None
        class_stack = []
        pending_class_header = None
        pending_categories = set()

        for raw_line in lines:
            code, in_block_comment = _strip_comments_and_strings(raw_line, in_block_comment)
            stripped = code.strip()
            if not stripped:
                continue

            sanitized = _strip_string_and_char_literals(stripped)

            if pending_class_header is not None:
                pending_class_header["text"] += " " + sanitized
                if "{" in sanitized:
                    cls_info = pending_class_header
                    pending_class_header = None
                    bases = _parse_base_types(cls_info["text"])
                    cls_record = {
                        "fqn": cls_info["fqn"],
                        "simple_name": cls_info["simple_name"],
                        "is_abstract": cls_info["is_abstract"],
                        "own_categories": set(cls_info["own_categories"]),
                        "bases": bases,
                        "methods": [],
                    }
                    parsed_classes.append(cls_record)
                    opens, closes = _count_braces(sanitized)
                    class_stack.append((cls_record, brace_depth + 1))
                    brace_depth = max(0, brace_depth + opens - closes)
                    while class_stack and brace_depth < class_stack[-1][1]:
                        class_stack.pop()
                    while namespace_stack and brace_depth < namespace_stack[-1][1]:
                        namespace_stack.pop()
                continue

            pending_categories.update(_extract_categories_from_line(stripped))

            ns_match = ns_re.match(sanitized)
            if ns_match and not class_stack:
                ns_name = ns_match.group(1)
                delim = ns_match.group(2)
                if delim == ";":
                    file_scoped_ns = ns_name
                elif delim == "{":
                    opens, closes = _count_braces(sanitized)
                    namespace_stack.append((ns_name, brace_depth + 1))
                    brace_depth = max(0, brace_depth + opens - closes)
                    while namespace_stack and brace_depth < namespace_stack[-1][1]:
                        namespace_stack.pop()
                    continue
                else:
                    pending_ns = ns_name
                pending_categories.clear()
                continue

            if pending_ns is not None and "{" in sanitized:
                opens, closes = _count_braces(sanitized)
                namespace_stack.append((pending_ns, brace_depth + 1))
                pending_ns = None
                brace_depth = max(0, brace_depth + opens - closes)
                while namespace_stack and brace_depth < namespace_stack[-1][1]:
                    namespace_stack.pop()
                continue

            class_match = class_re.search(sanitized)
            if class_match:
                cls_name = class_match.group(1)
                prefix = sanitized[:class_match.start()]
                is_abstract = bool(re.search(r'\babstract\b', prefix))
                ns_parts = [n for n, _ in namespace_stack]
                if file_scoped_ns and not ns_parts:
                    ns_parts = [file_scoped_ns]
                ns_prefix = ".".join(ns_parts)
                if class_stack:
                    fqn = f"{class_stack[-1][0]['fqn']}+{cls_name}"
                elif ns_prefix:
                    fqn = f"{ns_prefix}.{cls_name}"
                else:
                    fqn = cls_name

                header_rest = sanitized[class_match.start():]
                own_cats = set(pending_categories)
                pending_categories.clear()

                if "{" in header_rest:
                    bases = _parse_base_types(header_rest)
                    cls_record = {
                        "fqn": fqn,
                        "simple_name": cls_name,
                        "is_abstract": is_abstract,
                        "own_categories": own_cats,
                        "bases": bases,
                        "methods": [],
                    }
                    parsed_classes.append(cls_record)
                    opens, closes = _count_braces(sanitized)
                    class_stack.append((cls_record, brace_depth + 1))
                    brace_depth = max(0, brace_depth + opens - closes)
                    while class_stack and brace_depth < class_stack[-1][1]:
                        class_stack.pop()
                    while namespace_stack and brace_depth < namespace_stack[-1][1]:
                        namespace_stack.pop()
                else:
                    pending_class_header = {
                        "fqn": fqn,
                        "simple_name": cls_name,
                        "is_abstract": is_abstract,
                        "own_categories": own_cats,
                        "text": header_rest,
                    }
                continue

            if class_stack and pending_categories and brace_depth == class_stack[-1][1]:
                method_match = method_re.search(sanitized)
                if method_match:
                    method_name = method_match.group(1)
                    class_stack[-1][0]["methods"].append((method_name, set(pending_categories)))
                    pending_categories.clear()
                elif ";" in sanitized and "[" not in sanitized:
                    pending_categories.clear()

            opens, closes = _count_braces(sanitized)
            brace_depth = max(0, brace_depth + opens - closes)
            while class_stack and brace_depth < class_stack[-1][1]:
                class_stack.pop()
            while namespace_stack and brace_depth < namespace_stack[-1][1]:
                namespace_stack.pop()

    by_fqn = {c["fqn"]: c for c in parsed_classes}
    by_simple = {}
    for c in parsed_classes:
        by_simple.setdefault(c["simple_name"], []).append(c)

    def resolve_effective_categories(cls_rec, visited=None):
        if visited is None:
            visited = set()
        fqn = cls_rec["fqn"]
        if fqn in visited:
            return set()
        visited.add(fqn)
        cats = set(cls_rec["own_categories"])
        for base_ref in cls_rec["bases"]:
            base_candidates = []
            if base_ref in by_fqn:
                base_candidates.append(by_fqn[base_ref])
            else:
                simple_base = base_ref.split(".")[-1]
                base_candidates.extend(by_simple.get(simple_base, ()))
            for base_cls in base_candidates:
                cats.update(resolve_effective_categories(base_cls, visited))
        return cats

    matches = set()
    for cls_rec in parsed_classes:
        if cls_rec["is_abstract"]:
            continue
        effective_cats = resolve_effective_categories(cls_rec)
        if target_cat in effective_cats:
            matches.add(cls_rec["fqn"])
            continue
        for method_name, method_cats in cls_rec["methods"]:
            if target_cat in method_cats:
                matches.add(f"{cls_rec['fqn']}.{method_name}")

    return sorted(matches)


def build_test_filter(is_logic, target_class="", category="", tests_dir="", version=None):
    """Build VSTest --filter expression and indicate whether category yielded zero matches."""
    target_class = (target_class or "").strip()
    category = (category or "").strip()

    if is_logic:
        if category and target_class:
            return f"TestCategory={category}&(FullyQualifiedName~{target_class})", False
        if category:
            return f"TestCategory={category}", False
        if target_class:
            return f"FullyQualifiedName~{target_class}", False
        return "", False

    if category:
        matched_names = find_tests_by_category(tests_dir, category, version=version)
        if not matched_names:
            return "", True
        cat_expr = "(" + "|".join(f"FullyQualifiedName~{name}" for name in matched_names) + ")"
        if target_class:
            return f"{cat_expr}&(FullyQualifiedName~{target_class})", False
        return cat_expr, False

    if target_class:
        return f"FullyQualifiedName~{target_class}", False

    return "", False


REQUIRED_WORKER_POOL_ARTIFACTS = (
    "RevitWorkerPool.exe",
    "RevitCleanShim.dll",
    "RevitCleanLauncher.dll",
)
EXPECTED_WORKER_POOL_JSON_FIELDS = (
    "success",
    "exitCode",
    "version",
    "workerIds",
    "totalTests",
    "zeroMatches",
    "shimEnabled",
)
_UNKNOWN_POOL_OPTION_RE = re.compile(
    r"\b(?:unknown|unrecognized)\s+(?:option|argument|flag)\b",
    re.IGNORECASE,
)


def detect_worker_pool_skew(
    stderr_text="",
    stdout_text="",
    parsed_json=None,
    expected_fields=EXPECTED_WORKER_POOL_JSON_FIELDS,
):
    """Detect CLI flag or JSON protocol skew from a Worker Pool invocation."""
    reasons = []
    combined_lines = f"{stderr_text or ''}\n{stdout_text or ''}".splitlines()
    for line in combined_lines:
        stripped = line.strip()
        if stripped and _UNKNOWN_POOL_OPTION_RE.search(stripped):
            reasons.append(stripped)
            break

    if isinstance(parsed_json, dict):
        missing = [field_name for field_name in expected_fields if field_name not in parsed_json]
        if missing:
            reasons.append(f"Missing expected JSON field(s): {', '.join(missing)}")

    return reasons


def _build_worker_pool_skew_fields(workspace_path, pool_cmd, reasons, main_worktree_path=None):
    wt_binary = os.path.join(workspace_path or "", "tools", "bin", "RevitWorkerPool", "RevitWorkerPool.exe")
    main_binary = pool_cmd or (
        os.path.join(main_worktree_path, "tools", "bin", "RevitWorkerPool", "RevitWorkerPool.exe")
        if main_worktree_path
        else ""
    )
    refresh_root = main_worktree_path or (
        os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(pool_cmd))))
        if pool_cmd
        and os.path.basename(os.path.dirname(pool_cmd)).lower() == "revitworkerpool"
        and os.path.basename(os.path.dirname(os.path.dirname(pool_cmd))).lower() == "bin"
        else ""
    )
    refresh_cmd = (
        f'powershell -ExecutionPolicy Bypass -File "{os.path.join(refresh_root, "tools", "build.ps1")}"'
        if refresh_root
        else "powershell -ExecutionPolicy Bypass -File tools/build.ps1"
    )
    reason_summary = "; ".join(reasons) if reasons else "Binary/protocol mismatch detected."
    reason = (
        f"{reason_summary} "
        f"(worktree binary: {wt_binary}; invoked/main-checkout binary: {main_binary})"
    )
    action = f"Rebuild Worker Pool binaries with: {refresh_cmd}"
    return "WORKER POOL BINARY/PROTOCOL SKEW", reason, action


def format_worker_pool_skew_banner(workspace_path, pool_cmd, reasons, main_worktree_path=None):
    """Format a bordered warning banner describing Worker Pool binary/protocol skew."""
    title, reason, action = _build_worker_pool_skew_fields(
        workspace_path=workspace_path,
        pool_cmd=pool_cmd,
        reasons=reasons,
        main_worktree_path=main_worktree_path,
    )
    return format_warning_banner(title=title, reason=reason, action=action)


def emit_worker_pool_skew_warning(workspace_path, pool_cmd, reasons, main_worktree_path=None, print_fn=None):
    """Emit an atomic UTF-8 warning banner describing Worker Pool binary/protocol skew."""
    title, reason, action = _build_worker_pool_skew_fields(
        workspace_path=workspace_path,
        pool_cmd=pool_cmd,
        reasons=reasons,
        main_worktree_path=main_worktree_path,
    )
    return emit_warning_banner(title=title, reason=reason, action=action, print_fn=print_fn)


def get_missing_worker_pool_artifacts(pool_dir):
    """Return missing filenames among the required Worker Pool binary artifacts."""
    if not pool_dir:
        return list(REQUIRED_WORKER_POOL_ARTIFACTS)
    return [
        name
        for name in REQUIRED_WORKER_POOL_ARTIFACTS
        if not os.path.isfile(os.path.join(pool_dir, name))
    ]


def has_complete_worker_pool_artifacts(pool_dir):
    """Return True iff all three required Worker Pool artifacts exist (no staleness checks)."""
    return not get_missing_worker_pool_artifacts(pool_dir)


def resolve_main_worktree_path(workspace_path, runner=None):
    """Resolve the main git worktree root via `git rev-parse --git-common-dir`, or None if unavailable."""
    if not workspace_path:
        return None
    run_fn = subprocess.run if runner is None else runner
    try:
        res = run_fn(
            ["git", "-C", workspace_path, "rev-parse", "--git-common-dir"],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
        )
    except OSError:
        return None
    if res.returncode != 0:
        return None
    raw = (res.stdout or "").strip()
    if not raw:
        return None
    if os.path.isabs(raw):
        common_dir = os.path.normpath(os.path.abspath(raw))
    else:
        common_dir = os.path.abspath(os.path.join(workspace_path, raw))
    return os.path.dirname(common_dir)


def _worker_pool_candidates(root_path):
    """Return ordered RevitWorkerPool binary candidate paths under a repo root."""
    tools_dir = os.path.join(root_path, "tools")
    return [
        os.path.join(tools_dir, "bin", "RevitWorkerPool", "RevitWorkerPool.exe"),
        os.path.join(tools_dir, "RevitWorkerPool", "RevitWorkerPool.exe"),
        os.path.join(tools_dir, "RevitWorkerPool", "RevitWorkerPool.py"),
        os.path.join(tools_dir, "RevitWorkerPool.exe"),
        os.path.join(tools_dir, "RevitWorkerPool.py"),
        os.path.join(tools_dir, "RevitWorkerPool.bat"),
        os.path.join(tools_dir, "RevitWorkerPool.cmd"),
        os.path.join(tools_dir, "RevitWorkerPool"),
    ]


def probe_worker_pool_with_source(workspace_path, env=None, runner=None):
    """Probe for RevitWorkerPool in priority order: env override, local cwd, main git worktree."""
    env = os.environ if env is None else env
    env_cmd = env.get("SYNTHETIC_WORKER_POOL_CMD", "").strip()
    if env_cmd:
        return env_cmd, "env"

    for candidate in _worker_pool_candidates(workspace_path):
        if os.path.isfile(candidate):
            return candidate, "local"

    main_worktree = resolve_main_worktree_path(workspace_path, runner=runner)
    if main_worktree:
        norm_workspace = os.path.normcase(os.path.normpath(os.path.abspath(workspace_path)))
        norm_main = os.path.normcase(os.path.normpath(os.path.abspath(main_worktree)))
        if norm_main != norm_workspace:
            for candidate in _worker_pool_candidates(main_worktree):
                if os.path.isfile(candidate):
                    return candidate, "main_worktree"

    return None, None


def probe_worker_pool(workspace_path, env=None, runner=None):
    """Probe for RevitWorkerPool command via env var, local workspace, or main git worktree."""
    pool_cmd, _ = probe_worker_pool_with_source(workspace_path, env=env, runner=runner)
    return pool_cmd


def _resolve_powershell_exe():
    """Return powershell.exe or pwsh path for executing tools/build.ps1."""
    return shutil.which("powershell") or shutil.which("pwsh") or "powershell.exe"


def _pool_source_label(workspace_path, target_worktree):
    norm_workspace = os.path.normcase(os.path.normpath(os.path.abspath(workspace_path)))
    norm_target = os.path.normcase(os.path.normpath(os.path.abspath(target_worktree)))
    return "local" if norm_target == norm_workspace else "main_worktree"


def _summarize_build_failure(stdout_text, stderr_text, max_len=400):
    combined = (stderr_text or "").strip() or (stdout_text or "").strip()
    if not combined:
        return "no diagnostic output captured."
    lines = [line.strip() for line in combined.splitlines() if line.strip()]
    summary = " | ".join(lines[-3:]) if lines else combined
    if len(summary) > max_len:
        summary = summary[: max_len - 3] + "..."
    return summary


def ensure_worker_pool_built(
    workspace_path,
    main_worktree_path=None,
    env=None,
    runner=None,
    win32=None,
    popen_fn=None,
    tree_killer=None,
    lock_timeout_ms=DEFAULT_WORKER_POOL_BUILD_LOCK_TIMEOUT_MS,
    build_timeout_seconds=DEFAULT_WORKER_POOL_BUILD_TIMEOUT_SECONDS,
    mutex_name=WORKER_POOL_BUILD_MUTEX_NAME,
    print_fn=None,
):
    """
    Ensure a complete 3-artifact Worker Pool binary set exists in the main worktree.

    Acquires Win32 mutex Local\\Synthetic_WorkerPoolBuild (>= 600s default timeout),
    re-checks for a completed sibling build, treats WAIT_ABANDONED or any missing
    artifact among REQUIRED_WORKER_POOL_ARTIFACTS as incomplete, and invokes
    tools/build.ps1 via Popen so KeyboardInterrupt/timeout/abort terminate and reap
    the child process tree in `finally` before releasing the mutex.

    Returns (pool_cmd_or_none, source_or_none, error_message_or_none).
    """
    main_worktree = main_worktree_path or resolve_main_worktree_path(workspace_path, runner=runner) or workspace_path
    build_script = os.path.join(main_worktree, "tools", "build.ps1")
    main_pool_dir = os.path.join(main_worktree, "tools", "bin", "RevitWorkerPool")
    main_pool_exe = os.path.join(main_pool_dir, "RevitWorkerPool.exe")
    source_label = _pool_source_label(workspace_path, main_worktree)

    if not os.path.isfile(build_script):
        return None, None, f"tools/build.ps1 not found at '{build_script}'."

    kernel = _Win32KernelLease() if win32 is None else win32
    popen_impl = subprocess.Popen if popen_fn is None else popen_fn
    killer_impl = kill_process_tree if tree_killer is None else tree_killer

    def _log(msg):
        if print_fn is not None:
            print_fn(msg)
        else:
            with _PRINT_LOCK:
                print(msg, flush=True)

    try:
        h_mutex, abandoned = kernel.acquire_mutex_with_status(mutex_name, timeout_ms=lock_timeout_ms)
    except TimeoutError as exc:
        return None, None, f"Timed out acquiring Worker Pool build mutex '{mutex_name}': {exc}"
    except OSError as exc:
        return None, None, f"Failed acquiring Worker Pool build mutex '{mutex_name}': {exc}"

    try:
        missing_artifacts = get_missing_worker_pool_artifacts(main_pool_dir)
        if not abandoned and not missing_artifacts:
            return main_pool_exe, source_label, None

        if abandoned:
            reason = "mutex was abandoned by a previous builder (WAIT_ABANDONED)"
        else:
            reason = f"missing required artifact(s): {', '.join(missing_artifacts)}"
        _log(f"[TESTS] Auto-building Worker Pool in '{main_worktree}' ({reason})...")

        ps_exe = _resolve_powershell_exe()
        build_cmd = [
            ps_exe,
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            build_script,
        ]
        build_env = dict(os.environ if env is None else env)
        _pop_env_case_insensitive(build_env, "MSBuildSdksPath")

        proc = None
        build_finished = False
        try:
            proc = popen_impl(
                build_cmd,
                cwd=main_worktree,
                env=build_env,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                text=True,
                encoding="utf-8",
                errors="replace",
            )
            stdout_text, stderr_text = proc.communicate(timeout=build_timeout_seconds)
            build_finished = True
            returncode = proc.returncode
        except subprocess.TimeoutExpired:
            return (
                None,
                None,
                f"Worker Pool auto-build timed out after {build_timeout_seconds:.0f}s ({build_script}).",
            )
        except OSError as exc:
            return None, None, f"Failed running Worker Pool auto-build ({build_script}): {exc}"
        finally:
            if proc is not None and not build_finished:
                _terminate_process_tree_and_wait(proc, killer_impl)

        if returncode != 0:
            detail = _summarize_build_failure(stdout_text, stderr_text)
            return None, None, f"tools/build.ps1 failed (exit code {returncode}): {detail}"

        missing_after = get_missing_worker_pool_artifacts(main_pool_dir)
        if missing_after:
            return (
                None,
                None,
                f"tools/build.ps1 exited 0 but required artifact(s) remain missing in '{main_pool_dir}': "
                f"{', '.join(missing_after)}.",
            )

        return main_pool_exe, source_label, None
    finally:
        kernel.release_mutex(h_mutex)


def _is_pool_bin_exe_candidate(candidate_path, root_path):
    expected = os.path.join(root_path, "tools", "bin", "RevitWorkerPool", "RevitWorkerPool.exe")
    return os.path.normcase(os.path.normpath(os.path.abspath(candidate_path))) == os.path.normcase(
        os.path.normpath(os.path.abspath(expected))
    )


def _find_complete_pool_candidate(root_path):
    """Return first valid pool candidate under root_path; tools/bin exe requires all 3 artifacts."""
    for candidate in _worker_pool_candidates(root_path):
        if _is_pool_bin_exe_candidate(candidate, root_path):
            if has_complete_worker_pool_artifacts(os.path.dirname(candidate)):
                return candidate
        elif os.path.isfile(candidate):
            return candidate
    return None


def resolve_worker_mode(
    no_pool,
    workspace_path,
    env=None,
    runner=None,
    auto_build=True,
    build_kwargs=None,
):
    """Decide worker execution mode ('pool' vs 'cold') with auto-build and warning banners."""
    if no_pool:
        banner = format_warning_banner(
            title="MANUAL --no-pool COLD EXECUTION (VISIBLE REVIT)",
            reason="--no-pool bypasses RevitWorkerPool and launches visible, unshimmed Revit windows under Startup Gate.",
            action="Remove --no-pool to use the shimmed Worker Pool; automatic fallback is already handled deterministically.",
        )
        return "cold", None, banner

    env_map = os.environ if env is None else env
    env_cmd = env_map.get("SYNTHETIC_WORKER_POOL_CMD", "").strip()
    if env_cmd:
        return "pool", env_cmd, f"[TESTS] Detected RevitWorkerPool at: {env_cmd}"

    local_cmd = _find_complete_pool_candidate(workspace_path)
    if local_cmd:
        return "pool", local_cmd, f"[TESTS] Detected RevitWorkerPool at: {local_cmd}"

    main_worktree = resolve_main_worktree_path(workspace_path, runner=runner)
    if main_worktree:
        norm_workspace = os.path.normcase(os.path.normpath(os.path.abspath(workspace_path)))
        norm_main = os.path.normcase(os.path.normpath(os.path.abspath(main_worktree)))
        if norm_main != norm_workspace:
            main_cmd = _find_complete_pool_candidate(main_worktree)
            if main_cmd:
                return "pool", main_cmd, f"[TESTS] Detected RevitWorkerPool at: {main_cmd} (main git worktree)"

    target_root = main_worktree or workspace_path
    build_script = os.path.join(target_root, "tools", "build.ps1")
    refresh_cmd = f'powershell -ExecutionPolicy Bypass -File "{build_script}"'

    if auto_build:
        built_cmd, built_source, build_error = ensure_worker_pool_built(
            workspace_path,
            main_worktree_path=main_worktree,
            env=env_map,
            runner=runner,
            **(build_kwargs or {}),
        )
        if built_cmd:
            suffix = " (main git worktree)" if built_source == "main_worktree" else ""
            return "pool", built_cmd, f"[TESTS] Auto-built RevitWorkerPool at: {built_cmd}{suffix}"

        missing_list = ", ".join(REQUIRED_WORKER_POOL_ARTIFACTS)
        if build_error and "not found" in build_error:
            banner = format_warning_banner(
                title="WORKER POOL UNAVAILABLE — COLD FALLBACK (VISIBLE REVIT)",
                reason=(
                    f"No complete Worker Pool binary set ({missing_list}) found and {build_error} "
                    "Falling back sequentially to cold execution under Startup Gate (launches visible, unshimmed Revit windows)."
                ),
                action="Restore tools/build.ps1 or set SYNTHETIC_WORKER_POOL_CMD to a complete Worker Pool binary.",
            )
        else:
            banner = format_warning_banner(
                title="WORKER POOL AUTO-BUILD FAILED — COLD FALLBACK (VISIBLE REVIT)",
                reason=(
                    f"No complete Worker Pool binary set ({missing_list}) found and auto-build failed: {build_error} "
                    "Falling back sequentially to cold execution under Startup Gate (launches visible, unshimmed Revit windows)."
                ),
                action=f"Fix the build error and run: {refresh_cmd}",
            )
        return "cold", None, banner

    missing_list = ", ".join(REQUIRED_WORKER_POOL_ARTIFACTS)
    banner = format_warning_banner(
        title="WORKER POOL UNAVAILABLE — COLD FALLBACK (VISIBLE REVIT)",
        reason=(
            f"No complete Worker Pool binary set ({missing_list}) found. "
            "Falling back sequentially to cold execution under Startup Gate (launches visible, unshimmed Revit windows)."
        ),
        action=f"Build Worker Pool binaries with: {refresh_cmd}",
    )
    return "cold", None, banner


def generate_run_id():
    return f"{time.strftime('%Y%m%d_%H%M%S')}_{os.getpid()}_{uuid.uuid4().hex[:8]}"


def rotate_test_results(results_root, keep=MAX_TEST_RESULT_RUNS):
    """Keep only the latest `keep` TestResults/<RunId>/ directories, skipping non-run entries."""
    if not os.path.isdir(results_root):
        return []

    run_dirs = []
    for entry in os.listdir(results_root):
        full_path = os.path.join(results_root, entry)
        if not os.path.isdir(full_path):
            continue
        if not RUN_DIR_PATTERN.match(entry):
            continue
        try:
            mtime = os.path.getmtime(full_path)
        except OSError:
            mtime = 0.0
        run_dirs.append((mtime, entry, full_path))

    run_dirs.sort(key=lambda item: (item[0], item[1]), reverse=True)
    removed = []
    for _, entry, full_path in run_dirs[keep:]:
        shutil.rmtree(full_path, ignore_errors=True)
        removed.append(entry)
    return removed


def build_executor_env(base_env=None):
    """Return a child environment copy exporting SYNTHETIC_TEST_EXECUTOR=1 without mutating os.environ."""
    env = dict(os.environ if base_env is None else base_env)
    env["SYNTHETIC_TEST_EXECUTOR"] = "1"
    return env


def build_worker_env(workspace_path, run_id, base_env=None, timeout_seconds=DEFAULT_TEST_TIMEOUT_SECONDS):
    """Build isolated child environment variables for Revit test worker processes."""
    env = build_executor_env(base_env=base_env)
    env["SYNTHETIC_PROJECT_ROOT"] = workspace_path
    env["SYNTHETIC_TEST_WORKER"] = "1"
    env["SYNTHETIC_TEST_RUN_ID"] = str(run_id)
    env["RICAUN_REVITTEST_CONSOLE_PROCESS_ARGUMENTS"] = "/nosplash"
    effective_timeout = DEFAULT_TEST_TIMEOUT_SECONDS if timeout_seconds is None else int(timeout_seconds)
    env["RICAUN_REVITTEST_TESTADAPTER_NUNIT_TIMEOUT"] = f"{effective_timeout / 60.0:g}"
    return env


def get_default_journals_dir(version, env=None):
    env_map = os.environ if env is None else env
    local_appdata = env_map.get("LOCALAPPDATA") or os.path.expanduser("~\\AppData\\Local")
    return os.path.join(local_appdata, "Autodesk", "Revit", f"Autodesk Revit {version}", "Journals")


VSTEST_NO_TESTS_MARKER = "No test is available"


def snapshot_known_journals(version, snapshot_path, journals_dir=None, env=None):
    """Snapshot pre-launch journal*.txt files into a JSON list before starting Revit."""
    target_dir = journals_dir or get_default_journals_dir(version, env=env)
    known = []
    if os.path.isdir(target_dir):
        for entry in sorted(os.listdir(target_dir)):
            if entry.startswith("journal") and entry.endswith(".txt"):
                full_path = os.path.join(target_dir, entry)
                if os.path.isfile(full_path):
                    known.append(os.path.abspath(full_path))

    os.makedirs(os.path.dirname(os.path.abspath(snapshot_path)), exist_ok=True)
    with open(snapshot_path, "w", encoding="utf-8") as f:
        json.dump(known, f, indent=2)
    return snapshot_path


def has_new_journal_since_snapshot(version, snapshot_path, journals_dir=None, env=None):
    """Return True if any journal*.txt exists in journals_dir that was not in the pre-launch snapshot."""
    target_dir = journals_dir or get_default_journals_dir(version, env=env)
    if not os.path.isdir(target_dir):
        return False
    current_journals = []
    for entry in os.listdir(target_dir):
        if entry.startswith("journal") and entry.endswith(".txt"):
            full_path = os.path.join(target_dir, entry)
            if os.path.isfile(full_path):
                current_journals.append(os.path.normcase(os.path.abspath(full_path)))
    if not current_journals:
        return False
    if not snapshot_path or not os.path.isfile(snapshot_path):
        return True
    try:
        with open(snapshot_path, "r", encoding="utf-8-sig") as f:
            data = json.load(f)
    except (OSError, ValueError):
        return True
    if not isinstance(data, list):
        return True
    known = {
        os.path.normcase(os.path.abspath(item if os.path.isabs(item) else os.path.join(target_dir, item)))
        for item in data
        if isinstance(item, str)
    }
    return any(path not in known for path in current_journals)


def _output_indicates_no_tests(out_file_path):
    """Return True if the VSTest output log contains the 'No test is available' marker."""
    if not out_file_path or not os.path.isfile(out_file_path):
        return False
    try:
        with open(out_file_path, "r", encoding="utf-8", errors="replace") as f:
            return VSTEST_NO_TESTS_MARKER in f.read()
    except OSError:
        return False


def kill_process_tree(pid, runner=subprocess.run):
    """Terminate only the timed-out dotnet test / Revit child PID tree."""
    return runner(
        ["taskkill", "/F", "/T", "/PID", str(pid)],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )


def get_journal_tool_path():
    return os.path.abspath(
        os.path.join(_SCRIPT_DIR, "..", "..", "revit-journal-telemetry", "scripts", "revit_journal_tool.py")
    )


def get_model_upgrader_path():
    """Return the path to the standalone RevitModelUpgrader CLI driver."""
    return os.path.abspath(
        os.path.join(_SCRIPT_DIR, "..", "..", "..", "..", "..", "..", "tools", "RevitModelUpgrader", "revit_model_upgrader.py")
    )


def inspect_model_format_year(model_path):
    """
    Read the BasicFileInfo UTF-16LE 'Format: <Year>' marker from a .rvt/.rte/.rfa file
    without launching Revit. Returns an integer year or None if unreadable/missing.
    """
    if not model_path or not os.path.isfile(model_path):
        return None

    chunk_size = 1024 * 1024
    overlap_size = 64
    overlap = b""

    try:
        with open(model_path, "rb") as f:
            while True:
                chunk = f.read(chunk_size)
                if not chunk:
                    break
                buf = overlap + chunk
                idx = buf.find(BASIC_FILE_INFO_FORMAT_MARKER)
                while idx != -1:
                    tail_bytes = buf[idx : idx + 128]
                    if len(tail_bytes) % 2 == 1:
                        tail_bytes = tail_bytes[:-1]
                    tail_text = tail_bytes.decode("utf-16-le", errors="ignore")
                    match = BASIC_FILE_INFO_FORMAT_RE.search(tail_text)
                    if match:
                        return int(match.group(1))
                    idx = buf.find(BASIC_FILE_INFO_FORMAT_MARKER, idx + 2)
                overlap = buf[-overlap_size:] if len(buf) >= overlap_size else buf
    except OSError:
        return None

    return None


def atomic_stage_file(staging_path, target_path):
    """
    Atomically move or replace `target_path` using verified `staging_path` on disk.
    Falls back to copying into a sibling temp file when staging resides on a different volume.
    """
    abs_staging = os.path.abspath(staging_path)
    abs_target = os.path.abspath(target_path)
    if not os.path.isfile(abs_staging):
        raise FileNotFoundError(f"Verified staging file not found: '{abs_staging}'.")

    target_dir = os.path.dirname(abs_target)
    os.makedirs(target_dir, exist_ok=True)

    staging_drive = os.path.splitdrive(abs_staging)[0].casefold()
    target_drive = os.path.splitdrive(abs_target)[0].casefold()
    if staging_drive != target_drive:
        sibling_temp = os.path.join(
            target_dir, f".{os.path.basename(abs_target)}.staging_{os.getpid()}"
        )
        try:
            shutil.copy2(abs_staging, sibling_temp)
            os.replace(sibling_temp, abs_target)
        finally:
            if os.path.exists(sibling_temp):
                try:
                    os.remove(sibling_temp)
                except OSError:
                    pass
        return abs_target

    os.replace(abs_staging, abs_target)
    return abs_target


def get_test_template_upgrade_mutex_name(version, test_models_dir):
    """Return the Win32 named mutex used to serialize missing-TestTemplate upgrades."""
    norm_dir = os.path.normcase(os.path.abspath(test_models_dir))
    dir_digest = hashlib.sha256(norm_dir.encode("utf-8")).hexdigest()[:12]
    return f"{TEST_TEMPLATE_UPGRADE_MUTEX_PREFIX}{version}_{dir_digest}"


def select_earlier_versioned_source(
    candidates,
    target_year,
    inspect_fn=inspect_model_format_year,
    allow_same_year=False,
):
    """
    Pick the best source model targeting `target_year` from `candidates`:
      1. Prefer `<Family><target_year - 1>.<ext>` when its effective year < target_year.
      2. Fall back to the newest earlier copy (effective year < target_year).
      3. When `allow_same_year` is True and no earlier copy exists, allow effective year == target_year.
    Returns (source_path, source_year) or (None, None).
    """
    scored = []
    for path in candidates or ():
        stem = os.path.splitext(os.path.basename(path))[0]
        year_match = TRAILING_YEAR_RE.search(stem)
        name_year = int(year_match.group(1)) if year_match else None
        file_format = inspect_fn(path)
        effective_year = file_format if file_format is not None else name_year
        if effective_year is None:
            continue
        is_prev_year = name_year == (target_year - 1)
        has_explicit_year = name_year is not None
        scored.append((path, effective_year, is_prev_year, has_explicit_year))

    earlier = [item for item in scored if item[1] < target_year]
    if earlier:
        earlier.sort(
            key=lambda item: (
                1 if item[2] else 0,
                item[1],
                1 if item[3] else 0,
                item[0],
            ),
            reverse=True,
        )
        return earlier[0][0], earlier[0][1]

    if allow_same_year:
        same_year = [item for item in scored if item[1] == target_year]
        if same_year:
            same_year.sort(key=lambda item: (1 if item[3] else 0, item[0]), reverse=True)
            return same_year[0][0], same_year[0][1]

    return None, None


def _find_earlier_test_template(test_models_dir, target_year, inspect_fn=inspect_model_format_year):
    """
    Locate the newest earlier TestTemplate*.rvt (< target_year) under `test_models_dir`,
    preferring `TestTemplate<target_year - 1>.rvt`. Returns (path, source_year) or (None, None).
    """
    if not os.path.isdir(test_models_dir):
        return None, None

    candidates = []
    for entry in sorted(os.listdir(test_models_dir)):
        if not TEST_TEMPLATE_FILE_RE.match(entry):
            continue
        full_path = os.path.join(test_models_dir, entry)
        if os.path.isfile(full_path):
            candidates.append(full_path)

    return select_earlier_versioned_source(
        candidates,
        target_year,
        inspect_fn=inspect_fn,
        allow_same_year=False,
    )


def _verify_staged_test_template(
    staged_path,
    report_path,
    target_year,
    inspect_fn=inspect_model_format_year,
):
    """Verify staged TestTemplate output exists, passes report checks, and matches target_year."""
    if not os.path.isfile(staged_path) or os.path.getsize(staged_path) == 0:
        raise RuntimeError(
            f"RevitModelUpgrader verification failed: missing or empty staged template '{staged_path}'."
        )

    if report_path and os.path.isfile(report_path):
        try:
            with open(report_path, "r", encoding="utf-8") as rf:
                report_data = json.load(rf)
        except (OSError, json.JSONDecodeError) as exc:
            raise RuntimeError(
                f"RevitModelUpgrader verification failed: unreadable upgrade report '{report_path}': {exc}"
            ) from exc

        batches = report_data.get("Batches") or []
        if not batches:
            raise RuntimeError(
                f"RevitModelUpgrader verification failed: upgrade report '{report_path}' recorded no executed batches."
            )
        for batch in batches:
            if not batch.get("JournalClean"):
                raise RuntimeError(
                    f"RevitModelUpgrader verification failed: journal cleanliness gate failed for Revit {target_year}."
                )
            jobs = batch.get("Jobs") or []
            if not jobs:
                raise RuntimeError(
                    f"RevitModelUpgrader verification failed: batch for Revit {target_year} recorded no jobs."
                )
            for job in jobs:
                if not job.get("Success"):
                    detail = job.get("ErrorMessage") or "job reported Success=false"
                    raise RuntimeError(
                        f"RevitModelUpgrader verification failed for Revit {target_year}: {detail}"
                    )
                verified_fmt = str(job.get("VerifiedFormat") or "").strip()
                if verified_fmt and verified_fmt != str(target_year):
                    raise RuntimeError(
                        f"RevitModelUpgrader verification failed: report VerifiedFormat '{verified_fmt}' != '{target_year}'."
                    )

    actual_format = inspect_fn(staged_path)
    if actual_format != target_year:
        raise RuntimeError(
            f"RevitModelUpgrader verification failed for '{staged_path}': "
            f"expected BasicFileInfo Format {target_year}, got {actual_format}."
        )


def ensure_test_template_ready(
    version,
    workspace_path,
    no_auto_upgrade=False,
    python_exe=sys.executable,
    upgrader_script_path=None,
    lock_factory=None,
    upgrader_runner=None,
    inspect_fn=inspect_model_format_year,
):
    """
    Ensure `tests/Assets/test_models/TestTemplate<Year>.rvt` exists prior to dispatching live
    Revit workers. Takes a <1ms no-op path when present; when missing and an earlier
    TestTemplate exists, acquires a Win32 mutex, emits a loud diagnostic log, invokes
    RevitModelUpgrader with atomic staging (never auto-upgrading INC Standards models),
    and verifies the staged template before promotion.
    Returns True if an upgrade was performed, False if already present or no earlier source exists.
    """
    ver_num = _parse_revit_major_version(version)
    if ver_num is None:
        return False

    ver_str = str(ver_num)
    test_models_dir = os.path.join(os.path.abspath(workspace_path), "tests", "Assets", "test_models")
    target_filename = f"TestTemplate{ver_str}.rvt"
    target_template_path = os.path.join(test_models_dir, target_filename)

    # Fast <1ms no-op path when target template is already on disk
    if os.path.isfile(target_template_path):
        return False

    if no_auto_upgrade:
        raise RuntimeError(
            f"Missing '{target_template_path}' for Revit {ver_str}, and --no-auto-upgrade was specified. "
            f"Generate or restore it before running live Revit {ver_str} tests, e.g.: "
            f"python tools/RevitModelUpgrader/revit_model_upgrader.py --preset test-models --versions {ver_str}"
        )

    if (
        os.environ.get("SYNTHETIC_TEST_WORKER", "").strip() == "1"
        or os.environ.get("SYNTHETIC_UPGRADER_MANIFEST", "").strip()
    ):
        raise RuntimeError(
            f"Missing '{target_template_path}' inside an active Revit worker process; "
            "refusing nested RevitModelUpgrader launch."
        )

    if not os.path.isdir(test_models_dir):
        return False

    source_path, _ = _find_earlier_test_template(test_models_dir, ver_num, inspect_fn=inspect_fn)
    if source_path is None:
        print(
            f"[WARN] Missing '{target_template_path}' for Revit {ver_str}, and no earlier "
            f"TestTemplate*.rvt exists under '{test_models_dir}' to auto-upgrade from."
        )
        return False

    upgrader_path = upgrader_script_path or get_model_upgrader_path()
    if not os.path.isfile(upgrader_path):
        raise RuntimeError(f"RevitModelUpgrader script not found at '{upgrader_path}'.")

    lock_obj = (
        lock_factory(ver_str, test_models_dir)
        if lock_factory is not None
        else RevitStartupGate(
            ver_str,
            mutex_name=get_test_template_upgrade_mutex_name(ver_str, test_models_dir),
            acquire_timeout_ms=DEFAULT_TEMPLATE_UPGRADE_LOCK_TIMEOUT_MS,
        )
    )
    run_fn = subprocess.run if upgrader_runner is None else upgrader_runner

    with lock_obj:
        # Double-checked locking: another concurrent runner may have staged it while we waited
        if os.path.isfile(target_template_path):
            print(
                f"[PRE-RUN UPGRADE] '{target_template_path}' became ready while waiting on lock; skipping duplicate upgrade."
            )
            return False

        source_path, source_year = _find_earlier_test_template(
            test_models_dir, ver_num, inspect_fn=inspect_fn
        )
        if source_path is None:
            return False

        print("=" * 72)
        print(f"[PRE-RUN UPGRADE] Missing '{target_template_path}' for Revit {ver_str}.")
        print(
            f"[PRE-RUN UPGRADE] Synchronization lock acquired; invoking RevitModelUpgrader "
            f"for '{source_path}' (Format {source_year}) -> Revit {ver_str}..."
        )
        print("[PRE-RUN UPGRADE] Pass --no-auto-upgrade to fail fast instead of auto-upgrading.")
        print("=" * 72)

        staging_dir = tempfile.mkdtemp(prefix=f"SyntheticTestTemplateStage_{ver_str}_")
        report_path = os.path.join(staging_dir, f"upgrade_report_{ver_str}.json")
        staged_template_path = os.path.join(staging_dir, target_filename)
        try:
            cmd = [
                python_exe,
                upgrader_path,
                source_path,
                "--versions",
                ver_str,
                "--output-dir",
                staging_dir,
                "--report",
                report_path,
            ]
            res = run_fn(cmd)
            if res.returncode != 0:
                detail = (getattr(res, "stderr", None) or getattr(res, "stdout", None) or "").strip()
                suffix = f": {detail}" if detail else ""
                raise RuntimeError(
                    f"RevitModelUpgrader failed while generating '{target_template_path}' "
                    f"(exit code {res.returncode}){suffix}"
                )

            _verify_staged_test_template(
                staged_template_path,
                report_path=report_path,
                target_year=ver_num,
                inspect_fn=inspect_fn,
            )
            atomic_stage_file(staged_template_path, target_template_path)
        finally:
            shutil.rmtree(staging_dir, ignore_errors=True)

    print(
        f"[PRE-RUN UPGRADE] Verified and atomically staged '{target_template_path}' "
        f"(Format {ver_str})."
    )
    return True


def run_journal_cleanliness_gate(
    version,
    run_id,
    snapshot_path,
    python_exe=sys.executable,
    journal_tool_path=None,
    runner=subprocess.run,
):
    """Run revit_journal_tool.py --assert-clean for the completed worker run."""
    tool_path = journal_tool_path or get_journal_tool_path()
    cmd = [
        python_exe,
        tool_path,
        "--version",
        str(version),
        "--run-id",
        str(run_id),
        "--known-journals-file",
        snapshot_path,
        "--assert-clean",
    ]
    res = runner(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    parts = [p.strip() for p in (res.stdout, res.stderr) if p and p.strip()]
    return res.returncode == 0, "\n".join(parts)


def run_worker_journal_cleanliness_gate(
    version,
    worker_id,
    python_exe=sys.executable,
    journal_tool_path=None,
    runner=subprocess.run,
):
    """Run revit_journal_tool.py --worker-id <worker_id> --assert-clean for a pooled worker shard."""
    if not worker_id or not str(worker_id).strip():
        return False, "[-] Worker ID must be non-empty for --worker-id journal cleanliness gating."
    tool_path = journal_tool_path or get_journal_tool_path()
    cmd = [
        python_exe,
        tool_path,
        "--version",
        str(version),
        "--worker-id",
        str(worker_id).strip(),
        "--assert-clean",
    ]
    res = runner(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    parts = [p.strip() for p in (res.stdout, res.stderr) if p and p.strip()]
    return res.returncode == 0, "\n".join(parts)


def cleanup_revit_test_temp(run_id, temp_dir=None):
    """Remove %TEMP%/RevitTest/*<run_id>* archives and extracted folders for passing runs."""
    if not run_id:
        return []
    revit_test_dir = os.path.join(temp_dir or tempfile.gettempdir(), "RevitTest")
    if not os.path.isdir(revit_test_dir):
        return []
    removed = []
    for entry in os.listdir(revit_test_dir):
        if run_id not in entry:
            continue
        candidate = os.path.join(revit_test_dir, entry)
        try:
            if os.path.isdir(candidate):
                shutil.rmtree(candidate, ignore_errors=True)
            elif os.path.isfile(candidate):
                os.remove(candidate)
            removed.append(candidate)
        except OSError:
            pass
    return removed


def _list_journal_files(journals_dir):
    """Return journal*.txt paths in journals_dir sorted newest-first by mtime."""
    if not journals_dir or not os.path.isdir(journals_dir):
        return []
    files = []
    try:
        entries = os.listdir(journals_dir)
    except OSError:
        return []
    for entry in entries:
        if entry.startswith("journal") and entry.endswith(".txt"):
            full_path = os.path.join(journals_dir, entry)
            if os.path.isfile(full_path):
                try:
                    mtime = os.path.getmtime(full_path)
                except OSError:
                    mtime = 0.0
                files.append((mtime, full_path))
    files.sort(key=lambda item: (item[0], item[1]), reverse=True)
    return [item[1] for item in files]


def _read_journal_text_best_effort(filepath):
    """Read an active or completed Revit journal without failing on partial writes or encoding."""
    try:
        with open(filepath, "rb") as f:
            raw = f.read()
    except OSError:
        return ""
    if not raw:
        return ""
    if raw.startswith((b"\xff\xfe", b"\xfe\xff")):
        return raw.decode("utf-16", errors="ignore")
    if raw.startswith(b"\xef\xbb\xbf"):
        return raw.decode("utf-8-sig", errors="ignore")
    try:
        return raw.decode("utf-8")
    except UnicodeDecodeError:
        return raw.decode("cp1252", errors="ignore")


def _contains_run_id_marker(text, run_id):
    if not run_id or not text:
        return False
    pattern = rf"SYNTHETIC_TEST_RUN:{re.escape(str(run_id))}(?![A-Za-z0-9_.-])"
    return bool(re.search(pattern, text))


def find_live_worker_journal(journals_dir, run_id=None, known_journals=None):
    """
    Resolve the active worker journal in journals_dir:
      1) new journal (not in known_journals) containing SYNTHETIC_TEST_RUN:<run_id>
      2) newly created journal relative to known_journals not attributed to another run ID
    Returns (filepath, text) or (None, "").
    """
    known_set = {os.path.normcase(os.path.abspath(p)) for p in (known_journals or ())}
    candidates = _list_journal_files(journals_dir)
    new_candidates = [
        p for p in candidates if os.path.normcase(os.path.abspath(p)) not in known_set
    ]
    if not new_candidates:
        return None, ""

    cached = {}
    for candidate in new_candidates:
        text = _read_journal_text_best_effort(candidate)
        cached[candidate] = text
        if run_id and _contains_run_id_marker(text, run_id):
            return candidate, text

    for candidate in new_candidates:
        text = cached.get(candidate, "")
        if "SYNTHETIC_TEST_RUN:" in text:
            continue
        return candidate, text

    return None, ""


def _has_startup_completed(journal_text):
    return bool(journal_text) and any(
        marker in journal_text for marker in STARTUP_COMPLETE_JOURNAL_MARKERS
    )


def _poll_process(proc):
    poll_fn = getattr(proc, "poll", None)
    if callable(poll_fn):
        return poll_fn()
    return getattr(proc, "returncode", None)


def _terminate_process_tree_and_wait(proc, tree_killer):
    tree_killer(proc.pid)
    try:
        proc.wait(timeout=10)
    except subprocess.TimeoutExpired:
        proc.kill()


class _PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD),
        ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD),
        ("th32DefaultHeapID", ctypes.c_size_t),
        ("th32ModuleID", wintypes.DWORD),
        ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD),
        ("pcPriClassBase", wintypes.LONG),
        ("dwFlags", wintypes.DWORD),
        ("szExeFile", wintypes.WCHAR * 260),
    ]


def iter_process_snapshot():
    """Return list of (pid, ppid, exe_name) tuples from Win32 CreateToolhelp32Snapshot."""
    th32cs_snapprocess = 0x00000002
    invalid_handle = ctypes.c_void_p(-1).value
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
    k32.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    k32.Process32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(_PROCESSENTRY32W)]
    k32.Process32FirstW.restype = wintypes.BOOL
    k32.Process32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(_PROCESSENTRY32W)]
    k32.Process32NextW.restype = wintypes.BOOL
    k32.CloseHandle.argtypes = [wintypes.HANDLE]
    k32.CloseHandle.restype = wintypes.BOOL

    snap = k32.CreateToolhelp32Snapshot(th32cs_snapprocess, 0)
    if not snap or snap == invalid_handle:
        return []

    entries = []
    try:
        pe = _PROCESSENTRY32W()
        pe.dwSize = ctypes.sizeof(_PROCESSENTRY32W)
        ok = k32.Process32FirstW(snap, ctypes.byref(pe))
        while ok:
            entries.append((int(pe.th32ProcessID), int(pe.th32ParentProcessID), str(pe.szExeFile)))
            ok = k32.Process32NextW(snap, ctypes.byref(pe))
    finally:
        k32.CloseHandle(snap)
    return entries


def find_descendant_revit_pids(root_pid, process_snapshot=None):
    """Return sorted PIDs of Revit.exe processes within the descendant tree of root_pid."""
    if root_pid is None or root_pid <= 0:
        return []
    entries = process_snapshot if process_snapshot is not None else iter_process_snapshot()
    children_by_parent = {}
    exe_by_pid = {}
    for pid, ppid, exe_name in entries:
        if pid <= 0:
            continue
        exe_by_pid[pid] = exe_name or ""
        children_by_parent.setdefault(ppid, []).append(pid)

    visited = set()
    queue = [int(root_pid)]
    revit_pids = []
    while queue:
        current = queue.pop(0)
        if current in visited or current <= 0:
            continue
        visited.add(current)
        if exe_by_pid.get(current, "").casefold() == "revit.exe":
            revit_pids.append(current)
        for child_pid in children_by_parent.get(current, ()):
            if child_pid not in visited:
                queue.append(child_pid)
    return sorted(revit_pids)


def _enumerate_win32_windows_for_pids(target_pids):
    """Enumerate top-level Win32 #32770 windows (and child control text) owned by target_pids."""
    if not target_pids:
        return []
    u32 = ctypes.WinDLL("user32", use_last_error=True)
    wndenumproc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    u32.EnumWindows.argtypes = [wndenumproc, wintypes.LPARAM]
    u32.EnumWindows.restype = wintypes.BOOL
    u32.EnumChildWindows.argtypes = [wintypes.HWND, wndenumproc, wintypes.LPARAM]
    u32.EnumChildWindows.restype = wintypes.BOOL
    u32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    u32.GetWindowThreadProcessId.restype = wintypes.DWORD
    u32.GetClassNameW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    u32.GetClassNameW.restype = wintypes.INT if hasattr(wintypes, "INT") else ctypes.c_int
    u32.GetWindowTextLengthW.argtypes = [wintypes.HWND]
    u32.GetWindowTextLengthW.restype = ctypes.c_int
    u32.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    u32.GetWindowTextW.restype = ctypes.c_int

    def _read_window_text(hwnd):
        length = u32.GetWindowTextLengthW(hwnd)
        buf_len = min(max(length + 1, 256), 4096)
        buf = ctypes.create_unicode_buffer(buf_len)
        u32.GetWindowTextW(hwnd, buf, buf_len)
        return buf.value

    def _read_class_name(hwnd):
        buf = ctypes.create_unicode_buffer(256)
        u32.GetClassNameW(hwnd, buf, 256)
        return buf.value

    target_set = set(target_pids)
    results = []

    def _on_top_window(hwnd, _lparam):
        try:
            pid_val = wintypes.DWORD()
            u32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid_val))
            pid_int = int(pid_val.value)
            if pid_int not in target_set:
                return True
            class_name = _read_class_name(hwnd)
            if class_name != "#32770":
                return True
            title = _read_window_text(hwnd)
            child_texts = []

            def _on_child(child_hwnd, _child_lp):
                try:
                    txt = _read_window_text(child_hwnd)
                    if txt:
                        child_texts.append(txt)
                except (OSError, ctypes.ArgumentError, ValueError) as exc:
                    print(f"[WARN] Failed reading modal child window text (hwnd={child_hwnd}): {exc}")
                return True

            child_cb = wndenumproc(_on_child)
            u32.EnumChildWindows(hwnd, child_cb, 0)
            results.append((int(hwnd), pid_int, class_name, title, child_texts))
        except (OSError, ctypes.ArgumentError, ValueError) as exc:
            print(f"[WARN] Failed inspecting top-level window (hwnd={hwnd}): {exc}")
        return True

    top_cb = wndenumproc(_on_top_window)
    u32.EnumWindows(top_cb, 0)
    return results


def detect_startup_modal_window(
    root_pid,
    process_snapshot_fn=iter_process_snapshot,
    enumerate_windows_fn=None,
):
    """
    Detect a #32770 External Tool Failure TaskDialog owned by any descendant Revit.exe of root_pid.
    Returns metadata dict if detected, otherwise None.
    """
    revit_pids = find_descendant_revit_pids(root_pid, process_snapshot=process_snapshot_fn())
    if not revit_pids:
        return None
    target_set = set(revit_pids)
    windows = (
        enumerate_windows_fn(target_set)
        if enumerate_windows_fn is not None
        else _enumerate_win32_windows_for_pids(target_set)
    )
    for hwnd, pid, class_name, title, child_texts in windows:
        if pid not in target_set or class_name != "#32770":
            continue
        texts = [title or ""] + list(child_texts or ())
        for txt in texts:
            lowered = txt.casefold()
            if any(marker in lowered for marker in STARTUP_FAILURE_WINDOW_TEXT_MARKERS):
                return {
                    "source": "window",
                    "pid": pid,
                    "hwnd": hwnd,
                    "class_name": class_name,
                    "title": title,
                    "matched_text": txt,
                }
    return None


def _build_effective_known_journals(journals_dir, known_journals, run_id):
    """Merge caller snapshot with any pre-spawn journals on disk not tagged for run_id."""
    effective_known = {os.path.normcase(os.path.abspath(p)) for p in (known_journals or ())}
    for existing_j in _list_journal_files(journals_dir):
        norm_j = os.path.normcase(os.path.abspath(existing_j))
        if norm_j in effective_known:
            continue
        existing_text = _read_journal_text_best_effort(existing_j)
        if run_id and _contains_run_id_marker(existing_text, run_id):
            continue
        effective_known.add(norm_j)
    return effective_known


def _detect_startup_modal_reason(proc_pid, journals_dir, run_id, known_journals, window_modal_detector):
    """Inspect live journal and descendant Revit.exe #32770 windows; return (startup_done, modal_reason)."""
    journal_path, journal_text = find_live_worker_journal(
        journals_dir,
        run_id=run_id,
        known_journals=known_journals,
    )
    startup_done = _has_startup_completed(journal_text)
    if startup_done:
        return True, None

    if journal_text and STARTUP_FAILURE_DIALOG_ID in journal_text:
        return False, f"journal '{journal_path}' ({STARTUP_FAILURE_DIALOG_ID})"

    modal_win = window_modal_detector(proc_pid)
    if modal_win:
        return (
            False,
            f"descendant Revit window (PID={modal_win.get('pid')}, title={modal_win.get('title')!r})",
        )
    return False, None


def _execute_revit_test_attempt(
    cmd,
    out_f,
    worker_env,
    version,
    run_id=None,
    journals_dir=None,
    known_journals=None,
    timeout=DEFAULT_TEST_TIMEOUT_SECONDS,
    startup_hold_cap=DEFAULT_STARTUP_GATE_HOLD_SECONDS,
    poll_interval=DEFAULT_STARTUP_POLL_INTERVAL_SECONDS,
    acquire_timeout_ms=DEFAULT_STARTUP_GATE_ACQUIRE_TIMEOUT_MS,
    popen_fn=subprocess.Popen,
    tree_killer=kill_process_tree,
    gate_factory=None,
    window_modal_detector=None,
    monotonic_fn=time.monotonic,
    sleep_fn=time.sleep,
):
    """Run one cold Revit test worker attempt coordinated by the per-version Startup Gate."""
    resolved_journals_dir = journals_dir or get_default_journals_dir(version, env=worker_env)
    modal_win_detector = window_modal_detector or detect_startup_modal_window
    gate = (
        gate_factory(version)
        if gate_factory is not None
        else RevitStartupGate(version, acquire_timeout_ms=acquire_timeout_ms)
    )
    try:
        gate.acquire()
    except TimeoutError as exc:
        print(
            f"[WARN] Timed out acquiring Startup Gate '{gate.mutex_name}' ({exc}); "
            "proceeding with early-boot watchdog."
        )

    proc = None
    timed_out = False
    modal_aborted = False
    proc_started_at = monotonic_fn()
    gate_acquired_at = proc_started_at

    def _kill_on_timeout():
        print(
            f"[TESTS] Test execution timed out after {timeout} seconds. "
            f"Killing worker PID tree {proc.pid}..."
        )
        _terminate_process_tree_and_wait(proc, tree_killer)

    try:
        effective_known = _build_effective_known_journals(resolved_journals_dir, known_journals, run_id)
        proc = popen_fn(cmd, stdout=out_f, stderr=out_f, env=worker_env)
        proc_started_at = monotonic_fn()
        gate_acquired_at = proc_started_at

        while True:
            if _poll_process(proc) is not None:
                gate.release()
                break

            startup_done, modal_reason = _detect_startup_modal_reason(
                proc.pid,
                resolved_journals_dir,
                run_id,
                effective_known,
                modal_win_detector,
            )
            if modal_reason:
                modal_aborted = True
                print(
                    f"[WARN] Startup failure modal detected in {modal_reason} for Revit {version} "
                    f"(worker PID {proc.pid}); killing PID tree and releasing Startup Gate..."
                )
                _terminate_process_tree_and_wait(proc, tree_killer)
                gate.release()
                break

            if startup_done:
                gate.release()
                break

            now = monotonic_fn()
            if gate.is_held and (now - gate_acquired_at) >= startup_hold_cap:
                print(
                    f"[TESTS] Startup Gate hold cap ({startup_hold_cap:.1f}s) expired for Revit {version}; "
                    "releasing Startup Gate while continuing early-boot monitoring."
                )
                gate.release()

            elapsed = now - proc_started_at
            if elapsed >= timeout:
                timed_out = True
                _kill_on_timeout()
                gate.release()
                break

            if poll_interval > 0:
                sleep_fn(min(poll_interval, max(0.0, timeout - elapsed)))
    finally:
        gate.release()

    if proc is not None and not timed_out and not modal_aborted and _poll_process(proc) is None:
        remaining = max(0.001, timeout - (monotonic_fn() - proc_started_at))
        try:
            proc.wait(timeout=remaining)
        except subprocess.TimeoutExpired:
            timed_out = True
            _kill_on_timeout()

    rc = proc.returncode if (proc is not None and proc.returncode is not None) else 1
    if modal_aborted and rc == 0:
        rc = 1
    return rc, timed_out, modal_aborted


def _collect_aborted_attempt_journals(journals_dir, known_set, attempt_run_id):
    """Collect newly created journals belonging to (or unattributed from) an aborted attempt."""
    added = []
    for candidate in _list_journal_files(journals_dir):
        norm = os.path.normcase(os.path.abspath(candidate))
        if norm in known_set:
            continue
        text = _read_journal_text_best_effort(candidate)
        if "SYNTHETIC_TEST_RUN:" in text:
            if attempt_run_id and _contains_run_id_marker(text, attempt_run_id):
                added.append(os.path.abspath(candidate))
        else:
            added.append(os.path.abspath(candidate))
    return added


def _append_snapshot_entries(snapshot_path, new_paths):
    if not snapshot_path or not new_paths:
        return
    try:
        existing = []
        if os.path.isfile(snapshot_path):
            with open(snapshot_path, "r", encoding="utf-8") as f:
                loaded = json.load(f)
            if isinstance(loaded, list):
                existing = [str(p) for p in loaded]
        seen = {os.path.normcase(os.path.abspath(p)) for p in existing}
        for path in new_paths:
            abs_path = os.path.abspath(path)
            norm = os.path.normcase(abs_path)
            if norm not in seen:
                existing.append(abs_path)
                seen.add(norm)
        with open(snapshot_path, "w", encoding="utf-8") as f:
            json.dump(existing, f, indent=2)
    except (OSError, ValueError) as exc:
        print(f"[WARN] Failed to update journal snapshot '{snapshot_path}': {exc}")


def execute_revit_test_with_startup_gate(
    cmd,
    out_f,
    worker_env,
    version,
    run_id=None,
    journals_dir=None,
    known_journals=None,
    snapshot_path=None,
    timeout=DEFAULT_TEST_TIMEOUT_SECONDS,
    startup_hold_cap=DEFAULT_STARTUP_GATE_HOLD_SECONDS,
    poll_interval=DEFAULT_STARTUP_POLL_INTERVAL_SECONDS,
    acquire_timeout_ms=DEFAULT_STARTUP_GATE_ACQUIRE_TIMEOUT_MS,
    max_retries=1,
    popen_fn=subprocess.Popen,
    tree_killer=kill_process_tree,
    gate_factory=None,
    window_modal_detector=None,
    monotonic_fn=time.monotonic,
    sleep_fn=time.sleep,
):
    """
    Execute a cold Revit test run under the per-version Startup Gate with fail-fast
    startup modal detection and bounded single retry (max_retries=1).
    """
    resolved_journals_dir = journals_dir or get_default_journals_dir(version, env=worker_env)
    attempt_known = set()
    if known_journals is not None:
        attempt_known = {os.path.normcase(os.path.abspath(p)) for p in known_journals}
    elif snapshot_path and os.path.isfile(snapshot_path):
        try:
            with open(snapshot_path, "r", encoding="utf-8") as f:
                loaded = json.load(f)
            if isinstance(loaded, list):
                attempt_known = {os.path.normcase(os.path.abspath(str(p))) for p in loaded}
        except (OSError, ValueError):
            attempt_known = set()

    total_attempts = max(0, int(max_retries)) + 1
    rc = 1
    timed_out = False
    modal_aborted = False
    effective_run_id = run_id

    for attempt in range(total_attempts):
        attempt_run_id = run_id if attempt == 0 else (f"{run_id}_retry{attempt}" if run_id else None)
        effective_run_id = attempt_run_id
        attempt_env = build_executor_env(base_env=worker_env)
        if attempt_run_id:
            attempt_env["SYNTHETIC_TEST_RUN_ID"] = str(attempt_run_id)

        if attempt > 0:
            print(
                f"[TESTS] Retrying Revit {version} cold startup (attempt {attempt + 1}/{total_attempts}, "
                f"run ID: {attempt_run_id})..."
            )
            if hasattr(out_f, "write"):
                try:
                    out_f.write(
                        f"\n[TESTS] Retrying Revit {version} after startup modal abort "
                        f"(attempt {attempt + 1}/{total_attempts}, run ID: {attempt_run_id})...\n"
                    )
                    out_f.flush()
                except OSError as exc:
                    print(f"[WARN] Failed writing retry marker to log file: {exc}")

        rc, timed_out, modal_aborted = _execute_revit_test_attempt(
            cmd,
            out_f,
            attempt_env,
            version=version,
            run_id=attempt_run_id,
            journals_dir=resolved_journals_dir,
            known_journals=attempt_known,
            timeout=timeout,
            startup_hold_cap=startup_hold_cap,
            poll_interval=poll_interval,
            acquire_timeout_ms=acquire_timeout_ms,
            popen_fn=popen_fn,
            tree_killer=tree_killer,
            gate_factory=gate_factory,
            window_modal_detector=window_modal_detector,
            monotonic_fn=monotonic_fn,
            sleep_fn=sleep_fn,
        )

        if not modal_aborted or attempt >= total_attempts - 1:
            break

        aborted_journals = _collect_aborted_attempt_journals(
            resolved_journals_dir, attempt_known, attempt_run_id
        )
        for jpath in aborted_journals:
            attempt_known.add(os.path.normcase(os.path.abspath(jpath)))
        _append_snapshot_entries(snapshot_path, aborted_journals)

    return rc, timed_out, effective_run_id, modal_aborted


def execute_revit_test_process(
    cmd,
    out_f,
    worker_env,
    timeout=DEFAULT_TEST_TIMEOUT_SECONDS,
    popen_fn=subprocess.Popen,
    tree_killer=kill_process_tree,
    version=None,
    run_id=None,
    journals_dir=None,
    known_journals=None,
    startup_hold_cap=DEFAULT_STARTUP_GATE_HOLD_SECONDS,
    poll_interval=DEFAULT_STARTUP_POLL_INTERVAL_SECONDS,
):
    """Launch dotnet test for a Revit worker and kill only its PID tree on timeout."""
    if version is not None:
        rc, timed_out, _ = _execute_revit_test_attempt(
            cmd,
            out_f,
            build_executor_env(base_env=worker_env),
            version=version,
            run_id=run_id,
            journals_dir=journals_dir,
            known_journals=known_journals,
            timeout=timeout,
            startup_hold_cap=startup_hold_cap,
            poll_interval=poll_interval,
            popen_fn=popen_fn,
            tree_killer=tree_killer,
        )
        return rc, timed_out

    proc = popen_fn(cmd, stdout=out_f, stderr=out_f, env=build_executor_env(base_env=worker_env))
    timed_out = False
    try:
        proc.wait(timeout=timeout)
    except subprocess.TimeoutExpired:
        timed_out = True
        print(f"[TESTS] Test execution timed out after {timeout} seconds. Killing worker PID tree {proc.pid}...")
        _terminate_process_tree_and_wait(proc, tree_killer)
    return (proc.returncode if proc.returncode is not None else 1), timed_out


def build_trx_filename(version_key, tfm="", is_multi_tfm=False):
    if is_multi_tfm and tfm:
        return f"results_{version_key}_{tfm}.trx"
    return f"results_{version_key}.trx"


def build_log_filename(version_key, tfm="", is_multi_tfm=False):
    if is_multi_tfm and tfm:
        return f"output_{version_key}_{tfm}.log"
    return f"output_{version_key}.log"


def build_telemetry_filename(version_key, tfm="", is_multi_tfm=False):
    if is_multi_tfm and tfm:
        return f"telemetry_{version_key}_{tfm}.json"
    return f"telemetry_{version_key}.json"


def resolve_isolated_test_assembly_path(run_build_root, proj_name, run_id, tfm="", is_multi_tfm=False):
    """Resolve the compiled test DLL inside the isolated per-run MSBuild output root."""
    out_dir = os.path.join(run_build_root, "bin", f"{proj_name}_{run_id}")
    if is_multi_tfm and tfm:
        return os.path.join(out_dir, tfm, f"{proj_name}.dll")
    direct_path = os.path.join(out_dir, f"{proj_name}.dll")
    if tfm and not os.path.isfile(direct_path):
        tfm_path = os.path.join(out_dir, tfm, f"{proj_name}.dll")
        if os.path.isfile(tfm_path):
            return tfm_path
    return direct_path


def build_worker_pool_run_command(
    pool_cmd,
    version,
    assembly_path,
    trx_path,
    project_root,
    target_class="",
    category="",
    shards=None,
    no_shim=False,
    pipe_name=None,
    max_workers=None,
    max_concurrent_boots=None,
    timeout_seconds=None,
    inactivity_timeout_seconds=None,
    stream_progress=True,
    telemetry_history_cap=None,
    heartbeat_seconds=None,
    shard_granularity=None,
    split_threshold_seconds=None,
    python_exe=sys.executable,
):
    """Build the RevitWorkerPool run CLI command passing raw filter/category for ECMA-335 discovery."""
    if pool_cmd.casefold().endswith(".py"):
        cmd = [python_exe, pool_cmd]
    else:
        cmd = [pool_cmd]

    cmd.extend(
        [
            "run",
            "--version",
            str(version),
            "--assembly",
            assembly_path,
            "--trx",
            trx_path,
            "--project-root",
            project_root,
            "--json",
            "--diagnostics",
        ]
    )

    if stream_progress:
        cmd.append("--stream-progress")

    clean_filter = (target_class or "").strip()
    if clean_filter:
        cmd.extend(["--filter", clean_filter])

    clean_category = (category or "").strip()
    if clean_category:
        cmd.extend(["--category", clean_category])

    if shards is not None:
        cmd.extend(["--shards", str(shards)])

    if max_workers is not None:
        cmd.extend(["--max-workers", str(max_workers)])

    if max_concurrent_boots is not None:
        cmd.extend(["--max-concurrent-boots", str(max_concurrent_boots)])

    if timeout_seconds is not None:
        cmd.extend(["--timeout-seconds", str(timeout_seconds)])

    if inactivity_timeout_seconds is not None:
        cmd.extend(["--inactivity-timeout-seconds", str(inactivity_timeout_seconds)])

    if telemetry_history_cap is not None:
        cmd.extend(["--telemetry-history-cap", str(telemetry_history_cap)])

    if heartbeat_seconds is not None:
        cmd.extend(["--heartbeat-seconds", str(heartbeat_seconds)])

    if shard_granularity is not None:
        cmd.extend(["--shard-granularity", str(shard_granularity)])

    if split_threshold_seconds is not None:
        cmd.extend(["--split-threshold-seconds", str(split_threshold_seconds)])

    if no_shim:
        cmd.append("--no-shim")

    raw_pipe_name = (
        os.environ.get("SYNTHETIC_WORKER_POOL_PIPE_NAME", "")
        if pipe_name is None
        else pipe_name
    )
    clean_pipe_name = (raw_pipe_name or "").strip()
    if clean_pipe_name:
        cmd.extend(["--pipe-name", clean_pipe_name])

    return cmd


def _atomic_emit(message, print_fn=None):
    """Emit a line atomically using _PRINT_LOCK when no custom print_fn is provided."""
    if print_fn is not None:
        print_fn(message)
    else:
        with _PRINT_LOCK:
            print(message, flush=True)


def parse_worker_pool_stream_line(raw_line):
    """
    Parse one line from RevitWorkerPool stdout.

    Returns (kind, payload) where kind is one of:
      - "progress": payload is the inner event dict
      - "result": payload is the inner flat OneShotRunResult dict
      - "legacy_result": payload is a flat OneShotRunResult dict lacking a "type" envelope
      - "empty": blank line
      - "malformed": non-JSON or unexpected payload (never raises)
    """
    if raw_line is None:
        return "empty", None
    line = raw_line.strip()
    if not line:
        return "empty", None
    if not line.startswith("{"):
        return "malformed", None
    try:
        parsed = json.loads(line)
    except ValueError:
        return "malformed", None
    if not isinstance(parsed, dict):
        return "malformed", None

    envelope_type = parsed.get("type")
    if envelope_type == "progress":
        event = parsed.get("event")
        if isinstance(event, dict):
            return "progress", event
        return "malformed", None
    if envelope_type == "result":
        run_result = parsed.get("runResult")
        if isinstance(run_result, dict):
            return "result", run_result
        return "malformed", None
    if envelope_type is None:
        return "legacy_result", parsed
    return "malformed", None


def format_progress_event_lines(version, event):
    """Format a structured progress event dict into concise human/agent-readable line(s)."""
    if not isinstance(event, dict):
        return []
    kind = event.get("kind") or ""
    if kind == "plan":
        shards = event.get("shardCount", 0)
        units = event.get("unitCount", 0)
        fixtures = event.get("fixtureCount", 0)
        wave_mode = event.get("waveMode", "static")
        active_cap = event.get("activeCap", "?")
        max_boots = event.get("maxConcurrentBoots", "?")
        granularity = event.get("granularity", "?")
        lines = [
            f"[POOL] Revit {version} plan: {shards} shard(s), {units} unit(s) / {fixtures} fixture(s), "
            f"waveMode={wave_mode}, activeCap={active_cap}, maxConcurrentBoots={max_boots}, "
            f"granularity={granularity}"
        ]
        for warning in event.get("warnings") or []:
            if warning:
                lines.append(f"[POOL] Revit {version} plan warning: {warning}")
        return lines

    if kind == "shardStarted":
        shard_idx = event.get("shardIndex", "?")
        worker_id = event.get("workerId") or "unknown"
        test_count = event.get("testCount", 0)
        est_ms = event.get("estimatedMs")
        est_suffix = f", est={est_ms / 1000.0:.1f}s" if isinstance(est_ms, (int, float)) else ""
        return [
            f"[POOL] Revit {version} shard {shard_idx} started (worker={worker_id}, tests={test_count}{est_suffix})"
        ]

    if kind == "shardCompleted":
        shard_idx = event.get("shardIndex", "?")
        worker_id = event.get("workerId") or "unknown"
        status = event.get("status") or "completed"
        actual_ms = event.get("actualMs")
        actual_str = f"{actual_ms / 1000.0:.1f}s" if isinstance(actual_ms, (int, float)) else "?"
        passed = event.get("passed", 0)
        failed = event.get("failed", 0)
        skipped = event.get("skipped", 0)
        return [
            f"[POOL] Revit {version} shard {shard_idx} {status} "
            f"(worker={worker_id}, {actual_str}, passed={passed}, failed={failed}, skipped={skipped})"
        ]

    if kind == "failure":
        shard_idx = event.get("shardIndex", "?")
        worker_id = event.get("workerId") or "unknown"
        reason = (event.get("reason") or "failure").strip()
        timeout_kind = event.get("timeoutKind")
        if timeout_kind:
            last_completed = event.get("lastCompletedTest") or "<none>"
            silent_ms = event.get("silentDurationMs")
            silent_str = f"{silent_ms / 1000.0:.1f}s" if isinstance(silent_ms, (int, float)) else "?"
            unexecuted = event.get("unexecutedTests") or []
            lines = [
                f"[POOL] Revit {version} TIMEOUT shard {shard_idx} "
                f"(worker={worker_id}, kind={timeout_kind}, lastCompleted={last_completed}, "
                f"silent={silent_str}, unexecuted={len(unexecuted)}): {reason}"
            ]
            if unexecuted:
                preview = ", ".join(str(t) for t in unexecuted[:10])
                extra = f" (+{len(unexecuted) - 10} more)" if len(unexecuted) > 10 else ""
                lines.append(f"[POOL] Revit {version} unexecuted tests (shard {shard_idx}): {preview}{extra}")
            return lines

        test_name = event.get("testName") or "<shard>"
        return [f"[POOL] Revit {version} FAIL shard {shard_idx} ({test_name}): {reason}"]

    if kind == "heartbeat":
        completed = event.get("completedTests", 0)
        total = event.get("totalTests", 0)
        active = event.get("activeWorkers", 0)
        booting = event.get("bootingWorkers", 0)
        queued = event.get("queuedShards", 0)
        elapsed = event.get("elapsedSec")
        elapsed_str = f"{elapsed:.0f}s" if isinstance(elapsed, (int, float)) else "?"
        eta = event.get("etaSec")
        eta_suffix = f", eta={eta:.0f}s" if isinstance(eta, (int, float)) else ""
        return [
            f"[POOL] Revit {version} heartbeat: {completed}/{total} tests, "
            f"active={active}, booting={booting}, queued={queued}, elapsed={elapsed_str}{eta_suffix}"
        ]

    return []


def parse_worker_pool_json_output(stdout_text):
    """Extract and parse the last non-empty JSON result object from RevitWorkerPool stdout."""
    if not stdout_text:
        return None
    for line in reversed(stdout_text.splitlines()):
        kind, payload = parse_worker_pool_stream_line(line)
        if kind in ("result", "legacy_result") and isinstance(payload, dict):
            return payload
    return None


def _write_pool_log(out_file_path, pool_args, stderr_text, stdout_text, parsed_json):
    """Write pool stderr diagnostics and structured summary to output_<ver>.log."""
    with open(out_file_path, "w", encoding="utf-8") as out_f:
        out_f.write(f"[POOL] Command: {' '.join(pool_args)}\n")
        if stderr_text:
            out_f.write("\n=== Worker Pool Diagnostics (stderr) ===\n")
            out_f.write(stderr_text)
            if not stderr_text.endswith("\n"):
                out_f.write("\n")
        out_f.write("\n=== Worker Pool Result Summary ===\n")
        if parsed_json is not None:
            out_f.write(json.dumps(parsed_json, indent=2) + "\n")
        elif stdout_text:
            out_f.write(stdout_text)
            if not stdout_text.endswith("\n"):
                out_f.write("\n")


def _run_worker_journal_gates(gate_fn, version, worker_ids, print_fn=None, error_collector=None):
    """Run --assert-clean journal gates for all consumed worker_ids and return True iff all pass."""
    emit = print if print_fn is None else print_fn
    all_clean = True
    for wid in worker_ids:
        is_clean, gate_output = gate_fn(version, wid)
        if gate_output:
            emit(gate_output)
        if not is_clean:
            all_clean = False
            msg = (
                f"[ERROR] Revit {version} worker '{wid}' failed post-run journal "
                "cleanliness gate (--assert-clean)."
            )
            emit(msg)
            if error_collector is not None:
                if gate_output:
                    error_collector.append(gate_output)
                error_collector.append(msg)
    return all_clean


_NON_FALLBACKABLE_SHIM_MARKERS = (
    "cleanshimlaunchexception",
    "clean-launch shim",
    "clean launch shim",
    "clean-launch launcher",
    "revitcleanshim",
    "revitcleanlauncher",
    "authenticode",
    "winverifytrust",
    "signature invalid",
    "invalid signature",
    "detours injection",
    "syntheticlaunchsuspendedwithshim",
    "resumethread failed for shimmed",
    "failed to finalize shimmed worker",
    "shimenabled=false",
    "shim mode mismatch",
    "expected shim",
    "required for isolated desktop launch",
    "expected cn=",
)

_NON_FALLBACKABLE_DRAINING_MARKERS = (
    "drainingwhenidle",
    "draining when idle",
    "supervisor is draining",
    "worker pool supervisor is draining",
)

_FALLBACK_ELIGIBLE_BOOT_PIPE_MARKERS = (
    "prepipeworkerexitexception",
    "pre-pipe",
    "before named pipe",
    "waiting for worker pid",
    "did not report servermessage.isbusy == false",
    "during readiness handshake",
    "worker boot failed unexpectedly across",
    "worker startup aborted by",
    "boot attempts exhausted",
    "boot exhaustion",
    "pipe exhaustion",
    "boot timeout",
    "pipe timeout",
    "timed out waiting for supervisor",
    "failed to launch detached worker pool supervisor",
)

_BOOT_ATTEMPTS_EXHAUSTED_RE = re.compile(r"exhausted\s+\d+\s+boot\s+attempt", re.IGNORECASE)


def classify_worker_pool_fallback_eligibility(
    json_error="",
    stderr_text="",
    locked_desktop=False,
    journal_clean=True,
    expect_shim=True,
    shim_enabled=None,
):
    """
    Classify a failed RevitWorkerPool run for narrow deterministic cold fallback.

    Returns (fallback_eligible, category, reason).
    Fail-closed precedence: lockedDesktop -> dirty partial journal -> unexpected
    shimEnabled=false -> Clean-Launch Shim error -> DrainingWhenIdle ->
    eligible boot/pipe exhaustion allowlist -> fail closed on unknown errors.
    """
    combined = "\n".join(part for part in (json_error or "", stderr_text or "") if part).strip()
    err_lc = combined.lower()

    if locked_desktop is True or (locked_desktop is None and "[locked_desktop]" in err_lc):
        return False, "locked_desktop", combined or "Interactive Windows desktop is locked or unavailable."

    if not journal_clean:
        return False, "dirty_partial_journal", "One or more partial Worker Pool shard journals failed --assert-clean."

    if expect_shim and shim_enabled is False:
        return False, "shim_disabled_mismatch", "RevitWorkerPool reported shimEnabled=false while Clean-Launch Shim was required."

    if any(marker in err_lc for marker in _NON_FALLBACKABLE_SHIM_MARKERS):
        return False, "clean_shim_error", combined or "Clean-Launch Shim launch/injection/signature error."

    if any(marker in err_lc for marker in _NON_FALLBACKABLE_DRAINING_MARKERS):
        return False, "draining_when_idle", combined or "Worker Pool supervisor is draining when idle."

    if (
        any(marker in err_lc for marker in _FALLBACK_ELIGIBLE_BOOT_PIPE_MARKERS)
        or _BOOT_ATTEMPTS_EXHAUSTED_RE.search(err_lc) is not None
        or ("supervisor pipe" in err_lc and "closed" in err_lc)
    ):
        return True, "boot_pipe_exhaustion", combined or "Worker Pool boot/pipe exhaustion."

    return False, "non_fallbackable_error", combined or "Pool failure did not match eligible boot/pipe exhaustion."


def execute_revit_tests_via_pool(
    pool_cmd,
    version,
    dll_path,
    trx_path,
    workspace_path,
    out_file_path,
    target_class="",
    category="",
    shards=None,
    no_shim=False,
    max_workers=None,
    max_concurrent_boots=None,
    timeout_seconds=None,
    inactivity_timeout_seconds=None,
    telemetry_history_cap=None,
    heartbeat_seconds=None,
    shard_granularity=None,
    split_threshold_seconds=None,
    runner=None,
    journal_gate_fn=None,
    expect_shim=None,
    details_out=None,
    print_fn=None,
    stream_progress=True,
    verbose=False,
):
    """
    Execute a Revit test target via RevitWorkerPool run, enforcing fail-closed shim
    semantics and per-shard --worker-id --assert-clean journal cleanliness gating.
    Returns (executed_target, had_error, pool_returncode).
    """
    run_fn = runner
    if run_fn is None and subprocess.run is not _ORIGINAL_SUBPROCESS_RUN:
        run_fn = subprocess.run
    gate_fn = run_worker_journal_cleanliness_gate if journal_gate_fn is None else journal_gate_fn
    emit = lambda msg: _atomic_emit(msg, print_fn=print_fn)
    details = details_out if isinstance(details_out, dict) else {}
    details.setdefault("pool_error", "")
    details.setdefault("journal_clean", True)
    details.setdefault("journal_error", "")
    details.setdefault("worker_ids", [])
    details.setdefault("zero_matches", False)
    details.setdefault("total_tests", 0)
    details.setdefault("skew_detected", False)
    details.setdefault("skew_reasons", [])
    details.setdefault("locked_desktop", False)
    details.setdefault("fallback_eligible", False)
    details.setdefault("fallback_category", "")
    details.setdefault("fallback_reason", "")

    pool_args = build_worker_pool_run_command(
        pool_cmd=pool_cmd,
        version=version,
        assembly_path=dll_path,
        trx_path=trx_path,
        project_root=workspace_path,
        target_class=target_class,
        category=category,
        shards=shards,
        no_shim=no_shim,
        max_workers=max_workers,
        max_concurrent_boots=max_concurrent_boots,
        timeout_seconds=timeout_seconds,
        inactivity_timeout_seconds=inactivity_timeout_seconds,
        stream_progress=stream_progress,
        telemetry_history_cap=telemetry_history_cap,
        heartbeat_seconds=heartbeat_seconds,
        shard_granularity=shard_granularity,
        split_threshold_seconds=split_threshold_seconds,
    )

    if run_fn is not None:
        try:
            res = run_fn(pool_args, capture_output=True, text=True, encoding="utf-8", errors="replace", env=build_executor_env())
        except OSError as exc:
            _write_pool_log(out_file_path, pool_args, str(exc), "", None)
            msg = f"[ERROR] Failed to invoke RevitWorkerPool for Revit {version}: {exc}"
            emit(msg)
            details["pool_error"] = msg
            return False, True, 2

        pool_returncode = res.returncode
        stderr_text = res.stderr or ""
        stdout_text = res.stdout or ""
        parsed_json = None
        for raw_line in stdout_text.splitlines():
            kind, payload = parse_worker_pool_stream_line(raw_line)
            if kind == "progress":
                for line in format_progress_event_lines(version, payload):
                    emit(line)
            elif kind in ("result", "legacy_result"):
                parsed_json = payload
        if verbose and stderr_text:
            for err_line in stderr_text.splitlines():
                if err_line.strip().startswith("[test]"):
                    emit(f"[Revit {version}] {err_line}")
        _write_pool_log(out_file_path, pool_args, stderr_text, stdout_text, parsed_json)
    else:
        stdout_lines = []
        stderr_lines = []
        parsed_json = None
        log_lock = threading.Lock()
        try:
            os.makedirs(os.path.dirname(os.path.abspath(out_file_path)), exist_ok=True)
            log_file = open(out_file_path, "w", encoding="utf-8")
        except OSError as exc:
            msg = f"[ERROR] Failed to open pool log '{out_file_path}' for Revit {version}: {exc}"
            emit(msg)
            details["pool_error"] = msg
            return False, True, 2

        with log_file:
            log_file.write(f"[POOL] Command: {' '.join(pool_args)}\n")
            log_file.write("\n=== Worker Pool Diagnostics (stderr) ===\n")
            log_file.flush()

            try:
                proc = subprocess.Popen(
                    pool_args,
                    stdout=subprocess.PIPE,
                    stderr=subprocess.PIPE,
                    text=True,
                    encoding="utf-8",
                    errors="replace",
                    bufsize=1,
                    env=build_executor_env(),
                )
            except OSError as exc:
                log_file.write(str(exc) + "\n")
                msg = f"[ERROR] Failed to invoke RevitWorkerPool for Revit {version}: {exc}"
                emit(msg)
                details["pool_error"] = msg
                return False, True, 2

            def _drain_stderr():
                try:
                    if proc.stderr is None:
                        return
                    for raw_err in proc.stderr:
                        stderr_lines.append(raw_err)
                        with log_lock:
                            log_file.write(raw_err)
                            log_file.flush()
                        if verbose and raw_err.strip().startswith("[test]"):
                            emit(f"[Revit {version}] {raw_err.rstrip()}")
                except Exception as exc:
                    drain_err = f"[WARN] stderr drain error for Revit {version}: {exc}\n"
                    stderr_lines.append(drain_err)
                    try:
                        with log_lock:
                            log_file.write(drain_err)
                            log_file.flush()
                    except Exception as log_exc:
                        emit(f"[WARN] Failed to record stderr drain error for Revit {version}: {log_exc}")
                    emit(drain_err.rstrip())

            stderr_thread = threading.Thread(target=_drain_stderr, name=f"pool-stderr-{version}", daemon=True)
            stderr_thread.start()

            try:
                if proc.stdout is not None:
                    for raw_out in proc.stdout:
                        stdout_lines.append(raw_out)
                        kind, payload = parse_worker_pool_stream_line(raw_out)
                        if kind == "progress":
                            for line in format_progress_event_lines(version, payload):
                                emit(line)
                        elif kind in ("result", "legacy_result"):
                            parsed_json = payload
            finally:
                pool_returncode = proc.wait()
                stderr_thread.join(timeout=10.0)
                if proc.stdout is not None:
                    proc.stdout.close()
                if proc.stderr is not None:
                    proc.stderr.close()

            stdout_text = "".join(stdout_lines)
            stderr_text = "".join(stderr_lines)
            with log_lock:
                log_file.write("\n=== Worker Pool Result Summary ===\n")
                if parsed_json is not None:
                    log_file.write(json.dumps(parsed_json, indent=2) + "\n")
                elif stdout_text:
                    log_file.write(stdout_text)
                    if not stdout_text.endswith("\n"):
                        log_file.write("\n")
                log_file.flush()

    skew_reasons = detect_worker_pool_skew(
        stderr_text=stderr_text,
        stdout_text=stdout_text,
        parsed_json=parsed_json,
    )
    if skew_reasons:
        details["skew_detected"] = True
        details["skew_reasons"] = skew_reasons
        emit_worker_pool_skew_warning(
            workspace_path=workspace_path,
            pool_cmd=pool_cmd,
            reasons=skew_reasons,
            main_worktree_path=resolve_main_worktree_path(workspace_path),
            print_fn=print_fn,
        )

    if parsed_json is None:
        detail = stderr_text.strip() or stdout_text.strip() or "empty stdout"
        msg = (
            f"[ERROR] RevitWorkerPool run for Revit {version} exited with code {pool_returncode} "
            f"without valid JSON output ({detail}). See {out_file_path}"
        )
        emit(msg)
        details["pool_error"] = msg
        return False, True, pool_returncode if pool_returncode != 0 else 2

    json_exit_code = parsed_json.get("exitCode")
    json_success = parsed_json.get("success")
    json_error = (parsed_json.get("error") or "").strip()
    zero_matches = bool(parsed_json.get("zeroMatches"))
    total_tests = int(parsed_json.get("totalTests") or 0)
    raw_worker_ids = parsed_json.get("workerIds")
    worker_ids = (
        [str(w).strip() for w in raw_worker_ids if str(w).strip()]
        if isinstance(raw_worker_ids, list)
        else []
    )
    details["worker_ids"] = worker_ids
    details["zero_matches"] = zero_matches
    details["total_tests"] = total_tests

    effective_rc = json_exit_code if json_exit_code is not None else pool_returncode
    is_fail_closed = (
        pool_returncode == 2
        or json_exit_code == 2
        or (effective_rc != 0 and total_tests == 0 and not zero_matches)
        or (json_success is False and total_tests == 0 and not zero_matches)
        or (zero_matches and (effective_rc != 0 or bool(json_error)))
    )

    resolved_expect_shim = (
        not bool(no_shim or os.environ.get("SYNTHETIC_CLEAN_SHIM", "").strip() == "0")
        if expect_shim is None
        else bool(expect_shim)
    )

    locked_desktop_raw = parsed_json.get("lockedDesktop")
    combined_err_lc = f"{json_error}\n{stderr_text}".lower()
    is_locked_desktop = bool(locked_desktop_raw) or (
        locked_desktop_raw is None and "[locked_desktop]" in combined_err_lc
    )
    details["locked_desktop"] = is_locked_desktop

    journal_errors = []

    if is_locked_desktop:
        err_detail = json_error or stderr_text.strip() or f"exitCode={effective_rc}"
        emit_warning_banner(
            title=f"LOCKED DESKTOP DETECTED — REVIT {version} BOOT STALLED",
            reason=(
                f"RevitWorkerPool reported lockedDesktop=true for Revit {version} ({err_detail}). "
                "Cold Revit fallback is disabled because an interactive locked desktop stalls on the same DirectX/WARP modal."
            ),
            action=(
                "Unlock the interactive Windows desktop (or reconnect the RDP session / dismiss UAC/screensaver) "
                "and re-run."
            ),
            print_fn=emit,
        )
        msg = (
            f"[ERROR] RevitWorkerPool run for Revit {version} failed closed due to locked desktop "
            f"(lockedDesktop=true, exitCode={effective_rc}): {err_detail}. See {out_file_path}"
        )
        details["pool_error"] = msg
        details["fallback_eligible"] = False
        details["fallback_category"] = "locked_desktop"
        details["fallback_reason"] = err_detail
        if worker_ids:
            if not _run_worker_journal_gates(gate_fn, version, worker_ids, print_fn=emit, error_collector=journal_errors):
                details["journal_clean"] = False
                details["journal_error"] = "\n".join(journal_errors)
        return False, True, effective_rc if effective_rc != 0 else 2

    if is_fail_closed:
        err_detail = json_error or stderr_text.strip() or f"exitCode={effective_rc}"
        if worker_ids:
            if not _run_worker_journal_gates(gate_fn, version, worker_ids, print_fn=emit, error_collector=journal_errors):
                details["journal_clean"] = False
                details["journal_error"] = "\n".join(journal_errors)

        fallback_eligible, fallback_category, fallback_reason = classify_worker_pool_fallback_eligibility(
            json_error=json_error,
            stderr_text=stderr_text,
            locked_desktop=is_locked_desktop,
            journal_clean=details["journal_clean"],
            expect_shim=resolved_expect_shim,
            shim_enabled=parsed_json.get("shimEnabled"),
        )
        details["fallback_eligible"] = fallback_eligible
        details["fallback_category"] = fallback_category
        details["fallback_reason"] = fallback_reason

        if fallback_eligible:
            msg = (
                f"[WARN] RevitWorkerPool run for Revit {version} failed with eligible boot/pipe exhaustion "
                f"(exitCode={effective_rc}): {err_detail}. See {out_file_path}"
            )
        else:
            msg = (
                f"[ERROR] RevitWorkerPool run for Revit {version} failed closed "
                f"(exitCode={effective_rc}): {err_detail}. See {out_file_path}"
            )
        emit(msg)
        details["pool_error"] = msg
        return False, True, effective_rc

    should_skip_journal_gate = total_tests == 0 and not worker_ids

    if zero_matches:
        if worker_ids:
            if resolved_expect_shim and parsed_json.get("shimEnabled") is False:
                msg = (
                    f"[ERROR] RevitWorkerPool reported shimEnabled=false for Revit {version} "
                    "while Clean-Launch Shim was required."
                )
                emit(msg)
                details["pool_error"] = msg
                details["fallback_eligible"] = False
                details["fallback_category"] = "shim_disabled_mismatch"
                if not _run_worker_journal_gates(gate_fn, version, worker_ids, print_fn=emit, error_collector=journal_errors):
                    details["journal_clean"] = False
                    details["journal_error"] = "\n".join(journal_errors)
                return False, True, 2

            if not _run_worker_journal_gates(gate_fn, version, worker_ids, print_fn=emit, error_collector=journal_errors):
                details["journal_clean"] = False
                details["journal_error"] = "\n".join(journal_errors)
                details["fallback_eligible"] = False
                details["fallback_category"] = "dirty_partial_journal"
                return False, True, pool_returncode or 1
        elif not should_skip_journal_gate:
            msg = (
                f"[ERROR] Revit {version} worker pool run reported zeroMatches=true with "
                f"totalTests={total_tests} without returning any workerIds for journal cleanliness gating."
            )
            emit(msg)
            details["pool_error"] = msg
            return False, True, pool_returncode if pool_returncode != 0 else 2

        emit(
            f"[TESTS] 0 matching tests for {version} "
            f"(filter: {target_class or '-'}, category: {category or '-'})."
        )
        return False, False, 0

    if resolved_expect_shim and parsed_json.get("shimEnabled") is False:
        msg = (
            f"[ERROR] RevitWorkerPool reported shimEnabled=false for Revit {version} "
            "while Clean-Launch Shim was required."
        )
        emit(msg)
        details["pool_error"] = msg
        details["fallback_eligible"] = False
        details["fallback_category"] = "shim_disabled_mismatch"
        if worker_ids:
            if not _run_worker_journal_gates(gate_fn, version, worker_ids, print_fn=emit, error_collector=journal_errors):
                details["journal_clean"] = False
                details["journal_error"] = "\n".join(journal_errors)
        return False, True, 2

    had_error = False
    if not worker_ids:
        had_error = True
        msg = (
            f"[ERROR] Revit {version} worker pool run completed (totalTests={total_tests}) "
            "without returning any workerIds for journal cleanliness gating."
        )
        emit(msg)
        details["pool_error"] = msg
    elif not _run_worker_journal_gates(gate_fn, version, worker_ids, print_fn=emit, error_collector=journal_errors):
        had_error = True
        details["journal_clean"] = False
        details["journal_error"] = "\n".join(journal_errors)

    if pool_returncode != 0 and not os.path.exists(trx_path):
        had_error = True
        msg = (
            f"[ERROR] RevitWorkerPool exited with code {pool_returncode} without generating "
            f"{os.path.basename(trx_path)}. See {out_file_path}"
        )
        emit(msg)
        if not details["pool_error"]:
            details["pool_error"] = msg

    return True, had_error, pool_returncode


MAX_CONCURRENT_BUILDS = 2


@dataclass
class VersionExecutionResult:
    """Structured per-target execution result returned by worker tasks to the top-level coordinator."""

    version: str
    is_headless: bool = False
    executed: bool = False
    succeeded: bool = True
    cancelled: bool = False
    passed_count: int = 0
    failed_count: int = 0
    total_count: int = 0
    total_tests: int = 0
    zero_matches: bool = False
    journal_clean: bool = True
    duration_seconds: float = 0.0
    build_error: str = ""
    build_log_path: str = ""
    pool_error: str = ""
    pool_exit_code: int = 0
    journal_error: str = ""
    fallback_pending: bool = False
    fallback_banner: str = ""
    fallback_items: list = field(default_factory=list)
    execution_errors: list = field(default_factory=list)
    failing_tests: list = field(default_factory=list)
    trx_paths: list = field(default_factory=list)


def _parse_trx_file(trx_path):
    """Parse a single .trx file into (total, passed, failed, failing_tests, parse_error)."""
    ns = {"ns": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    total = 0
    passed = 0
    failed = 0
    failing = []
    try:
        tree = ET.parse(trx_path)
        root = tree.getroot()

        counters = root.find(".//ns:ResultSummary/ns:Counters", ns)
        if counters is not None:
            total = int(counters.attrib.get("total", 0))
            failed = int(counters.attrib.get("failed", 0))
            passed = int(counters.attrib.get("passed", 0))

        base_name = os.path.basename(trx_path)
        ver_str = base_name.replace("results_", "").replace(".trx", "")
        for result in root.findall(".//ns:UnitTestResult", ns):
            if result.attrib.get("outcome") != "Failed":
                continue
            test_name = result.attrib.get("testName")
            error_message = ""
            stack_trace = ""
            error_info = result.find(".//ns:ErrorInfo", ns)
            if error_info is not None:
                msg_el = error_info.find("ns:Message", ns)
                if msg_el is not None:
                    error_message = msg_el.text or ""
                stack_el = error_info.find("ns:StackTrace", ns)
                if stack_el is not None:
                    stack_trace = stack_el.text or ""
            failing.append(
                {
                    "name": f"[{ver_str}] {test_name}",
                    "message": error_message.strip(),
                    "stack_trace": stack_trace.strip(),
                }
            )
        return total, passed, failed, failing, ""
    except Exception as exc:
        return 0, 0, 0, [], f"Failed to parse TRX file '{trx_path}': {exc}"


def _build_isolated_project(
    dotnet_exe,
    csproj_path,
    proj_name,
    target_key,
    target_build_root,
    run_id,
    build_log_path,
    is_headless,
    print_fn,
):
    """Build one target project inside its isolated <RunBuildRoot>/<TargetKey> directory."""
    os.makedirs(target_build_root, exist_ok=True)
    if is_headless:
        print_fn(f"[TESTS] Building {proj_name} ({target_key}) with dotnet build ({run_id}): {dotnet_exe}...")
    else:
        print_fn(f"[TESTS] Building {proj_name} for Revit {target_key} with dotnet build ({run_id}): {dotnet_exe}...")

    build_cmd = [
        dotnet_exe,
        "build",
        csproj_path,
        "-c",
        "Debug",
        "-p:Platform=x64",
        f"-p:SyntheticIsolatedBuildRoot={target_build_root}",
        f"-p:SyntheticRunId={run_id}",
        "-v:minimal",
        "-clp:ErrorsOnly;Summary",
    ]
    output_text = ""
    returncode = 0
    try:
        res = subprocess.run(build_cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", env=build_executor_env())
        returncode = res.returncode
        parts = [p for p in (getattr(res, "stdout", None), getattr(res, "stderr", None)) if p]
        output_text = "\n".join(parts).strip()
    except subprocess.CalledProcessError as exc:
        returncode = exc.returncode or 1
        parts = [
            p
            for p in (
                getattr(exc, "stdout", None),
                getattr(exc, "stderr", None),
                getattr(exc, "output", None),
                str(exc),
            )
            if p
        ]
        output_text = "\n".join(str(p) for p in parts).strip()
    except OSError as exc:
        returncode = 1
        output_text = str(exc)

    if build_log_path and output_text:
        try:
            with open(build_log_path, "w", encoding="utf-8") as bf:
                bf.write(output_text + "\n")
        except OSError as exc:
            print_fn(f"[WARN] Could not write build log '{build_log_path}': {exc}")

    if returncode == 0:
        print_fn(f"[TESTS] Build succeeded for {proj_name}.")
        return True, ""

    detail = output_text or f"dotnet build exited with code {returncode}"
    err_msg = f"Build failed for {proj_name} ({target_key}, exit code {returncode}): {detail}"
    print_fn(f"[ERROR] {err_msg}")
    return False, err_msg


def _collect_target_trx_results(result):
    """Parse all TRX files associated with a VersionExecutionResult and update its counters."""
    for trx_path in result.trx_paths:
        if not os.path.exists(trx_path):
            continue
        total, passed, failed, failing, parse_err = _parse_trx_file(trx_path)
        result.total_count += total
        result.total_tests += total
        result.passed_count += passed
        result.failed_count += failed
        result.failing_tests.extend(failing)
        if parse_err:
            result.execution_errors.append(parse_err)


def _format_revit_completion_line(result):
    """Format the thread-safe single-line Revit version completion summary."""
    status = "PASS" if result.succeeded else "FAIL"
    journal_state = "clean" if result.journal_clean else "dirty"
    return (
        f"[TESTS] Revit {result.version}: {status} "
        f"({result.passed_count} passed, {result.failed_count} failed, "
        f"{journal_state} journal, {result.duration_seconds:.1f}s)"
    )


def _select_project_tfms(csproj_path, target_framework):
    proj_tfms, is_multi_tfm = get_project_target_frameworks(csproj_path)
    if target_framework:
        selected_tfms = [t for t in proj_tfms if t and t.casefold() == target_framework.casefold()]
    else:
        selected_tfms = proj_tfms
    return selected_tfms, is_multi_tfm


def _execute_headless_target(
    ver,
    csproj_list,
    target_class,
    category,
    target_framework,
    test_dir,
    run_build_root,
    run_results_dir,
    run_id,
    dotnet_exe,
    print_fn,
):
    """Build and execute a headless target (Logic) inside <RunBuildRoot>/<TargetKey>."""
    start = time.monotonic()
    result = VersionExecutionResult(version=ver, is_headless=True, succeeded=True)
    target_build_root = os.path.join(run_build_root, ver)

    for csproj_path in csproj_list:
        selected_tfms, is_multi_tfm = _select_project_tfms(csproj_path, target_framework)
        if not selected_tfms:
            continue

        filter_expr, matched_zero = build_test_filter(
            is_logic=True,
            target_class=target_class,
            category=category,
            tests_dir=test_dir,
            version=None,
        )
        if matched_zero:
            result.zero_matches = True
            print_fn(f"[TESTS] 0 matching tests for {ver} (category: {category}).")
            continue

        result.executed = True
        os.makedirs(run_build_root, exist_ok=True)
        os.makedirs(run_results_dir, exist_ok=True)
        proj_name = os.path.splitext(os.path.basename(csproj_path))[0]
        build_log_path = os.path.join(run_results_dir, f"build_{ver}.log")
        result.build_log_path = build_log_path

        ok_build, build_err = _build_isolated_project(
            dotnet_exe,
            csproj_path,
            proj_name,
            ver,
            target_build_root,
            run_id,
            build_log_path,
            is_headless=True,
            print_fn=print_fn,
        )
        if not ok_build:
            result.build_error = build_err
            result.succeeded = False
            result.duration_seconds = time.monotonic() - start
            return result

        for tfm in selected_tfms:
            log_name = build_trx_filename(ver, tfm=tfm, is_multi_tfm=is_multi_tfm)
            trx_path = os.path.join(run_results_dir, log_name)
            out_file_path = os.path.join(run_results_dir, build_log_filename(ver, tfm=tfm, is_multi_tfm=is_multi_tfm))
            tfm_label = f" [{tfm}]" if is_multi_tfm and tfm else ""
            print_fn(f"[TESTS] Executing headless NUnit tests for {proj_name}{tfm_label}...")

            cmd = [
                dotnet_exe,
                "test",
                csproj_path,
                "--no-build",
                "--logger",
                f"trx;LogFileName={log_name}",
                "--results-directory",
                run_results_dir,
                "-p:Configuration=Debug",
                "-p:Platform=x64",
                f"-p:SyntheticIsolatedBuildRoot={target_build_root}",
                f"-p:SyntheticRunId={run_id}",
            ]
            if is_multi_tfm and tfm:
                cmd.extend(["--framework", tfm])
            if filter_expr:
                cmd.extend(["--filter", filter_expr])

            with open(out_file_path, "w", encoding="utf-8") as out_f:
                res = subprocess.run(cmd, stdout=out_f, stderr=out_f, env=build_executor_env())
                proc_returncode = res.returncode

            result.trx_paths.append(trx_path)
            if proc_returncode != 0 and not os.path.exists(trx_path):
                if _output_indicates_no_tests(out_file_path):
                    result.zero_matches = True
                    print_fn(
                        f"[TESTS] 0 matching tests for {ver} "
                        f"(filter: {target_class or '-'}, category: {category or '-'})."
                    )
                else:
                    err_msg = (
                        f"Test runner exited with code {proc_returncode} without generating {log_name}. "
                        f"See {out_file_path}"
                    )
                    print_fn(f"[ERROR] {err_msg}")
                    result.execution_errors.append(err_msg)

    _collect_target_trx_results(result)
    result.duration_seconds = time.monotonic() - start
    if result.build_error or result.execution_errors or result.failed_count > 0 or result.failing_tests:
        result.succeeded = False
    return result


def _execute_revit_target_pool(
    ver,
    csproj_list,
    target_class,
    category,
    target_framework,
    shards,
    no_shim,
    pool_cmd,
    workspace_path,
    run_build_root,
    run_results_dir,
    run_id,
    dotnet_exe,
    build_semaphore,
    fail_fast,
    fail_fast_event,
    print_fn,
    max_workers=None,
    tests_dir="",
    defer_fallback=False,
    max_concurrent_boots=None,
    timeout_seconds=None,
    inactivity_timeout_seconds=None,
    verbose=False,
    telemetry_history_cap=None,
    heartbeat_seconds=None,
    shard_granularity=None,
    split_threshold_seconds=None,
):
    """Build one Revit target under build_semaphore and immediately dispatch to RevitWorkerPool."""
    start = time.monotonic()
    result = VersionExecutionResult(version=ver, is_headless=False, succeeded=True)
    target_build_root = os.path.join(run_build_root, ver)
    resolved_tests_dir = tests_dir or os.path.join(workspace_path, "tests")

    if fail_fast and fail_fast_event.is_set():
        result.cancelled = True
        return result

    for csproj_path in csproj_list:
        selected_tfms, is_multi_tfm = _select_project_tfms(csproj_path, target_framework)
        if not selected_tfms:
            continue

        if fail_fast and fail_fast_event.is_set():
            result.cancelled = True
            return result

        proj_name = os.path.splitext(os.path.basename(csproj_path))[0]
        build_log_path = os.path.join(run_results_dir, f"build_{ver}.log")
        result.build_log_path = build_log_path

        with build_semaphore:
            if fail_fast and fail_fast_event.is_set():
                result.cancelled = True
                return result

            ok_build, build_err = _build_isolated_project(
                dotnet_exe,
                csproj_path,
                proj_name,
                ver,
                target_build_root,
                run_id,
                build_log_path,
                is_headless=False,
                print_fn=print_fn,
            )

        if not ok_build:
            result.build_error = build_err
            result.succeeded = False
            result.fallback_pending = False
            result.fallback_items.clear()
            if fail_fast:
                fail_fast_event.set()
            result.duration_seconds = time.monotonic() - start
            print_fn(_format_revit_completion_line(result))
            return result

        for tfm in selected_tfms:
            if fail_fast and fail_fast_event.is_set():
                result.cancelled = True
                return result

            log_name = build_trx_filename(ver, tfm=tfm, is_multi_tfm=is_multi_tfm)
            trx_path = os.path.join(run_results_dir, log_name)
            out_file_path = os.path.join(run_results_dir, build_log_filename(ver, tfm=tfm, is_multi_tfm=is_multi_tfm))
            dll_path = resolve_isolated_test_assembly_path(
                target_build_root,
                proj_name,
                run_id,
                tfm=tfm,
                is_multi_tfm=is_multi_tfm,
            )

            is_unshimmed = bool(no_shim or os.environ.get("SYNTHETIC_CLEAN_SHIM", "").strip() == "0")
            guid_whitelister.whitelist_existing_addins(ver)
            if is_unshimmed:
                check_legacy_programdata_manifest(ver)

            shard_label = f", shards={shards}" if shards is not None else ""
            shim_label = " [no-shim]" if is_unshimmed else ""
            print_fn(f"[TESTS] Executing Revit {ver} tests via RevitWorkerPool{shim_label}{shard_label}...")

            pool_details = {}
            ran_pool, pool_err, pool_rc = execute_revit_tests_via_pool(
                pool_cmd=pool_cmd,
                version=ver,
                dll_path=dll_path,
                trx_path=trx_path,
                workspace_path=workspace_path,
                out_file_path=out_file_path,
                target_class=target_class,
                category=category,
                shards=shards,
                no_shim=no_shim,
                max_workers=max_workers,
                max_concurrent_boots=max_concurrent_boots,
                timeout_seconds=timeout_seconds,
                inactivity_timeout_seconds=inactivity_timeout_seconds,
                telemetry_history_cap=telemetry_history_cap,
                heartbeat_seconds=heartbeat_seconds,
                shard_granularity=shard_granularity,
                split_threshold_seconds=split_threshold_seconds,
                expect_shim=not is_unshimmed,
                details_out=pool_details,
                print_fn=print_fn,
                verbose=verbose,
            )

            if not pool_details.get("journal_clean", True):
                result.journal_clean = False
                if pool_details.get("journal_error"):
                    result.journal_error = (
                        f"{result.journal_error}\n{pool_details['journal_error']}".strip()
                    )

            can_fallback = bool(
                pool_err
                and not ran_pool
                and pool_details.get("fallback_eligible", False)
                and pool_details.get("journal_clean", True)
                and not result.pool_error
            )
            if can_fallback:
                result.fallback_pending = True
                result.fallback_items.append(
                    {
                        "csproj_path": csproj_path,
                        "proj_name": proj_name,
                        "tfm": tfm,
                        "is_multi_tfm": is_multi_tfm,
                        "reason": pool_details.get("fallback_reason") or f"exitCode={pool_rc}",
                        "pool_log_path": out_file_path,
                    }
                )
                continue

            result.trx_paths.append(trx_path)
            if pool_details.get("zero_matches"):
                result.zero_matches = True
            if ran_pool:
                result.executed = True
                result.pool_exit_code = pool_rc
            elif pool_err:
                result.pool_exit_code = pool_rc

            if pool_details.get("pool_error"):
                result.pool_error = (
                    f"{result.pool_error}\n{pool_details['pool_error']}".strip()
                )
                result.fallback_pending = False
                result.fallback_items.clear()
            elif pool_err and pool_details.get("journal_clean", True):
                result.pool_error = f"RevitWorkerPool failed for Revit {ver} (exitCode={pool_rc})."
                result.fallback_pending = False
                result.fallback_items.clear()

    if (
        result.fallback_pending
        and not result.build_error
        and not result.pool_error
        and result.journal_clean
    ):
        result.duration_seconds = time.monotonic() - start
        if defer_fallback:
            return result
        if fail_fast and fail_fast_event.is_set():
            result.cancelled = True
            result.fallback_pending = False
            return result
        banner_reason = " ".join(str(result.fallback_items[0]["reason"]).split())
        result.fallback_banner = emit_warning_banner(
            title=f"WORKER POOL COLD FALLBACK — REVIT {ver} (VISIBLE REVIT)",
            reason=(
                f"RevitWorkerPool exhausted boot/pipe retries for Revit {ver} ({banner_reason}). "
                "Falling back sequentially to cold --no-build execution under Startup Gate "
                "(launches visible, unshimmed Revit windows)."
            ),
            action=(
                "Inspect the Worker Pool log (output_*.log) if boot failures persist; "
                "subsequent runs will retry the shimmed Worker Pool automatically."
            ),
            print_fn=print_fn,
        )
        return _execute_revit_target_cold(
            ver=ver,
            csproj_list=csproj_list,
            target_class=target_class,
            category=category,
            target_framework=target_framework,
            test_dir=resolved_tests_dir,
            workspace_path=workspace_path,
            run_build_root=run_build_root,
            run_results_dir=run_results_dir,
            run_id=run_id,
            dotnet_exe=dotnet_exe,
            print_fn=print_fn,
            skip_build=True,
            only_items=result.fallback_items,
            existing_result=result,
            artifact_suffix="_cold_fallback",
            timeout_seconds=timeout_seconds,
        )

    _collect_target_trx_results(result)
    if (
        result.executed
        and result.pool_exit_code != 0
        and result.failed_count == 0
        and not result.failing_tests
        and not result.pool_error
        and not result.execution_errors
        and result.journal_clean
    ):
        msg = (
            f"[ERROR] RevitWorkerPool reported test failures for Revit {ver}, "
            "but TRX recorded 0 failed tests."
        )
        print_fn(msg)
        result.pool_error = msg

    result.duration_seconds = time.monotonic() - start
    if (
        result.build_error
        or result.pool_error
        or not result.journal_clean
        or result.execution_errors
        or result.failed_count > 0
        or result.failing_tests
    ):
        result.succeeded = False
        if fail_fast:
            fail_fast_event.set()

    if result.executed or not result.succeeded or result.pool_exit_code == 0:
        print_fn(_format_revit_completion_line(result))
    return result


def _with_filename_suffix(filename, suffix):
    if not suffix:
        return filename
    stem, ext = os.path.splitext(filename)
    return f"{stem}{suffix}{ext}"


def _execute_revit_target_cold(
    ver,
    csproj_list,
    target_class,
    category,
    target_framework,
    test_dir,
    workspace_path,
    run_build_root,
    run_results_dir,
    run_id,
    dotnet_exe,
    print_fn,
    skip_build=False,
    only_items=None,
    existing_result=None,
    artifact_suffix="",
    timeout_seconds=None,
):
    """Build and execute one Revit target sequentially using an isolated cold dotnet test worker."""
    start = time.monotonic()
    result = existing_result if existing_result is not None else VersionExecutionResult(version=ver, is_headless=False, succeeded=True)
    prior_duration = result.duration_seconds if existing_result is not None else 0.0
    if existing_result is not None:
        result.fallback_pending = False
        result.pool_exit_code = 0
        result.total_count = 0
        result.total_tests = 0
        result.passed_count = 0
        result.failed_count = 0
        result.failing_tests = []
    target_build_root = os.path.join(run_build_root, ver)
    any_tfm_executed = result.executed if existing_result is not None else False

    if only_items is not None:
        grouped_work = []
        by_csproj = {}
        for item in only_items:
            cp = item["csproj_path"]
            if cp not in by_csproj:
                entry = (cp, [], bool(item.get("is_multi_tfm")))
                by_csproj[cp] = entry
                grouped_work.append(entry)
            by_csproj[cp][1].append(item.get("tfm", ""))
    else:
        grouped_work = []
        for csproj_path in csproj_list:
            selected_tfms, is_multi_tfm = _select_project_tfms(csproj_path, target_framework)
            if selected_tfms:
                grouped_work.append((csproj_path, selected_tfms, is_multi_tfm))

    for csproj_path, selected_tfms, is_multi_tfm in grouped_work:
        filter_expr, matched_zero = build_test_filter(
            is_logic=False,
            target_class=target_class,
            category=category,
            tests_dir=test_dir,
            version=ver,
        )
        if matched_zero:
            result.zero_matches = True
            print_fn(f"[TESTS] 0 matching tests for {ver} (category: {category}).")
            continue

        result.executed = True
        os.makedirs(run_build_root, exist_ok=True)
        os.makedirs(run_results_dir, exist_ok=True)
        proj_name = os.path.splitext(os.path.basename(csproj_path))[0]
        build_log_path = os.path.join(run_results_dir, f"build_{ver}.log")
        if not result.build_log_path:
            result.build_log_path = build_log_path

        if not skip_build:
            ok_build, build_err = _build_isolated_project(
                dotnet_exe,
                csproj_path,
                proj_name,
                ver,
                target_build_root,
                run_id,
                build_log_path,
                is_headless=False,
                print_fn=print_fn,
            )
            if not ok_build:
                result.build_error = build_err
                result.succeeded = False
                result.duration_seconds = prior_duration + (time.monotonic() - start)
                print_fn(_format_revit_completion_line(result))
                return result

        for tfm in selected_tfms:
            log_name = _with_filename_suffix(
                build_trx_filename(ver, tfm=tfm, is_multi_tfm=is_multi_tfm),
                artifact_suffix,
            )
            trx_path = os.path.join(run_results_dir, log_name)
            out_file_path = os.path.join(
                run_results_dir,
                _with_filename_suffix(
                    build_log_filename(ver, tfm=tfm, is_multi_tfm=is_multi_tfm),
                    artifact_suffix,
                ),
            )
            print_fn(f"[TESTS] Executing dotnet test for Revit {ver}...")

            cmd = [
                dotnet_exe,
                "test",
                csproj_path,
                "--no-build",
                "--logger",
                f"trx;LogFileName={log_name}",
                "--results-directory",
                run_results_dir,
                "-p:Configuration=Debug",
                "-p:Platform=x64",
                f"-p:SyntheticIsolatedBuildRoot={target_build_root}",
                f"-p:SyntheticRunId={run_id}",
            ]
            if is_multi_tfm and tfm:
                cmd.extend(["--framework", tfm])
            if filter_expr:
                cmd.extend(["--filter", filter_expr])

            guid_whitelister.whitelist_existing_addins(ver)
            check_legacy_programdata_manifest(ver)
            snapshot_name = _with_filename_suffix(f"known_journals_{ver}.json", artifact_suffix)
            snapshot_path = os.path.join(run_results_dir, snapshot_name)
            snapshot_known_journals(ver, snapshot_path)
            effective_timeout = (
                DEFAULT_TEST_TIMEOUT_SECONDS
                if timeout_seconds is None
                else int(timeout_seconds)
            )
            worker_env = build_worker_env(workspace_path, run_id, timeout_seconds=effective_timeout)
            isolated_test_outdir = os.path.join(target_build_root, "bin", f"{proj_name}_{run_id}")
            timeout = effective_timeout

            with open(out_file_path, "w", encoding="utf-8") as out_f:
                with RicaunBundleLease(testadapter_search_dirs=[isolated_test_outdir]):
                    print_fn(f"[TESTS] Waiting for Revit {ver} test execution to complete (timeout: {timeout}s)...")
                    proc_returncode, timed_out, effective_run_id, modal_aborted = execute_revit_test_with_startup_gate(
                        cmd,
                        out_f,
                        worker_env,
                        version=ver,
                        run_id=run_id,
                        snapshot_path=snapshot_path,
                        timeout=timeout,
                    )
                    if timed_out or modal_aborted:
                        err_kind = "timed out" if timed_out else "aborted on startup modal"
                        result.execution_errors.append(
                            f"Cold Revit {ver} test execution {err_kind}. See {out_file_path}"
                        )

            no_tests_marker = _output_indicates_no_tests(out_file_path)
            new_journal_present = has_new_journal_since_snapshot(ver, snapshot_path)
            trx_has_tests = False
            if os.path.exists(trx_path):
                trx_total, _, _, _, _ = _parse_trx_file(trx_path)
                trx_has_tests = trx_total > 0

            skip_journal_gate = (
                no_tests_marker
                and not new_journal_present
                and not timed_out
                and not modal_aborted
                and not trx_has_tests
            )

            if skip_journal_gate:
                result.zero_matches = True
                print_fn(
                    f"[TESTS] 0 matching tests for {ver} "
                    f"(filter: {target_class or '-'}, category: {category or '-'}) — "
                    "no Revit worker journal launched; skipping journal cleanliness gate."
                )
            else:
                any_tfm_executed = True
                is_clean, gate_output = run_journal_cleanliness_gate(ver, effective_run_id, snapshot_path)
                if gate_output:
                    print_fn(gate_output)
                if not is_clean:
                    result.journal_clean = False
                    err_msg = f"[ERROR] Revit {ver} failed post-run journal cleanliness gate (--assert-clean)."
                    print_fn(err_msg)
                    result.journal_error = "\n".join(p for p in (result.journal_error, gate_output, err_msg) if p)

                result.trx_paths.append(trx_path)
                if proc_returncode != 0 and not os.path.exists(trx_path):
                    err_msg = (
                        f"Test runner exited with code {proc_returncode} without generating {log_name}. "
                        f"See {out_file_path}"
                    )
                    print_fn(f"[ERROR] {err_msg}")
                    result.execution_errors.append(err_msg)

    _collect_target_trx_results(result)
    if not any_tfm_executed:
        result.executed = False
    result.duration_seconds = prior_duration + (time.monotonic() - start)
    if (
        result.build_error
        or result.pool_error
        or not result.journal_clean
        or result.execution_errors
        or result.failed_count > 0
        or result.failing_tests
    ):
        result.succeeded = False
    if result.executed or not result.succeeded:
        print_fn(_format_revit_completion_line(result))
    return result


def _emit_combined_summary_and_exit(
    results,
    run_build_root,
    run_id,
    results_root,
    allow_empty=False,
    target_class="",
    category="",
):
    """Emit one combined Markdown summary across all executed targets and exit cleanly."""
    active_results = [r for r in results if not r.cancelled]
    executed_any = any(r.executed for r in active_results)
    is_filtered = bool((target_class or "").strip() or (category or "").strip())
    failing_tests = []
    build_failures = []
    pool_failures = []
    journal_failures = []
    other_errors = []
    empty_targets = []
    total_run = 0
    total_passed = 0
    total_failed = 0

    for r in active_results:
        target_total = max(r.total_tests, r.total_count)
        total_run += target_total
        total_passed += r.passed_count
        total_failed += r.failed_count
        failing_tests.extend(r.failing_tests)
        has_target_err = bool(
            r.build_error or r.pool_error or not r.journal_clean or r.journal_error or r.execution_errors
        )
        if r.build_error:
            build_failures.append(r)
        if r.pool_error:
            pool_failures.append(r)
        if not r.journal_clean or r.journal_error:
            journal_failures.append(r)
        if r.execution_errors:
            other_errors.append(r)
        if (
            not has_target_err
            and r.failed_count == 0
            and not r.failing_tests
            and target_total == 0
            and (not r.is_headless or is_filtered)
        ):
            empty_targets.append(r)

    had_any_error = bool(build_failures or pool_failures or journal_failures or other_errors)
    filter_mismatch_failure = bool(empty_targets and not allow_empty)

    if empty_targets and allow_empty:
        for r in empty_targets:
            print(
                f"[WARN] 0 matching tests for {r.version} "
                f"(filter: {target_class or '-'}, category: {category or '-'}) "
                "— allowed by --allow-empty."
            )

    if not executed_any and not had_any_error and not filter_mismatch_failure:
        shutil.rmtree(run_build_root, ignore_errors=True)
        cleanup_revit_test_temp(run_id)
        rotate_test_results(results_root)
        print("0 matching tests")
        sys.exit(0)

    rotate_test_results(results_root)

    print("\n# Test Execution Summary\n")
    if failing_tests or total_failed > 0 or had_any_error or filter_mismatch_failure:
        if failing_tests or total_failed > 0:
            print(f"## [FAIL] Failing Tests ({len(failing_tests)} / {total_run})\n")
            for idx, t in enumerate(failing_tests, 1):
                print(f"### {idx}. Test Name: `{t['name']}`")
                print("**Error Message:**")
                print("```")
                print(t["message"])
                print("```\n")
                print("**Stack Trace:**")
                print("```")
                print(t["stack_trace"])
                print("```\n")
                print("---")

        if build_failures:
            print(f"## [FAIL] Build Errors ({len(build_failures)})\n")
            for r in build_failures:
                log_note = f" (log: `{r.build_log_path}`)" if r.build_log_path else ""
                print(f"- **Target `{r.version}`**{log_note}:")
                print("```")
                print(r.build_error)
                print("```")

        if pool_failures or other_errors:
            combined_exec = pool_failures + [r for r in other_errors if r not in pool_failures]
            print(f"## [FAIL] Worker Pool / Execution Errors ({len(combined_exec)})\n")
            for r in combined_exec:
                detail_parts = []
                if r.pool_error:
                    detail_parts.append(r.pool_error)
                detail_parts.extend(r.execution_errors)
                rc_note = f" (exitCode={r.pool_exit_code})" if r.pool_exit_code else ""
                print(f"- **Target `{r.version}`**{rc_note}:")
                print("```")
                print("\n".join(detail_parts))
                print("```")

        if journal_failures:
            print(f"## [FAIL] Journal Cleanliness Errors ({len(journal_failures)})\n")
            for r in journal_failures:
                print(f"- **Target `{r.version}`**:")
                print("```")
                print(r.journal_error or "Journal cleanliness gate failed (--assert-clean).")
                print("```")

        if filter_mismatch_failure:
            print(f"## [FAIL] Filter Mismatch / 0 Matching Tests ({len(empty_targets)})\n")
            for r in empty_targets:
                print(
                    f"- **Target `{r.version}`**: 0 matching tests "
                    f"(filter: `{target_class or '-'}`, category: `{category or '-'}`). "
                    "Fix the filter/category or pass `--allow-empty` to exit 0 with a warning."
                )

        print(f"[TESTS] Preserving failed isolated build root for inspection: {run_build_root}")
        sys.exit(1)

    shutil.rmtree(run_build_root, ignore_errors=True)
    cleanup_revit_test_temp(run_id)
    if total_run > 0:
        print(f"## All tests passed successfully! [PASS] (Total: {total_passed})")
    else:
        print("## No tests were executed. [WARN]")
    sys.exit(0)


def run_test_suite(
    target_class="",
    target_version="",
    category="",
    no_pool=False,
    target_framework="",
    no_shim=False,
    shards=None,
    no_auto_upgrade=False,
    fail_fast=False,
    max_workers=None,
    allow_empty=False,
    allow_visible_revit=False,
    max_concurrent_boots=None,
    timeout_seconds=None,
    inactivity_timeout_seconds=None,
    verbose=False,
    telemetry_history_cap=None,
    heartbeat_seconds=None,
    shard_granularity=None,
    split_threshold_seconds=None,
):
    configure_utf8_streams()
    if shards is not None and shards < 1:
        print(f"[ERROR] --shards must be >= 1 (got {shards}).")
        sys.exit(2)
    if max_workers is not None and not (1 <= max_workers <= 16):
        print(f"[ERROR] --max-workers must be between 1 and 16 (got {max_workers}).")
        sys.exit(2)
    if max_concurrent_boots is not None and not (1 <= max_concurrent_boots <= 16):
        print(f"[ERROR] --max-concurrent-boots must be between 1 and 16 (got {max_concurrent_boots}).")
        sys.exit(2)
    if timeout_seconds is not None and timeout_seconds < 1:
        print(f"[ERROR] --timeout-seconds must be >= 1 (got {timeout_seconds}).")
        sys.exit(2)
    if inactivity_timeout_seconds is not None and inactivity_timeout_seconds < 1:
        print(f"[ERROR] --inactivity-timeout-seconds must be >= 1 (got {inactivity_timeout_seconds}).")
        sys.exit(2)
    if telemetry_history_cap is not None and telemetry_history_cap < 1:
        print(f"[ERROR] --telemetry-history-cap must be >= 1 (got {telemetry_history_cap}).")
        sys.exit(2)
    if heartbeat_seconds is not None and not (0 <= heartbeat_seconds <= 3600):
        print(f"[ERROR] --heartbeat-seconds must be between 0 and 3600 (got {heartbeat_seconds}).")
        sys.exit(2)
    if shard_granularity is not None and shard_granularity not in VALID_SHARD_GRANULARITIES:
        print(f"[ERROR] --shard-granularity must be one of {', '.join(VALID_SHARD_GRANULARITIES)} (got {shard_granularity}).")
        sys.exit(2)
    if split_threshold_seconds is not None and split_threshold_seconds < 1:
        print(f"[ERROR] --split-threshold-seconds must be >= 1 (got {split_threshold_seconds}).")
        sys.exit(2)

    workspace_path = os.getcwd()
    os.environ["SYNTHETIC_PROJECT_ROOT"] = workspace_path
    _pop_env_case_insensitive(os.environ, "MSBuildSdksPath")
    sdk_info = configure_dotnet_environment()

    # 1. Discover test projects dynamically
    test_dir = os.path.join(workspace_path, "tests")
    test_projects = discover_test_projects(test_dir)

    # Self-heal any leftover AddInsSettings.json.bak from older runs without mutating AddInsSettings.json
    for v in [ver for ver in test_projects if ver.isdigit()]:
        try:
            TempDisableThirdPartyAddins(v).restore_addins()
        except OSError as exc:
            print(f"[WARN] Failed restoring legacy AddInsSettings backup for Revit {v}: {exc}")

    # Filter by version if specified (case-insensitive fallback, comma-separated targets)
    try:
        run_projects = select_run_projects(test_projects, target_version=target_version)
    except ValueError as exc:
        print(f"[ERROR] {exc}")
        sys.exit(1)
    if target_version and not run_projects:
        print(f"[ERROR] Target version '{target_version}' test project not found in {list(test_projects.keys())}")
        sys.exit(1)

    if not run_projects:
        print("[WARN] No test projects discovered to execute.")
        return

    # 2. Prepare per-run isolated build and results directories
    run_id = generate_run_id()
    run_build_root = os.path.join(tempfile.gettempdir(), "SyntheticBuilds", run_id)
    results_root = os.path.join(test_dir, "TestResults")
    run_results_dir = os.path.join(results_root, run_id)

    headless_targets = []
    revit_targets = []
    for ver, csproj_list in run_projects.items():
        if isinstance(csproj_list, str):
            csproj_list = [csproj_list]
        if ver.lower() == "logic":
            headless_targets.append((ver, csproj_list))
        else:
            revit_targets.append((ver, csproj_list))

    worker_mode = "cold"
    pool_cmd = None
    dotnet_exe = resolve_dotnet_exe(sdk_info)
    target_framework = (target_framework or "").strip()

    def _safe_print(msg):
        with _PRINT_LOCK:
            print(msg, flush=True)

    if revit_targets:
        worker_mode, pool_cmd, pool_msg = resolve_worker_mode(no_pool, workspace_path)
        _safe_print(pool_msg)
        if no_shim:
            emit_warning_banner(
                title="CLEAN-LAUNCH SHIM DISABLED (--no-shim)",
                reason="--no-shim disables the Clean-Launch Shim and runs unshimmed Revit workers under Startup Gate.",
                action="Remove --no-shim unless intentionally debugging unshimmed add-in loading behavior.",
                print_fn=_safe_print,
            )
        if worker_mode == "cold" and shards is not None:
            _safe_print("[TESTS] Note: --shards is only used in RevitWorkerPool mode; running single cold worker.")
        if worker_mode == "cold" and max_workers is not None:
            _safe_print("[TESTS] Note: --max-workers is only used in RevitWorkerPool mode; running single cold worker.")
        if worker_mode == "cold" and max_concurrent_boots is not None:
            _safe_print("[TESTS] Note: --max-concurrent-boots is only used in RevitWorkerPool mode; running single cold worker.")
        if worker_mode == "cold" and inactivity_timeout_seconds is not None:
            _safe_print("[TESTS] Note: --inactivity-timeout-seconds is only used in RevitWorkerPool mode; cold runs use --timeout-seconds.")
        if worker_mode == "cold" and heartbeat_seconds is not None:
            _safe_print("[TESTS] Note: --heartbeat-seconds is only used in RevitWorkerPool mode; running single cold worker.")
        if worker_mode == "cold" and shard_granularity is not None:
            _safe_print("[TESTS] Note: --shard-granularity is only used in RevitWorkerPool mode; running single cold worker.")
        if worker_mode == "cold" and split_threshold_seconds is not None:
            _safe_print("[TESTS] Note: --split-threshold-seconds is only used in RevitWorkerPool mode; running single cold worker.")

    all_results = []

    # Phase 1: Execute headless targets (Logic) first in isolated <RunBuildRoot>\<TargetKey> subfolders.
    for ver, csproj_list in headless_targets:
        res = _execute_headless_target(
            ver=ver,
            csproj_list=csproj_list,
            target_class=target_class,
            category=category,
            target_framework=target_framework,
            test_dir=test_dir,
            run_build_root=run_build_root,
            run_results_dir=run_results_dir,
            run_id=run_id,
            dotnet_exe=dotnet_exe,
            print_fn=_safe_print,
        )
        all_results.append(res)
        if fail_fast and not res.succeeded:
            break

    is_explicitly_filtered = bool((target_class or "").strip() or (category or "").strip())
    # Fail fast before booting Revit if any headless target failed or matched 0 tests when filtered
    if revit_targets and any(
        not r.succeeded
        or (
            not allow_empty
            and is_explicitly_filtered
            and r.is_headless
            and max(r.total_tests, r.total_count) == 0
            and not r.cancelled
        )
        for r in all_results
    ):
        _emit_combined_summary_and_exit(
            all_results,
            run_build_root,
            run_id,
            results_root,
            allow_empty=allow_empty,
            target_class=target_class,
            category=category,
        )

    # Phase 2: Filter eligible Revit targets and run sequential ascending TestTemplate upgrade preflight
    eligible_revit_targets = []
    preskipped_zero_targets = []
    for ver, csproj_list in revit_targets:
        has_matching_tfm = any(_select_project_tfms(p, target_framework)[0] for p in csproj_list)
        if not has_matching_tfm:
            continue
        if worker_mode != "pool":
            _, matched_zero = build_test_filter(
                is_logic=False,
                target_class=target_class,
                category=category,
                tests_dir=test_dir,
                version=ver,
            )
            if matched_zero:
                print(f"[TESTS] 0 matching tests for {ver} (category: {category}).")
                zero_res = VersionExecutionResult(
                    version=ver,
                    is_headless=False,
                    executed=False,
                    succeeded=True,
                    total_count=0,
                    total_tests=0,
                    zero_matches=True,
                )
                all_results.append(zero_res)
                preskipped_zero_targets.append(zero_res)
                continue
        eligible_revit_targets.append((ver, csproj_list))

    if preskipped_zero_targets and not allow_empty:
        _emit_combined_summary_and_exit(
            all_results,
            run_build_root,
            run_id,
            results_root,
            allow_empty=allow_empty,
            target_class=target_class,
            category=category,
        )

    ascending_revit_targets = sorted(
        eligible_revit_targets,
        key=lambda item: (_parse_revit_major_version(item[0]) or 0, item[0]),
    )
    for ver, _ in ascending_revit_targets:
        try:
            ensure_test_template_ready(
                ver,
                workspace_path=workspace_path,
                no_auto_upgrade=no_auto_upgrade,
            )
        except (RuntimeError, OSError, ValueError) as exc:
            print(f"[ERROR] {exc}")
            sys.exit(1)

    if eligible_revit_targets:
        os.makedirs(run_build_root, exist_ok=True)
        os.makedirs(run_results_dir, exist_ok=True)

    # Phase 3: Execute Revit targets (parallel builds + immediate pipelined dispatch in Worker Pool mode; sequential in cold mode)
    if eligible_revit_targets:
        if worker_mode == "pool":
            build_semaphore = threading.Semaphore(MAX_CONCURRENT_BUILDS)
            fail_fast_event = threading.Event()
            revit_results_by_ver = {}
            with concurrent.futures.ThreadPoolExecutor(max_workers=len(eligible_revit_targets)) as executor:
                future_to_ver = {
                    executor.submit(
                        _execute_revit_target_pool,
                        ver,
                        csproj_list,
                        target_class,
                        category,
                        target_framework,
                        shards,
                        no_shim,
                        pool_cmd,
                        workspace_path,
                        run_build_root,
                        run_results_dir,
                        run_id,
                        dotnet_exe,
                        build_semaphore,
                        fail_fast,
                        fail_fast_event,
                        _safe_print,
                        max_workers,
                        test_dir,
                        True,
                        max_concurrent_boots,
                        timeout_seconds,
                        inactivity_timeout_seconds,
                        verbose,
                        telemetry_history_cap,
                        heartbeat_seconds,
                        shard_granularity,
                        split_threshold_seconds,
                    ): ver
                    for ver, csproj_list in eligible_revit_targets
                }
                for future in concurrent.futures.as_completed(future_to_ver):
                    ver_key = future_to_ver[future]
                    revit_results_by_ver[ver_key] = future.result()

            # Phase 3b: Serialize eligible cold fallbacks outside ThreadPoolExecutor, honoring fail_fast_event.
            for ver, csproj_list in eligible_revit_targets:
                res = revit_results_by_ver[ver]
                if res.fallback_pending:
                    if fail_fast and fail_fast_event.is_set():
                        res.cancelled = True
                        res.fallback_pending = False
                        _safe_print(f"[TESTS] Skipping cold fallback for Revit {ver} due to --fail-fast.")
                    else:
                        banner_reason = " ".join(str(res.fallback_items[0]["reason"]).split())
                        res.fallback_banner = emit_warning_banner(
                            title=f"WORKER POOL COLD FALLBACK — REVIT {ver} (VISIBLE REVIT)",
                            reason=(
                                f"RevitWorkerPool exhausted boot/pipe retries for Revit {ver} ({banner_reason}). "
                                "Falling back sequentially to cold --no-build execution under Startup Gate "
                                "(launches visible, unshimmed Revit windows)."
                            ),
                            action=(
                                "Inspect the Worker Pool log (output_*.log) if boot failures persist; "
                                "subsequent runs will retry the shimmed Worker Pool automatically."
                            ),
                            print_fn=_safe_print,
                        )
                        res = _execute_revit_target_cold(
                            ver=ver,
                            csproj_list=csproj_list,
                            target_class=target_class,
                            category=category,
                            target_framework=target_framework,
                            test_dir=test_dir,
                            workspace_path=workspace_path,
                            run_build_root=run_build_root,
                            run_results_dir=run_results_dir,
                            run_id=run_id,
                            dotnet_exe=dotnet_exe,
                            print_fn=_safe_print,
                            skip_build=True,
                            only_items=res.fallback_items,
                            existing_result=res,
                            artifact_suffix="_cold_fallback",
                            timeout_seconds=timeout_seconds,
                        )
                        if fail_fast and not res.succeeded:
                            fail_fast_event.set()
                all_results.append(res)
        else:
            for ver, csproj_list in eligible_revit_targets:
                res = _execute_revit_target_cold(
                    ver=ver,
                    csproj_list=csproj_list,
                    target_class=target_class,
                    category=category,
                    target_framework=target_framework,
                    test_dir=test_dir,
                    workspace_path=workspace_path,
                    run_build_root=run_build_root,
                    run_results_dir=run_results_dir,
                    run_id=run_id,
                    dotnet_exe=dotnet_exe,
                    print_fn=_safe_print,
                    timeout_seconds=timeout_seconds,
                )
                all_results.append(res)
                if fail_fast and not res.succeeded:
                    break

    _emit_combined_summary_and_exit(
        all_results,
        run_build_root,
        run_id,
        results_root,
        allow_empty=allow_empty,
        target_class=target_class,
        category=category,
    )


def parse_cli_args(argv=None):
    """Parse CLI arguments for test_executor.py."""
    import argparse as _ap

    parser = _ap.ArgumentParser(description="Run Synthetic test suite.")
    parser.add_argument(
        "--filter",
        dest="target_class",
        default="",
        help="FullyQualifiedName filter (class or method name fragment)",
    )
    parser.add_argument(
        "--version",
        dest="target_version",
        default=None,
        help="Target or comma-separated targets (e.g. 2025,2026,2027, Logic). Omit to run all.",
    )
    parser.add_argument(
        "--category",
        dest="category",
        default="",
        help="NUnit [Category] filter",
    )
    parser.add_argument(
        "--framework",
        dest="target_framework",
        default="",
        help="Target framework to execute for multi-TFM test projects (e.g. net48, net8.0-windows8.0, or net10.0-windows8.0)",
    )
    parser.add_argument(
        "--no-pool",
        dest="no_pool",
        action="store_true",
        default=False,
        help="Bypass RevitWorkerPool and use visible cold Revit workers (requires --allow-visible-revit)",
    )
    parser.add_argument(
        "--allow-visible-revit",
        dest="allow_visible_revit",
        action="store_true",
        default=False,
        help="Explicit confirmation required when passing --no-pool (launches visible unshimmed Revit windows)",
    )
    parser.add_argument(
        "--no-shim",
        dest="no_shim",
        action="store_true",
        default=False,
        help="Disable Clean-Launch Shim in RevitWorkerPool mode (uses StandardProcessLauncher + Startup Gate)",
    )
    parser.add_argument(
        "--shards",
        dest="shards",
        type=int,
        default=None,
        help="Override Test Shard worker count for RevitWorkerPool (>= 1)",
    )
    parser.add_argument(
        "--max-workers",
        dest="max_workers",
        type=int,
        default=None,
        help="Override Worker Pool max active workers (1-16); triggers live resize on a running supervisor",
    )
    parser.add_argument(
        "--max-concurrent-boots",
        dest="max_concurrent_boots",
        type=int,
        default=None,
        help="Override Worker Pool max concurrent booting workers (1-16); defaults to min(ActiveCap, 8)",
    )
    parser.add_argument(
        "--inactivity-timeout-seconds",
        dest="inactivity_timeout_seconds",
        type=int,
        default=None,
        help="Per-test inactivity watchdog timeout in seconds for RevitWorkerPool (>= 1, default 600)",
    )
    parser.add_argument(
        "--timeout-seconds",
        dest="timeout_seconds",
        type=int,
        default=None,
        help="Hard outer wall-clock timeout in seconds for RevitWorkerPool shards and cold runs (>= 1, default 3600)",
    )
    parser.add_argument(
        "--telemetry-history-cap",
        dest="telemetry_history_cap",
        type=int,
        default=None,
        help="Max retained run records in telemetry_runs.jsonl (>= 1, default 50)",
    )
    parser.add_argument(
        "--heartbeat-seconds",
        dest="heartbeat_seconds",
        type=int,
        default=None,
        help="Live progress heartbeat interval in seconds for RevitWorkerPool (0-3600, 0 disables, default 60)",
    )
    parser.add_argument(
        "--shard-granularity",
        dest="shard_granularity",
        choices=VALID_SHARD_GRANULARITIES,
        default=None,
        help="Fixture partitioning granularity for RevitWorkerPool (IsolatedDocMethods, ThresholdMethods, or FixtureOnly)",
    )
    parser.add_argument(
        "--split-threshold-seconds",
        dest="split_threshold_seconds",
        type=int,
        default=None,
        help="Duration threshold in seconds for ThresholdMethods sharding in RevitWorkerPool (>= 1)",
    )
    parser.add_argument(
        "--no-auto-upgrade",
        dest="no_auto_upgrade",
        action="store_true",
        default=False,
        help="Fail fast instead of invoking RevitModelUpgrader when TestTemplate<Year>.rvt is missing",
    )
    parser.add_argument(
        "--fail-fast",
        dest="fail_fast",
        action="store_true",
        default=False,
        help="Cancel unstarted builds and dispatches on first failure while letting in-flight workers finish",
    )
    parser.add_argument(
        "--allow-empty",
        dest="allow_empty",
        action="store_true",
        default=False,
        help="Exit 0 with a warning instead of failing when a target executes 0 matching tests",
    )
    parser.add_argument(
        "--verbose",
        dest="verbose",
        action="store_true",
        default=False,
        help="Mirror per-test [test] PASS/FAIL/SKIP lines from Worker Pool diagnostics to stdout",
    )
    # Legacy positional support: test_executor.py [class] [version]
    parser.add_argument("pos_class", nargs="?", default="")
    parser.add_argument("pos_version", nargs="?", default="")

    args = parser.parse_args(argv)
    if args.no_pool and not args.allow_visible_revit:
        parser.error(
            "--no-pool launches visible, unshimmed Revit windows and requires --allow-visible-revit. "
            "Automatic fallback from RevitWorkerPool to cold execution is already handled deterministically by test_executor.py."
        )
    if args.shards is not None and args.shards < 1:
        parser.error("--shards must be >= 1.")
    if args.max_workers is not None and not (1 <= args.max_workers <= 16):
        parser.error("--max-workers must be between 1 and 16.")
    if args.max_concurrent_boots is not None and not (1 <= args.max_concurrent_boots <= 16):
        parser.error("--max-concurrent-boots must be between 1 and 16.")
    if args.timeout_seconds is not None and args.timeout_seconds < 1:
        parser.error("--timeout-seconds must be >= 1.")
    if args.inactivity_timeout_seconds is not None and args.inactivity_timeout_seconds < 1:
        parser.error("--inactivity-timeout-seconds must be >= 1.")
    if args.telemetry_history_cap is not None and args.telemetry_history_cap < 1:
        parser.error("--telemetry-history-cap must be >= 1.")
    if args.heartbeat_seconds is not None and not (0 <= args.heartbeat_seconds <= 3600):
        parser.error("--heartbeat-seconds must be between 0 and 3600.")
    if args.split_threshold_seconds is not None and args.split_threshold_seconds < 1:
        parser.error("--split-threshold-seconds must be >= 1.")

    if args.target_version is not None:
        raw_ver = args.target_version
        if not raw_ver.strip() or any(not tok.strip() for tok in raw_ver.split(",")):
            parser.error("--version must be a non-empty target or comma-separated list of targets.")
        args.target_version = raw_ver.strip()
    else:
        args.target_version = (args.pos_version or "").strip()

    args.target_class = (args.target_class or args.pos_class or "").strip()
    args.category = (args.category or "").strip()
    args.target_framework = (args.target_framework or "").strip()
    if args.target_class == "DefaultAlignmentTests":
        args.target_class = ""
    return args


if __name__ == "__main__":
    configure_utf8_streams()
    _args = parse_cli_args()
    run_test_suite(
        _args.target_class,
        _args.target_version,
        category=_args.category,
        no_pool=_args.no_pool,
        target_framework=_args.target_framework,
        no_shim=_args.no_shim,
        shards=_args.shards,
        no_auto_upgrade=_args.no_auto_upgrade,
        fail_fast=_args.fail_fast,
        max_workers=_args.max_workers,
        allow_empty=_args.allow_empty,
        allow_visible_revit=_args.allow_visible_revit,
        max_concurrent_boots=_args.max_concurrent_boots,
        timeout_seconds=_args.timeout_seconds,
        inactivity_timeout_seconds=_args.inactivity_timeout_seconds,
        verbose=_args.verbose,
        telemetry_history_cap=_args.telemetry_history_cap,
        heartbeat_seconds=_args.heartbeat_seconds,
        shard_granularity=_args.shard_granularity,
        split_threshold_seconds=_args.split_threshold_seconds,
    )

