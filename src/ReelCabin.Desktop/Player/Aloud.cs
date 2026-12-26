using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// Reads out what happens over the film, for a screen reader. It is never drawn and never hidden: Windows hears only from parts it
/// already knows, and what shows over the film has just appeared.
/// </summary>
public sealed class Aloud : TextBlock
{
    public Aloud()
    {
        (Width, Height, Opacity, IsHitTestVisible) = (1, 1, 0, false);
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Top);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <param name="text">What is read.</param>
    /// <param name="atOnce">Before the rest of what is being read now.</param>
    public void Say(string text, bool atOnce = false)
    {
        AutomationProperties.SetLiveSetting(this, atOnce ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        Text = text == Text ? text + " " : text; // only a change is read, and the same words again are news too
    }
}
