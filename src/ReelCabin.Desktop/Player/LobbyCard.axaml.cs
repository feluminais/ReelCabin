using Avalonia.Controls;

namespace ReelCabin.Desktop.Player;

/// <summary>Who is in the room before it starts, and the host's button to start it.</summary>
public partial class LobbyCard : UserControl
{
    public LobbyCard() => InitializeComponent();

    /// <param name="openChat">Null in a room without a chat.</param>
    internal LobbyCard(Action? openChat) : this()
    {
        ChatButton.IsVisible = openChat is not null;
        ChatButton.Click += (_, _) => openChat?.Invoke();
    }

    internal IEnumerable<Control> Stops => [StartButton, ChatButton];
}
