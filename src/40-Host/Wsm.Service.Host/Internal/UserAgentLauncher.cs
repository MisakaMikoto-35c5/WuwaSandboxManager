using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Wsm.Service.Host.Internal;
using Wsm.Service.Host.UserMode;

namespace Wsm.Service.Host;

/// <summary>
/// Starts the user-mode tray/proxy in an interactive session from the SYSTEM
/// service. Uses the supported WTS token + CreateProcessAsUser path and hides the
/// console window. Failures are logged only: the SCM service must keep running.
/// </summary>
internal sealed class UserAgentLauncher
{
    private const uint TokenAssignPrimary = 0x0001;
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const uint MaximumAllowed = 0x02000000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNoWindow = 0x08000000;
    private const int StartfUseShowWindow = 0x00000001;
    private const short SwHide = 0;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    private readonly ILogger<UserAgentLauncher> _logger;
    private readonly WsmServiceHost.DataFolderArgument _dataFolder;

    public UserAgentLauncher(ILogger<UserAgentLauncher> logger, WsmServiceHost.DataFolderArgument dataFolder)
    {
        _logger = logger;
        _dataFolder = dataFolder;
    }

    /// <summary>Starts the tray for the active console session; returns its pid (0 on failure).</summary>
    public int LaunchActiveConsole() => Launch(null);

    /// <summary>Starts the tray for a specific session (session-change event).</summary>
    public int LaunchForSession(int sessionId) => Launch(sessionId);

    private int Launch(int? sessionId)
    {
        try
        {
            var exe = ResolveExe();
            if (exe is null)
            {
                _logger.LogWarning("Cannot start the tray: Wsm.Service.Host.exe was not found.");
                return 0;
            }

            var targetSession = sessionId ?? (int)NativeMethods.WTSGetActiveConsoleSessionId();
            if (targetSession < 0)
            {
                _logger.LogDebug("No active console session is available; the tray will start on logon.");
                return 0;
            }

            if (!NativeMethods.WTSQueryUserToken((uint)targetSession, out var userToken))
            {
                var error = Marshal.GetLastWin32Error();
                _logger.LogDebug(
                    "WTSQueryUserToken({Session}) failed with {Error}; the tray will start on logon/unlock.",
                    targetSession, error);
                return 0;
            }

            IntPtr environment = IntPtr.Zero;
            IntPtr primary = IntPtr.Zero;
            try
            {
                if (!NativeMethods.DuplicateTokenEx(
                        userToken,
                        MaximumAllowed,
                        IntPtr.Zero,
                        SecurityImpersonationLevel.SecurityImpersonation,
                        TokenType.TokenPrimary,
                        out primary))
                {
                    _logger.LogWarning(
                        "Duplicating the session {Session} token failed with {Error}.",
                        targetSession, Marshal.GetLastWin32Error());
                    return 0;
                }

                _ = NativeMethods.CreateEnvironmentBlock(out environment, primary, false);

                var commandLine = BuildCommandLine(exe);
                var startup = new StartupInfo
                {
                    cb = Marshal.SizeOf<StartupInfo>(),
                    lpDesktop = @"winsta0\default",
                    dwFlags = StartfUseShowWindow,
                    wShowWindow = SwHide,
                };

                if (!NativeMethods.CreateProcessAsUser(
                        primary,
                        null,
                        commandLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        inheritHandles: false,
                        CreateUnicodeEnvironment | CreateNoWindow,
                        environment,
                        AppContext.BaseDirectory,
                        ref startup,
                        out var processInformation))
                {
                    _logger.LogWarning(
                        "CreateProcessAsUser for the tray in session {Session} failed with {Error}.",
                        targetSession, Marshal.GetLastWin32Error());
                    return 0;
                }

                _logger.LogInformation(
                    "Started the WSM tray (pid {Pid}) in session {Session}.",
                    processInformation.dwProcessId, targetSession);
                NativeMethods.CloseHandle(processInformation.hProcess);
                NativeMethods.CloseHandle(processInformation.hThread);
                return processInformation.dwProcessId;
            }
            finally
            {
                if (environment != IntPtr.Zero)
                {
                    _ = NativeMethods.DestroyEnvironmentBlock(environment);
                }

                if (primary != IntPtr.Zero)
                {
                    NativeMethods.CloseHandle(primary);
                }

                NativeMethods.CloseHandle(userToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Starting the user-mode tray failed.");
            AgentLog.Write("Service could not start the user-mode tray.", ex);
        }

        return 0;
    }

    private string BuildCommandLine(string exe)
    {
        var builder = new StringBuilder()
            .Append('"').Append(exe).Append('"')
            .Append(" --user --proxy-only");

        if (_dataFolder is { Requested: true, Folder: { Length: > 0 } folder })
        {
            builder.Append(" --data \"").Append(folder).Append('"');
        }

        return builder.ToString();
    }

    private static string? ResolveExe()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath)
            && Path.GetFileName(processPath).Equals(
                "Wsm.Service.Host.exe", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        var candidate = Path.Combine(AppContext.BaseDirectory, "Wsm.Service.Host.exe");
        return File.Exists(candidate) ? candidate : null;
    }

    private enum SecurityImpersonationLevel
    {
        SecurityImpersonation = 2,
    }

    private enum TokenType
    {
        TokenPrimary = 1,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DuplicateTokenEx(
            IntPtr existingToken,
            uint desiredAccess,
            IntPtr tokenAttributes,
            SecurityImpersonationLevel impersonationLevel,
            TokenType tokenType,
            out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateProcessAsUser(
            IntPtr token,
            string? applicationName,
            string commandLine,
            IntPtr processAttributes,
            IntPtr threadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
            uint creationFlags,
            IntPtr environment,
            string? currentDirectory,
            ref StartupInfo startupInfo,
            out ProcessInformation processInformation);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateEnvironmentBlock(
            out IntPtr environment,
            IntPtr token,
            [MarshalAs(UnmanagedType.Bool)] bool inherit);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyEnvironmentBlock(IntPtr environment);
    }
}
