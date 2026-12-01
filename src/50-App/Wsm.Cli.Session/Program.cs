using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wsm.Cli;
using Wsm.Connection.Session;

// Session-host companion. The AOT wsm.exe forwards session presentation and
// the container-desktop viewer here because WPF, the mstscax ActiveX host and
// WinForms are not Native AOT compatible. It can also be run directly.
var level = Enum.TryParse<LogLevel>(Environment.GetEnvironmentVariable("WSM_LOG_LEVEL"), ignoreCase: true, out var parsed)
    ? parsed
    : LogLevel.Warning;

var services = new ServiceCollection();
services.AddLogging(builder => builder
    .AddSimpleConsole(options => options.SingleLine = true)
    .SetMinimumLevel(level));

services.AddWsmCliCore();
services.AddSessionLaunch();
services.AddSingleton<ICliDesktopView, WinFormsDesktopView>();

using var provider = services.BuildServiceProvider();
return await provider.GetRequiredService<CliApplication>().RunAsync(args);
