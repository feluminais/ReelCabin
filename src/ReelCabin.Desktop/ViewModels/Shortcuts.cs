namespace ReelCabin.Desktop.ViewModels;

/// <summary>What a key does. <see cref="Keys"/> are alternatives.</summary>
public sealed record Shortcut(string Action, IReadOnlyList<ShortcutKey> Keys)
{
    public Shortcut(string action, params string[] keys)
        : this(action, keys.Select((key, i) => new ShortcutKey(key, IsAlternative: i > 0)).ToList())
    {
    }

    /// <summary>The keys in a sentence: "Menu or Shift+F10".</summary>
    public string KeysText => Keys.Count < 3
        ? string.Join(" or ", Keys.Select(k => k.Text))
        : $"{string.Join(", ", Keys.SkipLast(1).Select(k => k.Text))} or {Keys[^1].Text}";
}

/// <param name="Text">As it is drawn on the key cap, such as "Ctrl+F".</param>
/// <param name="IsAlternative">Another key for the same action comes before it.</param>
public sealed record ShortcutKey(string Text, bool IsAlternative);

/// <param name="Place">Where in the app the keys work.</param>
/// <param name="OwnerOnly">The place is missing on a PC that shows someone else's library.</param>
public sealed record ShortcutGroup(string Place, IReadOnlyList<Shortcut> Shortcuts, bool OwnerOnly = false);

/// <summary>
/// Every key the app handles, by where it works. Settings lists them all and the guide takes its keys from here, so a
/// key that changes in a view's key handler changes here too.
/// </summary>
public static class Shortcuts
{
    // MainWindow
    public static Shortcut Search { get; } = new("Search", "Ctrl+F");

    public static Shortcut Back { get; } = new("Go back", "Backspace", "Alt+←", "Browser Back");

    public static Shortcut Forward { get; } = new("Go forward", "→", "Alt+→", "Browser Forward");

    public static Shortcut Leave { get; } = new("Leave a title, an open collection or a list", "Esc");

    // SearchPalette
    public static Shortcut ClearSearch { get; } = new("Clear the text, then the filters, then close", "Esc");

    public static Shortcut RemoveFilter { get; } = new("Remove the last filter while the box is empty", "Backspace");

    // HomeView.PageRow
    public static Shortcut ContinueBack { get; } = new("Continue watching: previous titles", "Q");

    public static Shortcut ContinueNext { get; } = new("Continue watching: next titles", "E");

    public static Shortcut RecentBack { get; } = new("Recently added: previous titles", "A");

    public static Shortcut RecentNext { get; } = new("Recently added: next titles", "D");

    public static Shortcut UpcomingBack { get; } = new("Upcoming: previous titles", "Z");

    public static Shortcut UpcomingNext { get; } = new("Upcoming: next titles", "C");

    // PosterHost
    public static Shortcut Menu { get; } = new("Open the menu", "Menu", "Shift+F10");

    // CardSelection and CardGestures
    public static Shortcut Select { get; } = new("Select, or take out of the selection", "Ctrl+Click");

    public static Shortcut SelectRange { get; } = new("Select a range", "Shift+Click");

    public static Shortcut SelectAll { get; } = new("Select every title shown", "Ctrl+A");

    public static Shortcut EndSelection { get; } = new("End the selection", "Esc");

    public static IReadOnlyList<ShortcutGroup> Groups { get; } =
    [
        new("Everywhere", [Search, Back, Forward, Leave]),
        // PlayerView
        new("Player",
        [
            new("Play or pause", "Space", "K"),
            new("Skip back", "←", "J"),
            new("Skip forward", "→", "L"),
            new("Previous chapter", "Ctrl+←"),
            new("Next chapter", "Ctrl+→"),
            new("Volume", "↑", "↓"),
            new("Mute", "M"),
            new("Subtitles on or off", "S"),
            new("Audio and subtitles", "A"),
            new("Slower or faster", "[", "]"),
            new("Quality", "Q"),
            new("Episodes", "E"),
            new("Next episode", "Shift+N"),
            new("Full screen", "F", "F11"),
            new("Mini player", "I"),
            new("Chat", "C"),
            new("Write a message", "Enter"),
            new("One frame back or forward, while paused", ",", "."),
            new("Close the panel, leave full screen, then close the player", "Esc"),
        ]),
        new("Home", [ContinueBack, ContinueNext, RecentBack, RecentNext, UpcomingBack, UpcomingNext]),
        new("Posters", [Menu]),
        new("Movies, Shows, lists and collections",
        [
            Select, SelectRange, SelectAll, EndSelection,
            new("Cancel a drag", "Esc"), // CardDrag
        ], OwnerOnly: true),
        // SearchPalette
        new("Search",
        [
            new("Move through the results", "↑", "↓"),
            new("Open the result", "Enter"),
            ClearSearch, RemoveFilter,
        ]),
        // FilterBar, TitleView's cast filter, CollectionsView's Add titles and FixMatchPickerView, then RenameBox,
        // EditedRatingsView, the account forms and ConnectView
        new("Text boxes",
        [
            new("Clear a title or cast filter", "Esc"),
            new("Save a name, password or rating, or use an invite", "Enter"),
            new("Cancel the change", "Esc"),
        ]),
        // ComboBoxSearch
        new("Dropdown lists",
        [
            new("Jump to an entry by typing its name", "A–Z"),
            new("Delete the last letter typed", "Backspace"),
        ]),
        new("Dialogs",
        [
            new("Press the default button", "Enter"),
            new("Cancel or close", "Esc"),
        ]),
        // PosterDialog, then PhotoEditorDialog
        new("Change poster",
        [
            new("Paste a picture", "Ctrl+V", "Shift+Insert"),
            new("Close the Upload menu", "Esc", "Backspace"),
        ], OwnerOnly: true),
        new("Edit poster", [new("Move the photo", "←", "→", "↑", "↓")], OwnerOnly: true),
        // KeyGuidePanel and GuidePanel
        new("Guide", [new("Save an API key", "Enter"), new("Close", "Esc")], OwnerOnly: true),
    ];
}
