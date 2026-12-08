using System.Windows;
using System.Windows.Threading;
using AIVoiceCopilot.App.Services;
using AIVoiceCopilot.App.ViewModels;
using AIVoiceCopilot.App.Views;
using AIVoiceCopilot.Infrastructure.Storage;

namespace AIVoiceCopilot.App;

public partial class App : Application
{
    private SessionController? _controller;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();

        if (!await PrepareBuiltInModelsAsync()) { Shutdown(1); return; }
        Start(e);
    }

    /// <summary>
    /// Standalone executable: unpack the built-in engines and models on first launch (with a progress window), then use
    /// them. Development builds carry no payload and use the models folder as before.
    /// </summary>
    private async Task<bool> PrepareBuiltInModelsAsync()
    {
        Infrastructure.Models.PayloadIndex? index;
        try { index = Infrastructure.Models.EmbeddedPayload.ReadIndex(Environment.ProcessPath); }
        catch (Exception ex) { MessageBox.Show("The built-in models could not be read: " + ex.Message, "AIVoice Copilot"); return false; }
        if (index is null) return true;

        if (!Infrastructure.Models.EmbeddedPayload.IsExtracted(index))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown; // the progress window must not end the app when it closes
            var progressWindow = new FirstLaunchWindow(index.TotalBytes);
            progressWindow.Show();
            var progress = new Progress<double>(progressWindow.Report);
            try
            {
                await Task.Run(() => Infrastructure.Models.EmbeddedPayload.Extract(Environment.ProcessPath!, index, progress));
            }
            catch (Exception ex)
            {
                progressWindow.Close();
                MessageBox.Show(ex.Message, "AIVoice Copilot", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            progressWindow.Close();
        }
        Infrastructure.Models.EmbeddedPayload.Use(index);
        return true;
    }

    private void Start(StartupEventArgs e)
    {
        // --selftest-speech <wav> <output.txt>: transcribes a 16 kHz mono WAV with the local Whisper model and exits.
        // Verifies the packaged speech engine without opening a window or touching audio devices.
        var speechTest = Array.FindIndex(e.Args, a => a.Equals("--selftest-speech", StringComparison.OrdinalIgnoreCase));
        if (speechTest >= 0 && speechTest + 2 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Services.SpeechSelfTest.RunAsync(e.Args[speechTest + 1], e.Args[speechTest + 2]).ContinueWith(_ => Dispatcher.Invoke(Shutdown));
            return;
        }

        var snapshotIndex = Array.FindIndex(e.Args, a => a.Equals("--snapshot", StringComparison.OrdinalIgnoreCase));
        var snapshotDir = snapshotIndex >= 0 && snapshotIndex + 1 < e.Args.Length ? e.Args[snapshotIndex + 1] : null;
        var benchCallMode = e.Args.Any(a => a.Equals("--bench-callmode", StringComparison.OrdinalIgnoreCase));

        // Snapshot and benchmark modes never touch the user's saved settings.
        var settings = snapshotDir is null && !benchCallMode ? SettingsStore.Load() : new Core.Settings.AppSettings();
        _controller = new SessionController(settings);
        var vm = new MainViewModel(_controller);
        var window = new MainWindow { DataContext = vm };
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose; // after the first-launch progress window (OnExplicitShutdown meanwhile)

        if (snapshotDir is not null)
        {
            // Off-screen, non-activating, no global hotkeys: verification must not disturb the desktop.
            window.RegisterGlobalHotkeys = false;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -6000;
            window.Top = 0;
            window.Width = e.Args.Contains("--small") ? 1280 : 1600;
            window.Height = e.Args.Contains("--small") ? 760 : 900;
            window.Show();
            _ = new SnapshotRunner(window, vm, _controller, snapshotDir).RunAsync();
            return;
        }

        if (benchCallMode)
        {
            // Developer benchmark of the call modes: on screen (video thumbnails need a visible window), not activated,
            // no global hotkeys; the saved settings are not used.
            window.RegisterGlobalHotkeys = false;
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = 700;
            window.Top = 40;
            window.Width = 1280;
            window.Height = 760;
            window.Show();
            _ = new Services.CallModeBenchRunner(window, vm, _controller, e.Args).RunAsync();
            return;
        }

        window.Show();

        // --demo starts the offline simulation immediately.
        if (e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase))
            _ = vm.StartSimulationAsync();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_controller is not null) await _controller.DisposeAsync();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "AIVoice Copilot", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
