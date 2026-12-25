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
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(BouncerSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}

/// <summary>Where the settings file is read from and written to.</summary>
public enum SettingsLocation
{
    /// <summary>%APPDATA%\WindowBouncer\settings.json: one profile shared by every copy of the exe.</summary>
    UserProfile = 0,

    /// <summary>settings.json next to the executable, so a copied folder stays self-contained.</summary>
    Portable = 1,
}

/// <summary>
/// Loads and stores <see cref="BouncerSettings"/>.
/// <para>
/// Portable mode: when <c>settings.json</c> exists in the directory of the executable, that file is
/// used instead of the user profile, so the tool can be carried on a stick together with its
/// configuration. The choice is made once per process, so the file in use can never change while
/// the tool is running.
/// </para>
/// </summary>
public static class SettingsStore
{
    /// <summary>File name looked for next to the executable, and used inside the profile folder.</summary>
    public const string FileName = "settings.json";

    private static readonly Lazy<ResolvedSettings> Resolved = new(Resolve, isThreadSafe: true);

    public static SettingsLocation Location => Resolved.Value.Location;

    public static bool IsPortable => Location == SettingsLocation.Portable;

    public static string FilePath => Resolved.Value.Path;

    public static string DirectoryPath
    {
        get
        {
            string? directory = Path.GetDirectoryName(FilePath);
            return string.IsNullOrEmpty(directory) ? AppContext.BaseDirectory : directory;
        }
    }

    public static BouncerSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new BouncerSettings();
            }

            string json = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                // An empty file is the simplest way to switch a folder into portable mode.
                return new BouncerSettings();
            }

            BouncerSettings? loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.BouncerSettings);
            if (loaded is null || loaded.Version < 3)
            {
                // Written by an older build with different defaults; start over.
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
            Directory.CreateDirectory(DirectoryPath);
            string json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.BouncerSettings);
            File.WriteAllText(FilePath, json);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static ResolvedSettings Resolve()
    {
        string portable = Path.Combine(AppContext.BaseDirectory, FileName);
        if (File.Exists(portable))
        {
            return new ResolvedSettings(SettingsLocation.Portable, portable);
        }

        string profile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WindowBouncer",
            FileName);
        return new ResolvedSettings(SettingsLocation.UserProfile, profile);
    }

    private readonly record struct ResolvedSettings(SettingsLocation Location, string Path);
}
