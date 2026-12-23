using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>One button of <see cref="KindSwitchViewModel"/>. "All" has no kind.</summary>
public sealed partial class KindOption(string label, TitleKind? kind) : ObservableObject
{
    public string Label { get; } = label;

    public TitleKind? Kind { get; } = kind;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>All, Movies or Shows: the buttons beside a page's heading that say which titles it lists.</summary>
public sealed partial class KindSwitchViewModel : ObservableObject
{
    public IReadOnlyList<KindOption> Options { get; } =
        [new("All", null) { IsSelected = true }, new("Movies", TitleKind.Movie), new("Shows", TitleKind.Show)];

    /// <summary>What is listed. Null for both.</summary>
    public TitleKind? Kind { get; private set; }

    public event Action? Changed;

    [RelayCommand]
    private void Pick(KindOption option)
    {
        if (option.IsSelected) return;

        foreach (var other in Options) other.IsSelected = ReferenceEquals(other, option);
        Kind = option.Kind;
        Changed?.Invoke();
    }
}
