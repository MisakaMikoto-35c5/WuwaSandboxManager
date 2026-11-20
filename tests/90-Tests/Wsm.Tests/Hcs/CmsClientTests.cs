using System.Runtime.InteropServices;
using Wsm.Domain.Exceptions;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Interop.Internal;
using Xunit;

namespace Wsm.Tests.Hcs;

public sealed class CmsClientTests
{
    [Fact]
    public void Start_uses_the_current_managed_vm_contract_and_disposes_handles()
    {
        using var native = new FakeCmsNativeApi();
        var client = new CmsClient(native);
        var id = Guid.NewGuid();
        var options = new CmsStartOptions(id.ToString(), 4096, NetworkingEnabled: true);

        using (var session = client.Start(options, TimeSpan.FromSeconds(1), CancellationToken.None))
        {
            Assert.Equal(id.ToString(), session.ContainerId);
            Assert.Equal(32, native.ContainerType);
            Assert.Equal(31000, native.ActivityId);
            Assert.NotEqual(IntPtr.Zero, native.Container);
            Assert.NotEqual(IntPtr.Zero, native.Activity);

            var config = Marshal.PtrToStructure<CmsCreateConfig>(native.Configuration);
            Assert.Equal(9u, config.Field08);
            Assert.Equal(1u, config.Field0c);
            Assert.Equal(4096u, config.MemoryMB);
            Assert.Equal(2u, config.Flags58);
            Assert.Equal(1u, config.Version70);
            Assert.Equal(IntPtr.Zero, config.TypeGuid);
            Assert.Equal(IntPtr.Zero, config.Storage78);
            Assert.Equal("WindowsSandbox", native.Madrid);
            Assert.Equal("WindowsSandbox", native.Sandbox);
            Assert.Equal(1, native.AddHostNetworkCalls);
            Assert.Equal(native.Activity, native.AddHostNetworkActivity);
            Assert.NotEqual(Guid.Empty, native.AddHostNetworkId);
        }

        Assert.True(native.ActivityClosed);
        Assert.True(native.ContainerClosed);
    }

    [Fact]
    public void Sid_block_uses_the_native_inline_item_layout()
    {
        var sid = "S-1-5-21-1000000000-2000000000-3000000000-1001";
        var options = new CmsStartOptions(Guid.NewGuid().ToString(), 4096, NetworkingEnabled: true);

        using var config = CmsNativeConfig.Create(options, sid);
        var create = Marshal.PtrToStructure<CmsCreateConfig>(config.Pointer);

        Assert.Equal(0x10, Marshal.SizeOf<CmsSidBlock>());
        Assert.Equal(0x08, Marshal.OffsetOf<CmsSidBlock>(nameof(CmsSidBlock.Items)).ToInt64());

        var block = Marshal.PtrToStructure<CmsSidBlock>(create.Sids);
        Assert.Equal(1u, block.Count);
        Assert.Equal(0u, block.Padding);

        // The native block is { uint32 Count; uint32 Padding; const wchar_t* Items[1]; }:
        // +0x08 holds the SID string pointer itself, not a pointer to a pointer array.
        Assert.Equal("S-1-", Marshal.PtrToStringUni(block.Items, 4));
        Assert.Equal(sid, Marshal.PtrToStringUni(block.Items));
    }

    [Fact]
    public void Start_hands_the_native_api_an_inline_sid_pointer()
    {
        using var native = new FakeCmsNativeApi();
        var client = new CmsClient(native);
        var options = new CmsStartOptions(Guid.NewGuid().ToString(), 4096, NetworkingEnabled: true);

        using (client.Start(options, TimeSpan.FromSeconds(1), CancellationToken.None))
        {
            Assert.Equal(1u, native.SidCount);
            Assert.Equal("S-1-", native.SidItem0Prefix);
        }
    }

