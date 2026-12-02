using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.App.Controls;

/// <summary>
/// Renders a transcript paragraph as one flowing block of text. Finished sentences are solid, the words still
/// being recognised are shown softer in italics, and double-clicking a sentence raises <see cref="EditRequested"/>
/// with its segment id so it can be corrected in place.
/// </summary>
public sealed class ParagraphText : TextBlock
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(
        nameof(Parts), typeof(IReadOnlyList<FlowPart>), typeof(ParagraphText),
        new PropertyMetadata(null, (d, _) => ((ParagraphText)d).Rebuild()));

    public static readonly DependencyProperty LiveBrushProperty = DependencyProperty.Register(
        nameof(LiveBrush), typeof(Brush), typeof(ParagraphText), new PropertyMetadata(Brushes.Gray, (d, _) => ((ParagraphText)d).Rebuild()));

    public static readonly DependencyProperty EditCommandProperty = DependencyProperty.Register(
        nameof(EditCommand), typeof(ICommand), typeof(ParagraphText));

    public IReadOnlyList<FlowPart>? Parts
    {
        get => (IReadOnlyList<FlowPart>?)GetValue(PartsProperty);
        set => SetValue(PartsProperty, value);
    }

    public Brush LiveBrush
    {
        get => (Brush)GetValue(LiveBrushProperty);
        set => SetValue(LiveBrushProperty, value);
    }

    /// <summary>Executed with the segment id of a double-clicked, finished sentence.</summary>
    public ICommand? EditCommand
    {
        get => (ICommand?)GetValue(EditCommandProperty);
        set => SetValue(EditCommandProperty, value);
    }

    public ParagraphText()
    {
        TextWrapping = TextWrapping.Wrap;
        MouseLeftButtonDown += OnMouseDown;
    }

    private void Rebuild()
    {
        Inlines.Clear();
        var parts = Parts;
        if (parts is null) return;
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            var run = new Run((i > 0 ? " " : string.Empty) + p.Text) { Tag = p.SegmentId };
            if (!p.IsFinal)
            {
                run.Foreground = LiveBrush;
                run.FontStyle = FontStyles.Italic;
            }
            else if (p.IsEdited)
            {
                run.TextDecorations = null;
                run.ToolTip = "Corrected";
            }
            Inlines.Add(run);
        }
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        var position = GetPositionFromPoint(e.GetPosition(this), snapToText: true);
        if (position?.Parent is Run { Tag: long id } && EditCommand?.CanExecute(id) == true)
        {
            EditCommand.Execute(id);
            e.Handled = true;
        }
    }
}
