using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player;

/// <summary>The newest lines of the chat over the picture, each until its time is over. Nothing here takes a click.</summary>
internal sealed class ChatBubbles : StackPanel
{
    private const double Widest = 280;
    private const int MostLines = 4;

    private readonly TimeProvider _time;
    private readonly Dictionary<PartyChatLine, Fade> _shown = [];

    public ChatBubbles(TimeProvider time)
    {
        _time = time;
        (Spacing, MaxWidth, IsHitTestVisible) = (6, Widest, false);
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Bottom);
    }

    /// <summary>Shows these lines. One that is no longer among them fades away.</summary>
    public void Show(IReadOnlyCollection<PartyChatLine> lines)
    {
        foreach (var gone in _shown.Keys.Except(lines).ToList())
        {
            _shown[gone].Set(false);
            _shown.Remove(gone);
        }

        foreach (var line in lines.Where(line => !_shown.ContainsKey(line)))
        {
            var bubble = Draw(line);
            Children.Add(bubble);
            var fade = new Fade(bubble, _time);
            _shown.Add(line, fade);
            fade.Set(true);
            bubble.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && !bubble.IsVisible) Children.Remove(bubble);
            };
        }
    }

    /// <summary>All of them away at once.</summary>
    public void Clear()
    {
        _shown.Clear();
        Children.Clear();
    }

    private static Border Draw(PartyChatLine line)
    {
        var words = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = MostLines, TextTrimming = TextTrimming.CharacterEllipsis };
        if (line.Name is { } name)
        {
            var who = new Run(name + "\u2002") { Classes = { "filmWho" } };
            words.Inlines!.AddRange([who, new Run(line.Text)]);
        }
        else
        {
            words.Text = line.Text;
            words.Classes.Add("filmEvent");
        }

        return new Border { Classes = { "filmBubble" }, Child = words, HorizontalAlignment = HorizontalAlignment.Right, IsVisible = false };
    }
}
