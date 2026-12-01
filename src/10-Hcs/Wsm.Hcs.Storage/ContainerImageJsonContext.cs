using System.Text.Json.Serialization;

namespace Wsm.Hcs.Storage;

/// <summary>Source-generated metadata for the layer's <c>wsm-image.json</c> descriptor.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ContainerImageMetadata))]
internal sealed partial class ContainerImageJsonContext : JsonSerializerContext
{
}
