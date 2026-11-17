using System.Text;
using Wsm.Hcs.Interop;

namespace Wsm.Connection.Session.Internal;

internal static class HcsRemoteAppShell
{
    private const string Script = """
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class WsmRemoteAppShellLaunch {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    public struct StartupInfo {
        public int cb; public string reserved, desktop, title;
        public int x,y,xSize,ySize,xChars,yChars,fill,flags;
        public short showWindow,reserved2; public IntPtr reserved2Ptr,stdin,stdout,stderr;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation { public IntPtr process,thread; public int processId,threadId; }
    [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSQueryUserToken(uint session,out IntPtr token);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool DuplicateTokenEx(IntPtr token,uint access,IntPtr attributes,int impersonation,int tokenType,out IntPtr primary);
    [DllImport("userenv.dll",SetLastError=true)] static extern bool CreateEnvironmentBlock(out IntPtr environment,IntPtr token,bool inherit);
    [DllImport("userenv.dll",SetLastError=true)] static extern bool DestroyEnvironmentBlock(IntPtr environment);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool CreateProcessAsUser(IntPtr token,string application,string command,IntPtr processAttributes,IntPtr threadAttributes,bool inherit,uint flags,IntPtr environment,string directory,ref StartupInfo startup,out ProcessInformation process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    public static int Run(uint session) {
        IntPtr token=IntPtr.Zero,primary=IntPtr.Zero,environment=IntPtr.Zero;
        try {
            if (!WTSQueryUserToken(session,out token)) return Marshal.GetLastWin32Error();
            if (!DuplicateTokenEx(token,0x02000000,IntPtr.Zero,2,1,out primary)) return Marshal.GetLastWin32Error();
            if (!CreateEnvironmentBlock(out environment,primary,false)) return Marshal.GetLastWin32Error();
            var startup=new StartupInfo { cb=Marshal.SizeOf<StartupInfo>(),desktop=@"winsta0\default" };
            ProcessInformation process;
            var ok=CreateProcessAsUser(primary,@"C:\Windows\System32\rdpinit.exe",null,IntPtr.Zero,IntPtr.Zero,false,0x400,environment,@"C:\Windows\System32",ref startup,out process);
            var error=Marshal.GetLastWin32Error();
            if (process.process!=IntPtr.Zero) CloseHandle(process.process);
            if (process.thread!=IntPtr.Zero) CloseHandle(process.thread);
            return ok ? 0 : error;
        } finally {
            if (environment!=IntPtr.Zero) DestroyEnvironmentBlock(environment);
            if (primary!=IntPtr.Zero) CloseHandle(primary);
            if (token!=IntPtr.Zero) CloseHandle(token);
        }
    }
}
'@
if (-not (Get-Process -Name rdpinit -ErrorAction SilentlyContinue)) {
    $session = (Get-Process -Name winlogon | Select-Object -First 1).SessionId
    $launchError = [WsmRemoteAppShellLaunch]::Run([uint32]$session)
    if ($launchError -ne 0) { throw "CreateProcessAsUser(rdpinit) failed: $launchError" }
}
$deadline = (Get-Date).AddSeconds(10)
while (-not (Get-Process -Name rdpshell -ErrorAction SilentlyContinue)) {
    if ((Get-Date) -gt $deadline) { throw 'rdpshell did not start within 10 seconds' }
    Start-Sleep -Milliseconds 100
}
""";

    public static Task StartAsync(IHcsClient hcs, Guid vmId, CancellationToken cancellationToken)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
        var command = $"powershell.exe -NoProfile -NonInteractive -EncodedCommand {encoded}";
        return Task.Run(() => hcs.RunProcess(vmId.ToString(), command, @"NT AUTHORITY\System"), cancellationToken);
    }
}
