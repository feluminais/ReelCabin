using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;

namespace ReelCabin.Desktop.Player;

/// <summary>What a control does and its key, as its tooltip shows them.</summary>
public sealed record TipText(string Text, string? Key = null);

internal static class Tips
{
    /// <summary>Draws a <see cref="TipText"/>: the words, then the key on a cap. A view adds it to its data templates.</summary>
    public static readonly IDataTemplate Template = new FuncDataTemplate<TipText>((tip, _) =>
    {
        var words = new TextBlock { Text = tip?.Text, VerticalAlignment = VerticalAlignment.Center };
        if (tip?.Key is not { } key) return words;
        var cap = new Border { Classes = { "kbd" }, Child = new TextBlock { Text = key }, VerticalAlignment = VerticalAlignment.Center };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { words, cap } };
    });

    /// <summary>Gives a control its tooltip, which is also its name for a screen reader.</summary>
    public static void Name(Control control, string text, string? key = null)
    {
        Show(control, new TipText(text, key));
        AutomationProperties.SetName(control, text);
        if (key is not null) AutomationProperties.SetAcceleratorKey(control, key);
    }

    /// <summary>Only the tooltip, for a control with a name of its own. Null takes it away.</summary>
    public static void Show(Control control, TipText? tip)
    {
        if (!Equals(tip, ToolTip.GetTip(control))) ToolTip.SetTip(control, tip);
    }
}

/// <summary>Whole steps from a wheel. A touchpad sends many small parts of one.</summary>
internal struct WheelSteps
{
    private double _left;

    public int Take(double delta)
    {
        if (Math.Sign(delta) != Math.Sign(_left)) _left = 0;
        _left += delta;
        var steps = (int)Math.Truncate(_left);
        _left -= steps;
        return steps;
    }
}
