using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ReelCabin.Desktop.ViewModels;
using Path = Avalonia.Controls.Shapes.Path;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// The bar under a page of cards while some are selected: how many, a button for each thing they can do, and Cancel.
/// A button that stays keeps its element when the actions change, and so the focus on it.
/// </summary>
public partial class SelectionBar : UserControl
{
    // The icon of each action the bar can offer. The right-click menus show the same actions as words.
    private static readonly Dictionary<string, string> Icons = new(StringComparer.Ordinal)
    {
        ["Add to collection"] = "IconAddToCollection",
        [CollectionsViewModel.RemoveEntry] = "IconRemoveFromCollection",
        [OtherMediaActions.AddToGroup] = "IconMoveToFolder",
        [OtherMediaActions.RemoveFromGroup] = "IconRemoveFromGroup",
        [OtherMediaActions.MoveBack] = "IconMovies",
        ["Mark watched"] = "IconEyeOpen",
        ["Mark episode watched"] = "IconEyeOpen",
        ["Mark episodes watched"] = "IconEyeOpen",
        ["Mark unwatched"] = "IconEyeClosed",
        [ProgressReset.Reset] = "IconResetProgress",
        ["Hide"] = "IconHide",
        ["Show"] = "IconShow",
        [AsideActions.Many] = "IconNotMedia",
        [ArchiveActions.Move] = "IconArchive",
        [ArchiveActions.Return] = "IconUnarchive",
        [ArchiveActions.Remove] = "IconRemoveFromArchive",
        ["Delete from disk"] = "IconDelete",
        [MissingFiles.Remove] = "IconRemoveFromLibrary",
        [WatchlistViewModel.RemoveEntry] = "IconRemoveFromWatchlist",
    };

    private readonly List<Button> _buttons = [];
    private CardSelection? _selection;
    private bool _inWords;

    public SelectionBar()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Follow(this.IsAttachedToVisualTree() ? DataContext as CardSelection : null);
        AttachedToVisualTree += (_, _) => Follow(DataContext as CardSelection);
        DetachedFromVisualTree += (_, _) => Follow(null);
    }

    private void Follow(CardSelection? selection)
    {
        if (ReferenceEquals(_selection, selection)) return;

        if (_selection is not null) _selection.PropertyChanged -= OnSelectionChanged;
        _selection = selection;
        if (_selection is not null) _selection.PropertyChanged += OnSelectionChanged;
        Build();
    }

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CardSelection.Actions)) Build();
    }

    // The buttons go between the count and Cancel, in the order of the actions. The same words keep the same button.
    private void Build()
    {
        // The menu's separators group its lines. The bar's buttons need none.
        var actions = (_selection?.Actions ?? []).Where(a => !a.IsSeparator).ToList();
        // Icons only when each action has one, so a bar is all icons or all words.
        var inWords = actions.Exists(a => !Icons.ContainsKey(a.Header));
        var kept = _buttons.Where(b => inWords == _inWords && actions.Exists(a => a.Header == Header(b))).ToDictionary(Header, StringComparer.Ordinal);
        _inWords = inWords;
        foreach (var gone in _buttons.Except(kept.Values))
            Bar.Children.Remove(gone);

        _buttons.Clear();
        for (var i = 0; i < actions.Count; i++)
        {
            var header = actions[i].Header;
            if (!kept.TryGetValue(header, out var button)) button = Make(actions[i]);
            _buttons.Add(button);

            var at = i + 1; // after the count
            if (Bar.Children.IndexOf(button) == at) continue;

            Bar.Children.Remove(button);
            Bar.Children.Insert(at, button);
        }
    }

    private static string Header(Button button) => AutomationProperties.GetName(button) ?? "";

    private Button Make(MenuEntry entry)
    {
        var header = entry.Header;
        var button = new Button { Margin = new(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, header);
        if (!_inWords && this.TryFindResource(Icons[header], out var icon) && icon is Geometry geometry)
        {
            var path = new Path { Data = geometry };
            path.Classes.Add("icon");
            button.Content = path;
            button.Classes.Add("icon");
            ToolTip.SetTip(button, header);
        }
        else
        {
            button.Content = header;
            button.Classes.Add("small");
            button.Classes.Add("plain");
        }
        if (entry.IsDanger) button.Classes.Add("danger");

        // The actions are made again on every change, so a button asks for the current one when it is pressed.
        MenuEntry? Current() => _selection?.Actions.FirstOrDefault(a => a.Header == header);

        if (entry.Submenu is null)
        {
            var running = false;
            button.Click += async (_, _) =>
            {
                // A second press while the first is still working would ask, or act, twice.
                if (running || Current()?.Run is not { } run) return;

                running = true;
                try
                {
                    await run();
                }
                finally
                {
                    running = false;
                }
            };
            return button;
        }

        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) => flyout.ItemsSource = MenuViews.Items(Current()?.Submenu?.Invoke() ?? []);
        button.Flyout = flyout;
        return button;
    }
}
