using System.Text.Json;
using Wsm.Domain.ValueObjects;

namespace Wsm.Persistence;

/// <summary>Small, user-scoped UI preferences (the chosen UI language, the config &amp; data folder and the RDP connector).</summary>
public sealed record UiSettings
{
    /// <summary>The chosen UI culture name (for example <c>zh-Hans</c>), or null for the system default.</summary>
    public string? CultureName { get; init; }

    /// <summary>
    /// The presentation technology used for RDP sessions, or null for the
    /// default (<see cref="RdpConnectorKind.Wpf"/>). The
    /// <c>WSM_RDP_CONNECTOR</c> environment variable overrides it when set.
    /// </summary>
    public RdpConnectorKind? RdpConnector { get; init; }

    /// <summary>
    /// The user-selectable config &amp; data folder, or null for the default
    /// (<see cref="SandboxPersistenceOptions.DefaultConfigDataFolder"/>).
    /// </summary>
    public string? ConfigDataFolder { get; init; }

    /// <summary>
    /// <summary>
    /// The imported container base image layer the process-isolation engine is
    /// built from (a WCOW layer folder, e.g. an imported Windows Server 2022
    /// image), or null to fall back to the Windows Sandbox image.
    /// </summary>
    public string? ContainerBaseImagePath { get; init; }

    /// <summary>
    /// The global application launch list added by the user (offered as
    /// quick-launch buttons for every sandbox, on top of the built-in defaults
    /// and each sandbox's own additions).
    /// </summary>
    public IReadOnlyList<RailApp> QuickLaunchApps { get; init; } = Array.Empty<RailApp>();

    /// <summary>An empty settings instance (system defaults).</summary>
    public static UiSettings Default { get; } = new();

    /// <summary>
    /// Returns <see cref="ConfigDataFolder"/>, or the default
    /// (<c>%USERPROFILE%\Documents\WsmContainers</c>) when unset.
    /// </summary>
    public string ResolveConfigDataFolder() =>
        string.IsNullOrWhiteSpace(ConfigDataFolder)
            ? SandboxPersistenceOptions.DefaultConfigDataFolder
            : ConfigDataFolder;
}

/// <summary>
/// Loads/saves the UI settings file (<c>ui-settings.json</c>) under
/// <c>%LOCALAPPDATA%\WindowsSandboxManager</c>.
/// <para>
/// This is deliberately static: the WinUI host must apply the persisted culture
/// at process start, <b>before</b> any window or resource lookup and before the
/// service provider exists. All failures are swallowed and fall back to defaults.
/// </para>
/// </summary>
public static class UiSettingsStore
{
    /// <summary>The default settings file path under <c>%LOCALAPPDATA%</c>.</summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WindowsSandboxManager",
        "ui-settings.json");

    /// <summary>Loads the settings, returning <see cref="UiSettings.Default"/> on any failure.</summary>
    public static UiSettings Load(string? path = null)
    {
        try
        {
            var actual = path ?? DefaultPath;
            if (!File.Exists(actual))
            {
                return UiSettings.Default;
            }

            var json = File.ReadAllText(actual);
            var settings = JsonSerializer.Deserialize(json, PersistenceJsonContext.Default.UiSettings);
            // Older settings files do not have every property (QuickLaunchApps was
            // added later). The source-generated deserializer leaves a missing
            // reference-type property null instead of keeping the initializer, so
            // normalize the collections before callers enumerate them.
            return settings is null
                ? UiSettings.Default
                : settings with { QuickLaunchApps = settings.QuickLaunchApps ?? Array.Empty<RailApp>() };
        }
        catch (IOException)
        {
            return UiSettings.Default;
        }
        catch (JsonException)
        {
            return UiSettings.Default;
        }
        catch (UnauthorizedAccessException)
        {
            return UiSettings.Default;
        }
    }

    /// <summary>Persists the settings, creating the containing folder when needed.</summary>
    public static void Save(UiSettings settings, string? path = null)
    {
        var actual = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(actual);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(actual, JsonSerializer.Serialize(settings, PersistenceJsonContext.Default.UiSettings));
    }
}
