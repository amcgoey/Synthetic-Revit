using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RevitWorkerPool.Startup;

/// <summary>
/// Result of probing whether the interactive Windows input desktop is locked or unavailable.
/// </summary>
/// <param name="IsLocked">True when the input desktop is locked, on a secure desktop, or non-interactive.</param>
/// <param name="Reason">Diagnostic explanation when locked or unavailable (<c>null</c> when unlocked).</param>
public readonly record struct DesktopLockProbeResult(bool IsLocked, string? Reason)
{
    public static DesktopLockProbeResult Unlocked { get; } = new(false, null);

    public static DesktopLockProbeResult Locked(string reason) => new(true, reason);
}

/// <summary>
/// Injectable probe that checks whether the interactive Windows desktop is locked,
/// on a secure desktop (UAC / Winlogon), in Session 0, disconnected RDP, or under an active screensaver.
/// </summary>
public interface IDesktopLockProbe
{
    DesktopLockProbeResult Probe();
}

/// <summary>
/// Boot timeout exception carrying whether the interactive Windows desktop was probed and locked.
/// </summary>
public sealed class BootTimeoutException : TimeoutException
{
    public BootTimeoutException(
        string message,
        bool isLockedDesktop,
        string? lockReason = null,
        Exception? innerException = null,
        bool probedDesktopLock = true)
        : base(message, innerException)
    {
        IsLockedDesktop = isLockedDesktop;
        LockReason = lockReason;
        ProbedDesktopLock = probedDesktopLock;
    }

    public bool IsLockedDesktop { get; }

    public string? LockReason { get; }

    public bool ProbedDesktopLock { get; }
}

/// <summary>
/// Single timeout owner invoked across every Worker Pool boot timeout path.
/// Probes <see cref="IDesktopLockProbe"/> at most once per timeout so downstream callers
/// receive a consistent <see cref="BootTimeoutException"/> without double-probing.
/// </summary>
public static class BootTimeoutHelper
{
    public const string LockedDesktopActionHint =
        "Unlock the interactive Windows desktop (or reconnect the RDP session / dismiss UAC/screensaver) " +
        "and re-run. Do NOT fall back to cold Revit — it will stall on the same DirectX/WARP modal.";

    public static BootTimeoutException CreateTimeout(
        string baseMessage,
        IDesktopLockProbe? probe,
        Action<string>? logger = null,
        Exception? innerException = null)
    {
        DesktopLockProbeResult result = ProbeSafe(probe, logger);
        if (!result.IsLocked)
        {
            return new BootTimeoutException(
                baseMessage,
                isLockedDesktop: false,
                lockReason: null,
                innerException: innerException,
                probedDesktopLock: true);
        }

        string detail = string.IsNullOrWhiteSpace(result.Reason)
            ? "Interactive Windows desktop is locked or unavailable."
            : result.Reason;
        string enrichedMessage =
            $"{baseMessage} [LOCKED_DESKTOP] {detail} {LockedDesktopActionHint}";
        logger?.Invoke($"[desktop-lock] Detected locked desktop on boot timeout: {detail}");

        return new BootTimeoutException(
            enrichedMessage,
            isLockedDesktop: true,
            lockReason: detail,
            innerException: innerException,
            probedDesktopLock: true);
    }

    public static Exception AnnotateIfTimeout(
        Exception ex,
        IDesktopLockProbe? probe,
        Action<string>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(ex);

        if (ex is BootTimeoutException { ProbedDesktopLock: true })
        {
            return ex;
        }

        if (ex is TimeoutException)
        {
            return CreateTimeout(ex.Message, probe, logger, innerException: ex);
        }

        return ex;
    }

    public static bool IsLockedDesktop(Exception? ex)
    {
        return ex is BootTimeoutException { IsLockedDesktop: true };
    }

    private static DesktopLockProbeResult ProbeSafe(IDesktopLockProbe? probe, Action<string>? logger)
    {
        IDesktopLockProbe effectiveProbe = probe ?? Win32DesktopLockProbe.Instance;
        try
        {
            return effectiveProbe is Win32DesktopLockProbe win32
                ? win32.Probe(logger)
                : effectiveProbe.Probe();
        }
        catch (Exception ex)
        {
            logger?.Invoke($"[desktop-lock] Warning: desktop lock probe threw unexpectedly: {ex.Message}");
            return DesktopLockProbeResult.Unlocked;
        }
    }
}

