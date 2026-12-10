using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Lets the user type while a <see cref="ComboBox"/> is open or focused to jump to a matching entry.
/// Matches by prefix first, then anywhere in the label. Repeating the same first letter cycles through entries
/// starting with it.
/// </summary>
public static class ComboBoxSearch
{
    public static readonly TimeSpan ResetDelay = TimeSpan.FromMilliseconds(1000);

    private static readonly ConditionalWeakTable<ComboBox, SearchState> States = new();
    private static readonly ConcurrentDictionary<Type, Func<object, string?>> LabelGetters = new();

    private static bool _installed;

    /// <summary>Clock used to expire typed text. Tests replace this to avoid real waits.</summary>
    internal static TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Registers the class handlers on <see cref="ComboBox"/> once for the lifetime of the app.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        InputElement.TextInputEvent.AddClassHandler<ComboBox>(OnTextInput, RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
        InputElement.KeyDownEvent.AddClassHandler<ComboBox>(OnKeyDown, RoutingStrategies.Tunnel);
        InputElement.LostFocusEvent.AddClassHandler<ComboBox>(OnLostFocus);
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>(OnDropDownOpenChanged);
    }

    /// <summary>Extracts the visible label of a <see cref="ComboBox"/> item without needing a realized row.</summary>
    internal static string LabelOf(object? item)
    {
        if (item is null) return "";
        if (item is string text) return text;
        if (item is ComboBoxItem row) return LabelOf(row.Content);
        if (item is TextBlock block) return block.Text ?? "";

        var getter = LabelGetters.GetOrAdd(item.GetType(), BuildLabelGetter);
        return getter(item) ?? "";
    }

