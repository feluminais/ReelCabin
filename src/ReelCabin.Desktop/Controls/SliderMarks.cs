using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ReelCabin.Desktop.Controls;

internal enum MarkKind { Plain, Usual, Current }

/// <summary>What a <see cref="Slider"/> looks like: a mark for each step, with the one it is on longer and lit.</summary>
public sealed class SliderMarks : Control
{
    /// <summary>How wide the lit mark is. The slider's invisible thumb is as wide, so the pointer and the marks line up.</summary>
    public const double CurrentWidth = 3;

    private const double PlainWidth = 2;

    /// <summary>The value a slider starts out on, whose mark stands out a little.</summary>
    public static readonly AttachedProperty<double> UsualProperty =
        AvaloniaProperty.RegisterAttached<SliderMarks, Slider, double>("Usual", double.NaN);

    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<SliderMarks, double>(nameof(Minimum));

    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<SliderMarks, double>(nameof(Maximum));

    public static readonly StyledProperty<double> StepProperty = AvaloniaProperty.Register<SliderMarks, double>(nameof(Step));

    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<SliderMarks, double>(nameof(Value));

    public static readonly StyledProperty<double> UsualValueProperty =
        AvaloniaProperty.Register<SliderMarks, double>(nameof(UsualValue), double.NaN);

    public static readonly StyledProperty<IBrush?> PlainBrushProperty = AvaloniaProperty.Register<SliderMarks, IBrush?>(nameof(PlainBrush));

    public static readonly StyledProperty<IBrush?> UsualBrushProperty = AvaloniaProperty.Register<SliderMarks, IBrush?>(nameof(UsualBrush));

    public static readonly StyledProperty<IBrush?> CurrentBrushProperty =
        AvaloniaProperty.Register<SliderMarks, IBrush?>(nameof(CurrentBrush));

    static SliderMarks() => AffectsRender<SliderMarks>(
        MinimumProperty, MaximumProperty, StepProperty, ValueProperty, UsualValueProperty, PlainBrushProperty, UsualBrushProperty,
        CurrentBrushProperty);

    public double Minimum
    {
        get => GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>How far apart two marks are.</summary>
    public double Step
    {
        get => GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double UsualValue
    {
        get => GetValue(UsualValueProperty);
        set => SetValue(UsualValueProperty, value);
    }

    public IBrush? PlainBrush
    {
        get => GetValue(PlainBrushProperty);
        set => SetValue(PlainBrushProperty, value);
    }

    public IBrush? UsualBrush
    {
        get => GetValue(UsualBrushProperty);
        set => SetValue(UsualBrushProperty, value);
    }

    public IBrush? CurrentBrush
    {
        get => GetValue(CurrentBrushProperty);
        set => SetValue(CurrentBrushProperty, value);
    }

    public static double GetUsual(Slider slider) => slider.GetValue(UsualProperty);

    public static void SetUsual(Slider slider, double value) => slider.SetValue(UsualProperty, value);

    public override void Render(DrawingContext context)
    {
        foreach (var (area, kind) in Layout(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1))
        {
            var brush = kind switch { MarkKind.Current => CurrentBrush, MarkKind.Usual => UsualBrush, _ => PlainBrush };
            context.DrawRectangle(brush, null, new RoundedRect(area, 1));
        }
    }

    /// <summary>The marks from the lowest value to the highest, their edges on whole screen pixels so that all look the same.</summary>
    internal IReadOnlyList<(Rect Area, MarkKind Kind)> Layout(double scale)
    {
        // Without a step there is nothing to mark: that is also how it starts, before the slider's template fills it in.
        if (Step <= 0 || Maximum <= Minimum) return [];

        var steps = (int)Math.Round((Maximum - Minimum) / Step);
        var current = StepOf(Value);
        var usual = double.IsNaN(UsualValue) ? -1 : StepOf(UsualValue);
        var marks = new (Rect, MarkKind)[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var kind = i == current ? MarkKind.Current : i == usual ? MarkKind.Usual : MarkKind.Plain;
            var height = Math.Abs(i - current) switch { 0 => 20, 1 => 14, 2 => 10, _ => 8 };
            var middle = CurrentWidth / 2 + (Bounds.Width - CurrentWidth) * i / steps;
            var width = Snap(kind == MarkKind.Current ? CurrentWidth : PlainWidth);
            var tall = Snap(height);
            marks[i] = (new Rect(Snap(middle - width / 2), Snap((Bounds.Height - tall) / 2), width, tall), kind);
        }

        return marks;

        double Snap(double length) => Math.Round(length * scale) / scale;

        int StepOf(double value) => (int)Math.Round((value - Minimum) / Step);
    }
}
