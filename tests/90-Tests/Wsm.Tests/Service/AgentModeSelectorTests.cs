using Wsm.Service.Host.Internal;
using Xunit;

namespace Wsm.Tests.Service;

/// <summary>The shared service/tray binary must be runnable both ways.</summary>
public sealed class AgentModeSelectorTests
{
    [Fact]
    public void Console_flag_wins()
        => Assert.Equal(AgentMode.Console, AgentModeSelector.Select(["--console"], userInteractive: true));

    [Fact]
    public void User_flag_selects_the_tray()
        => Assert.Equal(AgentMode.User, AgentModeSelector.Select(["--user", "--proxy-only"], true));

    [Fact]
    public void A_bare_service_launch_selects_the_scm_host()
        => Assert.Equal(AgentMode.Service, AgentModeSelector.Select([], userInteractive: false));

    [Fact]
    public void A_bare_interactive_launch_selects_the_user_tray()
        => Assert.Equal(AgentMode.User, AgentModeSelector.Select([], userInteractive: true));

    [Fact]
    public void Service_flag_forces_the_scm_host()
        => Assert.Equal(AgentMode.Service, AgentModeSelector.Select(["--service"], userInteractive: true));
}
