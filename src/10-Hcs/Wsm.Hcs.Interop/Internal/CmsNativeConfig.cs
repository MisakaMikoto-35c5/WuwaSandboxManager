using System.Runtime.InteropServices;

namespace Wsm.Hcs.Interop.Internal;

internal sealed class CmsNativeConfig : IDisposable
{
    private readonly List<IntPtr> _allocations = new();

    private CmsNativeConfig(CmsStartOptions options, string currentSid)
    {
        var systemSddl = String("D:P(A;;FA;;;SY)");
        var serviceSddl = String("D:P(A;;FA;;;S-1-5-80-3635958274-2059881490-2225992882-984577281-633327304)");
        var sidString = String(currentSid);

        // The native block is { uint32 Count; uint32 Padding; const wchar_t* Items[1]; }:
        // the first SID pointer is stored inline at +0x08, not behind a pointer array.
        var sids = Struct(new CmsSidBlock { Count = 1, Items = sidString });
        var hvSocket = Struct(new CmsHvSocketConfig
        {
            DefaultBindSddl = systemSddl,
            DefaultConnectSddl = systemSddl,
            Count = 2,
            Service0 = new CmsHvSocketService
            {
                Id = new Guid("F58797F6-C9F3-4D63-9BD4-E52AC020E586"),
                BindSddl = systemSddl,
                ConnectSddl = systemSddl,
                AllowWildcardBinds = 1,
            },
            Service1 = new CmsHvSocketService
            {
                Id = new Guid("A715AC94-B745-4889-9A0F-772D85A3CFA4"),
                BindSddl = serviceSddl,
                ConnectSddl = serviceSddl,
                AllowWildcardBinds = 1,
            },
        });

        Pointer = Struct(new CmsCreateConfig
        {
            Madrid = String("WindowsSandbox"),
            Field08 = 9,
            Field0c = 1,
            MemoryMB = options.MemoryMb,
            Sandbox = String("WindowsSandbox"),
            Sids = sids,
            HvSocket = hvSocket,
            Flags58 = options.NetworkingEnabled ? 2u : 0u,
            Version70 = 1,
        });
    }

    public IntPtr Pointer { get; }

    public static CmsNativeConfig Create(CmsStartOptions options, string currentSid) => new(options, currentSid);

    private IntPtr String(string value)
    {
        var pointer = Marshal.StringToHGlobalUni(value);
        _allocations.Add(pointer);
        return pointer;
    }

    private IntPtr Allocate(int size)
    {
        var pointer = Marshal.AllocHGlobal(size);
        _allocations.Add(pointer);
        return pointer;
    }

    private IntPtr Struct<T>(T value) where T : struct
    {
        var pointer = Allocate(Marshal.SizeOf<T>());
        Marshal.StructureToPtr(value, pointer, false);
        return pointer;
    }

    public void Dispose()
    {
        for (var index = _allocations.Count - 1; index >= 0; --index)
        {
            Marshal.FreeHGlobal(_allocations[index]);
        }
        _allocations.Clear();
    }
}
