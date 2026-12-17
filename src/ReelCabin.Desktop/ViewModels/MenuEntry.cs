namespace ReelCabin.Desktop.ViewModels;

/// <summary>One line of a card's menu, which the selection bar draws as a button.</summary>
/// <param name="Header">The words on it.</param>
/// <param name="Run">What choosing it does. Null for a separator or an entry that opens a submenu.</param>
public sealed record MenuEntry(string Header, Func<Task>? Run = null)
{
    /// <summary>The entries under this one, asked for when it opens so they are current. Null for a plain entry.</summary>
    public Func<IReadOnlyList<MenuEntry>>? Submenu { get; init; }

    /// <summary>A second half on the same row that opens a submenu (e.g. "Resume | Resume in"). Null for a plain entry.</summary>
    public MenuEntry? Split { get; init; }

    /// <summary>Removes something, so it is drawn in the warning colour.</summary>
    public bool IsDanger { get; init; }

    public bool IsSeparator { get; init; }

    /// <summary>A program whose icon is drawn before the header (see <see cref="PlayerIcons"/>). Null for none.</summary>
    public string? IconPath { get; init; }

    /// <summary>Drawn with a tick: what it switches is on now, and choosing it switches that off.</summary>
    public bool IsChecked { get; init; }

    /// <summary>Short subtle tag drawn on the right of the row (e.g. "edited"). Null for none.</summary>
    public string? Badge { get; init; }

    public static MenuEntry Separator { get; } = new("") { IsSeparator = true };

    /// <summary>The groups in order, a separator between two that both have entries.</summary>
    public static IReadOnlyList<MenuEntry> Grouped(params IEnumerable<IEnumerable<MenuEntry>> groups)
    {
        var entries = new List<MenuEntry>();
        foreach (var group in groups)
        {
            var items = group.ToList();
            if (items.Count == 0) continue;
            if (entries.Count > 0) entries.Add(Separator);
            entries.AddRange(items);
        }

        return entries;
    }
}
