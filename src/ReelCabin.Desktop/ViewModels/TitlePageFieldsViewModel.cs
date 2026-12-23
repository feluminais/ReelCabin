using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A field the title page can show.</summary>
public sealed partial class TitlePageField(TitleFields field, string label, Action<TitlePageField, bool> changed) : ObservableObject
{
    private bool _applying;

    public TitleFields Field { get; } = field;

    public string Label => label;

    /// <summary>A source that is on gives it.</summary>
    [ObservableProperty]
    public partial bool CanShow { get; internal set; } = true;

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    partial void OnIsOnChanged(bool value)
    {
        if (!_applying) changed(this, value);
    }

    /// <summary>Shows the saved choice, which must not save it again.</summary>
    internal void Show(bool on)
    {
        _applying = true;
        IsOn = on;
        _applying = false;
    }
}

/// <summary>The fields that need the same key, under a line that says so. <paramref name="Needs"/> is null for the ones that can be shown.</summary>
public sealed record TitlePageFieldGroup(string? Needs, IReadOnlyList<TitlePageField> Fields)
{
    public bool HasNeeds => Needs is not null;
}

/// <summary>
/// The Title page part of Settings: which fields a movie's and a show's page shows. Fields no source that is on gives
/// come last, greyed, under the key they need. A viewer's PC does not know the sources, so there nothing is greyed.
/// </summary>
/// <param name="save">Saves a choice. When that fails, the field is set back through the callback: what was tried, then what is saved.</param>
/// <param name="knowsSources">The keys are this PC's own.</param>
public sealed partial class TitlePageFieldsViewModel(
    Action<Func<TitlePageSettings, TitlePageSettings>, Action<bool>, bool> save, bool knowsSources) : ObservableObject
{
    private readonly Dictionary<TitleKind, IReadOnlyList<TitlePageField>> _fields = [];
    private readonly Dictionary<TitleKind, IReadOnlyList<TitlePageFieldGroup>> _groups = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMovies), nameof(Groups))]
    public partial bool ShowsShows { get; private set; }

    public bool ShowsMovies => !ShowsShows;

    [RelayCommand]
    private void PickKind(bool shows) => ShowsShows = shows;

    public IReadOnlyList<TitlePageFieldGroup> Groups => _groups.GetValueOrDefault(Kind) ?? [];

    private TitleKind Kind => ShowsShows ? TitleKind.Show : TitleKind.Movie;

    /// <summary>Something differs from what a title page shows at first.</summary>
    public bool IsModified => _fields.Any(kind => Chosen(kind.Value) != FieldCatalog.OnPage(kind.Key));

    /// <summary>Shows the saved choices and what the sources that are on give.</summary>
    public void Show(AppSettings saved)
    {
        foreach (var kind in Enum.GetValues<TitleKind>())
        {
            if (!_fields.TryGetValue(kind, out var fields))
            {
                _fields[kind] = fields = FieldCatalog.All.Where(f => f.Sources(kind) != TitleSource.None)
                    .Select(f => new TitlePageField(f.Field, FieldLabels.Of(f.Field, kind), (field, on) => Save(kind, field, on))).ToList();
            }

            var shown = saved.TitlePage.Shown(kind);
            var given = knowsSources ? FieldCatalog.GivenBy(saved.SourcesOn, kind) : (TitleFields)(-1);
            foreach (var field in fields)
            {
                field.Show(shown.HasFlag(field.Field));
                field.CanShow = given.HasFlag(field.Field);
            }

            _groups[kind] = fields.GroupBy(f => f.CanShow ? null : NeedsOf(f.Field, kind))
                .OrderBy(g => g.Key is not null)
                .Select(g => new TitlePageFieldGroup(g.Key, g.ToList())).ToList();
        }

        OnPropertyChanged(nameof(Groups));
    }

    private void Save(TitleKind kind, TitlePageField field, bool on)
    {
        save(page =>
        {
            var chosen = on ? page.Shown(kind) | field.Field : page.Shown(kind) & ~field.Field;
            TitleFields? kept = chosen == FieldCatalog.OnPage(kind) ? null : chosen;
            return kind == TitleKind.Movie ? page with { Movies = kept } : page with { Shows = kept };
        }, field.Show, on);
        OnPropertyChanged(nameof(IsModified));
    }

    private static TitleFields Chosen(IEnumerable<TitlePageField> fields) =>
        fields.Where(f => f.IsOn).Aggregate(TitleFields.None, (set, f) => set | f.Field);

    // The keys that would bring it. Wikidata is no better way to a field a key gives.
    private static string NeedsOf(TitleFields field, TitleKind kind) =>
        (FieldCatalog.All.First(f => f.Field == field).Sources(kind) & ~TitleSource.Wikidata) switch
        {
            TitleSource.Tmdb => "Needs a TMDB key",
            TitleSource.Omdb => "Needs an OMDb key",
            _ => "Needs a TMDB or OMDb key",
        };
}
