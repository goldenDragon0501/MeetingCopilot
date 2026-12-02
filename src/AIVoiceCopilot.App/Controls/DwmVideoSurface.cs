using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using AIVoiceCopilot.App.Services;

namespace AIVoiceCopilot.App.Controls;

/// <summary>
/// Shows a live view of another application's window (the meeting app) using DWM thumbnails.
/// The compositor draws the source window directly on the GPU: no screenshots, no OCR, no second webcam
/// connection, near-zero CPU. A crop preset selects the part of the meeting window that contains the
/// customer's (or the user's) video tile; the original aspect ratio is preserved.
/// </summary>
public sealed class DwmVideoSurface : Border
{
    public static readonly string[] CropPresets =
    {
        "Full window", "Left half", "Right half", "Top half", "Bottom half",
        "Top-left", "Top-right", "Bottom-left", "Bottom-right", "Center",
    };

    public static readonly DependencyProperty SourceHandleProperty = DependencyProperty.Register(
        nameof(SourceHandle), typeof(IntPtr), typeof(DwmVideoSurface),
        new PropertyMetadata(IntPtr.Zero, (d, _) => ((DwmVideoSurface)d).Reattach()));

    public static readonly DependencyProperty CropProperty = DependencyProperty.Register(
        nameof(Crop), typeof(string), typeof(DwmVideoSurface),
        new PropertyMetadata("Full window", (d, _) => ((DwmVideoSurface)d).UpdateThumbnail()));

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(DwmVideoSurface),
        new PropertyMetadata(false));

    private IntPtr _thumb;
    private Window? _window;

    public DwmVideoSurface()
    {
        Loaded += (_, _) => { _window = Window.GetWindow(this); if (_window != null) _window.LocationChanged += OnMoved; Reattach(); };
        Unloaded += (_, _) => { if (_window != null) _window.LocationChanged -= OnMoved; Detach(); };
        SizeChanged += (_, _) => UpdateThumbnail();
        LayoutUpdated += (_, _) => UpdateThumbnail();
        IsVisibleChanged += (_, _) => UpdateThumbnail();
    }

    public IntPtr SourceHandle
    {
        get => (IntPtr)GetValue(SourceHandleProperty);
        set => SetValue(SourceHandleProperty, value);
    }

    public string Crop
    {
        get => (string)GetValue(CropProperty);
        set => SetValue(CropProperty, value);
    }

    /// <summary>True while a thumbnail is registered and visible.</summary>
    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        private set => SetValue(IsActiveProperty, value);
    }

    private void OnMoved(object? sender, EventArgs e) => UpdateThumbnail();

    private void Reattach()
    {
        Detach();
        if (SourceHandle == IntPtr.Zero || _window is null) return;
        var dest = new WindowInteropHelper(_window).Handle;
        if (dest == IntPtr.Zero) return;
        if (NativeMethods.DwmRegisterThumbnail(dest, SourceHandle, out _thumb) != 0)
        {
            _thumb = IntPtr.Zero;
            return;
        }
        IsActive = true;
        UpdateThumbnail();
    }

    private void Detach()
    {
        if (_thumb != IntPtr.Zero) NativeMethods.DwmUnregisterThumbnail(_thumb);
        _thumb = IntPtr.Zero;
        IsActive = false;
    }

    private Rect _lastDest;
    private string? _lastCrop;
    private NativeMethods.SIZE _lastSource;

    private void UpdateThumbnail()
    {
        if (_thumb == IntPtr.Zero || _window is null) return;

        if (!IsVisible || ActualWidth < 4 || ActualHeight < 4)
        {
            var hidden = new NativeMethods.DWM_THUMBNAIL_PROPERTIES { dwFlags = NativeMethods.DWM_TNP_VISIBLE, fVisible = 0 };
            NativeMethods.DwmUpdateThumbnailProperties(_thumb, ref hidden);
            _lastDest = Rect.Empty;
            return;
        }

        if (NativeMethods.DwmQueryThumbnailSourceSize(_thumb, out var src) != 0 || src.cx <= 0 || src.cy <= 0)
        {
            // Source window closed or minimized.
            Detach();
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        Rect bounds;
        try
        {
            bounds = TransformToAncestor(_window).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight));
        }
        catch (InvalidOperationException) { return; }

        var srcRect = CropRect(Crop, src.cx, src.cy);
        var destPx = new Rect(bounds.X * dpi.DpiScaleX, bounds.Y * dpi.DpiScaleY, bounds.Width * dpi.DpiScaleX, bounds.Height * dpi.DpiScaleY);
        destPx.Inflate(-2, -2); // keep the rounded border visible

        // Preserve the source aspect ratio (letterbox inside the panel).
        var srcAspect = (double)(srcRect.Right - srcRect.Left) / Math.Max(1, srcRect.Bottom - srcRect.Top);
        var destAspect = destPx.Width / Math.Max(1, destPx.Height);
        if (srcAspect > destAspect)
        {
            var h = destPx.Width / srcAspect;
            destPx = new Rect(destPx.X, destPx.Y + (destPx.Height - h) / 2, destPx.Width, h);
        }
        else
        {
            var w = destPx.Height * srcAspect;
            destPx = new Rect(destPx.X + (destPx.Width - w) / 2, destPx.Y, w, destPx.Height);
        }

        if (destPx == _lastDest && Crop == _lastCrop && src.cx == _lastSource.cx && src.cy == _lastSource.cy) return;
        _lastDest = destPx;
        _lastCrop = Crop;
        _lastSource = src;

        var props = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = NativeMethods.DWM_TNP_RECTDESTINATION | NativeMethods.DWM_TNP_RECTSOURCE | NativeMethods.DWM_TNP_VISIBLE |
                      NativeMethods.DWM_TNP_OPACITY | NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY,
            rcDestination = new NativeMethods.RECT((int)destPx.Left, (int)destPx.Top, (int)destPx.Right, (int)destPx.Bottom),
            rcSource = srcRect,
            opacity = 255,
            fVisible = 1,
            fSourceClientAreaOnly = 1,
        };
        NativeMethods.DwmUpdateThumbnailProperties(_thumb, ref props);
    }

    internal static NativeMethods.RECT CropRect(string? preset, int w, int h)
    {
        int hw = w / 2, hh = h / 2;
        return preset switch
        {
            "Left half" => new(0, 0, hw, h),
            "Right half" => new(hw, 0, w, h),
            "Top half" => new(0, 0, w, hh),
            "Bottom half" => new(0, hh, w, h),
            "Top-left" => new(0, 0, hw, hh),
            "Top-right" => new(hw, 0, w, hh),
            "Bottom-left" => new(0, hh, hw, h),
            "Bottom-right" => new(hw, hh, w, h),
            "Center" => new(w / 4, h / 4, w * 3 / 4, h * 3 / 4),
            _ => new(0, 0, w, h),
        };
    }
}