/// <summary>
/// Production <see cref="IDesktopLockProbe"/> using Win32 <c>OpenInputDesktop</c> +
/// <c>GetUserObjectInformationW(UOI_NAME)</c> with mandatory <c>CloseDesktop</c> in <c>finally</c>.
/// Explicitly handles:
/// <list type="bullet">
///   <item><description>Session 0 (non-interactive service session) and non-<c>WinSta0</c> window stations.</description></item>
///   <item><description>Disconnected RDP sessions (<c>WTSConnectState == WTSDisconnected</c>).</description></item>
///   <item><description>Active screensaver (<c>SPI_GETSCREENSAVERRUNNING</c> or desktop <c>"Screen-saver"</c>).</description></item>
///   <item><description>Locked workstation and UAC secure desktop (<c>"Winlogon"</c> or <c>ERROR_ACCESS_DENIED</c>).</description></item>
/// </list>
/// </summary>
public sealed class Win32DesktopLockProbe : IDesktopLockProbe
{
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;
    private const int ErrorAccessDenied = 5;
    private const uint SpiGetScreensaverRunning = 0x0072;
    private const int WtsConnectState = 8;
    private const int WtsDisconnected = 4;
    private static readonly IntPtr WtsCurrentServerHandle = IntPtr.Zero;
    private const int WtsCurrentSession = -1;

    public static IDesktopLockProbe Instance { get; } = new Win32DesktopLockProbe();

    public DesktopLockProbeResult Probe() => Probe(diagnosticLogger: null);

    internal DesktopLockProbeResult Probe(Action<string>? diagnosticLogger)
    {
        if (!OperatingSystem.IsWindows())
        {
            return DesktopLockProbeResult.Unlocked;
        }

        uint sessionId = GetCurrentSessionId(diagnosticLogger);
        string? windowStationName = GetCurrentWindowStationName(diagnosticLogger);
        bool rdpDisconnected = IsCurrentSessionDisconnectedRdp(diagnosticLogger);
        bool screensaverRunning = IsScreensaverRunning(diagnosticLogger);

        DesktopLockProbeResult envResult = EvaluateEnvironment(
            sessionId,
            windowStationName,
            rdpDisconnected,
            screensaverRunning);
        if (envResult.IsLocked)
        {
            return envResult;
        }

        IntPtr hDesktop = NativeMethods.OpenInputDesktop(
            dwFlags: 0,
            fInherit: false,
            dwDesiredAccess: DesktopReadObjects);
        if (hDesktop == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            return EvaluateOpenInputDesktopFailure(error);
        }

        try
        {
            if (!TryGetDesktopName(hDesktop, out string? desktopName, out int nameError))
            {
                return EvaluateOpenInputDesktopFailure(nameError);
            }

            return EvaluateDesktopName(desktopName);
        }
        finally
        {
            NativeMethods.CloseDesktop(hDesktop);
        }
    }

    internal static DesktopLockProbeResult EvaluateEnvironment(
        uint sessionId,
        string? windowStationName,
        bool isRdpDisconnected,
        bool isScreensaverRunning)
    {
        if (sessionId == 0)
        {
            return DesktopLockProbeResult.Locked(
                "Session 0 (non-interactive service session) has no interactive desktop.");
        }

        if (!string.IsNullOrWhiteSpace(windowStationName) &&
            !string.Equals(windowStationName, "WinSta0", StringComparison.OrdinalIgnoreCase))
        {
            return DesktopLockProbeResult.Locked(
                $"Non-interactive window station '{windowStationName}' detected.");
        }

        if (isRdpDisconnected)
        {
            return DesktopLockProbeResult.Locked(
                "RDP session is disconnected (WTSConnectState == WTSDisconnected).");
        }

        if (isScreensaverRunning)
        {
            return DesktopLockProbeResult.Locked(
                "Active screensaver detected (SPI_GETSCREENSAVERRUNNING).");
        }

        return DesktopLockProbeResult.Unlocked;
    }

    internal static DesktopLockProbeResult EvaluateOpenInputDesktopFailure(int win32Error)
    {
        if (win32Error == ErrorAccessDenied)
        {
            return DesktopLockProbeResult.Locked(
                "OpenInputDesktop denied access (ERROR_ACCESS_DENIED; likely locked desktop, Winlogon, or UAC secure desktop).");
        }

        return DesktopLockProbeResult.Locked(
            $"OpenInputDesktop failed (Win32 error {win32Error}; interactive input desktop unavailable).");
    }

    internal static DesktopLockProbeResult EvaluateDesktopName(string? desktopName)
    {
        if (string.IsNullOrWhiteSpace(desktopName))
        {
            return DesktopLockProbeResult.Locked(
                "Input desktop name was empty (interactive desktop unavailable).");
        }

        if (string.Equals(desktopName, "Winlogon", StringComparison.OrdinalIgnoreCase))
        {
            return DesktopLockProbeResult.Locked(
                "Input desktop is 'Winlogon' (locked workstation or UAC secure desktop).");
        }

        if (string.Equals(desktopName, "Screen-saver", StringComparison.OrdinalIgnoreCase))
        {
            return DesktopLockProbeResult.Locked(
                "Input desktop is 'Screen-saver' (active screensaver).");
        }

        if (string.Equals(desktopName, "Disconnect", StringComparison.OrdinalIgnoreCase))
        {
            return DesktopLockProbeResult.Locked(
                "Input desktop is 'Disconnect' (disconnected session).");
        }

        return DesktopLockProbeResult.Unlocked;
    }

