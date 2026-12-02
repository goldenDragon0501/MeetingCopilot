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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();

        var snapshotIndex = Array.FindIndex(e.Args, a => a.Equals("--snapshot", StringComparison.OrdinalIgnoreCase));
        var snapshotDir = snapshotIndex >= 0 && snapshotIndex + 1 < e.Args.Length ? e.Args[snapshotIndex + 1] : null;

        // Snapshot mode never touches the user's saved settings.
        var settings = snapshotDir is null ? SettingsStore.Load() : new Core.Settings.AppSettings();
        _controller = new SessionController(settings);
        var vm = new MainViewModel(_controller);
        var window = new MainWindow { DataContext = vm };
        MainWindow = window;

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
