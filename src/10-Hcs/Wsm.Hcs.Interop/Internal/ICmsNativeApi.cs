using System.Runtime.InteropServices;

namespace Wsm.Hcs.Interop.Internal;

internal interface ICmsNativeApi
{
    int CreateContainer(ref Guid id, int type, IntPtr configuration, IntPtr reserved, uint access, out IntPtr container);
    int RegisterForContainerNotifications(IntPtr container, CmsNotificationCallback callback, IntPtr context);
    int CreateActivity(IntPtr container, int activityId, out IntPtr activity);
    int StartActivityAsync(IntPtr activity, CmsNotificationCallback callback, IntPtr context);
    int GetNetworkId(IntPtr reserved, out Guid networkId);
    int AddHostNetworkToContainer(IntPtr activity, ref Guid networkId, string hostNetworkName, string endpointName);
    int CloseActivity(ref IntPtr activity);
    int CloseContainer(ref IntPtr container);
}

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate void CmsNotificationCallback(ref CmsNotification notification, IntPtr context);

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct CmsNotification
{
    public uint Status;
    public uint Value;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct CmsCreateConfig
{
    public IntPtr Madrid;
    public uint Field08;
    public uint Field0c;
    public IntPtr TypeGuid;
    public IntPtr MemoryLimit;
    public uint MemoryMB;
    public uint Padding24;
    public ulong Reserved28;
    public ulong Reserved30;
    public ulong Reserved38;
    public IntPtr Sandbox;
    public IntPtr Sids;
    public IntPtr HvSocket;
    public uint Flags58;
    public uint Padding5c;
    public ulong Reserved60;
    public uint Vgpu68;
    public uint VgpuFlags6c;
    public uint Version70;
    public uint Padding74;
    public IntPtr Storage78;
    public ulong Reserved80;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct CmsSidBlock
{
    public uint Count;
    public uint Padding;
    public IntPtr Items;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct CmsHvSocketService
{
    public Guid Id;
    public IntPtr BindSddl;
    public IntPtr ConnectSddl;
    public uint AllowWildcardBinds;
    public uint Padding;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct CmsHvSocketConfig
{
    public IntPtr DefaultBindSddl;
    public IntPtr DefaultConnectSddl;
    public uint Count;
    public uint Padding;
    public CmsHvSocketService Service0;
    public CmsHvSocketService Service1;
}
