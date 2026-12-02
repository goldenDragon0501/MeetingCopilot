using System.Windows;
using AIVoiceCopilot.App.Services;

namespace AIVoiceCopilot.App.Views;

public partial class ConsentDialog : Window
{
    private readonly bool _micRequired;

    private ConsentDialog(bool micRequired)
    {
        InitializeComponent();
        _micRequired = micRequired;
        MicBox.Visibility = micRequired ? Visibility.Visible : Visibility.Collapsed;
        SourceInitialized += (_, _) => NativeMethods.ApplyDarkFrame(this);
    }

    /// <summary>Shows the consent dialog; returns true only when the user explicitly confirms.</summary>
    public static bool Ask(Window owner, bool microphoneEnabled)
    {
        var dlg = new ConsentDialog(microphoneEnabled) { Owner = owner };
        return dlg.ShowDialog() == true;
    }

    private void OnChanged(object sender, RoutedEventArgs e) =>
        StartButton.IsEnabled = ConsentBox.IsChecked == true && (!_micRequired || MicBox.IsChecked == true);

    private void OnStart(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
