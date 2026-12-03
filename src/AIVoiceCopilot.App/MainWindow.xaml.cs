using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AIVoiceCopilot.App.Controls;
using AIVoiceCopilot.App.Services;
using AIVoiceCopilot.App.ViewModels;
using AIVoiceCopilot.App.Views;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Infrastructure.Storage;
using AIVoiceCopilot.Infrastructure.Windows;

namespace AIVoiceCopilot.App;

public partial class MainWindow : Window
{
    private HotkeyManager? _hotkeys;
    private readonly DispatcherTimer _meterTimer;
    private ScrollViewer? _transcriptScroll;
    private (GridLength Left, GridLength Right)? _beforeExpand;
    private bool _videosSwapped;
    private IntPtr _linkedWindow;

    private static readonly Brush SpeakingBrush = (Brush)Application.Current.FindResource("ActiveBorderBrush");
    private static readonly Brush IdleBorder = (Brush)Application.Current.FindResource("BorderBrush");

    public MainWindow()
    {
        InitializeComponent();

        // Fit the default 1600x900 design size into smaller screens (e.g. 1280x800 laptops / VPS sessions).
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Width, work.Width * 0.96);
        Height = Math.Min(Height, work.Height * 0.96);
        MinWidth = Math.Min(MinWidth, work.Width);
        MinHeight = Math.Min(MinHeight, work.Height);

        foreach (var preset in DwmVideoSurface.CropPresets)
        {
            ClientCrop.Items.Add(preset);
            MyCrop.Items.Add(preset);
        }
        ClientCrop.SelectedIndex = 0;
        MyCrop.SelectedIndex = 0;

