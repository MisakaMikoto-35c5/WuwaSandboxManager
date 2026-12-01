using Wsm.Hcs.Interop;
using Xunit;

namespace Wsm.Tests.Hcs;

public sealed class ContainerComSessionTests
{
    [Fact]
    public void Release_transfers_decodes_and_invokes_the_guest_client()
    {
        var commands = new List<string>();

        ContainerComSession.ReleaseAfterLogon(
            Guid.NewGuid(),
            command =>
            {
                commands.Add(command);
                return new HcsProcessResult(0, string.Empty, string.Empty);
            },
            () => [1, 2, 3]);

        Assert.Equal(3, commands.Count);
        Assert.Contains("AQID>", commands[0]);
        Assert.Contains("certutil.exe -decode -f", commands[1]);
        Assert.Equal(ContainerComSession.GuestClientPath, commands[2]);
    }

    [Fact]
    public void The_guest_client_is_embedded_as_a_pe_executable()
    {
        using var stream = typeof(ContainerComSession).Assembly.GetManifestResourceStream(
            "Wsm.Hcs.Interop.ContainerCom.WsmContainerCom.exe");

        Assert.NotNull(stream);
        Assert.Equal(0x5a4d, ReadUInt16(stream));
    }

    private static ushort ReadUInt16(Stream stream)
    {
        var bytes = new byte[2];
        Assert.Equal(2, stream.Read(bytes));
        return BitConverter.ToUInt16(bytes);
    }
}
