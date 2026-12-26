using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// A line with a knob to drag, drawn by itself so that a value that moves redraws the line and lays out nothing. It says what
/// was pressed and leaves the value to its owner.
/// </summary>
public abstract class LineBar : Control
{
    /// <summary>Where the knob is, from 0 to 1.</summary>
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<LineBar, double>(nameof(Value));

    /// <summary>The part before the knob, and the knob.</summary>
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<LineBar, IBrush?>(nameof(Fill), Brushes.White);

    /// <summary>1 while it is pointed at or dragged, 0 at rest, and between the two for a moment.</summary>
    public static readonly StyledProperty<double> HeatProperty = AvaloniaProperty.Register<LineBar, double>(nameof(Heat));

    /// <summary>Drawn around it while the keyboard is on it.</summary>
    public static readonly StyledProperty<IBrush?> RingProperty = AvaloniaProperty.Register<LineBar, IBrush?>(nameof(Ring));

    private double _dragged;
    private WheelSteps _wheel;

    static LineBar()
    {
        AffectsRender<LineBar>(ValueProperty, FillProperty, HeatProperty);
        FocusableProperty.OverrideDefaultValue<LineBar>(true);
    }

    protected LineBar() =>
        Transitions = [new DoubleTransition { Property = HeatProperty, Duration = TimeSpan.FromMilliseconds(120) }];

    /// <summary>The knob was taken, or the line was pressed: from 0 to 1.</summary>
    public event Action<double>? DragStarted;

    public event Action<double>? Dragged;

    /// <summary>The knob was let go.</summary>
    public event Action<double>? DragEnded;

    /// <summary>The place under the pointer, or null once it left.</summary>
    public event Action<double?>? PointedAt;

    /// <summary>An arrow key was pressed, or with true the wheel turned: steps up or down.</summary>
    public event Action<int, bool>? Stepped;

    /// <summary>Pressed while <see cref="MayDrag"/> says no.</summary>
    public event Action? Refused;

    /// <summary>Asked before a drag.</summary>
    public Func<bool> MayDrag { get; set; } = () => true;

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double Heat
    {
        get => GetValue(HeatProperty);
        set => SetValue(HeatProperty, value);
    }

    public IBrush? Ring
    {
        get => GetValue(RingProperty);
        set => SetValue(RingProperty, value);
    }

    public bool IsDragging { get; private set; }

    /// <summary>What a screen reader says for the value.</summary>
    public Func<string> Spoken { get; set; } = () => "";

    /// <summary>The value in the unit that <see cref="Spoken"/> has: its largest, and one step.</summary>
    public (double Most, double Step) Scale { get; set; } = (100, 5);

    /// <summary>The room at both ends that the line leaves for its knob.</summary>
    protected virtual double Inset => 0;

    /// <summary>A screen reader hears of a value the viewer set. One that moves with the film would talk without end.</summary>
    public void Announce() => (ControlAutomationPeer.FromElement(this) as Peer)?.Announce();

    /// <summary>Where a value is on the line.</summary>
    public double XOf(double value) => Inset + value * Math.Max(0, Bounds.Width - 2 * Inset);

    protected double ValueAt(double x) => Math.Clamp((x - Inset) / Math.Max(1, Bounds.Width - 2 * Inset), 0, 1);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the whole height takes the pointer
        if (Ring is { } ring && Classes.Contains(":focus-visible"))
            context.DrawRectangle(null, new Pen(ring, 2), new RoundedRect(new Rect(Bounds.Size).Inflate(1), 6));
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        Heat = 1;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!IsDragging) Cool();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = ValueAt(e.GetPosition(this).X);
        PointedAt?.Invoke(at);
        if (!IsDragging || at == _dragged) return;
        _dragged = at;
        Dragged?.Invoke(at);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (!MayDrag())
        {
            Refused?.Invoke();
            return;
        }

        e.Pointer.Capture(this);
        IsDragging = true;
        Heat = 1;
        _dragged = ValueAt(e.GetPosition(this).X);
        DragStarted?.Invoke(_dragged);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        if (_wheel.Take(e.Delta.Y) is var steps and not 0) Step(steps, byWheel: true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        var steps = e.Key switch { Key.Left => -1, Key.Right => 1, _ => 0 };
        if (steps == 0) return;
        e.Handled = true;
        Step(steps, byWheel: false);
    }

    private void Step(int steps, bool byWheel)
    {
        if (MayDrag()) Stepped?.Invoke(steps, byWheel);
        else Refused?.Invoke();
    }

    private void EndDrag()
    {
        if (!IsDragging) return;
        IsDragging = false;
        if (!IsPointerOver) Cool();
        DragEnded?.Invoke(_dragged);
        Announce();
    }

    private void Cool()
    {
        Heat = 0;
        PointedAt?.Invoke(null);
    }

    private sealed class Peer(LineBar owner) : ControlAutomationPeer(owner), IRangeValueProvider, IValueProvider
    {
        private double _told = owner.Value * owner.Scale.Most;

        public bool IsReadOnly => !owner.IsEffectivelyEnabled || !owner.MayDrag();

        public double Minimum => 0;

        public double Maximum => owner.Scale.Most;

        public double Value => owner.Value * owner.Scale.Most;

        public double SmallChange => owner.Scale.Step;

        public double LargeChange => owner.Scale.Step;

        string IValueProvider.Value => owner.Spoken();

        public void SetValue(double value)
        {
            if (IsReadOnly) return;
            owner.DragEnded?.Invoke(Math.Clamp(value / Maximum, 0, 1));
            Announce();
        }

        void IValueProvider.SetValue(string? value)
        {
            // The text is for reading. A number goes through the other one.
        }

        public void Announce()
        {
            RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, _told, Value);
            _told = Value;
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, "", owner.Spoken());
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    }
}