    [Fact]
    public void Start_propagates_async_failure_and_closes_partial_handles()
    {
        using var native = new FakeCmsNativeApi { ActivityResult = unchecked((uint)0x80370106) };
        var client = new CmsClient(native);

        var ex = Assert.Throws<SandboxBackendException>(() => client.Start(
            new CmsStartOptions(Guid.NewGuid().ToString(), 2048, NetworkingEnabled: false),
            TimeSpan.FromSeconds(1),
            CancellationToken.None));

        Assert.Equal(unchecked((int)0x80370106), ex.HResult);
        Assert.True(native.ActivityClosed);
        Assert.True(native.ContainerClosed);
    }

    private sealed class FakeCmsNativeApi : ICmsNativeApi, IDisposable
    {
        private CmsNotificationCallback? _containerCallback;
        private CmsNotificationCallback? _activityCallback;

        public int ContainerType { get; private set; }
        public int ActivityId { get; private set; }
        public IntPtr Configuration { get; private set; }
        public IntPtr Container { get; private set; }
        public IntPtr Activity { get; private set; }
        public bool ContainerClosed { get; private set; }
        public bool ActivityClosed { get; private set; }
        public uint ActivityResult { get; set; }
        public string? Madrid { get; private set; }
        public string? Sandbox { get; private set; }
        public uint SidCount { get; private set; }
        public string? SidItem0Prefix { get; private set; }
        public int AddHostNetworkCalls { get; set; }
        public IntPtr AddHostNetworkActivity { get; set; }
        public Guid AddHostNetworkId { get; set; }

        public int CreateContainer(ref Guid id, int type, IntPtr configuration, IntPtr reserved, uint access, out IntPtr container)
        {
            ContainerType = type;
            Madrid = Marshal.PtrToStringUni(Marshal.ReadIntPtr(configuration, 0));
            Sandbox = Marshal.PtrToStringUni(Marshal.ReadIntPtr(configuration, 0x40));
            var sids = Marshal.PtrToStructure<CmsCreateConfig>(configuration).Sids;
            var block = Marshal.PtrToStructure<CmsSidBlock>(sids);
            SidCount = block.Count;
            SidItem0Prefix = Marshal.PtrToStringUni(block.Items, 4);
            Configuration = Marshal.AllocHGlobal(0x88);
            var bytes = new byte[0x88];
            Marshal.Copy(configuration, bytes, 0, bytes.Length);
            Marshal.Copy(bytes, 0, Configuration, bytes.Length);
            Container = container = new IntPtr(0x1000);
            return 0;
        }

        public int RegisterForContainerNotifications(IntPtr container, CmsNotificationCallback callback, IntPtr context)
        {
            _containerCallback = callback;
            return 0;
        }

        public int CreateActivity(IntPtr container, int activityId, out IntPtr activity)
        {
            ActivityId = activityId;
            Activity = activity = new IntPtr(0x2000);
            return 0;
        }

        public int StartActivityAsync(IntPtr activity, CmsNotificationCallback callback, IntPtr context)
        {
            _activityCallback = callback;
            var notification = new CmsNotification { Status = 0, Value = ActivityResult };
            callback(ref notification, context);
            return 0;
        }

        public int GetNetworkId(IntPtr reserved, out Guid networkId)
        {
            networkId = Guid.Parse("c08cb7b8-9b3c-408e-8e30-5e16a3aeb444");
            return 0;
        }

        public int AddHostNetworkToContainer(IntPtr activity, ref Guid networkId, string hostNetworkName, string endpointName)
        {
            AddHostNetworkCalls++;
            AddHostNetworkActivity = activity;
            AddHostNetworkId = networkId;
            return 0;
        }

        public int CloseActivity(ref IntPtr activity)
        {
            ActivityClosed = true;
            activity = IntPtr.Zero;
            return 0;
        }

        public int CloseContainer(ref IntPtr container)
        {
            ContainerClosed = true;
            container = IntPtr.Zero;
            return 0;
        }

        public void Dispose()
        {
            if (Configuration != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(Configuration);
                Configuration = IntPtr.Zero;
            }
        }
    }
}
