using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Application;
using Wsm.Connection.Legacy;
using Wsm.Connection.RailClient;
using Wsm.Connection.RdpBase;
using Wsm.Connection.RdpHost;
using Wsm.Connection.RdpHost.WinUi;
using Wsm.Connection.RdpHost.Wpf;
using Wsm.Connection.RemoteApp;
using Wsm.Host.Environment;

namespace Wsm.Connection.Session;

/// <summary>
/// Registers RDP session presentation. Full desktops use the selectable RDP
/// connector (WPF by default); RemoteApp sessions use the WDAG-style client.
/// This graph is GUI-only and is not part of the Native AOT CLI closure.
/// </summary>
public static class SessionLaunchServiceCollectionExtensions
{
    public static IServiceCollection AddSessionLaunch(this IServiceCollection services)
    {
        services.AddHostEnvironment();
        services.AddRdpBase();
        services.AddRdpHost();
        services.AddRailClient();
        services.AddRemoteApp();
        services.AddWpfRdpHost();
        services.AddWinUiRdpHost();
        services.AddLegacyLauncher();
        services.TryAddSingleton<ISessionLauncher, Internal.SessionLauncher>();
        services.TryAddSingleton<Internal.ISessionProcessLauncher, Internal.ShellSessionProcessLauncher>();
        return services;
    }
}
