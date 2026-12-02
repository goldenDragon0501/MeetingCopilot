using System.Windows;
using AIVoiceCopilot.App.Services;
using AIVoiceCopilot.Infrastructure.Windows;

namespace AIVoiceCopilot.App.Views;

public partial class WindowPickerDialog : Window
{
    private WindowPickerDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => NativeMethods.ApplyDarkFrame(this);
        Refresh();
    }

    public static MeetingWindow? Pick(Window owner)
    {
        var dlg = new WindowPickerDialog { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.List.SelectedItem as MeetingWindow : null;
    }

    private void Refresh()
    {
        var windows = MeetingWindows.Enumerate(meetingAppsOnly: AllWindows.IsChecked != true);
        List.ItemsSource = windows;
        Empty.Visibility = windows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (windows.Count > 0) List.SelectedIndex = 0;
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is MeetingWindow) DialogResult = true;
    }
}
