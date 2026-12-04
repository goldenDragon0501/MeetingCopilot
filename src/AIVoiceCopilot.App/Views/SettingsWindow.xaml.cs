using System.Windows;
using System.Windows.Controls;
using AIVoiceCopilot.App.Services;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.Audio;
using AIVoiceCopilot.Infrastructure.AI;
using AIVoiceCopilot.Infrastructure.Models;
using AIVoiceCopilot.Infrastructure.Security;
using AIVoiceCopilot.App.ViewModels;
using System.IO;

namespace AIVoiceCopilot.App.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SessionController _session;

    private SettingsWindow(AppSettings settings, SessionController session)
    {
        InitializeComponent();
        _settings = settings;
        _session = session;
        DataContext = settings;
        SourceInitialized += (_, _) => NativeMethods.ApplyDarkFrame(this);

        ProviderBox.ItemsSource = Enum.GetValues<AiProviderKind>();
        EnginePriorityBox.ItemsSource = Enum.GetValues<EnginePriority>();
        SpeechProviderBox.ItemsSource = new[] { TranscriptionProviderKind.SherpaOnnx, TranscriptionProviderKind.Whisper, TranscriptionProviderKind.DeepgramFlux };
        ModeBox.ItemsSource = Enum.GetValues<OperatingMode>();
        ModeBox.SelectedItem = settings.Mode;
        ModeBox.SelectionChanged += (_, _) => ShowModeHint();
        ShowModeHint();
        CaptureModeBox.ItemsSource = new[] { CaptureMode.ApplicationLoopback, CaptureMode.DeviceLoopback };
        KeytermsBox.Text = string.Join(", ", settings.Transcription.Keyterms);

        EngineRows.ItemsSource = Rows(ModelCatalog.Engines);
        LlmRows.ItemsSource = Rows(ModelCatalog.LanguageModels);
        SpeechRows.ItemsSource = Rows(ModelCatalog.SpeechModels);
        StreamingRows.ItemsSource = Rows(ModelCatalog.StreamingSpeechModels);
        RefreshModelChoices();

        if (RuntimeCheck.IsVcRuntimeOutdated(out var vc))
        {
            RuntimeWarning.Text = RuntimeCheck.VcRuntimeAdvice(vc);
            RuntimeWarning.Visibility = Visibility.Visible;
        }

        ShowKeyState(ServerKeyState, CredentialNames.AiServer);
        ShowKeyState(DeepgramKeyState, CredentialNames.Deepgram);
        ShowKeyState(CloudKeyState, CredentialNames.CloudAi);
        LoadDevices();
    }

    private void ShowModeHint()
    {
        var mode = ModeBox.SelectedItem is OperatingMode m ? m : OperatingMode.Custom;
        var text = mode switch
        {
            OperatingMode.MaximumSpeed => "Fastest: quickest speech model for your language, fastest local model, short answers.",
            OperatingMode.Balanced => "Recommended: accurate multilingual speech, the default local model, answer length adapted to the question.",
            OperatingMode.MaximumQuality => "Most accurate: best speech model, strongest local model, fuller technical answers (slower).",
            _ => "Custom: your own choices in the other tabs are used as they are.",
        };
        var missing = OperatingModes.MissingModels(mode, ModelStore.IsInstalled);
        if (missing.Count > 0) text += " Download first: " + string.Join(", ", missing.Select(x => x.DisplayName)) + ".";
        ModeHint.Text = text;
    }

    private List<ModelRowViewModel> Rows(IEnumerable<ModelInfo> infos)
    {
        var rows = infos.Select(i => new ModelRowViewModel(i)).ToList();
        foreach (var r in rows) r.Installed += OnModelInstalled;
        return rows;
    }

    private void OnModelInstalled(ModelRowViewModel row)
    {
        // Select a freshly downloaded model if nothing usable is selected yet.
        if (row.Info.Kind == ModelKind.Speech && !ModelStore.Exists(_settings.Transcription.WhisperModelFile))
            _settings.Transcription.WhisperModelFile = row.Info.FileName;
        if (row.Info.Kind == ModelKind.Language && !ModelStore.Exists(_settings.Ai.LocalFastModelFile) && row.Info != ModelCatalog.StrongLlm)
            _settings.Ai.LocalFastModelFile = row.Info.FileName;
        if (row.Info == ModelCatalog.StrongLlm && string.IsNullOrWhiteSpace(_settings.Ai.LocalStrongModelFile))
            _settings.Ai.LocalStrongModelFile = row.Info.FileName;
        RefreshModelChoices();
    }

    private void RefreshModelChoices()
    {
        var ggufs = ModelStore.InstalledFiles(".gguf");
        FastModelBox.ItemsSource = ggufs;
        StrongModelBox.ItemsSource = new[] { string.Empty }.Concat(ggufs).ToList();
        WhisperModelBox.ItemsSource = ModelStore.InstalledFiles(".bin");
        StreamingModelBox.ItemsSource = new[] { "auto" }.Concat(Directory.Exists(ModelStore.SherpaFolder)
            ? Directory.GetDirectories(ModelStore.SherpaFolder).Select(Path.GetFileName).OfType<string>() : Array.Empty<string>()).ToList();
        StreamingModelBox.Text = _settings.Transcription.StreamingModel;
        FastModelBox.Text = _settings.Ai.LocalFastModelFile;
        StrongModelBox.Text = _settings.Ai.LocalStrongModelFile;
        WhisperModelBox.Text = _settings.Transcription.WhisperModelFile;
    }

    private void OnOpenModels(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ModelStore.ModelsFolder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{ModelStore.ModelsFolder}\"") { UseShellExecute = true });
    }

    public static bool Edit(Window owner, AppSettings settings, SessionController session) =>
        new SettingsWindow(settings, session) { Owner = owner }.ShowDialog() == true;

    private static void ShowKeyState(TextBlock target, string name)
    {
        var env = CredentialNames.EnvironmentVariable(name);
        target.Text = CredentialStore.HasStored(name)
            ? "A key is stored in Windows Credential Manager. Leave empty to keep it."
            : Environment.GetEnvironmentVariable(env) is { Length: > 0 }
                ? $"Using the {env} environment variable."
                : "No key configured.";
    }

    private void LoadDevices()
    {
        try
        {
            var apps = AudioDeviceCatalog.CapturableApplications().ToList();
            if (!string.IsNullOrWhiteSpace(_settings.Audio.CustomerProcessName) &&
                apps.All(a => !string.Equals(a.ProcessName, _settings.Audio.CustomerProcessName, StringComparison.OrdinalIgnoreCase)))
                apps.Insert(0, new AudioSourceInfo($"app:{_settings.Audio.CustomerProcessName}", $"{_settings.Audio.CustomerProcessName} (not running)",
                    CaptureMode.ApplicationLoopback, null, _settings.Audio.CustomerProcessName));
            AppBox.ItemsSource = apps;
            AppBox.SelectedItem = apps.FirstOrDefault(a => string.Equals(a.ProcessName, _settings.Audio.CustomerProcessName, StringComparison.OrdinalIgnoreCase));

            var playback = AudioDeviceCatalog.PlaybackDevices();
            PlaybackBox.ItemsSource = playback;
            PlaybackBox.SelectedItem = playback.FirstOrDefault(d => d.Id == (_settings.Audio.CustomerDeviceId ?? "")) ?? playback[0];

            var mics = AudioDeviceCatalog.Microphones();
            MicBox.ItemsSource = mics;
            MicBox.SelectedItem = mics.FirstOrDefault(d => d.Id == (_settings.Audio.MicrophoneDeviceId ?? "")) ?? mics[0];
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not enumerate audio devices: {ex.Message}", "Audio", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRefreshDevices(object sender, RoutedEventArgs e) => LoadDevices();

    private async void OnDeleteAll(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Permanently delete all locally stored sessions?", "Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await _session.DeleteAllStoredSessionsAsync();
        MessageBox.Show(this, "All stored sessions were deleted.", "Privacy");
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (AppBox.SelectedItem is AudioSourceInfo app) _settings.Audio.CustomerProcessName = app.ProcessName;
        if (PlaybackBox.SelectedItem is AudioSourceInfo dev) _settings.Audio.CustomerDeviceId = dev.Id.Length == 0 ? null : dev.Id;
        if (MicBox.SelectedItem is AudioSourceInfo mic) _settings.Audio.MicrophoneDeviceId = mic.Id.Length == 0 ? null : mic.Id;
        _settings.Audio.ChunkMs = Math.Clamp(_settings.Audio.ChunkMs, 10, 100);
        _settings.Transcription.Keyterms = KeytermsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        _settings.Ai.Temperature = Math.Clamp(_settings.Ai.Temperature, 0, 1.5);
        _settings.Ai.LocalFastModelFile = FastModelBox.Text.Trim();
        _settings.Ai.LocalStrongModelFile = StrongModelBox.Text.Trim();
        _settings.Transcription.WhisperModelFile = WhisperModelBox.Text.Trim();
        _settings.Transcription.StreamingModel = string.IsNullOrWhiteSpace(StreamingModelBox.Text) ? "auto" : StreamingModelBox.Text.Trim();
        if (ModeBox.SelectedItem is OperatingMode chosen && chosen != _settings.Mode) OperatingModes.Apply(_settings, chosen);
        var t = _settings.Transcription;
        t.EndpointingMinMs = Math.Clamp(t.EndpointingMinMs, 150, 3000);
        t.EndpointingMaxMs = Math.Clamp(t.EndpointingMaxMs, t.EndpointingMinMs, 5000);
        t.InterimIntervalMs = Math.Clamp(t.InterimIntervalMs, 200, 5000);
        var p = _settings.Prediction;
        p.DebounceMs = Math.Clamp(p.DebounceMs, 0, 3000);
        p.LiveMinWordsMin = Math.Clamp(p.LiveMinWordsMin, 1, 30);
        p.LiveMinWordsMax = Math.Clamp(p.LiveMinWordsMax, p.LiveMinWordsMin, 40);
        p.MinRestartIntervalMs = Math.Clamp(p.MinRestartIntervalMs, 0, 5000);

        foreach (var (_, gesture) in _settings.Hotkeys.All())
        {
            if (!string.IsNullOrWhiteSpace(gesture) && !HotkeyManager.TryParse(gesture, out _, out _))
            {
                MessageBox.Show(this, $"\"{gesture}\" is not a valid shortcut.", "Shortcuts", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        try
        {
            if (ServerKey.Password.Length > 0) CredentialStore.Set(CredentialNames.AiServer, ServerKey.Password);
            if (DeepgramKey.Password.Length > 0) CredentialStore.Set(CredentialNames.Deepgram, DeepgramKey.Password);
            if (CloudKey.Password.Length > 0) CredentialStore.Set(CredentialNames.CloudAi, CloudKey.Password);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not store the key securely: {ex.Message}", "Credentials", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        DialogResult = true;
    }
}
