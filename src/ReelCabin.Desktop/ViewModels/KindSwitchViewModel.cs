using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>One button of <see cref="KindSwitchViewModel"/>. "All" and "Episodes" have no kind.</summary>
public sealed partial class KindOption(string label, TitleKind? kind, bool isEpisodes = false) : ObservableObject
{
    public bool IsEpisodes { get; } = isEpisodes;
    public string Label { get; } = label;

    public TitleKind? Kind { get; } = kind;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>All, Movies or Shows: the buttons beside a page's heading that say which titles it lists.</summary>
/// <param name="withEpisodes">There is an Episodes button too.</param>
public sealed partial class KindSwitchViewModel(bool withEpisodes = false) : ObservableObject
{
    public IReadOnlyList<KindOption> Options { get; } =
    [
        new("All", null) { IsSelected = true },
        new("Movies", TitleKind.Movie),
        new("Shows", TitleKind.Show),
        .. withEpisodes ? [new KindOption("Episodes", null, isEpisodes: true)] : Array.Empty<KindOption>(),
    ];

    /// <summary>What is listed. Null for both.</summary>
    public TitleKind? Kind { get; private set; }

    /// <summary>Only episodes are listed.</summary>
    public bool OnlyEpisodes { get; private set; }

    public event Action? Changed;

    [RelayCommand]
    private void Pick(KindOption option)
    {
        if (option.IsSelected) return;

        foreach (var other in Options) other.IsSelected = ReferenceEquals(other, option);
        Kind = option.Kind;
        OnlyEpisodes = option.IsEpisodes;
        Changed?.Invoke();
    }
}
