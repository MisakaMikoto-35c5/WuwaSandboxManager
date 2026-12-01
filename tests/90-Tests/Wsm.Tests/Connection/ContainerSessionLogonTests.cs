using Wsm.Connection.RdpHost;
using Wsm.Connection.RdpHost.Ax;
using Xunit;

namespace Wsm.Tests.Connection;

[Collection("mstscax ActiveX host")]
public sealed class ContainerSessionLogonTests
{
    [Fact]
    public void Rdp_control_runs_the_release_before_signalling_logon_complete()
    {
        RdpClientControlRemoteAppTests.WithHostedControl(control =>
        {
            var vmId = Guid.NewGuid();
            var released = Guid.Empty;
            var logonComplete = false;
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                VmId = vmId,
                ReleaseContainerSessionAfterLogon = true,
            });
            control.LogonComplete += (_, _) => logonComplete = true;

            control.CompleteLogonAsync(id =>
            {
                released = id;
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();

            Assert.Equal(vmId, released);
            Assert.True(logonComplete);
        });
    }

    [Fact]
    public void Rdp_control_signals_logon_complete_when_the_release_fails()
    {
        RdpClientControlRemoteAppTests.WithHostedControl(control =>
        {
            var logonComplete = false;
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                VmId = Guid.NewGuid(),
                ReleaseContainerSessionAfterLogon = true,
            });
            control.LogonComplete += (_, _) => logonComplete = true;

            control.CompleteLogonAsync(_ => Task.FromException(new InvalidOperationException("release failed")))
                .GetAwaiter().GetResult();

            Assert.True(logonComplete);
        });
    }

    [Fact]
    public async Task Logon_complete_releases_the_requested_vm_when_enabled()
    {
        var vmId = Guid.NewGuid();
        var released = Guid.Empty;
        var request = new RdpSessionRequest
        {
            PipeName = @"\\.\pipe\wsm-test",
            VmId = vmId,
            ReleaseContainerSessionAfterLogon = true,
        };

        await ContainerSessionLogon.ReleaseAsync(request, id =>
        {
            released = id;
            return Task.CompletedTask;
        });

        Assert.Equal(vmId, released);
    }
}
