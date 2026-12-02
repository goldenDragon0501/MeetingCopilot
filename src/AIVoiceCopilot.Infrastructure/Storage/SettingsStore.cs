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
    /// Version 3 (0.3.0):
    /// <list type="bullet">
    /// <item>lower timing defaults (a value moves to the new default only when it still equals the old default, so
    /// timings changed on purpose are kept);</item>
    /// <item>the fixed live-draft refresh interval is replaced by semantic restarts; a custom end-of-utterance silence
    /// becomes the upper bound of the adaptive range;</item>
    /// <item>the transcript shows the customer only (the user's own speech is used for context, never shown).</item>
    /// </list>
    /// </summary>
    internal static void Migrate(JsonObject root)
    {
        var version = root["SchemaVersion"]?.GetValue<int>() ?? 1;
        if (version >= AppSettings.CurrentSchemaVersion) return;
        if (version < 2)
        {
            if (root["Ai"] is JsonObject ai) ai["Provider"] = nameof(Core.AI.AiProviderKind.LocalEngine);
            if (root["Transcription"] is JsonObject stt) stt["Provider"] = nameof(Core.Transcription.TranscriptionProviderKind.Whisper);
        }
        if (version < 3)
        {
            if (root["Prediction"] is JsonObject p)
            {
                Retune(p, "MinWords", 4, 3);
                Retune(p, "DebounceMs", 250, 100);
                Retune(p, "MinRestartIntervalMs", 400, 150);
                p.Remove("LiveMinWords");
                p.Remove("LiveRefreshIntervalMs");
            }
            if (root["Transcription"] is JsonObject t)
            {
                if (t["EndpointingMs"] is JsonValue e && e.TryGetValue<int>(out var endpointing) && endpointing != 650)
                {
                    t["EndpointingMaxMs"] = endpointing;
                    t["EndpointingMinMs"] = Math.Min(300, endpointing);
                }
                t.Remove("EndpointingMs");
                // True streaming becomes the default; the Whisper fallback is used until a streaming model is installed.
                if (t["Provider"]?.GetValue<string>() == nameof(Core.Transcription.TranscriptionProviderKind.Whisper))
                    t["Provider"] = nameof(Core.Transcription.TranscriptionProviderKind.SherpaOnnx);
                Retune(t, "InterimIntervalMs", 700, 450);
            }
            if (root["Ui"] is JsonObject ui) ui["ShowUserSpeechInTranscript"] = false;
        }
        if (version < 4)
        {
            // 0.4 operating modes: existing settings are kept exactly as they are (Custom) until a mode is chosen.
            root["Mode"] = nameof(Core.Settings.OperatingMode.Custom);
        }
        root["SchemaVersion"] = AppSettings.CurrentSchemaVersion;
    }

    private static void Retune(JsonObject section, string name, int oldDefault, int newDefault)
    {
        if (section[name] is JsonValue v && v.TryGetValue<int>(out var current) && current == oldDefault)
            section[name] = newDefault;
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
