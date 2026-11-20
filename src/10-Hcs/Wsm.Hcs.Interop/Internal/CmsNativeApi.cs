using System.Runtime.InteropServices;

namespace Wsm.Hcs.Interop.Internal;

internal sealed class CmsNativeApi : ICmsNativeApi
{
    private const string Library = "cmclient.dll";

    [DllImport(Library, EntryPoint = "CmsCreateContainer", ExactSpelling = true)]
    private static extern int CreateContainerNative(ref Guid id, int type, IntPtr configuration, IntPtr reserved, uint access, out IntPtr container);

    [DllImport(Library, EntryPoint = "CmsRegisterForContainerNotifications", ExactSpelling = true)]
    private static extern int RegisterForContainerNotificationsNative(IntPtr container, CmsNotificationCallback callback, IntPtr context);

    [DllImport(Library, EntryPoint = "CmsCreateActivity", ExactSpelling = true)]
    private static extern int CreateActivityNative(IntPtr container, int activityId, out IntPtr activity);

    [DllImport(Library, EntryPoint = "CmsStartActivityAsync", ExactSpelling = true)]
    private static extern int StartActivityAsyncNative(IntPtr activity, CmsNotificationCallback callback, IntPtr context);

    [DllImport(Library, EntryPoint = "CmsGetNetworkId", ExactSpelling = true)]
    private static extern int GetNetworkIdNative(IntPtr reserved, out Guid networkId);

    [DllImport(Library, EntryPoint = "CmsAddHostNetworkToContainer", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int AddHostNetworkToContainerNative(IntPtr activity, ref Guid networkId, string hostNetworkName, string endpointName);

    [DllImport(Library, EntryPoint = "CmsCloseActivity", ExactSpelling = true)]
    private static extern int CloseActivityNative(ref IntPtr activity);

    [DllImport(Library, EntryPoint = "CmsCloseContainer", ExactSpelling = true)]
    private static extern int CloseContainerNative(ref IntPtr container);

    public int CreateContainer(ref Guid id, int type, IntPtr configuration, IntPtr reserved, uint access, out IntPtr container)
        => CreateContainerNative(ref id, type, configuration, reserved, access, out container);

    public int RegisterForContainerNotifications(IntPtr container, CmsNotificationCallback callback, IntPtr context)
        => RegisterForContainerNotificationsNative(container, callback, context);

    public int CreateActivity(IntPtr container, int activityId, out IntPtr activity)
        => CreateActivityNative(container, activityId, out activity);

    public int StartActivityAsync(IntPtr activity, CmsNotificationCallback callback, IntPtr context)
        => StartActivityAsyncNative(activity, callback, context);

    public int GetNetworkId(IntPtr reserved, out Guid networkId)
        => GetNetworkIdNative(reserved, out networkId);

    public int AddHostNetworkToContainer(IntPtr activity, ref Guid networkId, string hostNetworkName, string endpointName)
        => AddHostNetworkToContainerNative(activity, ref networkId, hostNetworkName, endpointName);

    public int CloseActivity(ref IntPtr activity) => CloseActivityNative(ref activity);

    public int CloseContainer(ref IntPtr container) => CloseContainerNative(ref container);
}
