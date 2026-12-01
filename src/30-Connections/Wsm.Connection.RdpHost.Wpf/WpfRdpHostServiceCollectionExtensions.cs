using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.RdpHost;
using Wsm.Connection.RdpHost.Wpf.Internal;
using Wsm.Localization;

namespace Wsm.Connection.RdpHost.Wpf;

/// <summary>
/// Registers the WPF RDP connector (a XAML window hosting the shared
/// <c>mstscax</c> ActiveX control).
/// </summary>
public static class WpfRdpHostServiceCollectionExtensions
{
    public static IServiceCollection AddWpfRdpHost(this IServiceCollection services)
    {
        services.AddRdpHost();
        services.AddWsmLocalization();
        services.AddSingleton<IRdpConnectorHost, WpfRdpConnectorHost>();
        return services;
    }
}
