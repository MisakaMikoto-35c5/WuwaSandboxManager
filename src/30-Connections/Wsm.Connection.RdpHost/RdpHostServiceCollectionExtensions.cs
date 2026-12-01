using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.RdpHost.Internal;

namespace Wsm.Connection.RdpHost;

/// <summary>
/// Registers the RDP connector abstractions and the presentation selector.
/// Hosts add one or more <see cref="IRdpConnectorHost"/> implementations (WPF,
/// WinUI 3 or both).
/// </summary>
public static class RdpHostServiceCollectionExtensions
{
    public static IServiceCollection AddRdpHost(this IServiceCollection services)
    {
        services.TryAddSingleton<IRdpConnectorPreference, RdpConnectorPreference>();
        services.TryAddSingleton<IRdpSessionHost, SelectingRdpSessionHost>();
        return services;
    }
}
