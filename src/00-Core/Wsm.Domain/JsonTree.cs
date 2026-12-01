using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wsm.Domain;

/// <summary>
/// Serializes the small <c>Dictionary&lt;string, object?&gt;</c> trees the HCS
/// document builders assemble without reflection-based
/// <see cref="JsonSerializer"/> metadata. Native AOT cannot generate converters
/// for arbitrary <c>object</c> graphs, and the HCS schema only needs maps,
/// arrays and JSON primitives.
/// </summary>
public static class JsonTree
{
    /// <summary>Serializes a map/array/primitive tree to compact (or indented) JSON.</summary>
    public static string Serialize(object? value, bool indented = false)
    {
        var node = ToNode(value);
        return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = indented }) ?? "null";
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        JsonNode node => node,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        byte number => JsonValue.Create(number),
        sbyte number => JsonValue.Create(number),
        short number => JsonValue.Create(number),
        ushort number => JsonValue.Create(number),
        int number => JsonValue.Create(number),
        uint number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        ulong number => JsonValue.Create(number),
        float number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        IDictionary<string, object?> map => new JsonObject(
            map.Select(pair => KeyValuePair.Create(pair.Key, ToNode(pair.Value)))),
        IEnumerable<object?> items => new JsonArray(items.Select(ToNode).ToArray()),
        IEnumerable items => new JsonArray(items.Cast<object?>().Select(ToNode).ToArray()),
        _ => throw new NotSupportedException(
            $"JSON tree values must be maps, arrays or primitives; '{value.GetType()}' is not supported."),
    };
}
