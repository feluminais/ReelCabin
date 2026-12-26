using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player;

// Watch together: the card before the start, the chat beside the picture, and bubbles over it while the chat is closed.
public partial class PlayerView
{
    private const double ChatWidth = 320;
    private const double NarrowChatWidth = 280;

    // Of the window, and of what is left of it for the picture. With less than that the chat covers the player.
    private const double NarrowWindow = 900;
    private const double LeastPicture = 400;

    private const double BubblesBottom = 96;
    private const double CardBottom = 88;
    private const double HeadingLeft = 12;
    private const double WindowButtonWidth = 46;

    private LobbyCard? _lobby;
    private ChatPane? _chat;
    private ChatBubbles? _bubbles;
    private bool _wantsChat;
    private bool _chatCovers;

    private bool IsChatOpen => _chat is not null;

    /// <summary>The viewer writes a message, so the keys are letters.</summary>
    private bool IsWriting => _chat?.Box.IsFocused == true;

    private void ListenToRoom(PlayerModel model)
    {
        Side.AddHandler(PointerPressedEvent, (_, _) => ClosePanel(), handledEventsToo: true);
        if (model.Parts.Chat is not { } chat) return;
        chat.PropertyChanged += OnChatChanged;
        chat.Bubbles.CollectionChanged += (_, _) => UpdateBubbles();
    }

    private void OnChatChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PartyChatViewModel.IsAvailable)) UpdateChat();
        if (e.PropertyName == nameof(PartyChatViewModel.Heard) && _isOn && _model?.Parts.Chat?.Heard is { } line) Heard.Say(line.Spoken);
        if (e.PropertyName is nameof(PartyChatViewModel.IsAvailable) or nameof(PartyChatViewModel.Label) && _controls != Controls.Hidden) UpdateChatButton();
    }

    private void UpdateChatButton()
    {
        var chat = _model?.Parts.Chat;
        ChatButton.IsVisible = chat is { IsAvailable: true };
        if (chat is null) return;
        ChatButton.Classes.Set("open", IsChatOpen);
        ChatDot.IsVisible = chat.HasUnread;
        AutomationProperties.SetName(ChatButton, chat.Label);
    }

    private void OnChat(object? sender, RoutedEventArgs e) => ToggleChat();

    private void ToggleChat() => SetChat(!IsChatOpen);

    private void SetChat(bool open)
    {
        if (open) ClosePanel();
        _wantsChat = open;
        UpdateChat();
        Poke();
    }

    /// <summary>Opens the chat with the keyboard in its message box.</summary>
    private void Write()
    {
        SetChat(true);
        _chat?.Box.Focus();
    }

    // Closed, there is no chat to lay out or to keep up to date.
    private void UpdateChat()
    {
        if (_model is not { Parts.Chat: { } chat } model) return;
        if (!chat.IsAvailable) _wantsChat = false;
        var on = _isOn && _wantsChat && model.Problem is null;
        if (on == IsChatOpen) return;
        chat.IsOpen = on;
        if (on)
        {
            _chat = new ChatPane { DataContext = chat };
            Side.Child = _chat;
            _bubbles?.Clear();
        }
        else
        {
            if (Side.IsKeyboardFocusWithin) Focus();
            Side.Child = null;
            _chat = null;
        }

        _overControl = false; // the row moves away under a pointer that rests
        PlaceChat();
        _chat?.ShowNewest();
        if (_controls != Controls.Hidden) UpdateChatButton();
        if (_chatCovers && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: false }) Focus();
    }

    // Beside the picture, which gets smaller. Or over the whole player, when the picture would get too small.
    private void PlaceChat()
    {
        var width = Bounds.Width / UiScale;
        var side = width >= NarrowWindow ? ChatWidth : NarrowChatWidth;
        var covers = IsChatOpen && width - side < LeastPicture;
        Side.IsVisible = IsChatOpen;
        Side.Width = covers ? width : side;
        Area.IsVisible = !covers;
        Surface.Margin = new Thickness(0, 0, IsChatOpen && !covers ? side * UiScale : 0, 0);

        // The title ends where the chat begins. Over the whole player the strip is the chat's own, and Back closes it.
        var stripScale = IsFullScreen ? UiScale : 1;
        var buttons = IsFullScreen ? 0 : WindowButtons.Children.Count * WindowButtonWidth;
        ChatRoom.Width = IsChatOpen && !covers ? Math.Max(0, side * UiScale / stripScale - buttons) : 0;
        TitleLine.IsVisible = !covers;
        _chat?.AlignHeading(UiScale / stripScale, covers ? BackButton.Margin.Left + BackButton.Width + BackButton.Margin.Right : HeadingLeft * UiScale / stripScale);
        if (covers == _chatCovers) return;
        _chatCovers = covers;
        if (covers) Tips.Name(BackButton, "Close chat", "Esc");
        else Tips.Name(BackButton, "Back", "Esc");
    }

    // The message box has the keyboard: letters are letters, and only these mean something else.
    private bool TakeBoxKey(KeyEventArgs e)
    {
        switch (e)
        {
            case { Key: Key.Enter, KeyModifiers: KeyModifiers.None }:
                _chat!.Send();
                return true;
            case { Key: Key.Escape, KeyModifiers: KeyModifiers.None }:
                if (_chat!.Clear()) return true;
                if (_chatCovers) SetChat(false);
                else Focus();
                return true;
            case { Key: Key.F11, KeyModifiers: KeyModifiers.None }:
                ToggleFullScreen();
                return true;
            default:
                return false;
        }
    }

    private IEnumerable<Control> SideStops() => _chat?.Stops ?? [];

    private void ShowLobby(bool on)
    {
        if (on == (_lobby is not null) || _model?.Parts.People is not { } people) return;
        if (on)
        {
            _lobby = new LobbyCard(_model.Parts.Chat is { IsAvailable: true } ? ToggleChat : null) { DataContext = people };
            Centre.Children.Add(_lobby);
            return;
        }

        if (_lobby!.IsKeyboardFocusWithin) Focus();
        Centre.Children.Remove(_lobby);
        _lobby = null;
    }

    private void UpdateBubbles()
    {
        if (!_isOn || IsChatOpen || _model?.Parts.Chat is not { } chat) return;
        if (_bubbles is null)
        {
            if (chat.Bubbles.Count == 0) return;
            _bubbles = new ChatBubbles(_model.Parts.Time);
            Area.Children.Insert(Area.Children.IndexOf(News), _bubbles);
        }

        PlaceBubbles();
        _bubbles.Show(chat.Bubbles);
    }

    // Above the row, and above the next episode where that is.
    private void PlaceBubbles()
    {
        if (_bubbles is not { } bubbles) return;
        var bottom = BubblesBottom;
        if (_card is { IsVisible: true } card)
        {
            card.Measure(Area.Bounds.Size);
            bottom = CardBottom + card.DesiredSize.Height - card.Margin.Bottom + 8;
        }

        if (bubbles.Margin.Bottom != bottom) bubbles.Margin = new Thickness(16, 48, 16, bottom);
    }
}
