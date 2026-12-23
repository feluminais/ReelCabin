using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The guide to the whole app: a sidebar of pages and the page chosen. It opens by itself, at the API keys, while no key
/// is saved and starting without one was not chosen, stays until closed, and can be opened again at any time. Only a PC with its own library has one.
/// </summary>
public sealed partial class GuideViewModel : ObservableObject
{
    private readonly SettingsStore _settings;
    private readonly ActivityHub _hub;
    private readonly GuideKeys _keys;
    private IReadOnlyDictionary<string, Action> _targets = new Dictionary<string, Action>();

    // Both last as long as the app runs. The lasting choice is in the settings, which may not take it.
    private bool _closed;
    private bool _muted;

    // Once is enough: a PC with no player finds none the next time either, and Settings looks again when it opens.
    private bool _playersAsked;

    /// <param name="settings">Where the keys and the choice to stop reminding are.</param>
    /// <param name="keys">The Settings page's view model: a key saved in the guide is a key saved there.</param>
    /// <param name="hub">Hears about a choice that couldn't be saved.</param>
    public GuideViewModel(SettingsStore settings, SettingsViewModel keys, ActivityHub hub)
    {
        _settings = settings;
        _hub = hub;
        Keys = keys;
        _keys = new GuideKeys(keys);
        Groups = GuideTopics.Contents
            .GroupBy(c => c.Group)
            .Select(g => new GuideGroup(g.Key, g.Select(c => new GuideEntry(c.Page, c.Title)).ToList()))
            .ToList();
        keys.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.Players) && Current.Page == GuidePage.Players) Show(GuidePage.Players);
        };
        var saved = settings.Load();
        Show(saved.CanFindTitles ? GuidePage.Overview : GuidePage.Keys);
        Apply(saved);
        settings.Changed += OnSettingsChanged;
    }

    public SettingsViewModel Keys { get; }

    /// <summary>The look for players that showing the Players page started. A finished task until then.</summary>
    public Task PlayersLookup { get; private set; } = Task.CompletedTask;

    /// <summary>The sidebar, in order.</summary>
    public IReadOnlyList<GuideGroup> Groups { get; }

    /// <summary>The page shown.</summary>
    [ObservableProperty]
    public partial GuideTopic Current { get; private set; } = GuideTopics.Overview;

    /// <summary>
    /// Where the guide's links lead: the app's page keys (and <see cref="GuideTopics.SearchTarget"/>) and what opens each.
    /// A link to anything else is left out.
    /// </summary>
    public void Connect(IReadOnlyDictionary<string, Action> targets)
    {
        _targets = targets;
        Show(Current.Page);
    }

    /// <summary>Shows a page, in the guide as it is: an open guide stays open and a closed one closed.</summary>
    [RelayCommand]
    public void Show(GuidePage page)
    {
        Current = page switch
        {
            GuidePage.Overview => GuideTopics.Overview,
            GuidePage.Keys => _keys,
            GuidePage.SharingSafety => new GuideSharingSafety(SharingPort()),
            _ => WithIcons(Linked(GuideTopics.Articles.Single(a => a.Page == page))),
        };
        Select(page);
        // The players' own icons come from the players found on this PC. Nothing has looked for them before Settings opens.
        if (page == GuidePage.Players && Keys.Players.Count == 0 && !_playersAsked)
        {
            _playersAsked = true;
            PlayersLookup = Keys.LoadPlayersAsync();
        }
    }

    /// <summary>Opens the guide at a page.</summary>
    public void OpenAt(GuidePage page)
    {
        Show(page);
        Open();
    }

    /// <summary>Opens the guide at "Sharing security", for the port sharing listens on.</summary>
    public void OpenSharing(int port)
    {
        Current = new GuideSharingSafety(port);
        Select(GuidePage.SharingSafety);
        Open();
    }

    [RelayCommand]
    private void Follow(GuideLink link)
    {
        if (!_targets.TryGetValue(link.Target, out var open)) return;

        open();
        Followed?.Invoke();
    }

    /// <summary>A link was followed: the app comes in front of the guide, which stays open.</summary>
    public event Action? Followed;

    private GuideArticle Linked(GuideArticle article) =>
        article.Link is { } link && !_targets.ContainsKey(link.Target) ? article with { Link = null } : article;

    private GuideArticle WithIcons(GuideArticle article) => article with
    {
        Sections = article.Sections.Select(section => section.Table is not { } table ? section : section with
        {
            Table = table with
            {
                Rows = table.Rows.Select(row => row.PlayerIds is { } ids ? row with { IconPath = Keys.FoundPath(ids) } : row).ToList(),
            },
        }).ToList(),
    };

    private int SharingPort() => _settings.TryLoad() is SettingsReadResult.Ok ok ? ok.Settings.Sharing.Port : new SharingSettings().Port;

    private void Select(GuidePage page)
    {
        foreach (var entry in Groups.SelectMany(g => g.Entries)) entry.IsSelected = entry.Page == page;
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <summary>The guide's window stays in front of the app's, until the app closes.</summary>
    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    /// <summary>No source of titles is set up and the guide still opens by itself, so there is a reminder to stop.</summary>
    [ObservableProperty]
    public partial bool CanMute { get; private set; }

    /// <summary>
    /// The guide was asked for, so the focus may move into it. Raised before it opens, while what asked still has the
    /// focus.
    /// </summary>
    public event Action? Asked;

    /// <summary>Opens the guide at the page it showed last.</summary>
    [RelayCommand]
    private void Open()
    {
        Asked?.Invoke();
        IsOpen = true;
    }

    /// <summary>Closes the guide until the next launch, or until a key is saved and removed again.</summary>
    [RelayCommand]
    private void Close()
    {
        _closed = true;
        IsOpen = false;
    }

    /// <summary>Closes the guide and keeps it from opening by itself again.</summary>
    [RelayCommand]
    private void Mute()
    {
        _muted = true;
        CanMute = false;
        IsOpen = false;
        try
        {
            _settings.Update(s => s with { KeyReminderOff = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _hub.Log(ActivityLevel.Error, $"Couldn't save settings: {e.Message}", "Make sure you can write to the ReelCabin data folder.");
        }
    }

    // Off the UI thread, what is saved by the time this runs is read again: a newer change may have been applied already.
    private void OnSettingsChanged(AppSettings saved)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Apply(saved);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_settings.TryLoad() is SettingsReadResult.Ok current) Apply(current.Settings);
        });
    }

    // Only ever opens: a choice made in the guide leaves it open for the next one.
    private void Apply(AppSettings saved)
    {
        if (saved.CanFindTitles) _closed = false;
        CanMute = !saved.CanFindTitles && !_muted && !saved.KeyReminderOff;
        if (!CanMute || _closed || IsOpen) return;

        Show(GuidePage.Keys);
        IsOpen = true;
    }
}
