using System.Windows;
using System.Windows.Controls;
using AIVoiceCopilot.App.Services;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.Audio;
using AIVoiceCopilot.Infrastructure.Security;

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
        SttBox.ItemsSource = Enum.GetValues<TranscriptionProviderKind>();
        CaptureModeBox.ItemsSource = new[] { CaptureMode.ApplicationLoopback, CaptureMode.DeviceLoopback };
        FastEffortBox.ItemsSource = StrongEffortBox.ItemsSource = new[] { "low", "medium", "high" };
        KeytermsBox.Text = string.Join(", ", settings.Transcription.Keyterms);

        ShowKeyState(AnthropicKeyState, CredentialNames.Anthropic);
        ShowKeyState(OpenAiKeyState, CredentialNames.OpenAI);
        ShowKeyState(DeepgramKeyState, CredentialNames.Deepgram);
        LoadDevices();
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
            if (AnthropicKey.Password.Length > 0) CredentialStore.Set(CredentialNames.Anthropic, AnthropicKey.Password);
            if (OpenAiKey.Password.Length > 0) CredentialStore.Set(CredentialNames.OpenAI, OpenAiKey.Password);
            if (DeepgramKey.Password.Length > 0) CredentialStore.Set(CredentialNames.Deepgram, DeepgramKey.Password);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not store the key securely: {ex.Message}", "Credentials", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        DialogResult = true;
    }
}
