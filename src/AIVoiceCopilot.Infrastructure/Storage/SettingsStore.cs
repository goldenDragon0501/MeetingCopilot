using System.Text.Json;
using System.Text.Json.Serialization;
using AIVoiceCopilot.Core.Settings;

namespace AIVoiceCopilot.Infrastructure.Storage;

/// <summary>Settings live in %APPDATA%\AIVoiceCopilot\settings.json. API keys are never stored here.</summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AIVoiceCopilot");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load(string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // Corrupt file: keep a copy for inspection and start from defaults.
            File.Copy(path, path + ".bak", overwrite: true);
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
