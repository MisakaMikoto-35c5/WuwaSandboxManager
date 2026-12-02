using Wsm.Service.Client;
using Xunit;

namespace Wsm.Tests.Service;

public sealed class ServiceHostExeLocatorTests
{
    [Fact]
    public void Installed_agent_folder_is_preferred()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "wsm-locator-" + Guid.NewGuid().ToString("N"));
        var candidates = ServiceHostExeLocator.EnumerateCandidates(baseDirectory).ToArray();

        Assert.Equal(Path.Combine(baseDirectory, "agent", "Wsm.Service.Host.exe"), candidates[0]);
        Assert.Contains(Path.Combine(baseDirectory, "Wsm.Service.Host.exe"), candidates);
    }
}
