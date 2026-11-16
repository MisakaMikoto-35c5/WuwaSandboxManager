using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Wsm.Host.Elevation;
using Wsm.Host.Environment.Internal;
using Wsm.Host.Policy;
using Xunit;

namespace Wsm.Tests.HostEnvironment;

public sealed class SandboxEnvironmentTests
{
    [Fact]
    public void Server_pipe_name_includes_user_and_token_owner_hashes()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var environment = new SandboxEnvironment(new TestPolicy(), new TestElevation());

        var expected = Path.Combine(
            "wsandbox",
            $"{HashOf(identity.User!)}-{HashOf(identity.Owner!)}");

        Assert.Equal(expected, environment.ServerPipeName);
    }

    private static string HashOf(SecurityIdentifier sid) =>
        new Guid(MD5.HashData(Encoding.UTF8.GetBytes(sid.ToString()))).ToString();

    private sealed class TestPolicy : IMultiInstancePolicy
    {
        public string? CurrentBuildBranch => null;
        public bool AllowsMultipleInstances => false;
        public bool TryEnable(out string message) => throw new NotSupportedException();
        public bool TryRestore(string? originalValue, out string message) => throw new NotSupportedException();
    }

    private sealed class TestElevation : IElevationService
    {
        public bool IsElevated => false;
        public bool TryRelaunchElevated(string? arguments = null) => throw new NotSupportedException();
    }
}