        // ~30 fps meters; rendering a few rectangles costs well under 1% CPU.
        _meterTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, OnMeterTick, Dispatcher);
        Loaded += OnLoaded;
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private MainViewModel Vm => (MainViewModel)DataContext;

    /// <summary>False in automated snapshot mode so the user's keys are never captured.</summary>
    public bool RegisterGlobalHotkeys { get; set; } = true;

    /// <summary>Overrides the work-area clamp applied in the constructor (snapshot mode renders the design size).</summary>
    public void ForceSize(double width, double height)
    {
        MinWidth = MinHeight = 0;
        Width = width;
        Height = height;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NativeMethods.ApplyDarkFrame(this);
        Vm.LayoutChanged += ApplyLayout;
        Vm.CallModeChanged += _ => ApplyCallMode();
        ApplyCallMode();
        Vm.TranscriptAppended += ScrollTranscriptIfAtBottom;
        Vm.PropertyChanged += OnVmPropertyChanged;
        Vm.ConfirmConsent = () => ConsentDialog.Ask(this, Vm.Settings.Audio.CaptureMicrophone);
        Vm.Layout = Vm.Settings.Ui.Layout;
        ApplyLayout(Vm.Layout);
        RegisterHotkeys();
        ApplyMeterTimer();
        _transcriptScroll = FindChild<ScrollViewer>(TranscriptList);
        if (_transcriptScroll is not null) _transcriptScroll.ScrollChanged += OnTranscriptScrolled;
        MyPanel.SizeChanged += (_, _) => SizeMyVideo();
        LiveTextBlock.SizeChanged += (_, _) => LiveScroll.ScrollToEnd(); // the newest words of the live draft stay in view
        ApplyLiveDraftVisibility();
        SizeMyVideo();

        // Text size: Ctrl + / Ctrl − / Ctrl 0 and Ctrl + mouse wheel.
        InputBindings.Add(new System.Windows.Input.KeyBinding(Vm.ZoomInCommand, System.Windows.Input.Key.OemPlus, System.Windows.Input.ModifierKeys.Control));
        InputBindings.Add(new System.Windows.Input.KeyBinding(Vm.ZoomInCommand, System.Windows.Input.Key.Add, System.Windows.Input.ModifierKeys.Control));
        InputBindings.Add(new System.Windows.Input.KeyBinding(Vm.ZoomOutCommand, System.Windows.Input.Key.OemMinus, System.Windows.Input.ModifierKeys.Control));
        InputBindings.Add(new System.Windows.Input.KeyBinding(Vm.ZoomOutCommand, System.Windows.Input.Key.Subtract, System.Windows.Input.ModifierKeys.Control));
        InputBindings.Add(new System.Windows.Input.KeyBinding(Vm.ZoomResetCommand, System.Windows.Input.Key.D0, System.Windows.Input.ModifierKeys.Control));
        PreviewMouseWheel += (_, args) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control) return;
            (args.Delta > 0 ? Vm.ZoomInCommand : Vm.ZoomOutCommand).Execute(null);
            args.Handled = true;
        };
    }

    /// <summary>The live draft takes the top half of the AI area; hidden, the final response uses all of it.</summary>
    private void ApplyLiveDraftVisibility()
    {
        var show = Vm.ShowLiveDraft;
        LiveArea.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LiveRow.Height = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        LiveGapRow.Height = new GridLength(show ? 10 : 0);
    }

    // ------------------------------------------------------------------ hotkeys

    private void RegisterHotkeys()
    {
        if (!RegisterGlobalHotkeys) return;
        _hotkeys?.Dispose();
        _hotkeys = new HotkeyManager(this);
        _hotkeys.Pressed += command => Vm.Send(command);
        var conflicts = _hotkeys.RegisterAll(Vm.Settings.Hotkeys.All());
        Vm.HotkeyWarning = conflicts.Count == 0 ? null
            : "Some shortcuts could not be registered: " + string.Join("; ", conflicts) + ". Change them in Settings → Shortcuts.";
    }

    // ------------------------------------------------------------------ meters

    private void OnMeterTick(object? sender, EventArgs e)
    {
        var customer = Vm.Session.CustomerLevel;
        var mic = Vm.Session.MicLevel;
        ClientLevel.SetLevel(_videosSwapped ? mic : customer);
        MicLevel.SetLevel(_videosSwapped ? customer : mic);
        ClientFrame.BorderBrush = ClientLevel.IsSpeaking ? SpeakingBrush : IdleBorder;
        MyFrame.BorderBrush = MicLevel.IsSpeaking ? SpeakingBrush : IdleBorder;
        if (Vm.ShowWaveform && Vm.IsSessionActive) Wave.Push(customer);

        ClientPlaceholder.Visibility = ClientSurface.IsActive ? Visibility.Collapsed : Visibility.Visible;
        MyPlaceholder.Visibility = MySurface.IsActive ? Visibility.Collapsed : Visibility.Visible;
    }

    // ------------------------------------------------------------------ layout

    private void ApplyLayout(string layout)
    {
        var (l, c, r) = layout switch
        {
            "Focus AI" => (24, 52, 24),
            "Video focus" => (40, 35, 25),
            "Transcript focus" => (25, 37, 38),
            _ => (30, 40, 30),
        };
        LeftCol.Width = new GridLength(l, GridUnitType.Star);
        CenterCol.Width = new GridLength(c, GridUnitType.Star);
        RightCol.Width = new GridLength(r, GridUnitType.Star);
        _beforeExpand = null;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ResponseExpanded)) ToggleResponseExpanded(Vm.ResponseExpanded);
        else if (e.PropertyName == nameof(MainViewModel.ShowLiveDraft)) ApplyLiveDraftVisibility();
        else if (e.PropertyName == nameof(MainViewModel.IsSessionActive)) ApplyMeterTimer();
    }

    /// <summary>
    /// The 30 fps meters run only during a session. Idle, one final tick clears them. (0.4 ran them forever; with
    /// software rendering on a machine without GPU every tick costs CPU that the answer model needs.)
    /// </summary>
    private void ApplyMeterTimer()
    {
        if (Vm.IsSessionActive) { _meterTimer.Start(); return; }
        _meterTimer.Stop();
        OnMeterTick(null, EventArgs.Empty);
    }

    /// <summary>Expanded: the AI response takes the full body width; video and transcript collapse.</summary>
    private void ToggleResponseExpanded(bool expanded)
    {
        if (expanded)
        {
            _beforeExpand = (LeftCol.Width, RightCol.Width);
            LeftCol.Width = new GridLength(0);
            RightCol.Width = new GridLength(0);
            LeftSplitCol.Width = RightSplitCol.Width = new GridLength(0);
            VideoColumn.Visibility = TranscriptPanel.Visibility = Visibility.Collapsed;
        }
        else if (_beforeExpand is { } saved)
        {
            LeftCol.Width = saved.Left;
            RightCol.Width = saved.Right;
            LeftSplitCol.Width = RightSplitCol.Width = new GridLength(12);
            VideoColumn.Visibility = TranscriptPanel.Visibility = Visibility.Visible;
        }
    }

    private enum PanelState { Normal, Expanded, Minimized }
    private PanelState _clientState, _myState;

    private void OnExpandClient(object s, RoutedEventArgs e) => SetVideoStates(_clientState == PanelState.Expanded ? PanelState.Normal : PanelState.Expanded, PanelState.Normal);
    private void OnMinimizeClient(object s, RoutedEventArgs e) => SetVideoStates(_clientState == PanelState.Minimized ? PanelState.Normal : PanelState.Minimized, PanelState.Normal);
    private void OnExpandMine(object s, RoutedEventArgs e) => SetVideoStates(PanelState.Normal, _myState == PanelState.Expanded ? PanelState.Normal : PanelState.Expanded);
    private void OnMinimizeMine(object s, RoutedEventArgs e) => SetVideoStates(PanelState.Normal, _myState == PanelState.Minimized ? PanelState.Normal : PanelState.Minimized);

    private void SetVideoStates(PanelState client, PanelState mine)
    {
        _clientState = client;
        _myState = mine;
        // Customer video fills the column; your own video is a compact card (half size) with the follow-up
        // questions underneath. Expanding one video gives it the whole column.
        ClientRow.Height = client == PanelState.Minimized || mine == PanelState.Expanded ? new GridLength(46) : new GridLength(1, GridUnitType.Star);
        ClientFrame.Visibility = ClientRow.Height.IsStar ? Visibility.Visible : Visibility.Collapsed;
        MyPanel.Visibility = client == PanelState.Expanded ? Visibility.Collapsed : Visibility.Visible;
        FollowPanel.Visibility = client == PanelState.Expanded || mine == PanelState.Expanded ? Visibility.Collapsed : Visibility.Visible;
        MyFrame.Visibility = mine == PanelState.Minimized ? Visibility.Collapsed : Visibility.Visible;
        MyVideoCol.Width = mine == PanelState.Expanded ? new GridLength(3, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
        Dispatcher.InvokeAsync(SizeMyVideo, DispatcherPriority.Loaded);
    }

    /// <summary>Your video keeps a 16:9 shape at half the column width.</summary>
    private void SizeMyVideo()
    {
        var w = MyFrame.ActualWidth;
        if (w <= 0) return;
        var max = _myState == PanelState.Expanded ? 420 : 170;
        MyFrame.Height = Math.Clamp(w * 9 / 16, 64, max);
    }

    // ------------------------------------------------------------------ call mode (0.5)

    /// <summary>
    /// Video is attached only in Video Call mode. In the other modes the thumbnails are released (no composition
    /// work) and the panel says why; the linked window is remembered for switching back.
    /// </summary>
    private void ApplyCallMode()
    {
        var mode = Vm.Settings.CallMode;
        var handle = CallModes.ShowsVideo(mode) ? _linkedWindow : IntPtr.Zero;
        if (ClientSurface.SourceHandle != handle) ClientSurface.SourceHandle = handle;
        if (MySurface.SourceHandle != handle) MySurface.SourceHandle = handle;
        (ClientPlaceholderTitle.Text, ClientPlaceholderText.Text) = mode switch
        {
            CallMode.VoiceCall => ("Voice call", "Video is off in this mode. The meeting app's audio is still followed; link its window to pick it."),
            CallMode.AudioOnly => ("Audio only", "Everything played on this computer is followed (phone link, softphone, speakers). No window to link."),
            CallMode.Text => ("Text", "Paste or type the customer's messages under the transcript. Nothing is listened to."),
            _ => ("No meeting window linked", "Link Zoom, Teams, Meet, Discord, Telegram, WhatsApp or Workana to show the customer's live video here."),
        };
    }

    /// <summary>Re-applies the call mode after settings changed in code (benchmark runner).</summary>
    internal void RefreshCallMode() => ApplyCallMode();

    /// <summary>Benchmark runner: links a window as the customer's video without the window picker.</summary>
    internal void LinkWindowForBenchmark(IntPtr hwnd)
    {
        _linkedWindow = hwnd;
        ApplyCallMode();
    }

    private void OnCustomerMessageKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)) return;
        e.Handled = true;
        if (Vm.SendCustomerMessageCommand.CanExecute(null)) Vm.SendCustomerMessageCommand.Execute(null);
    }

    // ------------------------------------------------------------------ video integration

    private void OnLinkWindow(object sender, RoutedEventArgs e)
    {
        var picked = WindowPickerDialog.Pick(this);
        if (picked is null) return;
        _linkedWindow = picked.Handle;
        if (Vm.ShowsVideo)
        {
            ClientSurface.SourceHandle = _linkedWindow;
            MySurface.SourceHandle = _linkedWindow;
        }
        // Typical gallery layouts: customer large, self-view small. Users refine the crop per panel.
        if (ClientCrop.SelectedIndex == 0 && MyCrop.SelectedIndex == 0) MyCrop.SelectedItem = "Bottom-right";
        Vm.ShowNotice($"Linked {picked.Platform}. Use the crop selectors to isolate the customer and your self-view.");

        // Offer to capture this app's audio if no application is configured yet.
        if (string.IsNullOrWhiteSpace(Vm.Settings.Audio.CustomerProcessName))
        {
            Vm.Settings.Audio.CustomerProcessName = picked.ProcessName;
            SettingsStore.Save(Vm.Settings);
        }
    }

    private void OnCropChanged(object sender, SelectionChangedEventArgs e)
    {
        ClientSurface.Crop = ClientCrop.SelectedItem as string ?? "Full window";
        MySurface.Crop = MyCrop.SelectedItem as string ?? "Full window";
    }

    /// <summary>
    /// Fallback when tile extraction is not practical: place the real meeting window on the left 30% of the
    /// screen and this window on the right 70%.
    /// </summary>
    private void OnArrange(object sender, RoutedEventArgs e)
    {
        var target = _linkedWindow;
        if (!MeetingWindows.IsAlive(target))
        {
            var picked = WindowPickerDialog.Pick(this);
            if (picked is null) return;
            target = _linkedWindow = picked.Handle;
            ApplyCallMode();
        }

        var area = SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var leftW = area.Width * 0.30;
        MeetingWindows.Arrange(target, (int)(area.Left * dpi.DpiScaleX), (int)(area.Top * dpi.DpiScaleY),
            (int)(leftW * dpi.DpiScaleX), (int)(area.Height * dpi.DpiScaleY));
        WindowState = WindowState.Normal;
        Left = area.Left + leftW;
        Top = area.Top;
        Width = area.Width - leftW;
        Height = area.Height;
        Vm.Layout = "Focus AI";
        Vm.ShowNotice("Meeting window placed on the left; the assistant fills the rest of the screen.");
    }

    private void OnSwapVideo(object sender, RoutedEventArgs e)
    {
        _videosSwapped = !_videosSwapped;
        (ClientCrop.SelectedItem, MyCrop.SelectedItem) = (MyCrop.SelectedItem, ClientCrop.SelectedItem);
    }

    // ------------------------------------------------------------------ transcript and live draft scrolling

    private bool _followTranscript = true;

    /// <summary>Keeps the newest words in view while following the conversation; scrolling up pauses following.</summary>
    private void ScrollTranscriptIfAtBottom()
    {
        _transcriptScroll ??= FindChild<ScrollViewer>(TranscriptList);
        if (_transcriptScroll is null) return;
        if (_followTranscript)
            Dispatcher.InvokeAsync(() => _transcriptScroll.ScrollToEnd(), DispatcherPriority.Background);
        else
            JumpToLive.Visibility = Visibility.Visible;
    }

    private void OnTranscriptScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (_transcriptScroll is null) return;
        // Content growth keeps us at the bottom; only a user scroll (offset change without extent change) toggles following.
        if (e.ExtentHeightChange == 0)
        {
            _followTranscript = _transcriptScroll.VerticalOffset >= _transcriptScroll.ScrollableHeight - 24;
            if (_followTranscript) JumpToLive.Visibility = Visibility.Collapsed;
        }
        else if (_followTranscript)
        {
            _transcriptScroll.ScrollToEnd();
        }
    }

    private void OnJumpToLive(object sender, RoutedEventArgs e)
    {
        _followTranscript = true;
        JumpToLive.Visibility = Visibility.Collapsed;
        _transcriptScroll?.ScrollToEnd();
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            var nested = FindChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    // ------------------------------------------------------------------ dialogs and chrome

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        var copy = SettingsStore.Load();
        // Keep transient UI values that are bound live.
        copy.Ui = Vm.Settings.Ui;
        copy.Prediction.MeetingTopic = Vm.Settings.Prediction.MeetingTopic;
        if (!SettingsWindow.Edit(this, copy, Vm.Session)) return;
        SettingsStore.Save(copy);
        Vm.ReloadSettings(copy);
        RegisterHotkeys();
        Vm.ShowNotice(Vm.IsSessionActive ? "Settings saved. Some changes apply when the next session starts." : "Settings saved.");
    }

    private void OnPerf(object sender, RoutedEventArgs e) => PerfPopup.IsOpen = true;

    private void OnMore(object sender, RoutedEventArgs e)
    {
        MoreButton.ContextMenu.PlacementTarget = MoreButton;
        MoreButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        MoreButton.ContextMenu.DataContext = DataContext;
        MoreButton.ContextMenu.IsOpen = true;
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (RegisterGlobalHotkeys) Vm.SaveSettings(); // not in snapshot mode, which runs on throwaway defaults
        _hotkeys?.Dispose();
        _meterTimer.Stop();
        base.OnClosing(e);
    }
}
