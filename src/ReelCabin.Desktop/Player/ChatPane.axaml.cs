using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The chat, made when it opens and gone when it closes. It follows the newest message, unless the reader went up to older ones.
/// </summary>
public partial class ChatPane : UserControl
{
    private const double HeadingHeight = 40;
    private const double TitleSize = 14;
    private const double AtEnd = 4;

    private bool _follows = true;

    public ChatPane()
    {
        InitializeComponent();
        Tips.Name(SendButton, "Send", "Enter");
        Messages.ItemTemplate = new FuncDataTemplate<PartyChatLine>((line, _) => line is null ? null : Draw(line));
        Scroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.Y == 0 && e.ViewportDelta.Y == 0)
                _follows = Scroll.Offset.Y >= Scroll.Extent.Height - Scroll.Viewport.Height - AtEnd;
            else if (_follows)
                Scroll.ScrollToEnd();
        };

        // A message that wasn't sent comes back, and the writer goes on where it ends.
        Box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && string.IsNullOrEmpty(e.GetOldValue<string?>())) Dispatcher.UIThread.Post(CaretToEnd, DispatcherPriority.Render);
        };
    }

    /// <summary>What takes the keyboard, from top to bottom.</summary>
    internal IEnumerable<Control> Stops => [ControlButton, ContinueButton, LeaveButton, Box, SendButton];

    /// <summary>Puts the heading in line with the window's title strip.</summary>
    /// <param name="scale">How much larger the chat is drawn than the strip.</param>
    /// <param name="left">Where the heading starts, in the strip's own units.</param>
    internal void AlignHeading(double scale, double left) =>
        (Heading.LineHeight, Heading.FontSize, Heading.Margin) = (HeadingHeight / scale, TitleSize / scale, new Thickness(left / scale, 0, 12, 0));

    /// <summary>The first frame has the newest message at the bottom.</summary>
    internal void ShowNewest()
    {
        UpdateLayout();
        Scroll.ScrollToEnd();
        UpdateLayout();
    }

    internal void Send()
    {
        if (DataContext is not PartyChatViewModel chat || !chat.SendCommand.CanExecute(null)) return;
        _follows = true;
        chat.SendCommand.Execute(null);
    }

    /// <summary>Empties the message box. False when there is nothing in it.</summary>
    internal bool Clear()
    {
        if (string.IsNullOrEmpty(Box.Text)) return false;
        Box.Text = "";
        return true;
    }

    // The box remembers its caret while it is empty, but draws it at the start. It draws it again only when the index changes.
    private void CaretToEnd()
    {
        Box.CaretIndex = 0;
        Box.CaretIndex = Box.Text?.Length ?? 0;
    }

    // A message by the mouse leaves the keyboard where the next one is written.
    private void OnSend(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        _follows = true;
        Box.Focus();
    });

    // Only the controls a line needs: there can be 200 of them.
    private static Control Draw(PartyChatLine line)
    {
        if (line.IsEvent) return new TextBlock { Text = line.Text, Classes = { "filmEvent" } };
        var words = new SelectableTextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap, IsTabStop = false };
        AutomationProperties.SetName(words, line.Spoken);
        if (!line.ShowsName) return words;
        return new StackPanel { Children = { new TextBlock { Text = line.Name, Classes = { "filmWho" } }, words } };
    }
}
