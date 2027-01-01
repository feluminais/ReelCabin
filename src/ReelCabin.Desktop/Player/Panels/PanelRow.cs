using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>What a row of a panel shows now.</summary>
/// <param name="Text">Its label.</param>
/// <param name="Meta">Muted, at the end: a value, a time, "Watched".</param>
/// <param name="IsOn">The choice that is made, or the switch that is on.</param>
internal sealed record RowLook(string Text, string? Meta = null, bool IsOn = false)
{
    /// <summary>Framed, before <see cref="Meta"/>: "Recommended".</summary>
    public string? Mark { get; init; }
}

internal enum RowKind
{
    /// <summary>Does something.</summary>
    Action,

    /// <summary>One of several, with a check when it is the one.</summary>
    Choice,

    /// <summary>Opens a list in place of this one.</summary>
    Way,

    Switch,
}

/// <summary>
/// A row of a panel. It never changes its own state: it asks for its look again after every press and every change of the film,
/// so it always shows what is true.
/// </summary>
internal sealed class PanelRow : ToggleButton
{
    private readonly RowKind _kind;
    private readonly Func<RowLook> _look;
    private readonly Action _act;
    private readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _meta = new() { Classes = { "filmMeta" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Glyph? _check;
    private readonly Border? _track;
    private Border? _mark;
    private RowLook? _shown;

    /// <param name="kind">What a press means.</param>
    /// <param name="look">Asked again whenever something may have changed.</param>
    /// <param name="act">Runs on a press.</param>
    /// <param name="number">In front of the text: an episode's.</param>
    /// <param name="lead">An icon in front of the text, in line with the checks of the rows around it.</param>
    /// <param name="keepsText">When both are long, the meta is cut short and not the text.</param>
    public PanelRow(RowKind kind, Func<RowLook> look, Action act, string? number = null, FilmIcon? lead = null, bool keepsText = false)
    {
        (_kind, _look, _act) = (kind, look, act);
        Classes.Add("filmRow");
        var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalSpacing = 8 };
        if (kind == RowKind.Choice || lead is not null)
        {
            _check = new Glyph { Size = 18, Icon = lead ?? FilmIcon.Check, Classes = { "filmCheck" }, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(_check);
        }

        if (number is not null)
            row.Children.Add(new TextBlock { Text = number, Width = 26, TextAlignment = TextAlignment.Right, Classes = { "filmMeta" }, VerticalAlignment = VerticalAlignment.Center });
        if (kind == RowKind.Way) Add(new Glyph { Icon = FilmIcon.Forward, Classes = { "filmMeta" }, VerticalAlignment = VerticalAlignment.Center });
        if (kind == RowKind.Switch)
        {
            _track = new Border { Classes = { "filmSwitch" }, Child = new Border(), VerticalAlignment = VerticalAlignment.Center };
            Add(_track);
        }

        if (keepsText)
        {
            row.Children.Add(_text);
            (_meta.TextTrimming, _meta.HorizontalAlignment) = (TextTrimming.CharacterEllipsis, HorizontalAlignment.Right);
            row.Children.Add(_meta);
        }
        else
        {
            Add(_meta);
            row.Children.Add(_text);
        }

        Content = row;
        if (kind == RowKind.Choice) AutomationProperties.SetControlTypeOverride(this, AutomationControlType.RadioButton);
        Refresh();

        void Add(Control atEnd)
        {
            DockPanel.SetDock(atEnd, Dock.Right);
            row.Children.Add(atEnd);
        }
    }

    protected override Type StyleKeyOverride => typeof(ToggleButton);

    public bool IsOnNow => _shown?.IsOn == true;

    public void Refresh()
    {
        var look = _look();
        if (look == _shown) return;
        _shown = look;
        _text.Text = look.Text;
        _meta.Text = look.Meta;
        _meta.IsVisible = look.Meta is not null;
        if (_kind == RowKind.Choice) _check!.Opacity = look.IsOn ? 1 : 0;
        if (_kind is RowKind.Choice or RowKind.Switch) IsChecked = look.IsOn;
        AutomationProperties.SetName(this, look.Mark is null ? look.Meta is null ? look.Text : $"{look.Text}, {look.Meta}" : $"{look.Text}, {look.Meta}, {look.Mark}");
        ShowMark(look.Mark);
    }

    protected override void OnClick()
    {
        base.OnClick();
        _act();
        Refresh();
    }

    // Its state is the film's.
    protected override void Toggle()
    {
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        _kind is RowKind.Choice or RowKind.Switch ? base.OnCreateAutomationPeer() : new ButtonAutomationPeer(this);

    private void ShowMark(string? mark)
    {
        if (mark is not null && _mark is null)
        {
            _mark = new Border { Classes = { "filmMark" }, Child = new TextBlock(), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_mark, Dock.Right);
            var row = (DockPanel)Content!;
            row.Children.Insert(row.Children.IndexOf(_meta) + 1, _mark);
        }

        if (_mark is null) return;
        _mark.IsVisible = mark is not null;
        ((TextBlock)_mark.Child!).Text = mark;
    }
}

/// <summary>A value with a step down, a step up, and an arrow back to its default once it differs.</summary>
internal sealed class PanelStepper : DockPanel
{
    private readonly Func<double> _get;
    private readonly Func<double, string> _text;
    private readonly double _usual;
    private readonly TextBlock _value = new() { MinWidth = 50, TextAlignment = TextAlignment.Center, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _reset;
    private readonly Button _fewer;

    /// <param name="label">What is shown.</param>
    /// <param name="name">What a screen reader says for it, inside "Increase audio delay".</param>
    /// <param name="get">The value now.</param>
    /// <param name="set">Takes a new one, which the model keeps within its limits.</param>
    /// <param name="step">One press.</param>
    /// <param name="usual">The default.</param>
    /// <param name="text">The value in words.</param>
    public PanelStepper(string label, string name, Func<double> get, Action<double> set, double step, double usual, Func<double, string> text)
    {
        (_get, _usual, _text) = (get, usual, text);
        Classes.Add("filmStepper");
        AutomationProperties.SetLiveSetting(_value, AutomationLiveSetting.Polite);
        _reset = Make(new Button(), FilmIcon.Replay, $"Reset {name}", () => usual);
        ToolTip.SetTip(_reset, new TipText("Reset"));
        _fewer = Make(new RepeatButton(), FilmIcon.Minus, $"Decrease {name}", () => get() - step);
        var more = Make(new RepeatButton(), FilmIcon.Plus, $"Increase {name}", () => get() + step);
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _reset, _fewer, _value, more } };
        SetDock(steps, Dock.Right);
        Children.Add(steps);
        Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        Refresh();

        Button Make(Button button, FilmIcon icon, string spoken, Func<double> to)
        {
            button.Classes.Add("filmStep");
            button.Content = new Glyph { Icon = icon };
            AutomationProperties.SetName(button, spoken);
            button.Click += (_, _) =>
            {
                set(to());
                Refresh();
            };
            return button;
        }
    }

    public void Refresh()
    {
        var value = _get();
        _value.Text = _text(value);

        // It keeps its place, or the others would move under the pointer. A press on it leaves the focus on a hidden button.
        var differs = Math.Abs(value - _usual) > 0.001;
        if (!differs && _reset.IsFocused) _fewer.Focus();
        _reset.Opacity = differs ? 1 : 0;
        _reset.IsEnabled = differs;
    }
}
