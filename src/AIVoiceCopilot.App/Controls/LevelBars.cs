using System.Windows;
using System.Windows.Media;

namespace AIVoiceCopilot.App.Controls;

/// <summary>Five-bar audio activity indicator for the video panel headers.</summary>
public sealed class LevelBars : FrameworkElement
{
    private static readonly Brush On = MakeBrush(0x00, 0xE5, 0xC5);
    private static readonly Brush Off = MakeBrush(0x26, 0x3C, 0x56);
    private static readonly double[] Shape = { 0.45, 0.75, 1.0, 0.75, 0.45 };
    private double _level;

    /// <summary>Sets the current RMS level (0..1).</summary>
    public void SetLevel(double rms)
    {
        var db = rms <= 1e-6 ? -60 : 20 * Math.Log10(rms);
        var v = Math.Clamp((db + 55) / 50, 0, 1);
        if (Math.Abs(v - _level) < 0.02) return;
        _level = v;
        InvalidateVisual();
    }

    public bool IsSpeaking => _level > 0.35;

    protected override Size MeasureOverride(Size availableSize) => new(22, 14);

    protected override void OnRender(DrawingContext dc)
    {
        const double barW = 3, gap = 1.5;
        var h = ActualHeight;
        for (var i = 0; i < Shape.Length; i++)
        {
            var lit = _level * Shape[i];
            var bh = Math.Max(3, lit * h);
            dc.DrawRoundedRectangle(lit > 0.15 ? On : Off, null, new Rect(i * (barW + gap), (h - bh) / 2, barW, bh), 1.5, 1.5);
        }
    }

    private static Brush MakeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
