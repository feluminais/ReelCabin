using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>Turns <see cref="MenuEntry"/> lists into menu items, for the card menus and the selection bar's submenus.</summary>
internal static class MenuViews
{
    public static List<Control> Items(IReadOnlyList<MenuEntry> entries)
    {
        var splitSubmenus = new List<MenuItem>();
        var items = entries.Select(e => Item(e, splitSubmenus)).ToList();

        // A submenu nested inside a split row isn't a direct child of the ContextMenu, so hovering a sibling row
        // won't close it or clear its :selected highlight automatically. Wire sibling pointer-enter to clear both.
        if (splitSubmenus.Count > 0)
        {
            foreach (var control in items)
            {
                if (control.Classes.Contains("menuSplitHost")) continue;
                control.PointerEntered += (_, _) =>
                {
                    foreach (var sub in splitSubmenus)
                    {
                        sub.IsSubMenuOpen = false;
                        sub.IsSelected = false;
                    }
                };
            }
        }

        return items;
    }

    private static Control Item(MenuEntry entry, List<MenuItem> splitSubmenus)
    {
        if (entry.IsSeparator) return new Separator();
        if (entry.Split is { } split) return SplitItem(entry, split, splitSubmenus);
        return PlainItem(entry);
    }

    private static MenuItem PlainItem(MenuEntry entry)
    {
        // An underscore in a header marks an access key, and a name may hold one.
        var headerText = entry.Header.Replace("_", "__", StringComparison.Ordinal);
        object header = entry.Badge is { Length: > 0 } badge
            ? BuildBadgedHeader(entry.Header, badge)
            : headerText;
        var item = new MenuItem { Header = header };
        if (entry.IsDanger) item.Classes.Add("danger");
        if (entry.IconPath is { } program && PlayerIcons.For(program) is { } icon)
            item.Icon = new Image { Source = icon, Classes = { "playerIcon" } };
        if (entry.IsChecked)
        {
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = true;
        }

        if (entry.Submenu is { } submenu) item.ItemsSource = Items(submenu());
        else if (entry.Run is { } run) item.Command = new AsyncRelayCommand(run);
        return item;
    }

    private static Grid BuildBadgedHeader(string label, string badge)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
        };
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var tag = new TextBlock
        {
            Text = badge,
            Classes = { "menuBadge" },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(text, 0);
        Grid.SetColumn(tag, 1);
        grid.Children.Add(text);
        grid.Children.Add(tag);
        return grid;
    }

    private static MenuItem SplitItem(MenuEntry primary, MenuEntry split, List<MenuItem> splitSubmenus)
    {
        var grid = new Grid { Classes = { "menuSplit" } };

        var primaryButton = new Button
        {
            Classes = { "menuSplitPrimary" },
            Content = primary.Header,
        };
        if (primary.Run is { } run)
        {
            primaryButton.Command = new AsyncRelayCommand(async () =>
            {
                grid.FindAncestorOfType<MenuBase>()?.Close();
                await run();
            });
        }

        var divider = new Border { Classes = { "menuSplitDivider" } };

        var subItem = PlainItem(split);
        subItem.Classes.Add("menuSplitSub");
        subItem.PointerEntered += (_, _) =>
        {
            subItem.IsSelected = true;
            if (subItem.ItemCount > 0) subItem.IsSubMenuOpen = true;
        };
        subItem.PointerExited += (_, _) =>
        {
            if (!subItem.IsSubMenuOpen) subItem.IsSelected = false;
        };
        // An entry with a command marks its click as handled, and the menu doesn't close by itself from inside the split row.
        subItem.AddHandler(MenuItem.ClickEvent, (_, _) =>
        {
            subItem.IsSubMenuOpen = false;
            subItem.IsSelected = false;
            grid.FindAncestorOfType<MenuBase>()?.Close();
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        primaryButton.PointerEntered += (_, _) =>
        {
            subItem.IsSubMenuOpen = false;
            subItem.IsSelected = false;
        };
        splitSubmenus.Add(subItem);

        // Two equal halves. Star columns would not do: a menu sizes to its rows, and there they take their own widths.
        grid.Children.Add(new UniformGrid { Columns = 2, Children = { primaryButton, subItem } });
        grid.Children.Add(divider);

        return new MenuItem
        {
            Classes = { "menuSplitHost" },
            Header = grid,
            StaysOpenOnClick = true,
        };
    }
}
