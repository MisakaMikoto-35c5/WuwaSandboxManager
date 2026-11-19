using System.Reflection;
using Wsm.Ui.WinUI;
using Xunit;

namespace Wsm.Tests.ViewModels;

public sealed class AppRelaunchTests
{
    [Fact]
    public void Starting_a_relaunch_with_an_invalid_executable_reports_failure()
    {
        object?[] arguments = [MissingExecutable(), null];

        var started = (bool)StartMethod().Invoke(null, arguments)!;

        Assert.False(started);
        Assert.IsAssignableFrom<Exception>(arguments[1]);
    }

    [Fact]
    public void Failed_relaunch_reports_the_error_without_closing_the_window()
    {
        var closeCalls = 0;
        Exception? reported = null;
        var method = typeof(App).GetMethod("RelaunchCore", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(App), "RelaunchCore");
        object?[] arguments = [
            MissingExecutable(),
            new Action(() => closeCalls++),
            new Action<Exception>(ex => reported = ex),
        ];

        method.Invoke(null, arguments);

        Assert.Equal(0, closeCalls);
        Assert.NotNull(reported);
    }

    [Fact]
    public void Process_that_cannot_accept_input_is_a_failed_relaunch()
    {
        object?[] arguments = [@"C:\Windows\System32\whoami.exe", null];

        var started = (bool)StartMethod().Invoke(null, arguments)!;

        Assert.False(started);
        Assert.IsAssignableFrom<Exception>(arguments[1]);
    }

    private static string MissingExecutable()
        => Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.exe");

    private static MethodInfo StartMethod()
        => typeof(App).GetMethod("TryStartNewProcess", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(App), "TryStartNewProcess");
}
