using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

/// <summary>One line over the picture: what was just pressed, for a moment, or what the viewer waits for, while it lasts.</summary>
public sealed class NewsLine : Border
{
    private readonly Glyph _icon = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Spinner _turns = new() { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _words = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private Fade? _fade;
    private UiTimer? _over;
    private PlayerNews? _said;
    private PlayerNews? _standing;

    public NewsLine()
    {
        Classes.Add("filmNote");
        (IsVisible, IsHitTestVisible) = (false, false);
        Padding = new Thickness(12, 7);
        AutomationProperties.SetLiveSetting(_words, AutomationLiveSetting.Polite);
        var line = new DockPanel { HorizontalSpacing = 8, Children = { _icon, _turns, _words } };
        Child = line;
    }

    protected override Type StyleKeyOverride => typeof(Border);

    public string? Text => _words.Text;

    public void Attach(TimeProvider time)
    {
        _fade = new Fade(this, time);
        _over = new UiTimer(time, () =>
        {
            _said = null;
            Show();
        });
    }

    /// <summary>Goes before what stands there, and gives way to it again.</summary>
    public void Say(PlayerNews news)
    {
        _said = news;
        _over?.Start(news.Lasts);
        Show();
    }

    /// <summary>Stays until it is set to something else.</summary>
    public void Stand(PlayerNews? news)
    {
        _standing = news;
        Show();
    }

    /// <summary>Gone at once, with all it had to say.</summary>
    public void Clear()
    {
        _over?.Stop();
        (_said, _standing) = (null, null);
        _fade?.Snap(false);
    }

    private void Show()
    {
        var news = _said ?? _standing;
        if (news is not null)
        {
            _icon.Icon = news.Icon;
            _icon.IsVisible = news.Icon is not null;
            _turns.IsVisible = news.Waits && !StillMotion.On;
            _words.Text = news.Text;
        }

        _fade?.Set(news is not null);
    }
}
