namespace ReelCabin.Desktop.ViewModels;

/// <summary>One line of a card's menu, which the selection bar draws as a button.</summary>
/// <param name="Header">The words on it.</param>
/// <param name="Run">What choosing it does; null for a separator or an entry that opens a submenu.</param>
public sealed record MenuEntry(string Header, Func<Task>? Run = null)
{
    /// <summary>The entries under this one, asked for when it opens so they are current; null for a plain entry.</summary>
    public Func<IReadOnlyList<MenuEntry>>? Submenu { get; init; }

    /// <summary>A second half on the same row that opens a submenu (e.g. "Resume | Resume in"); null for a plain entry.</summary>
    public MenuEntry? Split { get; init; }

    /// <summary>Removes something, so it is drawn in the warning colour.</summary>
    public bool IsDanger { get; init; }

    public bool IsSeparator { get; init; }

    /// <summary>A program whose icon is drawn before the header (see <see cref="PlayerIcons"/>); null for none.</summary>
    public string? IconPath { get; init; }

    /// <summary>Drawn with a tick: what it switches is on now, and choosing it switches that off.</summary>
    public bool IsChecked { get; init; }

    /// <summary>Short subtle tag drawn on the right of the row (e.g. "edited"); null for none.</summary>
    public string? Badge { get; init; }

    public static MenuEntry Separator { get; } = new("") { IsSeparator = true };
}
