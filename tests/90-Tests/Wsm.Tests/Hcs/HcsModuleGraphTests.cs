using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wsm.Engine.Hcs;
using Wsm.Hcs.Checkpoint;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Json.Sandbox;
using Wsm.Hcs.Layout;
using Wsm.Hcs.Storage;
using Xunit;

namespace Wsm.Tests.Hcs;

/// <summary>
/// Verifies the HCS capability assemblies compose through the plain .NET DI
/// extensions and that each public interface resolves. The test host composes
/// the same graph as <c>Wsm.Engine.Hcs</c>.
/// </summary>
public sealed class HcsModuleGraphTests
{
    [Fact]
    public void Hcs_services_resolve_all_five_interfaces()
    {
        using var provider = TestServices.Build(services => services.AddHcsEngine());

        Assert.NotNull(provider.GetRequiredService<IHcsClient>());
        Assert.NotNull(provider.GetRequiredService<IHcsHostLayout>());
        Assert.NotNull(provider.GetRequiredService<ISandboxVmJsonBuilder>());
        Assert.NotNull(provider.GetRequiredService<ISandboxStorageProvisioner>());
        Assert.NotNull(provider.GetRequiredService<ICheckpointService>());
    }

    [Fact]
    public void Host_layout_defaults_the_sandbox_data_folder_off_programdata()
    {
        using var provider = TestServices.Build(services => services.AddHcsEngine());
        var layout = provider.GetRequiredService<IHcsHostLayout>();

        Assert.Equal(@"C:\ProgramData\Microsoft\Windows\Containers", layout.PlatformContainersFolder);
        Assert.EndsWith(
            Path.Combine("Documents", "WsmContainers"),
            layout.SandboxDataFolder,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ProgramData", layout.SandboxDataFolder, StringComparison.OrdinalIgnoreCase);

        var id = Guid.NewGuid().ToString("D");
        Assert.Equal(
            Path.Combine(layout.SandboxDataFolder, id),
            layout.GetStorageDirectory(id));
    }

    [Fact]
    public void Sandbox_vm_json_builder_emits_expected_document()
    {
        using var provider = TestServices.Build(services => services.AddHcsEngine());
        var builder = provider.GetRequiredService<ISandboxVmJsonBuilder>();
        var definition = new HcsSandboxDefinition
        {
            Id = "11111111-2222-3333-4444-555555555555",
            BaseLayerPath = @"D:\images\base\Files",
            StorageDiskPath = @"E:\userdata\sandbox.vhdx",
            GuestStatePath = @"E:\userdata\sandbox.vmgs",
        };

        var json = builder.Build(definition);

        Assert.Contains("VirtualSmb", json);
        Assert.Contains("RunInSilo", json);
        Assert.Contains("Scsi", json);

        // The supplied storage path must round-trip through the SCSI attachment
        // (JSON escapes backslashes, so assert on the parsed document).
        using var doc = JsonDocument.Parse(json);
        var storagePath = doc.RootElement
            .GetProperty("VirtualMachine")
            .GetProperty("Devices")
            .GetProperty("Scsi")
            .GetProperty("primary")
            .GetProperty("Attachments")
            .GetProperty("0")
            .GetProperty("Path")
            .GetString();
        Assert.Equal(@"E:\userdata\sandbox.vhdx", storagePath);
    }
}
