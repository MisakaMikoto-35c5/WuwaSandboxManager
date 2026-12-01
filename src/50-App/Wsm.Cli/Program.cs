using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wsm.Application;
using Wsm.Cli;

// Native AOT entry point. The graph is composed from the same per-assembly
// Add* extensions as the GUI companion; the two presentation ports (RDP session
// and the container-desktop viewer) are process-forwarding implementations
// because WPF/WinForms are not Native AOT compatible.
//
// --quiet (desktop shortcuts) hides the console before anything is built, so
// the window never flashes; failures surface in a message box instead.
if (args.Any(arg => string.Equals(arg, "--quiet", StringComparison.OrdinalIgnoreCase)))
{
    ConsoleWindow.Hide();
}

var level = Enum.TryParse<LogLevel>(Environment.GetEnvironmentVariable("WSM_LOG_LEVEL"), ignoreCase: true, out var parsed)
    ? parsed
    : LogLevel.Warning;

var services = new ServiceCollection();
services.AddLogging(builder => builder
    .AddSimpleConsole(options => options.SingleLine = true)
    .SetMinimumLevel(level));

services.AddWsmCliCore();
services.AddSingleton<ISessionLauncher, ProcessSessionLauncher>();
services.AddSingleton<ICliDesktopView, ProcessDesktopView>();

using var provider = services.BuildServiceProvider();
return await provider.GetRequiredService<CliApplication>().RunAsync(args);
