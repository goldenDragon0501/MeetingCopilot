using System.Text.Json;
using System.Text.Json.Nodes;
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
            {
                var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (node is null) return new AppSettings();
                Migrate(node);
                return node.Deserialize<AppSettings>(Options) ?? new AppSettings();
            }
        }
        catch (JsonException)
        {
            // Corrupt file: keep a copy for inspection and start from defaults.
            File.Copy(path, path + ".bak", overwrite: true);
        }
        return new AppSettings();
    }

    /// <summary>
    /// Version 1 used cloud providers (Deepgram, Anthropic, OpenAI). Version 2 runs open models only: speech moves
    /// to local Whisper and answers to the built-in local engine. Other preferences are kept.
    /// </summary>
    internal static void Migrate(JsonObject root)
    {
        var version = root["SchemaVersion"]?.GetValue<int>() ?? 1;
        if (version >= AppSettings.CurrentSchemaVersion) return;
        if (root["Ai"] is JsonObject ai) ai["Provider"] = nameof(Core.AI.AiProviderKind.LocalEngine);
        if (root["Transcription"] is JsonObject stt) stt["Provider"] = nameof(Core.Transcription.TranscriptionProviderKind.Whisper);
        if (root["Ui"] is JsonObject ui) ui["ShowUserSpeechInTranscript"] = true;
        root["SchemaVersion"] = AppSettings.CurrentSchemaVersion;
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
