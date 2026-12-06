using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Players;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class ComboBoxSearchTests
{
    private static readonly string[] Genres =
    [
        "Any", "Action", "Adventure", "Animation", "Comedy", "Crime", "Drama",
        "Family", "Fantasy", "History", "Horror", "Science Fiction", "Thriller", "TV Movie", "War",
    ];

    [AvaloniaFact]
    public void TypingInOpenDropDown_FocusesMatchWithoutChangingSelectionUntilEnter()
    {
        var box = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
        WithWindow(box, window =>
        {
            box.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("s");
            window.KeyTextInput("c");
            window.KeyTextInput("i");
            Ui.Flush();

            Assert.Equal(0, box.SelectedIndex);
            Assert.Equal("Science Fiction", FocusedLabel(window, box));

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Ui.Flush();

            Assert.False(box.IsDropDownOpen);
            Assert.Equal("Science Fiction", box.SelectedItem);
        });
    }

    [AvaloniaFact]
    public void EscapeInOpenDropDownAfterTyping_CancelsAndKeepsOriginalSelection()
    {
        var box = new ComboBox { ItemsSource = Genres, SelectedIndex = 4 }; // Comedy
        WithWindow(box, window =>
        {
            box.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("h");
            window.KeyTextInput("o");
            Ui.Flush();
            Assert.Equal("Horror", FocusedLabel(window, box));

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Ui.Flush();

            Assert.False(box.IsDropDownOpen);
            Assert.Equal("Comedy", box.SelectedItem);
        });
    }

    [AvaloniaFact]
    public void TypingPrefixRefinesMatch_AndRepeatsCycleFirstLetter()
    {
        var box = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
        WithWindow(box, window =>
        {
            box.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("f");
            Ui.Flush();
            Assert.Equal("Family", FocusedLabel(window, box));

            window.KeyTextInput("a");
            Ui.Flush();
            Assert.Equal("Family", FocusedLabel(window, box));

            window.KeyTextInput("n");
            Ui.Flush();
            Assert.Equal("Fantasy", FocusedLabel(window, box));
        });

        var clock = new ManualClock();
        var previousClock = ComboBoxSearch.Clock;
        ComboBoxSearch.Clock = clock;
        try
        {
            var cycleBox = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
            WithWindow(cycleBox, window =>
            {
                cycleBox.IsDropDownOpen = true;
                Ui.Flush();

                window.KeyTextInput("h");
                Ui.Flush();
                Assert.Equal("History", FocusedLabel(window, cycleBox));

                window.KeyTextInput("h");
                Ui.Flush();
                Assert.Equal("Horror", FocusedLabel(window, cycleBox));

                window.KeyTextInput("h");
                Ui.Flush();
                Assert.Equal("History", FocusedLabel(window, cycleBox));
            });
        }
        finally
        {
            ComboBoxSearch.Clock = previousClock;
        }
    }

    [AvaloniaFact]
    public void SpaceMidQuery_KeepsDropDownOpenAndMatchesMultiWordEntry()
    {
        var box = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
        WithWindow(box, window =>
        {
            box.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("t");
            window.KeyTextInput("v");
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyTextInput(" ");
            window.KeyTextInput("m");
            Ui.Flush();

            Assert.True(box.IsDropDownOpen);
            Assert.Equal("TV Movie", FocusedLabel(window, box));
        });
    }

    [AvaloniaFact]
    public void SubstringFallback_MatchesRatingsAndLengthsAndMiddleWords()
    {
        var ratings = new[] { "Any", "★ 5+", "★ 6+", "★ 7+", "★ 8+", "★ 9+" };
        var box = new ComboBox { ItemsSource = ratings, SelectedIndex = 0 };
        WithWindow(box, window =>
        {
            box.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("7");
            Ui.Flush();
            Assert.Equal("★ 7+", FocusedLabel(window, box));
        });

        var genreBox = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
        WithWindow(genreBox, window =>
        {
            genreBox.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("f");
            window.KeyTextInput("i");
            window.KeyTextInput("c");
            Ui.Flush();
            Assert.Equal("Science Fiction", FocusedLabel(window, genreBox));
        });
    }

    [AvaloniaFact]
    public void Backspace_TrimsQueryAndReMatches_AndDoesNotBubbleWhenOpen()
    {
        var box = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
        var bubbledBack = false;
        WithWindow(box, window =>
        {
            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Back) bubbledBack = true;
            };

            box.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("s");
            window.KeyTextInput("c");
            window.KeyTextInput("x");
            Ui.Flush();

            window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            Ui.Flush();
            Assert.Equal("Science Fiction", FocusedLabel(window, box));

            // Clearing the query and pressing Backspace one extra time stays inside the open dropdown.
            window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            Ui.Flush();
            Assert.False(bubbledBack);
        });
    }

    [AvaloniaFact]
    public void QueryResets_AfterResetDelay()
    {
        var clock = new ManualClock();
        var previousClock = ComboBoxSearch.Clock;
        ComboBoxSearch.Clock = clock;
        try
        {
            var box = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
            WithWindow(box, window =>
            {
                box.IsDropDownOpen = true;
                Ui.Flush();

                window.KeyTextInput("c");
                Ui.Flush();
                Assert.Equal("Comedy", FocusedLabel(window, box));

                clock.Advance(ComboBoxSearch.ResetDelay + TimeSpan.FromMilliseconds(50));

                window.KeyTextInput("d");
                Ui.Flush();
                Assert.Equal("Drama", FocusedLabel(window, box));
            });
        }
        finally
        {
            ComboBoxSearch.Clock = previousClock;
        }
    }

    [AvaloniaFact]
    public void TypingWhenClosedAndFocused_SelectsMatchDirectly()
    {
        var box = new ComboBox { ItemsSource = Genres, SelectedIndex = 0 };
        WithWindow(box, window =>
        {
            box.Focus();
            Ui.Flush();

            window.KeyTextInput("t");
            window.KeyTextInput("h");
            Ui.Flush();

            Assert.Equal("Thriller", box.SelectedItem);
        });
    }

    [AvaloniaFact]
    public void FilterBarGenreMenu_InsideFlyout_SupportsStartTypingToSearch()
    {
        var vm = new FilterBarViewModel();
        vm.Offer(new FilterOptions(
            [new("Any", null), new("Action", "Action"), new("Comedy", "Comedy"), new("Science Fiction", "Science Fiction"), new("Thriller", "Thriller")],
            [], [], [new("Any", null)], [new("Any", null)]));

        var bar = new FilterBar { DataContext = vm };
        WithWindow(bar, window =>
        {
            var filtersButton = bar.FindControl<Button>("FiltersButton")!;
            filtersButton.Flyout!.ShowAt(filtersButton);
            Ui.Flush();

            var genreBox = window.GetVisualDescendants().OfType<ComboBox>()
                .Concat(bar.FindControl<StackPanel>("Panel")!.GetVisualDescendants().OfType<ComboBox>())
                .First(c => AutomationProperties.GetName(c) == "Genre");

            genreBox.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("s");
            window.KeyTextInput("c");
            Ui.Flush();

            Assert.Equal("Science Fiction", FocusedLabel(window, genreBox));

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Ui.Flush();

            Assert.Equal("Science Fiction", vm.SelectedGenre?.Label);
        });
    }

    [AvaloniaFact]
    public void LongList_ScrollsAndFocusesMatchedRow()
    {
        var items = Enumerable.Range(1, 60).Select(i => $"Language {i:D2}").ToArray();
        var box = new ComboBox { ItemsSource = items, SelectedIndex = 0, MaxDropDownHeight = 200 };
        WithWindow(box, window =>
        {
            box.IsDropDownOpen = true;
            Ui.Flush();

            window.KeyTextInput("5");
            window.KeyTextInput("4");
            Ui.Flush();

            Assert.Equal("Language 54", FocusedLabel(window, box));
        });
    }

    [Fact]
    public void LabelOf_ReadsLabelNameEnumAndString()
    {
        Assert.Equal("Action", ComboBoxSearch.LabelOf(new FilterChoice("Action", "Action")));
        Assert.Equal("Season 2", ComboBoxSearch.LabelOf(new SeasonChoice("Season 2", [])));
        Assert.Equal("VLC", ComboBoxSearch.LabelOf(new PlayerInfo("vlc", "VLC", "vlc.exe", false)));
        Assert.Equal("Movies", ComboBoxSearch.LabelOf(MatchFilter.Movies));
        Assert.Equal("Plain", ComboBoxSearch.LabelOf("Plain"));
        Assert.Equal("Row", ComboBoxSearch.LabelOf(new ComboBoxItem { Content = "Row" }));
    }

    [AvaloniaFact]
    public void ComboBoxDropdown_CapsMaxHeight_ClampsInsideShortWindow_AndFlipsAboveNearBottom()
    {
        var items = Enumerable.Range(1, 50).Select(i => $"Language {i:D2}").ToArray();
        var box = new ComboBox { ItemsSource = items, SelectedIndex = 0, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        var host = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { box } };
        var window = new Window { Width = 480, Height = 440, Content = host };
        window.Show();
        Ui.Flush();
        try
        {
            // Global style caps default dropdown height to 240.
            Assert.Equal(ComboBoxDropdown.DefaultMaxDropDownHeight, box.MaxDropDownHeight);

            // Near the bottom of the window (less room below than above): flips upward and clamps height inside window.
            box.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
            box.Margin = new Avalonia.Thickness(0, 0, 0, 40);
            Ui.Flush();
            window.UpdateLayout();

            box.IsDropDownOpen = true;
            Ui.Flush();
            var popup = box.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup");
            Assert.Equal(PlacementMode.TopEdgeAlignedLeft, popup.Placement);
            Assert.InRange(box.MaxDropDownHeight, 96, ComboBoxDropdown.DefaultMaxDropDownHeight);

            box.IsDropDownOpen = false;
            Ui.Flush();
            Assert.Equal(ComboBoxDropdown.DefaultMaxDropDownHeight, box.MaxDropDownHeight);

            // With constrained vertical room below, clamps below height cleanly.
            box.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            box.Margin = new Avalonia.Thickness(0, 120, 0, 0);
            Ui.Flush();
            window.UpdateLayout();
            box.IsDropDownOpen = true;
            Ui.Flush();
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, popup.Placement);
            Assert.InRange(box.MaxDropDownHeight, 96, ComboBoxDropdown.DefaultMaxDropDownHeight);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ComboBoxDropdown_RightClickAnywhere_ClosesOpenDropdownWithoutSelecting_AndDoesNotOpenClosed()
    {
        var box = new ComboBox
        {
            ItemsSource = Genres,
            SelectedIndex = 0,
            Width = 200,
            Margin = new Avalonia.Thickness(20),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
        };
        var host = new Grid { Children = { box } };
        WithWindow(host, window =>
        {
            // Right-clicking a closed ComboBox does not open it.
            var triggerCenter = box.TranslatePoint(new Avalonia.Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            window.MouseDown(triggerCenter, MouseButton.Right);
            window.MouseUp(triggerCenter, MouseButton.Right);
            Ui.Flush();
            Assert.False(box.IsDropDownOpen);
            Assert.Equal("Any", box.SelectedItem);

            // Right-clicking an open item closes without changing selection.
            box.IsDropDownOpen = true;
            Ui.Flush();
            var item = box.GetVisualDescendants().OfType<ComboBoxItem>()
                .FirstOrDefault(i => Equals(ComboBoxSearch.LabelOf(i.Content), "Comedy"))
                ?? (box.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup").Child as Control)?
                    .GetVisualDescendants().OfType<ComboBoxItem>()
                    .First(i => Equals(ComboBoxSearch.LabelOf(i.Content), "Comedy"));
            Assert.NotNull(item);
            var itemPoint = item!.TranslatePoint(new Avalonia.Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window);
            if (itemPoint is { } p)
            {
                window.MouseDown(p, MouseButton.Right);
                window.MouseUp(p, MouseButton.Right);
            }
            else
            {
                item.RaiseEvent(new PointerPressedEventArgs(
                    item,
                    new Pointer(1, PointerType.Mouse, true),
                    window,
                    new Avalonia.Point(4, 4),
                    0,
                    new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed),
                    KeyModifiers.None));
            }
            Ui.Flush();
            Assert.False(box.IsDropDownOpen);
            Assert.Equal("Any", box.SelectedItem);

            // Right-clicking the ComboBox trigger while open closes it.
            box.IsDropDownOpen = true;
            Ui.Flush();
            window.MouseDown(triggerCenter, MouseButton.Right);
            window.MouseUp(triggerCenter, MouseButton.Right);
            Ui.Flush();
            Assert.False(box.IsDropDownOpen);
            Assert.Equal("Any", box.SelectedItem);

            // Right-clicking outside the popup in the host window while open closes it.
            box.IsDropDownOpen = true;
            Ui.Flush();
            var outsidePoint = new Avalonia.Point(window.Bounds.Width - 20, window.Bounds.Height - 20);
            window.MouseDown(outsidePoint, MouseButton.Right);
            window.MouseUp(outsidePoint, MouseButton.Right);
            Ui.Flush();
            Assert.False(box.IsDropDownOpen);
            Assert.Equal("Any", box.SelectedItem);
        });
    }

    [AvaloniaFact]
    public async Task ComboBoxDropdown_WheelInsideKeepsOpenAndDoesNotScrollPage_WheelOutsideDismissesAndPassesScrollThrough()
    {
        var longBox = new ComboBox
        {
            ItemsSource = Enumerable.Range(1, 30).Select(i => $"Option {i}").ToArray(),
            SelectedIndex = 0,
            Width = 200,
        };
        var shortBox = new ComboBox
        {
            ItemsSource = new[] { "Auto", "IMDb", "TMDB" },
            SelectedIndex = 0,
            Width = 200,
        };
        var content = new StackPanel
        {
            Spacing = 24,
            Margin = new Avalonia.Thickness(20),
            Height = 1200,
            Children = { longBox, shortBox },
        };
        var scroller = new ScrollViewer
        {
            Content = content,
        };
        var window = new Window { Width = 520, Height = 440, Content = scroller };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();

            // 1. Scrollable long dropdown: wheel inside keeps it open and does not scroll page; wheel outside closes + scrolls page on first tick.
            longBox.IsDropDownOpen = true;
            Ui.Flush();
            window.UpdateLayout();

            var popupChild = longBox.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup").Child as Control;
            Assert.NotNull(popupChild);
            var insidePopup = popupChild!.TranslatePoint(new Point(popupChild.Bounds.Width / 2, popupChild.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(insidePopup, new Vector(0, -1));
            Ui.Flush();
            Assert.True(longBox.IsDropDownOpen);
            Assert.Equal(0, scroller.Offset.Y);

            var outsidePopup = scroller.TranslatePoint(new Point(scroller.Bounds.Width - 40, scroller.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(outsidePopup, new Vector(0, -1));
            Ui.Flush();
            Assert.False(longBox.IsDropDownOpen);
            await Ui.WaitForFramesUntil(() => scroller.Offset.Y > 0);
            var afterLongDismiss = scroller.Offset.Y;

            // 2. Short non-scrollable dropdown: wheel inside keeps it open and does not leak to page; wheel outside closes + scrolls page further.
            shortBox.IsDropDownOpen = true;
            Ui.Flush();
            window.UpdateLayout();

            var shortPopupChild = shortBox.GetVisualDescendants().OfType<Popup>().First(p => p.Name == "PART_Popup").Child as Control;
            Assert.NotNull(shortPopupChild);
            var insideShort = shortPopupChild!.TranslatePoint(new Point(shortPopupChild.Bounds.Width / 2, shortPopupChild.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(insideShort, new Vector(0, -1));
            Ui.Flush();
            Assert.True(shortBox.IsDropDownOpen);
            Assert.Equal(afterLongDismiss, scroller.Offset.Y);

            window.MouseWheel(outsidePopup, new Vector(0, -1));
            Ui.Flush();
            Assert.False(shortBox.IsDropDownOpen);
            await Ui.WaitForFramesUntil(() => scroller.Offset.Y > afterLongDismiss);
        }
        finally
        {
            window.Close();
        }
    }

    private static void WithWindow(Control content, Action<Window> run)
    {
        var window = new Window { Width = 500, Height = 500, Content = content };
        window.Show();
        Ui.Flush();
        try
        {
            run(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static string? FocusedLabel(Window window, ComboBox box)
    {
        var focused = window.FocusManager?.GetFocusedElement();
        if (focused is ComboBoxItem item) return ComboBoxSearch.LabelOf(item.Content);
        return null;
    }
}
