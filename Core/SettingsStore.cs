using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowBouncer.Core;

/// <summary>
/// Source-generated JSON serializer context (required for Native AOT: no reflection based
/// serialization is available at run time).
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BouncerSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}

/// <summary>Loads and stores <see cref="BouncerSettings"/> in %APPDATA%\WindowBouncer\settings.json.</summary>
public static class SettingsStore
{
    public static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowBouncer");

    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    public static BouncerSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new BouncerSettings();
            }

            string json = File.ReadAllText(FilePath);
            BouncerSettings? loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.BouncerSettings);
            if (loaded is null || loaded.Version < 2)
            {
                // Older files describe a collision model that turned out to be unusable; start over.
                return new BouncerSettings();
            }

            return loaded.Sanitized();
        }
        catch (Exception)
        {
            // A corrupt or unreadable file must never stop the tool from starting.
            return new BouncerSettings();
        }
    }

    public static bool Save(BouncerSettings settings)
    {
        try
        {
            System.IO.Directory.CreateDirectory(DirectoryPath);
            string json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.BouncerSettings);
            File.WriteAllText(FilePath, json);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
