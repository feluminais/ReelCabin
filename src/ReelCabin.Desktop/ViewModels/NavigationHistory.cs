namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The pages left behind and the pages Back left, as a browser keeps them. Opening a page from anywhere but Back and
/// Forward drops the forward list. Each list keeps the newest <see cref="Limit"/> pages, so an evening of browsing does
/// not keep every title page it saw in memory.
/// </summary>
public sealed class NavigationHistory
{
    public const int Limit = 50;

    private readonly LinkedList<PageViewModel> _back = new();
    private readonly LinkedList<PageViewModel> _forward = new();

    /// <summary><paramref name="current"/> is left for <paramref name="next"/>. Opening the same page again changes nothing.</summary>
    public void Leave(PageViewModel current, PageViewModel next)
    {
        if (ReferenceEquals(current, next)) return;

        Push(_back, current);
        _forward.Clear();
    }

    /// <summary>The page to return to, with <paramref name="current"/> kept for Forward. Null when there is none.</summary>
    public PageViewModel? Back(PageViewModel current) => Step(_back, _forward, current);

    /// <summary>The page Back left, with <paramref name="current"/> kept for Back. Null when there is none.</summary>
    public PageViewModel? Forward(PageViewModel current) => Step(_forward, _back, current);

    private static PageViewModel? Step(LinkedList<PageViewModel> from, LinkedList<PageViewModel> to, PageViewModel current)
    {
        if (from.Last is not { } last) return null;

        from.RemoveLast();
        Push(to, current);
        return last.Value;
    }

    private static void Push(LinkedList<PageViewModel> list, PageViewModel page)
    {
        list.AddLast(page);
        if (list.Count > Limit) list.RemoveFirst();
    }
}
