using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A genre, actor or other value under a title's description. <see cref="Open"/> shows its page. Null for plain text.</summary>
/// <param name="HasNext">A dot follows it: it is not the last one. A wrapped line ends with the dot rather than starting with it.</param>
/// <param name="Role">The actor's character. Null for a genre, or when the source gives none.</param>
/// <param name="Photo">The actor's photo, shown on hover and changed from the name's menu. Null for a genre.</param>
/// <param name="Episodes">How many episodes of a show the actor is in. Null for a film or a genre.</param>
public sealed record FactLink(string Name, string? Role, bool HasNext, IRelayCommand? Open, PersonPhoto? Photo = null, int? Episodes = null)
{
    public bool CanOpen => Open is not null;

    public bool HasRole => Role is not null;

    public bool HasEpisodes => Episodes is not null;

    public string? EpisodesText => Episodes switch
    {
        null => null,
        1 => "1 episode",
        var n => $"{n} episodes",
    };
}

/// <summary>
/// The genres, facts and cast under a title's description, as far as <see cref="Fields"/> shows them. The first-billed
/// names come with the title. The whole cast, with roles, arrives when the source has answered, and replaces them. A page
/// refresh that brings only the names again keeps the whole cast it already has for the same title. A show's cast is ordered by episodes, so its regulars lead and
/// one-episode parts trail. "Show all" swaps the inline names for the whole cast in a box of its own, filtered by actor
/// or role.
/// </summary>
/// <param name="photos">Where actors' photos come from. Null shows none.</param>
/// <param name="openSite">Opens a page on another site: the site's name and the address. Null shows no such pages.</param>
public sealed partial class TitleFactsBlock(
    Action<BrowseTarget>? openBrowse, PersonPhotos? photos = null, Action<string, string>? openSite = null) : ObservableObject
{
    /// <summary>How many actors show before "Show all".</summary>
    public const int Shown = 8;

    private (int TmdbId, TitleKind Kind)? _key;
    private TitleKind _kind;
    private IReadOnlyList<CastMember> _names = [];
    private IReadOnlyList<CastMember>? _full;
    private TitleFacts? _facts;
    private TitleDetails? _details;
    private readonly FactRows _rows = new(openBrowse, openSite);

    /// <summary>The fields the page shows. Read when the title's facts arrive, so it is set before them.</summary>
    public TitleFields Fields { get; set; } = FieldCatalog.OnPage(TitleKind.Movie);

    /// <summary>The facts that have no place of their own on the page, a line each.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    public partial IReadOnlyList<FactRow> Rows { get; private set; } = [];

    public bool HasRows => Rows.Count > 0;

    /// <summary>The line the title is sold with. Null when it has none or the page does not show it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTagline))]
    public partial string? Tagline { get; private set; }

    public bool HasTagline => Tagline is not null;

    /// <summary>Opens the article the description is from. Null when it is from another source, or the page has no description.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArticle))]
    public partial IRelayCommand? OpenArticle { get; private set; }

    public bool HasArticle => OpenArticle is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGenres), nameof(HasAny))]
    public partial IReadOnlyList<FactLink> Genres { get; private set; } = [];

    public bool HasGenres => Genres.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCast), nameof(HasAny), nameof(ShowsFirstNames), nameof(ShowsFullCast))]
    public partial IReadOnlyList<FactLink> Cast { get; private set; } = [];

    public bool HasCast => Cast.Count > 0;

    private bool AlwaysShowFullCast => _kind == TitleKind.Movie;

    /// <summary>Movies always show the full scrollable actor box. Shows open it via "Show all".</summary>
    public bool ShowsFullCast => HasCast && (AlwaysShowFullCast || Expanded);

    /// <summary>The first-billed names show inline only while collapsed: expanded, the box lists them.</summary>
    public bool ShowsFirstNames => HasCast && !ShowsFullCast;

    public bool ShowToggle => !AlwaysShowFullCast && CanExpand;

    public bool ShowFilter => ShowsFullCast && (_count > Shown || CastFilter.Length > 0);

    public bool ShowCastHeader => ShowToggle || ShowFilter;

    public bool HasAny => HasGenres || HasCast;

    /// <summary>Show how many episodes of a show each actor appears in.</summary>
    [ObservableProperty]
    public partial bool ShowEpisodes { get; set; }

    partial void OnShowEpisodesChanged(bool value)
    {
        if (_full is not null || _names.Count > 0) Rebuild();
    }

    /// <summary>The whole cast while shown in the box, narrowed by <see cref="CastFilter"/>. Empty while collapsed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatch))]
    public partial IReadOnlyList<FactLink> FullCast { get; private set; } = [];

    /// <summary>Part of an actor's name or of a role.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoMatch), nameof(ShowFilter), nameof(ShowCastHeader))]
    public partial string CastFilter { get; set; } = "";

    public bool NoMatch => ShowsFullCast && FullCast.Count == 0 && CastFilter.Length > 0;

    private IReadOnlyList<FactLink> _fullLinks = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText), nameof(NoMatch), nameof(ShowsFirstNames), nameof(ShowsFullCast), nameof(ShowFilter), nameof(ShowCastHeader))]
    public partial bool Expanded { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText), nameof(ShowAllText), nameof(ShowToggle), nameof(ShowCastHeader))]
    public partial bool CanExpand { get; private set; }

    private int _count;

    public string ShowAllText => $"Show all {_count}";

    public string ToggleText => Expanded ? "Show less" : ShowAllText;

    /// <summary>What the title itself carries: its genres and first-billed names. Null clears the block.</summary>
    public void ShowFacts(int? tmdbId, TitleKind kind, TitleFacts? facts)
    {
        _kind = kind;
        Keep(tmdbId, kind);
        _facts = facts;
        var genres = Fields.HasFlag(TitleFields.Genres) ? facts?.Genres ?? [] : [];
        Genres = genres.Select((g, i) => new FactLink(g, null, i < genres.Count - 1, new RelayCommand(() => OpenGenre(g)))).ToList();
        _names = facts?.Cast.Select(p => new CastMember(p.Id, p.Name)).ToList() ?? [];
        Rebuild();
        RebuildRows();
    }

    /// <summary>All the source sent for the title's page: the whole cast and the fields a card does not carry. Null keeps what is shown.</summary>
    public void ShowDetails(int tmdbId, TitleKind kind, TitleDetails? details)
    {
        if (details is null || _key != (tmdbId, kind)) return;

        _details = details;
        ShowCast(tmdbId, kind, details.Cast);
        RebuildRows();
    }

    private void RebuildRows()
    {
        Tagline = Fields.HasFlag(TitleFields.Tagline) ? _details?.Extras?.Tagline : null;
        OpenArticle = Fields.HasFlag(TitleFields.Description) && openSite is not null && _details?.OverviewUrl is { } article
            ? new RelayCommand(() => openSite("Wikipedia", article))
            : null;
        Rows = _rows.Of(new FactSource(_kind, _key?.TmdbId, _facts, _details), Fields);
    }

    /// <summary>The whole cast the source sent for the title. Null keeps what is shown.</summary>
    public void ShowCast(int tmdbId, TitleKind kind, IReadOnlyList<CastMember>? cast)
    {
        if (cast is null || _key != (tmdbId, kind)) return;

        _full = cast;
        Rebuild();
    }

    private void Keep(int? tmdbId, TitleKind kind)
    {
        var key = tmdbId is { } id ? (id, kind) : ((int, TitleKind)?)null;
        if (key == _key) return;

        _key = key;
        _full = null;
        _details = null;
        Expanded = false;
        CastFilter = "";
    }

    private void Rebuild()
    {
        // OrderByDescending is stable: actors with as many episodes keep the source's billing order.
        IReadOnlyList<CastMember> all = !Fields.HasFlag(TitleFields.Cast) ? [] : _full is { Count: > 0 } ? _full : _names;
        if (all.Any(m => m.Episodes is not null)) all = all.OrderByDescending(m => m.Episodes ?? 0).ToList();
        _count = all.Count;
        CanExpand = all.Count > Shown;
        if (!CanExpand || AlwaysShowFullCast) Expanded = false;
        var shown = all.Take(Shown).ToList();
        Cast = shown.Select((m, i) => Link(m, i < shown.Count - 1)).ToList();
        _fullLinks = ShowsFullCast ? all.Select(m => Link(m, false)).ToList() : [];
        OnPropertyChanged(nameof(ToggleText));
        OnPropertyChanged(nameof(ShowAllText));
        OnPropertyChanged(nameof(ShowToggle));
        OnPropertyChanged(nameof(ShowsFullCast));
        OnPropertyChanged(nameof(ShowsFirstNames));
        OnPropertyChanged(nameof(ShowFilter));
        OnPropertyChanged(nameof(ShowCastHeader));
        Filter();
    }

    private FactLink Link(CastMember m, bool hasNext) =>
        new(m.Name, m.Role, hasNext, new RelayCommand(() => OpenPerson(m)),
            photos is null ? null : new PersonPhoto(m.Id, m.Name, m.ProfilePath, photos),
            ShowEpisodes ? m.Episodes : null);

    partial void OnCastFilterChanged(string value) => Filter();

    private void Filter()
    {
        var typed = TitleNormalizer.Normalize(CastFilter);
        FullCast = typed.Length == 0
            ? _fullLinks
            : _fullLinks.Where(l => Matches(l.Name) || (l.Role is { } role && Matches(role))).ToList();

        bool Matches(string text) => TitleNormalizer.Normalize(text).Contains(typed, StringComparison.Ordinal);
    }

    [RelayCommand]
    private void Toggle()
    {
        Expanded = !Expanded;
        if (!Expanded) CastFilter = "";
        Rebuild();
    }

    private void OpenGenre(string genre) => openBrowse?.Invoke(BrowseTarget.Of(new Facet(FacetKind.Genre, genre, 0)));

    // The person's page: their titles in the library and, for a TMDB person, what else they acted in. OMDb's made-up
    // ids are negative and mean nothing to TMDB.
    private void OpenPerson(CastMember person) =>
        openBrowse?.Invoke(BrowseTarget.Of(new Facet(FacetKind.Actor, person.Name, 0, Math.Max(person.Id, 0))));
}
