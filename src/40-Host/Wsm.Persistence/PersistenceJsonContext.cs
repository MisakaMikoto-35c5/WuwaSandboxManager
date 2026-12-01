using System.Text.Json.Serialization;

namespace Wsm.Persistence;

/// <summary>
/// Source-generated JSON metadata for the on-disk formats. Native AOT has no
/// reflection-based serializer, so every persisted document type is listed here.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SandboxManifest))]
[JsonSerializable(typeof(UiSettings))]
internal sealed partial class PersistenceJsonContext : JsonSerializerContext
{
}