/// <summary>The film from its start to its end, with a gap where each chapter begins.</summary>
public sealed class SeekBar : LineBar
{
    /// <summary>Where the parts of the film begin, from 0 to 1, without the start itself.</summary>
    public static readonly StyledProperty<IReadOnlyList<double>> MarksProperty =
        AvaloniaProperty.Register<SeekBar, IReadOnlyList<double>>(nameof(Marks), []);

    /// <summary>How far the film has arrived, from 0 to 1. 0 for a file that is here.</summary>
    public static readonly StyledProperty<double> ArrivedProperty = AvaloniaProperty.Register<SeekBar, double>(nameof(Arrived));

    public static readonly StyledProperty<bool> HasKnobProperty = AvaloniaProperty.Register<SeekBar, bool>(nameof(HasKnob), true);

    private const double Target = 24;
    private const double Gap = 3;

    private static readonly IBrush Ahead = new SolidColorBrush(Colors.White, 0.30).ToImmutable();
    private static readonly IBrush ArrivedLine = new SolidColorBrush(Colors.White, 0.34).ToImmutable();

    static SeekBar() => AffectsRender<SeekBar>(MarksProperty, ArrivedProperty, HasKnobProperty);

    public IReadOnlyList<double> Marks
    {
        get => GetValue(MarksProperty);
        set => SetValue(MarksProperty, value);
    }

    public double Arrived
    {
        get => GetValue(ArrivedProperty);
        set => SetValue(ArrivedProperty, value);
    }

    /// <summary>False while there is no film to move in.</summary>
    public bool HasKnob
    {
        get => GetValue(HasKnobProperty);
        set => SetValue(HasKnobProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Target);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var (width, middle) = (Bounds.Width, Bounds.Height / 2);
        var height = 4 + 4 * Heat;
        var from = 0.0;
        for (var i = 0; i <= Marks.Count; i++)
        {
            var to = i < Marks.Count ? Marks[i] * width : width;
            var left = i == 0 ? from : from + Gap / 2;
            var right = i == Marks.Count ? to : to - Gap / 2;
            from = to;
            if (right <= left) continue;

            var part = new Rect(left, middle - height / 2, right - left, height);
            using (context.PushClip(new RoundedRect(part, 2 + Heat)))
            {
                context.FillRectangle(Ahead, part);
                if (Arrived * width > left) context.FillRectangle(ArrivedLine, part.WithWidth(Math.Min(right, Arrived * width) - left));
                if (Fill is { } fill && Value * width > left) context.FillRectangle(fill, part.WithWidth(Math.Min(right, Value * width) - left));
            }
        }

        if (HasKnob && Fill is { } knob) context.DrawEllipse(knob, null, new Point(XOf(Value), middle), 6 + 2 * Heat, 6 + 2 * Heat);
    }
}

/// <summary>The volume, from silence to full.</summary>
public sealed class VolumeBar : LineBar
{
    private const double Knob = 6;

    private static readonly IBrush Rest = new SolidColorBrush(Colors.White, 0.32).ToImmutable();

    protected override double Inset => Knob;

    protected override Size MeasureOverride(Size availableSize) => new(84, 28);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var middle = Bounds.Height / 2;
        var line = new Rect(Inset, middle - 2, Bounds.Width - 2 * Inset, 4);
        context.DrawRectangle(Rest, null, new RoundedRect(line, 2));
        if (Fill is not { } fill) return;
        context.DrawRectangle(fill, null, new RoundedRect(line.WithWidth(XOf(Value) - Inset), 2));
        context.DrawEllipse(fill, null, new Point(XOf(Value), middle), Knob, Knob);
    }
}
