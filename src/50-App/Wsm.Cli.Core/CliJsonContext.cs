using System.Text.Json.Serialization;
using Wsm.Application;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;

namespace Wsm.Cli;

/// <summary>
/// Source-generated JSON metadata for the CLI's diagnostic output. Native AOT
/// cannot fall back to reflection, so every shape <c>wsm list/show/env</c> emits
/// is listed here.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SandboxInstanceDto))]
[JsonSerializable(typeof(IReadOnlyList<SandboxInstanceDto>))]
[JsonSerializable(typeof(IReadOnlyList<Guid>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(SandboxCheckpoint))]
[JsonSerializable(typeof(IReadOnlyList<SandboxCheckpoint>))]
[JsonSerializable(typeof(SandboxEngineCapabilities))]
internal sealed partial class CliJsonContext : JsonSerializerContext
{
}
