using System.Security.Principal;
using Volo.Abp.DependencyInjection;
using Wsm.Domain.Exceptions;

namespace Wsm.Hcs.Interop.Internal;

[ExposeServices(typeof(ICmsClient))]
internal sealed class CmsClient : ICmsClient, ISingletonDependency
{
    private readonly ICmsNativeApi _native;

    public CmsClient() : this(new CmsNativeApi())
    {
    }

    internal CmsClient(ICmsNativeApi native)
    {
        _native = native;
    }

    public ICmsContainerSession Start(CmsStartOptions options, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(options.ContainerId, out var id))
        {
            throw new ArgumentException("The CMS container id must be a GUID.", nameof(options));
        }

        var currentSid = WindowsIdentity.GetCurrent().User?.Value;
        if (string.IsNullOrWhiteSpace(currentSid))
        {
            throw new InvalidOperationException("The current Windows user SID could not be resolved for CMS.");
        }

        using var configuration = CmsNativeConfig.Create(options, currentSid);
        CmsContainerSession? session = null;
        try
        {
            Check(_native.CreateContainer(ref id, 32, configuration.Pointer, IntPtr.Zero, 0xF00FF, out var container), "CmsCreateContainer");
            session = new CmsContainerSession(options.ContainerId, container, _native);
            Check(_native.RegisterForContainerNotifications(container, session.ContainerCallback, IntPtr.Zero), "CmsRegisterForContainerNotifications");
            Check(_native.CreateActivity(container, 31000, out var activity), "CmsCreateActivity");
            session.SetActivity(activity);
            Check(_native.StartActivityAsync(activity, session.ActivityCallback, IntPtr.Zero), "CmsStartActivityAsync");
            session.WaitForStart(options.ContainerId, timeout, cancellationToken);
            if (options.NetworkingEnabled)
            {
                Check(_native.GetNetworkId(IntPtr.Zero, out var networkId), "CmsGetNetworkId");
                Check(
                    _native.AddHostNetworkToContainer(activity, ref networkId, string.Empty, string.Empty),
                    "CmsAddHostNetworkToContainer");
            }
            return session;
        }
        catch
        {
            session?.Dispose();
            throw;
        }
    }

    private static void Check(int hresult, string operation)
    {
        if (hresult < 0)
        {
            throw new SandboxBackendException($"CMS '{operation}' failed with HRESULT 0x{hresult:X8}.", hresult);
        }
    }
}

internal sealed class CmsContainerSession : ICmsContainerSession
{
    private readonly ICmsNativeApi _native;
    private readonly ManualResetEventSlim _activityCompleted = new();
    private IntPtr _container;
    private IntPtr _activity;
    private uint _status;
    private uint _value;
    private bool _disposed;

    internal CmsContainerSession(string containerId, IntPtr container, ICmsNativeApi native)
    {
        ContainerId = containerId;
        _container = container;
        _native = native;
        ContainerCallback = OnContainerNotification;
        ActivityCallback = OnActivityNotification;
    }

    public string ContainerId { get; }

    internal CmsNotificationCallback ContainerCallback { get; }
    internal CmsNotificationCallback ActivityCallback { get; }

    internal void SetActivity(IntPtr activity) => _activity = activity;

    internal void WaitForStart(string containerId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!_activityCompleted.Wait(timeout, cancellationToken))
        {
            throw new TimeoutException($"CMS activity for {containerId} did not complete within {timeout}.");
        }

        var hresult = _status != 0 ? unchecked((int)_status) : unchecked((int)_value);
        if (hresult < 0)
        {
            throw new SandboxBackendException($"CMS activity for {containerId} failed with HRESULT 0x{hresult:X8}.", hresult);
        }
    }

    private void OnContainerNotification(ref CmsNotification notification, IntPtr context)
    {
    }

    private void OnActivityNotification(ref CmsNotification notification, IntPtr context)
    {
        _status = notification.Status;
        _value = notification.Value;
        _activityCompleted.Set();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_activity != IntPtr.Zero)
        {
            _native.CloseActivity(ref _activity);
        }
        if (_container != IntPtr.Zero)
        {
            _native.CloseContainer(ref _container);
        }
        _activityCompleted.Dispose();
        GC.SuppressFinalize(this);
    }
}
