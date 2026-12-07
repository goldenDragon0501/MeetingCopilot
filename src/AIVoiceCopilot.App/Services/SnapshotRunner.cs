using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIVoiceCopilot.App.ViewModels;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;

namespace AIVoiceCopilot.App.Services;

/// <summary>
/// Automated UI verification (<c>AIVoiceCopilot.exe --snapshot &lt;dir&gt;</c>): runs the offline simulation,
/// renders the window's own visual tree to PNG at key moments (no screen capture, no synthetic input), records
/// what the buffer did, writes the measured latency metrics and exits. Used for build verification on machines
/// where nobody watches the screen.
/// </summary>
public sealed class SnapshotRunner(MainWindow window, MainViewModel vm, SessionController session, string outputDir)
{
    private readonly StringBuilder _log = new();

    public async Task RunAsync()
    {
        Directory.CreateDirectory(outputDir);
        var sw = Stopwatch.StartNew();
        try
        {
            window.ForceSize(window.Width, window.Height);
            await Task.Delay(800);
            await Save("0-idle");

            await vm.StartSimulationAsync();
            Log(sw, "simulation started");
            var live = await WaitFor(() => vm.HasLive, TimeSpan.FromSeconds(30));
            await Task.Delay(700);
            Log(sw, $"live draft visible: {live}; final visible: {vm.HasResponse}; understanding: {vm.Understanding.Headline} [{string.Join(", ", vm.Understanding.Signals)}]");
            await Save("1-live-draft");

            // Wait for the first prepared (hidden) response.
            var ready = await WaitFor(() => session.Buffer.State == BufferState.Ready, TimeSpan.FromSeconds(40));
            Log(sw, $"buffer Ready: {ready}; final response shown before F8: {vm.HasResponse}; transcript lines: {vm.Transcript.Count}");
            await Task.Delay(300);
            await Save("2-ready-hidden");

            vm.Send(EngineCommand.Reveal);
            await WaitFor(() => vm.HasResponse, TimeSpan.FromSeconds(2));
            Log(sw, $"after F8: visible={vm.HasResponse}, follow-ups=[{vm.FollowUp1}] [{vm.FollowUp2}]");
            await Task.Delay(400);
            await Save("3-revealed");

            // Let the scripted conversation continue to the next question and reveal again.
            var nextReady = await WaitFor(() => session.Buffer.State == BufferState.Ready, TimeSpan.FromSeconds(30));
            Log(sw, $"second turn Ready: {nextReady}");
            await Task.Delay(300);
            Log(sw, $"new inquiry before F8: final shown={vm.HasResponse}, previous response kept={vm.HasPrevious} ({vm.PreviousText.Length} chars), caption='{vm.FinalLabel}'");
            await Save("4a-previous-response");
            vm.Send(EngineCommand.Reveal);
            await Task.Delay(500);
            await Save("4-second-turn");

            var before = session.Buffer.Current?.DraftId;
            vm.Send(EngineCommand.Detailed);
            await WaitFor(() => session.Buffer.Current?.DraftId != before, TimeSpan.FromSeconds(5));
            await WaitFor(() => session.Buffer.State == BufferState.Published && !vm.IsStreaming, TimeSpan.FromSeconds(15));
            await Task.Delay(300);
            await Save("5-detailed");
            Log(sw, $"detailed answer length: {vm.ResponseText.Length} chars");

            // Clear entire conversation while an answer is being generated and the simulated customer keeps talking.
            vm.Send(EngineCommand.Force);
            await WaitFor(() => session.Buffer.State == BufferState.Generating, TimeSpan.FromSeconds(3));
            var linesBefore = vm.Transcript.Count;
            var generatingAtClear = session.Buffer.State == BufferState.Generating;
            var clearedThrough = session.Store.LastIssuedId;
            await vm.ClearConversationAsync();
            Log(sw, $"clear during generation={generatingAtClear}: transcript {linesBefore} → {vm.Transcript.Count} lines, final visible={vm.HasResponse}, live='{vm.LiveText}', follow-ups=[{vm.FollowUp1}][{vm.FollowUp2}], memory turns={session.Memory.Turns.Count}");
            await Save("6-cleared");
            await Task.Delay(2500);
            var reappeared = vm.Transcript.Count(l => l.SegmentId <= clearedThrough);
            Log(sw, $"2.5 s after clear: old lines shown again={reappeared}, new lines={vm.Transcript.Count}, session still running={vm.IsSessionActive}, final visible={vm.HasResponse}");

            // Larger text (text zoom).
            vm.ZoomInCommand.Execute(null);
            vm.ZoomInCommand.Execute(null);
            vm.ZoomInCommand.Execute(null);
            vm.TranscriptFontUpCommand.Execute(null);
            vm.TranscriptFontUpCommand.Execute(null);
            await WaitFor(() => vm.HasLive, TimeSpan.FromSeconds(15));
            await Task.Delay(600);
            Log(sw, $"text zoom {vm.TextScaleText}, transcript {vm.TranscriptFontSize}px");
            // 0.5.2: Clear keeps the text zoom and the transcript font size; every panel keeps its newest text in view.
            var zoom = vm.TextScale; var tfont = vm.TranscriptFontSize;
            await vm.ClearConversationAsync();
            Log(sw, $"after clear: zoom kept={vm.TextScale == zoom} ({vm.TextScaleText}), transcript font kept={vm.TranscriptFontSize == tfont}");
            await WaitFor(() => vm.Transcript.Count >= 2 && vm.HasLive, TimeSpan.FromSeconds(20));
            await Task.Delay(800);
            Log(sw, "scroll: " + window.DescribeScroll());
            await Save("8-zoom-kept-after-clear");
            await Save("7-text-zoom");
        }
        catch (Exception ex)
        {
            Log(sw, "ERROR " + ex);
        }
        finally
        {
            WriteMetrics();
            await File.WriteAllTextAsync(Path.Combine(outputDir, "run-log.txt"), _log.ToString());
            Application.Current.Shutdown();
        }
    }

    private void Log(Stopwatch sw, string message) => _log.AppendLine($"[{sw.Elapsed.TotalSeconds,6:0.00}s] {message}");

    private static async Task<bool> WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    private Task Save(string name) => SaveWindowAsync(window, Path.Combine(outputDir, name + ".png"));

    /// <summary>Renders the window's own visual tree to a PNG (no screen capture).</summary>
    public static async Task SaveWindowAsync(Window window, string path)
    {
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(window);
        var w = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
        var h = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        rtb.Render(bg);
        rtb.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        await using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private void WriteMetrics()
    {
        var m = session.Metrics;
        var sb = new StringBuilder();
        sb.AppendLine("metric,count,p50_ms,p95_ms,p99_ms,max_ms");
        foreach (var s in m.SummarizeAll())
            sb.AppendLine($"{s.Name},{s.Count},{s.P50:0.000},{s.P95:0.000},{s.P99:0.000},{s.Max:0.000}");
        sb.AppendLine();
        foreach (var (k, v) in m.Counters.OrderBy(k => k.Key)) sb.AppendLine($"{k},{v}");
        sb.AppendLine($"duplicates_blocked_store,{session.Store.DuplicatesIgnored}");
        File.WriteAllText(Path.Combine(outputDir, "metrics.csv"), sb.ToString());
    }
}
