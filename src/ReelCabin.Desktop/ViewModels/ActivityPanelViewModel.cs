using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Something an entry offers to open: a place in the app, or a page in the browser.</summary>
public sealed record ActivityLinkItem(string Label, ICommand Command);

/// <summary>One line of the activity panel. <see cref="Hint"/> says what to do about a problem.</summary>
public sealed record ActivityItem(string Time, ActivityLevel Level, string Message, string? Hint)
{
    public bool IsError => Level == ActivityLevel.Error;

    public bool IsWarning => Level == ActivityLevel.Warning;

    public IReadOnlyList<ActivityLinkItem> Links { get; init; } = [];

    public bool HasLinks => Links.Count > 0;

    internal ActivityEntry? Entry { get; init; }

    public static ActivityItem From(ActivityEntry entry) =>
        new(entry.At.ToString("HH:mm", CultureInfo.InvariantCulture), entry.Level, entry.Message, entry.Hint) { Entry = entry };
}

/// <summary>Recent events and errors, oldest first, the way a console prints them. New entries arrive on background threads and are posted to the UI thread.</summary>
public sealed partial class ActivityPanelViewModel : ObservableObject
{
    // Entries read from the hub at construction. One logged between subscribing and reading is in that snapshot
    // and also raises EntryLogged, so its event is skipped. Compared by reference: two entries can be equal.
    private readonly HashSet<ActivityEntry> _listed = new(ReferenceEqualityComparer.Instance);
    private readonly Action<string>? _openUrl;
    private readonly ActivityHub _hub;
    private Action<ActivityTarget>? _open;

    public ActivityPanelViewModel(ActivityHub hub, Action<string>? openUrl = null)
    {
        _openUrl = openUrl;
        _hub = hub;
        hub.EntryLogged += OnEntryLogged;
        hub.EntryReplaced += (_, entry) => OnKeyChanged(entry);
        hub.EntryResolved += OnKeyChanged;
        foreach (var entry in hub.Recent)
        {
            if (entry.Key is null) _listed.Add(entry);
            Entries.Add(ItemOf(entry));
        }
    }

    public ObservableCollection<ActivityItem> Entries { get; } = [];

    public bool IsEmpty => Entries.Count == 0;

    /// <summary>Call on the UI thread. Gives the links that lead into the app somewhere to go.</summary>
    public void ConnectNavigation(Action<ActivityTarget> open) => _open = open;

    // A link the panel cannot open is left out: text that names no place, or a web page with no browser to hand it to.
    private ActivityItem ItemOf(ActivityEntry entry)
    {
        var links = new List<ActivityLinkItem>();
        foreach (var link in entry.Links ?? [])
        {
            switch (ActivityTarget.Parse(link.Target))
            {
                case ActivityTarget.Web web when _openUrl is { } openUrl:
                    links.Add(new(link.Label, new RelayCommand(() => openUrl(web.Url))));
                    break;
                case { } target and not ActivityTarget.Web:
                    links.Add(new(link.Label, new RelayCommand(() => _open?.Invoke(target))));
                    break;
            }
        }

        return ActivityItem.From(entry) with { Links = links };
    }

    private void OnEntryLogged(ActivityEntry entry) => Dispatcher.UIThread.Post(() =>
    {
        if (entry.Key is { } key)
        {
            // What an earlier entry with this key left behind is out of date, wherever it stands.
            var stale = IndexOf(key);
            if (stale >= 0 && !ReferenceEquals(Entries[stale].Entry, entry)) Entries.RemoveAt(stale);
            Sync(key);
            return;
        }

        if (_listed.Remove(entry)) return;

        Insert(entry);
    });

    private void OnKeyChanged(ActivityEntry entry) => Dispatcher.UIThread.Post(() =>
    {
        if (entry.Key is { } key) Sync(key);
    });

    // Shows a keyed entry as the hub has it now. Its events are raised outside the hub's lock, so two of them can
    // arrive in either order. Reading the hub makes the order harmless, and makes the snapshot's entries need no
    // bookkeeping.
    private void Sync(string key)
    {
        var current = _hub.Find(key);
        var at = IndexOf(key);
        if (current is null)
        {
            if (at >= 0) Entries.RemoveAt(at);
        }
        else if (at < 0)
        {
            Insert(current);
        }
        else if (!ReferenceEquals(Entries[at].Entry, current))
        {
            Entries[at] = ItemOf(current);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    private int IndexOf(string key)
    {
        for (var i = 0; i < Entries.Count; i++)
            if (Entries[i].Entry?.Key == key) return i;

        return -1;
    }

    private void Insert(ActivityEntry entry)
    {
        Entries.Add(ItemOf(entry));
        while (Entries.Count > ActivityHub.MaxEntries) Entries.RemoveAt(0);
        OnPropertyChanged(nameof(IsEmpty));
    }
}
