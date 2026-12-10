using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A page whose cards can be selected: a poster grid or a full list.</summary>
public interface ISelectionPage
{
    CardSelection Selection { get; }
}

/// <summary>
/// The selection of a page of title cards, for acting on several at once. It starts with Ctrl+click, Shift+click,
/// click-and-hold or Ctrl+A. From then on a click toggles a card. It ends with Escape, Cancel or when its last card is
/// taken out. Only cards the page shows are ever selected, so nothing out of sight is acted on. Any grid of cards can
/// use it: it needs the cards in the order shown, and what to offer for them.
/// </summary>
public sealed partial class CardSelection : ObservableObject
{
    private readonly Func<IEnumerable<PosterCardViewModel>> _shown;
    private readonly Func<IReadOnlyList<PosterCardViewModel>, IReadOnlyList<MenuEntry>> _actions;
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private string? _anchor; // where a Shift+click range starts

    /// <param name="shown">The cards the page shows now, in order.</param>
    /// <param name="enabled">False where there is nothing to do with several titles (a viewer).</param>
    /// <param name="actions">What the selection bar offers for the selected cards.</param>
    public CardSelection(
        Func<IEnumerable<PosterCardViewModel>> shown, bool enabled,
        Func<IReadOnlyList<PosterCardViewModel>, IReadOnlyList<MenuEntry>> actions)
    {
        _shown = shown;
        _actions = actions;
        IsEnabled = enabled;
    }

    /// <summary>A page switches it off while a click on a card means something else.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>Cards are selected: clicks toggle them and the selection bar shows.</summary>
    [ObservableProperty]
    public partial bool IsActive { get; private set; }

    [ObservableProperty]
    public partial string CountText { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<MenuEntry> Actions { get; private set; } = [];

    public int Count => _keys.Count;

    /// <summary>Raised when the selection ends, with the key of the card it was last about, so the focus can go back to it.</summary>
    public event Action<string?>? Ended;

    public bool Contains(PosterCardViewModel card) => _keys.Contains(card.Key);

    /// <summary>The selected cards in the order the page shows them.</summary>
    public IReadOnlyList<PosterCardViewModel> Selected() => _shown().Where(Contains).ToList();

    public void Toggle(PosterCardViewModel card)
    {
        if (!IsEnabled) return;

        if (!_keys.Remove(card.Key)) _keys.Add(card.Key);
        card.IsSelected = _keys.Contains(card.Key);
        _anchor = card.Key;
        Update();
    }

    /// <summary>Adds every card from the last one picked to this one.</summary>
    public void SelectRange(PosterCardViewModel card)
    {
        if (!IsEnabled) return;

        var shown = _shown().ToList();
        var to = shown.IndexOf(card);
        var from = shown.FindIndex(c => c.Key == _anchor);
        if (to < 0) return;
        if (from < 0)
        {
            from = to;
            _anchor = card.Key;
        }

        for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
        {
            _keys.Add(shown[i].Key);
            shown[i].IsSelected = true;
        }

        Update();
    }

    public void SelectAll()
    {
        if (!IsEnabled) return;

        foreach (var card in _shown())
        {
            _keys.Add(card.Key);
            card.IsSelected = true;
        }

        Update();
    }

    [RelayCommand]
    public void Clear()
    {
        if (_keys.Count == 0) return;

        _keys.Clear();
        foreach (var card in _shown()) card.IsSelected = false;
        Update();
    }

    /// <summary>
    /// The cards shown changed (a refresh, a filter, another collection): cards no longer shown leave the selection,
    /// and a card rebuilt for the same title stays in it.
    /// </summary>
    public void Sync()
    {
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in _shown())
        {
            card.IsSelected = _keys.Contains(card.Key);
            if (card.IsSelected) present.Add(card.Key);
        }

        _keys.IntersectWith(present);
        Update();
    }

    /// <summary>A click or a key press on a card. True when it was about the selection, so it must not open the card.</summary>
    public bool Click(PosterCardViewModel card, KeyModifiers modifiers)
    {
        if (!IsEnabled) return false;

        if (modifiers.HasFlag(KeyModifiers.Shift)) SelectRange(card);
        else if (IsActive || modifiers.HasFlag(KeyModifiers.Control)) Toggle(card);
        else return false;

        return true;
    }

    /// <summary>Ctrl+A selects everything shown, Escape ends the selection. True when the key did something.</summary>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        if (!IsEnabled) return false;

        if (key == Key.Escape && modifiers == KeyModifiers.None && IsActive)
        {
            Clear();
            return true;
        }

        if (key != Key.A || modifiers != KeyModifiers.Control || !_shown().Any()) return false;

        SelectAll();
        return true;
    }

    private void Update()
    {
        var was = IsActive;
        OnPropertyChanged(nameof(Count));
        if (_keys.Count > 0)
        {
            CountText = $"{_keys.Count} selected";
            Actions = _actions(Selected());
            IsActive = true;
            return;
        }

        IsActive = false;
        Actions = [];
        if (!was) return;

        var anchor = _anchor;
        _anchor = null;
        Ended?.Invoke(anchor);
    }
}
