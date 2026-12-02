using System.Windows;
using System.Windows.Media;

namespace AIVoiceCopilot.App.Controls;

/// <summary>
/// Compact scrolling level meter. Rendering is a handful of rectangles per frame on a frozen brush,
/// so it costs almost nothing and never competes with the AI pipeline.
/// </summary>
public sealed class Waveform : FrameworkElement
{
    private readonly double[] _levels = new double[96];
    private int _head;

    private static readonly Brush ActiveBrush = Freeze(new LinearGradientBrush(
        Color.FromRgb(0x00, 0xE5, 0xC5), Color.FromRgb(0x00, 0xB8, 0xD4), 90));
    private static readonly Brush IdleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x26, 0x3C, 0x56)));

    public void Push(double rms)
    {
        // Map RMS to a perceptual 0..1 scale (approx. -60 dBFS .. 0 dBFS).
        var db = rms <= 1e-6 ? -60 : 20 * Math.Log10(rms);
        _levels[_head] = Math.Clamp((db + 60) / 60, 0, 1);
        _head = (_head + 1) % _levels.Length;
        InvalidateVisual();
    }

    public void Clear()
    {
        Array.Clear(_levels);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var count = _levels.Length;
        var step = w / count;
        var barW = Math.Max(1, step * 0.55);
        var mid = h / 2;
        for (var i = 0; i < count; i++)
        {
            var v = _levels[(_head + i) % count];
            var bh = Math.Max(2, v * (h - 2));
            dc.DrawRoundedRectangle(v > 0.12 ? ActiveBrush : IdleBrush, null,
                new Rect(i * step, mid - bh / 2, barW, bh), barW / 2, barW / 2);
        }
    }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}
