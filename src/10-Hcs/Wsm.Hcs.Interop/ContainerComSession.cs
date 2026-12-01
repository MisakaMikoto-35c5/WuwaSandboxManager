using Wsm.Hcs.Interop.Internal;

namespace Wsm.Hcs.Interop;

/// <summary>Releases the CMS host's legacy session-arbitration slot without logging off the guest desktop.</summary>
public static class ContainerComSession
{
    internal const string GuestClientPath = @"C:\Windows\Temp\WsmContainerCom.exe";

    private const string GuestBase64Path = GuestClientPath + ".b64";
    private const string ClientResourceName = "Wsm.Hcs.Interop.ContainerCom.WsmContainerCom.exe";
    private const int CommandChunkSize = 6000;

    /// <summary>
    /// Sends the guest's session-logged-off notification after a successful logon, leaving the desktop active.
    /// The host counter becomes a logical quota rather than a physical session count so another CMS guest can log on.
    /// </summary>
    public static Task ReleaseAfterLogon(Guid vmId) => Task.Run(() =>
    {
        var hcs = new HcsClient();
        ReleaseAfterLogon(
            vmId,
            command => hcs.RunProcess(vmId.ToString(), command, @"NT AUTHORITY\System", 30_000),
            LoadClient);
    });

    internal static void ReleaseAfterLogon(
        Guid vmId,
        Func<string, HcsProcessResult> runProcess,
        Func<byte[]> loadClient)
    {
        var encoded = Convert.ToBase64String(loadClient());
        for (var offset = 0; offset < encoded.Length; offset += CommandChunkSize)
        {
            var chunk = encoded.Substring(offset, Math.Min(CommandChunkSize, encoded.Length - offset));
            var redirect = offset == 0 ? ">" : ">>";
            Check(runProcess($"cmd.exe /c echo {chunk}{redirect}\"{GuestBase64Path}\""));
        }

        Check(runProcess($"certutil.exe -decode -f \"{GuestBase64Path}\" \"{GuestClientPath}\""));
        var released = runProcess(GuestClientPath);
        if (released.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Releasing the CMS container session for {vmId} failed with exit code {released.ExitCode}: " +
                $"{released.StandardOutput} {released.StandardError}");
        }
    }

    private static byte[] LoadClient()
    {
        using var stream = typeof(ContainerComSession).Assembly.GetManifestResourceStream(ClientResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ClientResourceName}' was not found.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static void Check(HcsProcessResult result)
    {
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Copying the ContainerCom client failed with exit code {result.ExitCode}: " +
                $"{result.StandardOutput} {result.StandardError}");
        }
    }
}