    private static uint GetCurrentSessionId(Action<string>? diagnosticLogger)
    {
        try
        {
            uint pid = NativeMethods.GetCurrentProcessId();
            return NativeMethods.ProcessIdToSessionId(pid, out uint sessionId)
                ? sessionId
                : uint.MaxValue;
        }
        catch (Exception ex)
        {
            LogProbeFailure(diagnosticLogger, nameof(GetCurrentSessionId), ex);
            return uint.MaxValue;
        }
    }

    private static string? GetCurrentWindowStationName(Action<string>? diagnosticLogger)
    {
        try
        {
            IntPtr hWinSta = NativeMethods.GetProcessWindowStation();
            if (hWinSta == IntPtr.Zero)
            {
                return null;
            }

            return TryGetUserObjectName(hWinSta, out string? name, out _) ? name : null;
        }
        catch (Exception ex)
        {
            LogProbeFailure(diagnosticLogger, nameof(GetCurrentWindowStationName), ex);
            return null;
        }
    }

    private static bool IsCurrentSessionDisconnectedRdp(Action<string>? diagnosticLogger)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!NativeMethods.WTSQuerySessionInformationW(
                    WtsCurrentServerHandle,
                    WtsCurrentSession,
                    WtsConnectState,
                    out buffer,
                    out uint bytesReturned) ||
                buffer == IntPtr.Zero ||
                bytesReturned < sizeof(int))
            {
                return false;
            }

            int connectState = Marshal.ReadInt32(buffer);
            return connectState == WtsDisconnected;
        }
        catch (Exception ex)
        {
            LogProbeFailure(diagnosticLogger, nameof(IsCurrentSessionDisconnectedRdp), ex);
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                NativeMethods.WTSFreeMemory(buffer);
            }
        }
    }

    private static bool IsScreensaverRunning(Action<string>? diagnosticLogger)
    {
        try
        {
            return NativeMethods.SystemParametersInfoW(
                SpiGetScreensaverRunning,
                0,
                out int isRunning,
                0) && isRunning != 0;
        }
        catch (Exception ex)
        {
            LogProbeFailure(diagnosticLogger, nameof(IsScreensaverRunning), ex);
            return false;
        }
    }

    private static void LogProbeFailure(Action<string>? diagnosticLogger, string helperName, Exception ex)
    {
        string message = $"[desktop-lock] Warning: {helperName} failed: {ex.GetType().Name}: {ex.Message}";
        if (diagnosticLogger != null)
        {
            diagnosticLogger(message);
        }
        else
        {
            System.Diagnostics.Trace.WriteLine(message);
        }
    }

    private static bool TryGetDesktopName(IntPtr hDesktop, out string? desktopName, out int win32Error)
    {
        return TryGetUserObjectName(hDesktop, out desktopName, out win32Error);
    }

    private static bool TryGetUserObjectName(IntPtr hObject, out string? name, out int win32Error)
    {
        byte[] buffer = new byte[512];
        if (NativeMethods.GetUserObjectInformationW(hObject, UoiName, buffer, buffer.Length, out int neededBytes))
        {
            win32Error = 0;
            int charBytes = Math.Min(neededBytes, buffer.Length);
            name = charBytes <= 0
                ? string.Empty
                : Encoding.Unicode.GetString(buffer, 0, charBytes).TrimEnd('\0');
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        if (neededBytes > buffer.Length && neededBytes <= 65536)
        {
            byte[] resized = new byte[neededBytes];
            if (NativeMethods.GetUserObjectInformationW(hObject, UoiName, resized, resized.Length, out int resizedBytes))
            {
                win32Error = 0;
                int charBytes = Math.Min(resizedBytes, resized.Length);
                name = charBytes <= 0
                    ? string.Empty
                    : Encoding.Unicode.GetString(resized, 0, charBytes).TrimEnd('\0');
                return true;
            }

            win32Error = Marshal.GetLastWin32Error();
        }

        name = null;
        return false;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetProcessWindowStation();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr OpenInputDesktop(
            uint dwFlags,
            [MarshalAs(UnmanagedType.Bool)] bool fInherit,
            uint dwDesiredAccess);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserObjectInformationW(
            IntPtr hObj,
            int nIndex,
            [Out] byte[] pvInfo,
            int nLength,
            out int lpnLengthNeeded);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SystemParametersInfoW(
            uint uiAction,
            uint uiParam,
            out int pvParam,
            uint fWinIni);

        [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WTSQuerySessionInformationW(
            IntPtr hServer,
            int sessionId,
            int wtsInfoClass,
            out IntPtr ppBuffer,
            out uint pBytesReturned);

        [DllImport("wtsapi32.dll")]
        public static extern void WTSFreeMemory(IntPtr memory);
    }
}