    /// <summary>
    /// Finds the index of the entry matching <paramref name="query"/>.
    /// When <paramref name="cycle"/> is true, searches after <paramref name="currentIndex"/> and wraps around.
    /// </summary>
    internal static int FindMatch(IReadOnlyList<string> labels, string query, int currentIndex, bool cycle)
    {
        var count = labels.Count;
        if (count == 0 || string.IsNullOrEmpty(query)) return -1;

        var start = cycle && currentIndex >= 0 ? (currentIndex + 1) % count : 0;

        // If the current row already satisfies a non-cycling prefix query, keep it rather than jumping back.
        if (!cycle && currentIndex >= 0 && currentIndex < count
            && labels[currentIndex].StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
        {
            return currentIndex;
        }

        for (var offset = 0; offset < count; offset++)
        {
            var index = (start + offset) % count;
            if (labels[index].StartsWith(query, StringComparison.CurrentCultureIgnoreCase)) return index;
        }

        if (!cycle && currentIndex >= 0 && currentIndex < count
            && labels[currentIndex].Contains(query, StringComparison.CurrentCultureIgnoreCase))
        {
            return currentIndex;
        }

        for (var offset = 0; offset < count; offset++)
        {
            var index = (start + offset) % count;
            if (labels[index].Contains(query, StringComparison.CurrentCultureIgnoreCase)) return index;
        }

        return -1;
    }

    private static void OnTextInput(ComboBox box, TextInputEventArgs e)
    {
        if (e.Handled || box.IsEditable || !box.IsEnabled || box.ItemCount == 0) return;

        var input = e.Text;
        if (string.IsNullOrEmpty(input) || ContainsControlChar(input)) return;

        var state = States.GetOrCreateValue(box);
        var now = Clock.GetTimestamp();
        var active = IsActive(state, now);

        // Leading space keeps its standard ComboBox meaning (open dropdown or confirm the focused row).
        if (!active && string.IsNullOrWhiteSpace(input)) return;

        var previous = active ? state.Query : "";
        var current = CurrentIndex(box, state, e.Source as Visual);
        var labels = CollectLabels(box);

        string nextQuery;
        int match;

        // Repeating the same single letter cycles through rows starting with it, unless an entry actually starts with both.
        if (previous.Length == 1 && input.Length == 1
            && string.Equals(previous, input, StringComparison.OrdinalIgnoreCase))
        {
            var doubled = previous + input;
            var doubledMatch = FindEnabledMatch(box, labels, doubled, current, cycle: false);
            if (doubledMatch >= 0)
            {
                nextQuery = doubled;
                match = doubledMatch;
            }
            else
            {
                nextQuery = previous;
                match = FindEnabledMatch(box, labels, previous, current, cycle: true);
            }
        }
        else
        {
            nextQuery = previous + input;
            match = FindEnabledMatch(box, labels, nextQuery, current, cycle: false);
        }

        state.Query = nextQuery;
        state.LastInputTimestamp = now;
        e.Handled = true;

        if (match >= 0) ApplyMatch(box, state, match);
    }

    private static void OnKeyDown(ComboBox box, KeyEventArgs e)
    {
        if (box.IsEditable || !box.IsEnabled) return;

        var state = States.GetOrCreateValue(box);
        var now = Clock.GetTimestamp();
        var active = IsActive(state, now);

        switch (e.Key)
        {
            case Key.Space when e.KeyModifiers == KeyModifiers.None && active:
                // Keep Space for multi-word entries ("TV Movie", "Science Fiction") instead of confirming the row.
                e.Handled = true;
                return;

            case Key.Back when e.KeyModifiers == KeyModifiers.None:
                if (active)
                {
                    state.Query = state.Query[..^1];
                    state.LastInputTimestamp = state.Query.Length > 0 ? now : 0;
                    if (state.Query.Length > 0)
                    {
                        var match = FindEnabledMatch(box, CollectLabels(box), state.Query, currentIndex: -1, cycle: false);
                        if (match >= 0) ApplyMatch(box, state, match);
                    }
                    e.Handled = true;
                }
                else if (box.IsDropDownOpen)
                {
                    // Don't let an extra Backspace inside an open dropdown navigate the page behind it.
                    e.Handled = true;
                }
                return;

            case Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Tab or Key.Enter or Key.Escape:
                state.Reset();
                return;
        }
    }

    private static void OnLostFocus(ComboBox box, FocusChangedEventArgs e)
    {
        if (!box.IsDropDownOpen && States.TryGetValue(box, out var state)) state.Reset();
    }

    private static void OnDropDownOpenChanged(ComboBox box, AvaloniaPropertyChangedEventArgs e)
    {
        if (States.TryGetValue(box, out var state)) state.Reset();
    }

    private static bool IsActive(SearchState state, long now) =>
        state.Query.Length > 0 && Clock.GetElapsedTime(state.LastInputTimestamp, now) <= ResetDelay;

    private static int CurrentIndex(ComboBox box, SearchState state, Visual? source)
    {
        if (box.IsDropDownOpen)
        {
            var focused = source as ComboBoxItem
                ?? source?.FindAncestorOfType<ComboBoxItem>()
                ?? TopLevel.GetTopLevel(box)?.FocusManager?.GetFocusedElement() as ComboBoxItem;
            if (focused is not null)
            {
                var focusedIndex = box.IndexFromContainer(focused);
                if (focusedIndex >= 0) return focusedIndex;
            }
            if (state.LastMatchIndex >= 0 && state.LastMatchIndex < box.ItemCount) return state.LastMatchIndex;
        }

        return box.SelectedIndex;
    }

    private static int FindEnabledMatch(ComboBox box, IReadOnlyList<string> labels, string query, int currentIndex, bool cycle)
    {
        var count = labels.Count;
        var match = FindMatch(labels, query, currentIndex, cycle);
        if (match < 0 || IsRowEnabled(box, match)) return match;

        // Rare case: the matched row is disabled. Filter out disabled realized rows and try again.
        var enabledLabels = new string[count];
        for (var i = 0; i < count; i++) enabledLabels[i] = IsRowEnabled(box, i) ? labels[i] : "";
        return FindMatch(enabledLabels, query, currentIndex, cycle);
    }

    private static bool IsRowEnabled(ComboBox box, int index) =>
        box.ContainerFromIndex(index) is not Control container || container.IsEnabled;

    private static void ApplyMatch(ComboBox box, SearchState state, int index)
    {
        state.LastMatchIndex = index;

        if (!box.IsDropDownOpen)
        {
            box.SetCurrentValue(ComboBox.SelectedIndexProperty, index);
            return;
        }

        box.ScrollIntoView(index);
        if (FocusRow(box, index)) return;

        box.UpdateLayout();
        if (FocusRow(box, index)) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (box.IsDropDownOpen) FocusRow(box, index);
        }, DispatcherPriority.Loaded);
    }

    private static bool FocusRow(ComboBox box, int index)
    {
        if (box.ContainerFromIndex(index) is not Control container) return false;
        return container.Focus(NavigationMethod.Directional);
    }

    private static string[] CollectLabels(ComboBox box)
    {
        var view = box.ItemsView;
        var count = view.Count;
        var labels = new string[count];
        for (var i = 0; i < count; i++) labels[i] = LabelOf(view[i]);
        return labels;
    }

    private static bool ContainsControlChar(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsControl(ch)) return true;
        }
        return false;
    }

    private static Func<object, string?> BuildLabelGetter(Type type)
    {
        var property = FindStringProperty(type, "Label") ?? FindStringProperty(type, "Name");
        if (property is not null) return item => property.GetValue(item) as string;
        return item => item.ToString();
    }

    private static PropertyInfo? FindStringProperty(Type type, string name)
    {
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        return prop is { PropertyType: var pt, CanRead: true } && pt == typeof(string) ? prop : null;
    }

    private sealed class SearchState
    {
        public string Query = "";
        public long LastInputTimestamp;
        public int LastMatchIndex = -1;

        public void Reset()
        {
            Query = "";
            LastInputTimestamp = 0;
            LastMatchIndex = -1;
        }
    }
}
