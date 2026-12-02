using Wsm.Service.Contracts;
using Xunit;

namespace Wsm.Tests.Service;

public sealed class WsmAgentPipesTests
{
    [Fact]
    public void Service_pipe_is_the_engine_pipe()
        => Assert.Equal("wsm-agent", WsmAgentPipes.Service);

    [Fact]
    public void User_pipe_is_session_scoped()
    {
        Assert.Equal("wsm-agent-user-3", WsmAgentPipes.User(3));
        Assert.NotEqual(WsmAgentPipes.User(3), WsmAgentPipes.User(4));
    }

    [Fact]
    public void Service_name_is_stable()
        => Assert.Equal("WsmAgent", WsmAgentService.Name);
}
