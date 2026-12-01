using System.Text.Json.Serialization;

namespace Wsm.Connection.RdpHost;

/// <summary>
/// Source-generated metadata for the out-of-process connector request. The
/// WinUI 3 connector is published as Native AOT, so reflection-based JSON is not
/// available.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RdpSessionRequest))]
internal sealed partial class RdpHostJsonContext : JsonSerializerContext
{
}
