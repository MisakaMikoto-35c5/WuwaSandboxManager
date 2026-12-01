using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.RemoteApp.Internal;

namespace Wsm.Connection.RemoteApp;

/// <summary>
/// Registers the remoteapptool-style alternative kit: a generated <c>.rdp</c>
/// document opened by <c>mstsc.exe</c> plus the desktop-shortcut writer.
/// </summary>
public static class RemoteAppServiceCollectionExtensions
{
    public static IServiceCollection AddRemoteApp(this IServiceCollection services)
    {
        services.TryAddSingleton<IRemoteAppSessionHost, MstscRemoteAppSessionHost>();
        services.TryAddSingleton<IRemoteAppShortcutWriter, ShellLinkShortcutWriter>();
        return services;
    }
}
