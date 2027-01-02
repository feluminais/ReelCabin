using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The "More like this" row on the page of a library title: other titles of the library with the same people, genres or
/// keywords. It has a load of its own, so a slow answer leaves the rest of the page alone. With nothing close enough there
/// is no row.
/// </summary>
public sealed partial class SimilarTitlesViewModel : ObservableObject, ICardPage
{
    private readonly int _titleId;
    private readonly TitleServices _s;
    private readonly TitleNavigation _nav;
    private readonly BackgroundQuery _query;

    public SimilarTitlesViewModel(int titleId, TitleServices services, TitleNavigation navigation)
    {
        _titleId = titleId;
        _s = services;
        _nav = navigation;
        _query = new BackgroundQuery(services.Hub, "similar titles", capabilities: services.Capabilities);
    }

    public event Action<string?, int>? FocusRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCards))]
    public partial IReadOnlyList<PosterCardViewModel> Cards { get; private set; } = [];

    public bool HasCards => Cards.Count > 0;

    public Task RefreshAsync()
    {
        var known = PosterCards.Index(Cards);
        return _query.RunAsync(
            () => PosterCards.Build(_s.Library.SimilarTo(_titleId, HomeViewModel.RowLimit), known, CardOf),
            cards =>
            {
                if (!PosterCards.SameCards(Cards, cards)) Cards = cards;
            });
    }

    private PosterCardViewModel CardOf(TitleCard title)
    {
        var card = PosterCardViewModel.For(title, _s.Posters, c => _nav.OpenTitle?.Invoke(c.TitleId))
            .Limit(_s.VisibleRatings, RatingPlace.Cards);
        if (_nav.Cards is { } menu) card.Menu = () => menu.ForCard(card, this);
        return card;
    }

    public async Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items)
    {
        var from = items.Count > 0 ? items[0] : null;
        var place = from is PosterCardViewModel card ? Cards.ToList().IndexOf(card) : 0;
        await RefreshAsync();
        FocusRequested?.Invoke(from?.Key, place);
    }
}
