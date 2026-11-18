[CmdletBinding()]
param([string] $AgentDirectory = 'C:\wsm')

$ErrorActionPreference = 'Stop'
$log = Join-Path $AgentDirectory 'explorer.log'
function Log([string] $message) {
    $line = ('{0} {1}' -f (Get-Date -Format 'HH:mm:ss.fff'), $message)
    try { Add-Content -Path $log -Value $line -ErrorAction SilentlyContinue } catch { }
}

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class WsmExplorerLauncher {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO {
        public int cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LogonUser(string user, string domain, string password,
        int logonType, int provider, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags,
        string application, StringBuilder commandLine, int flags, IntPtr environment,
        string currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenDesktop(string name, int flags, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SwitchDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr desktop);

    public static int Run(string user, string password, string explorerPath) {
        IntPtr token;
        if (!LogonUser(user, ".", password, 2, 0, out token)) {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "LogonUser(" + user + ") failed");
        }

        try {
            STARTUPINFO startup = new STARTUPINFO();
            startup.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            startup.lpDesktop = "winsta0\\Default";
            PROCESS_INFORMATION process;
            StringBuilder command = new StringBuilder("\"" + explorerPath + "\"");
            IntPtr environment;
            if (!CreateEnvironmentBlock(out environment, token, false)) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateEnvironmentBlock(" + user + ") failed");
            }
            try {
                if (!CreateProcessWithTokenW(token, 1, null, command, 0x00000400, environment,
                        null, ref startup, out process)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessWithTokenW(" + user + ") failed");
                }
            } finally {
                DestroyEnvironmentBlock(environment);
            }

            CloseHandle(process.hThread);
            try {
                IntPtr desktop = OpenDesktop("Default", 0, false, 0x02000000);
                if (desktop == IntPtr.Zero) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenDesktop(Default) failed");
                }
                if (!SwitchDesktop(desktop)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SwitchDesktop(Default) failed");
                }
                if (!SetThreadDesktop(desktop) && Marshal.GetLastWin32Error() != 170) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetThreadDesktop(Default) failed");
                }
                if (WaitForSingleObject(process.hProcess, 500) == 0) {
                    uint exitCode;
                    if (!GetExitCodeProcess(process.hProcess, out exitCode)) {
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
                    if (exitCode != 0) {
                        throw new InvalidOperationException("The shell initializer exited immediately with code 0x" + exitCode.ToString("X8"));
                    }
                }
                return process.dwProcessId;
            } finally {
                CloseHandle(process.hProcess);
            }
        } finally {
            CloseHandle(token);
        }
    }
}
'@

try {
    $explorerPath = Join-Path $env:WINDIR 'explorer.exe'
    if (-not (Test-Path -LiteralPath $explorerPath -PathType Leaf)) {
        throw "Explorer is not present at '$explorerPath'; use a full Windows Server image, not Server Core."
    }

    $profilePaths = @(
        $env:USERPROFILE,
        $env:LOCALAPPDATA,
        $env:APPDATA,
        $env:TEMP
    ) | Where-Object { $_ } | Sort-Object -Unique
    foreach ($path in $profilePaths) {
        if (-not (Test-Path -LiteralPath $path -PathType Container)) {
            New-Item -Path $path -ItemType Directory -Force -ErrorAction Stop | Out-Null
        }
    }

    $session = (Get-Process -Id $PID).SessionId
    $running = @(Get-Process -Name explorer -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq $session })
    if ($running.Count -eq 0) {
        $logon = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -ErrorAction SilentlyContinue
        $userName = $logon.DefaultUserName
        if ($userName -and $null -ne $logon.DefaultPassword) {
            $userinitPath = Join-Path $env:WINDIR 'System32\userinit.exe'
            if (-not (Test-Path -LiteralPath $userinitPath -PathType Leaf)) {
                throw "The shell initializer is not present at '$userinitPath'."
            }
            Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell -Value 'explorer.exe'
            Log ("initializing $explorerPath in session $session as $userName")
            $startedPid = [WsmExplorerLauncher]::Run($userName, [string]$logon.DefaultPassword, $userinitPath)
            Log ("Shell initializer $startedPid created with a loaded interactive profile")
            $startedPid = [WsmExplorerLauncher]::Run($userName, [string]$logon.DefaultPassword, $explorerPath)
            Log ("Explorer process $startedPid created after shell initialization")
        } else {
            Log ("starting $explorerPath in session $session as $([Security.Principal.WindowsIdentity]::GetCurrent().Name)")
            Start-Process -FilePath $explorerPath -WindowStyle Normal | Out-Null
        }
    } else {
        Log ("Explorer is already running in session $session (pid $($running[0].Id))")
    }

    $deadline = (Get-Date).AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 250
        $running = @(Get-Process -Name explorer -ErrorAction SilentlyContinue |
            Where-Object { $_.SessionId -eq $session })
    } while ($running.Count -eq 0 -and (Get-Date) -lt $deadline)
    if ($running.Count -eq 0) {
        foreach ($process in (Get-Process -Name userinit,explorer,sihost,ShellExperienceHost,StartMenuExperienceHost -ErrorAction SilentlyContinue)) {
            Log ("shell process $($process.ProcessName) pid=$($process.Id) session=$($process.SessionId)")
        }
        $events = Get-WinEvent -FilterHashtable @{ LogName='Application'; StartTime=(Get-Date).AddMinutes(-5) } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'explorer|sihost|userinit' } |
            Select-Object -First 20 | ForEach-Object { $_.ProviderName + ' ' + $_.Id + ' ' + $_.Message }
        [IO.File]::WriteAllText((Join-Path $AgentDirectory 'explorer-events.txt'), ($events -join [Environment]::NewLine))
        throw "Explorer did not remain running in the agent's session $session."
    }

    Log ("Explorer ready in session $session (pid $($running[0].Id))")
} catch {
    Log ($_.Exception.ToString())
    throw
}
