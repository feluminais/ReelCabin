using System.Collections.Specialized;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Renders <see cref="SharingActivityRow"/> entries inside one <see cref="SelectableTextBlock"/> so the user can
/// drag-select across multiple lines, including timestamps, and copy them as plain text.
/// </summary>
public sealed class SharingLogText : SelectableTextBlock
{
    private static readonly Typeface TimestampTypeface = new(new FontFamily("Consolas"));

    public static readonly StyledProperty<IReadOnlyList<SharingActivityRow>?> ItemsProperty =
        AvaloniaProperty.Register<SharingLogText, IReadOnlyList<SharingActivityRow>?>(nameof(Items));

    public static readonly StyledProperty<IBrush?> TimestampForegroundProperty =
        AvaloniaProperty.Register<SharingLogText, IBrush?>(nameof(TimestampForeground));

    public static readonly StyledProperty<double> TimestampFontSizeProperty =
        AvaloniaProperty.Register<SharingLogText, double>(nameof(TimestampFontSize), 12);

    private INotifyCollectionChanged? _subscribed;
    private bool _attached;
    private bool _dirty;
    private (int Start, int Length)[] _timestampSpans = [];

    public IReadOnlyList<SharingActivityRow>? Items
    {
        get => GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public IBrush? TimestampForeground
    {
        get => GetValue(TimestampForegroundProperty);
        set => SetValue(TimestampForegroundProperty, value);
    }

    public double TimestampFontSize
    {
        get => GetValue(TimestampFontSizeProperty);
        set => SetValue(TimestampFontSizeProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    static SharingLogText()
    {
        ItemsProperty.Changed.AddClassHandler<SharingLogText>((c, _) => c.OnItemsChanged());
        TimestampForegroundProperty.Changed.AddClassHandler<SharingLogText>((c, _) => c.InvalidateTimestampLayout());
        TimestampFontSizeProperty.Changed.AddClassHandler<SharingLogText>((c, _) => c.InvalidateTimestampLayout());
    }

    public SharingLogText()
    {
        TextWrapping = TextWrapping.Wrap;
        IsTabStop = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Subscribe(Items as INotifyCollectionChanged);
        if (_dirty) Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        if (_subscribed is not null) _dirty = true;
        Subscribe(null);
    }

    protected override TextLayout CreateTextLayout(string? text)
    {
        if (string.IsNullOrEmpty(text) || _timestampSpans.Length == 0)
            return base.CreateTextLayout(text);

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var tsProps = new GenericTextRunProperties(TimestampTypeface, TimestampFontSize, TextDecorations, TimestampForeground ?? Foreground);

        var selStart = Math.Min(SelectionStart, SelectionEnd);
        var selEnd = Math.Max(SelectionStart, SelectionEnd);
        var hasSelection = selEnd > selStart && SelectionForegroundBrush is not null;

        var overrides = new List<ValueSpan<TextRunProperties>>(_timestampSpans.Length + (hasSelection ? 4 : 0));
        if (!hasSelection)
        {
            for (var i = 0; i < _timestampSpans.Length; i++)
            {
                var (start, length) = _timestampSpans[i];
                overrides.Add(new ValueSpan<TextRunProperties>(start, length, tsProps));
            }
        }
        else
        {
            var selDefaultProps = new GenericTextRunProperties(typeface, FontSize, TextDecorations, SelectionForegroundBrush);
            var selTsProps = new GenericTextRunProperties(TimestampTypeface, TimestampFontSize, TextDecorations, SelectionForegroundBrush);

            // Base selection highlight across the selected range; timestamp spans inside/overlapping it use selTsProps.
            var cursor = selStart;
            for (var i = 0; i < _timestampSpans.Length; i++)
            {
                var (start, length) = _timestampSpans[i];
                var end = start + length;
                if (end <= selStart)
                {
                    overrides.Add(new ValueSpan<TextRunProperties>(start, length, tsProps));
                    continue;
                }

                if (start >= selEnd)
                {
                    if (cursor < selEnd)
                    {
                        overrides.Add(new ValueSpan<TextRunProperties>(cursor, selEnd - cursor, selDefaultProps));
                        cursor = selEnd;
                    }

                    overrides.Add(new ValueSpan<TextRunProperties>(start, length, tsProps));
                    continue;
                }

                if (start < selStart)
                    overrides.Add(new ValueSpan<TextRunProperties>(start, selStart - start, tsProps));

                var overlapStart = Math.Max(start, selStart);
                var overlapEnd = Math.Min(end, selEnd);
                if (overlapStart > cursor)
                    overrides.Add(new ValueSpan<TextRunProperties>(cursor, overlapStart - cursor, selDefaultProps));
                overrides.Add(new ValueSpan<TextRunProperties>(overlapStart, overlapEnd - overlapStart, selTsProps));
                cursor = overlapEnd;

                if (end > selEnd)
                    overrides.Add(new ValueSpan<TextRunProperties>(selEnd, end - selEnd, tsProps));
            }

            if (cursor < selEnd)
                overrides.Add(new ValueSpan<TextRunProperties>(cursor, selEnd - cursor, selDefaultProps));
        }

        var maxWidth = double.IsInfinity(_constraint.Width)
            ? double.PositiveInfinity
            : Math.Max(0, _constraint.Width - Padding.Left - Padding.Right);
        var maxHeight = double.IsInfinity(_constraint.Height)
            ? double.PositiveInfinity
            : Math.Max(0, _constraint.Height - Padding.Top - Padding.Bottom);
        var lineHeight = double.IsNaN(LineHeight) ? Math.Round(FontSize * 1.6) : LineHeight;

        return new TextLayout(
            text,
            typeface,
            FontSize,
            Foreground,
            TextAlignment,
            TextWrapping,
            TextTrimming,
            TextDecorations,
            FlowDirection,
            maxWidth,
            maxHeight,
            lineHeight,
            LetterSpacing,
            MaxLines,
            FontFeatures,
            overrides);
    }

    private void OnItemsChanged()
    {
        if (_attached) Subscribe(Items as INotifyCollectionChanged);
        Rebuild();
    }

    private void Subscribe(INotifyCollectionChanged? source)
    {
        if (ReferenceEquals(_subscribed, source)) return;
        if (_subscribed is not null) _subscribed.CollectionChanged -= OnCollectionChanged;
        _subscribed = source;
        if (_subscribed is not null) _subscribed.CollectionChanged += OnCollectionChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void InvalidateTimestampLayout()
    {
        InvalidateTextLayout();
        InvalidateVisual();
    }

    private void Rebuild()
    {
        _dirty = false;
        ClearSelection();

        var items = Items;
        if (items is null || items.Count == 0)
        {
            _timestampSpans = [];
            Text = string.Empty;
            return;
        }

        var whenWidth = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var len = items[i].When.Length;
            if (len > whenWidth) whenWidth = len;
        }

        var prefixWidth = whenWidth + 2;
        var spans = new (int Start, int Length)[items.Count];
        var sb = new StringBuilder(items.Count * (prefixWidth + 48));
        var last = items.Count - 1;
        for (var i = 0; i < items.Count; i++)
        {
            var row = items[i];
            spans[i] = (sb.Length, prefixWidth);
            sb.Append(row.When);
            sb.Append(' ', prefixWidth - row.When.Length);
            sb.Append(row.Text);
            if (i != last) sb.AppendLine();
        }

        _timestampSpans = spans;
        Text = sb.ToString();
    }
}
