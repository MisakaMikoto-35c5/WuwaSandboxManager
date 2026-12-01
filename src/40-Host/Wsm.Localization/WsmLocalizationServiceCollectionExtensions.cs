using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Localization;

namespace Wsm.Localization;

/// <summary>
/// Registers the application's non-UI localization resource. Texts live in
/// embedded JSON files under <c>Localization/&lt;Resource&gt;/&lt;culture&gt;.json</c>
/// and are served through the standard
/// <see cref="IStringLocalizer{T}"/> contract, so callers do not depend on a
/// specific localization framework.
/// </summary>
public static class WsmLocalizationServiceCollectionExtensions
{
    public static IServiceCollection AddWsmLocalization(this IServiceCollection services)
    {
        services.TryAddSingleton(typeof(IStringLocalizer<>), typeof(JsonStringLocalizer<>));
        return services;
    }
}

/// <summary>
/// Minimal <see cref="IStringLocalizer{TResource}"/> over embedded JSON
/// resources. The resource name is the resource type name without the
/// <c>Resource</c> suffix (e.g. <c>WindowsSandboxManagerResource</c> reads
/// <c>Wsm.Localization.Localization.WindowsSandboxManager.&lt;culture&gt;.json</c>).
/// Lookup is performed per call against the current UI culture, with parent
/// cultures and <c>en</c> as fallbacks.
/// </summary>
internal sealed class JsonStringLocalizer<TResource> : IStringLocalizer<TResource>
{
    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string ResourceName = ResolveResourceName(typeof(TResource));
    private static readonly Assembly ResourceAssembly = typeof(TResource).Assembly;

    public LocalizedString this[string name]
    {
        get
        {
            var value = FindText(name);
            return value is null
                ? new LocalizedString(name, name, resourceNotFound: true, searchedLocation: ResourceName)
                : new LocalizedString(name, value);
        }
    }

    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            var value = FindText(name);
            if (value is null)
            {
                return new LocalizedString(name, name, resourceNotFound: true, searchedLocation: ResourceName);
            }

            return new LocalizedString(name, string.Format(CultureInfo.CurrentUICulture, value, arguments));
        }
    }

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
    {
        var texts = Load(CultureInfo.CurrentUICulture.Name);
        return texts.Select(pair => new LocalizedString(pair.Key, pair.Value));
    }

    private static string? FindText(string name)
    {
        foreach (var culture in CultureCandidates(CultureInfo.CurrentUICulture))
        {
            if (Load(culture).TryGetValue(name, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static IEnumerable<string> CultureCandidates(CultureInfo culture)
    {
        for (var current = culture; !string.IsNullOrEmpty(current.Name); current = current.Parent)
        {
            yield return current.Name;
        }

        yield return "en";
    }

    private static IReadOnlyDictionary<string, string> Load(string culture)
        => Cache.GetOrAdd(culture, static name => ReadResource(name));

    private static IReadOnlyDictionary<string, string> ReadResource(string culture)
    {
        var resource = $"{ResourceAssembly.GetName().Name}.Localization.{ResourceName}.{culture}.json";
        using var stream = ResourceAssembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        using var document = JsonDocument.Parse(stream);
        if (!document.RootElement.TryGetProperty("texts", out var texts) ||
            texts.ValueKind != JsonValueKind.Object)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in texts.EnumerateObject())
        {
            if (text.Value.ValueKind == JsonValueKind.String)
            {
                values[text.Name] = text.Value.GetString() ?? string.Empty;
            }
        }

        return values;
    }

    private static string ResolveResourceName(Type type)
    {
        const string suffix = "Resource";
        return type.Name.EndsWith(suffix, StringComparison.Ordinal)
            ? type.Name[..^suffix.Length]
            : type.Name;
    }
}
