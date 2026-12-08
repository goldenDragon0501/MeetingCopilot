using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AIVoiceCopilot.App.Views;

/// <summary>
/// Shown once, on the first launch of the standalone executable, while the built-in AI models are unpacked
/// (<see cref="Infrastructure.Models.EmbeddedPayload"/>). No choices, no setup: it closes by itself.
/// </summary>
public sealed class FirstLaunchWindow : Window
{
    private readonly ProgressBar _bar = new() { Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 18, 0, 10) };
    private readonly TextBlock _detail = new() { FontSize = 13 };

    public FirstLaunchWindow(long totalBytes)
    {
        Title = "AIVoice Copilot";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = (Brush)Application.Current.FindResource("BgBrush");
        var text = new SolidColorBrush((Color)Application.Current.FindResource("TextColor"));
        var text2 = new SolidColorBrush((Color)Application.Current.FindResource("Text2Color"));
        _bar.Foreground = new SolidColorBrush((Color)Application.Current.FindResource("AccentColor"));
        _bar.Background = new SolidColorBrush((Color)Application.Current.FindResource("Panel2Color"));
        _bar.BorderThickness = new Thickness(0);
        _detail.Foreground = text2;
        Content = new StackPanel
        {
            Margin = new Thickness(28, 24, 28, 24),
            Children =
            {
                new TextBlock { Text = "Preparing AIVoice Copilot", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = text },
                new TextBlock
                {
                    Text = $"First launch only: unpacking the built-in speech and language models ({totalBytes / 1e9:0.0} GB). " +
                           "Everything runs on this computer; nothing is downloaded.",
                    TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = text2, Margin = new Thickness(0, 8, 0, 0),
                },
                _bar,
                _detail,
            },
        };
        Report(0);
    }

    public void Report(double fraction)
    {
        _bar.Value = fraction;
        _detail.Text = $"{fraction:P0}";
    }
}
