using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.RdpHost;

namespace Wsm.Connection.RdpHost.WinUi;

/// <summary>
/// Registers the WinUI 3 RDP connector, which launches the dedicated
/// <c>Wsm.Rdp.WinUI.exe</c> process and waits for its window to close.
/// </summary>
public static class WinUiRdpHostServiceCollectionExtensions
{
    public static IServiceCollection AddWinUiRdpHost(this IServiceCollection services)
    {
        services.AddRdpHost();
        services.AddSingleton<IRdpConnectorHost, Internal.WinUiRdpConnectorHost>();
        return services;
    }
}
