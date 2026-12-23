using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class SettingsView : UserControl
{
    private const int MaxVisibleThemes = 6;
    private const double MinThemeTileWidth = 110;
    private const double ThemeLabelBaseSize = 12;
    private const double DockedOutlineGap = 40;
    private const double MinDockedWidth = 1080;
    private const double DefaultSettingsWidth = 760;

    private AccountViewModel? _account;
    private SettingsViewModel? _model;
    private (SettingsSectionId Id, Control Section, Border? RuleBefore)[] _sections = [];
    private double _lastScrollY;
    private SettingsSectionId? _cascadeTarget;
    private DispatcherTimer? _cascadeTimer;
    private bool _suppressNextScrollSync;
    private bool _scrollReady;

    public SettingsView()
    {
        InitializeComponent();
        _sections =
        [
            (SettingsSectionId.Display, DisplaySection, null),
            (SettingsSectionId.Playback, PlaybackSection, RuleBeforePlayback),
            (SettingsSectionId.TitleCards, TitleCardsSection, RuleBeforeTitleCards),
            (SettingsSectionId.TitlePage, TitlePageSection, RuleBeforeTitlePage),
            (SettingsSectionId.Ratings, RatingsSection, RuleBeforeRatings),
            (SettingsSectionId.AntiSpoiler, AntiSpoilerSection, RuleBeforeAntiSpoiler),
            (SettingsSectionId.Saved, SavedSection, RuleBeforeSaved),
            (SettingsSectionId.Archive, ArchiveSection, RuleBeforeArchive),
            (SettingsSectionId.Performance, PerformanceSection, RuleBeforePerformance),
            (SettingsSectionId.Account, AccountSection, RuleBeforeAccount),
            (SettingsSectionId.Keys, KeysSection, RuleBeforeKeys),
            (SettingsSectionId.EditedRatings, EditedRatingsSection, RuleBeforeEditedRatings),
            (SettingsSectionId.Shortcuts, ShortcutsSection, RuleBeforeShortcuts),
            (SettingsSectionId.About, AboutSection, RuleBeforeAbout),
        ];
        SettingsScroller.ScrollChanged += (_, _) =>
        {
            if (_scrollReady && _model is not null) _model.ScrollOffset = SettingsScroller.Offset.Y;
            UpdateActiveFromScroll();
        };
        SettingsScroller.AddHandler(InputElement.PointerWheelChangedEvent, OnSettingsWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
        ThemeScroller.ScrollChanged += (_, _) => UpdateThemeStrip();
        ThemePicker.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemCountProperty || e.Property == FontSizeProperty) UpdateThemeStrip();
        };
        ThemePrevButton.Click += (_, _) => ScrollThemes(-240);
        ThemeNextButton.Click += (_, _) => ScrollThemes(240);
        OutlineRail.PointerEntered += (_, _) =>
        {
            if (!OutlineRail.Classes.Contains("docked")) OutlineRail.Classes.Set("expanded", true);
        };
        OutlineRail.PointerExited += (_, _) => OutlineRail.Classes.Set("expanded", false);
        SizeChanged += (_, _) => UpdateOutlineVisibility();
        ResourcesChanged += (_, _) => UpdateOutlineVisibility();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_account is not null) _account.PropertyChanged -= OnAccountChanged;
        _account = (DataContext as SettingsViewModel)?.Account;
        if (_account is not null) _account.PropertyChanged += OnAccountChanged;

        if (_model is not null)
        {
            _model.RevealRequested -= ShowReveal;
            _model.SectionsChanged -= OnSectionsChanged;
            _model.JumpRequested -= OnJumpRequested;
        }
        _model = DataContext as SettingsViewModel;
        if (_model is not null)
        {
            _model.ExpireViewStateIfDue();
            _model.RevealRequested += ShowReveal;
            _model.SectionsChanged += OnSectionsChanged;
            _model.JumpRequested += OnJumpRequested;
        }

        base.OnDataContextChanged(e);
        OnSectionsChanged();
        if (this.IsAttachedToVisualTree()) RestoreOrReveal();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        OnSectionsChanged();
        RestoreOrReveal();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scrollReady && _model is not null) _model.ScrollOffset = SettingsScroller.Offset.Y;
        _scrollReady = false;
        _cascadeTimer?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    // One hairline between each pair of visible sections: never two hairlines back to back, never one at the top or bottom.
    private void OnSectionsChanged()
    {
        var seenVisible = false;
        foreach (var (_, section, rule) in _sections)
        {
            if (rule is not null) rule.IsVisible = section.IsVisible && seenVisible;
            if (section.IsVisible) seenVisible = true;
        }

        UpdateOutlineVisibility();
        Dispatcher.UIThread.Post(() =>
        {
            if (_scrollReady) SyncActiveOutlineImmediate();
        }, DispatcherPriority.Loaded);
    }

    private void UpdateOutlineVisibility()
    {
        var hasRoom = Bounds.Width <= 0 || Bounds.Width >= 520;
        var show = hasRoom && (_model?.HasVisibleSections ?? false);
        OutlineRail.IsVisible = show;
        if (!show) OutlineRail.Classes.Set("expanded", false);
        UpdateOutlineMetrics(show);
    }

    private void UpdateOutlineMetrics(bool showOutline)
    {
        var fontSize = this.TryFindResource("SmallFontSize", ActualThemeVariant, out var value) && value is double d && d > 0
            ? d
            : 12.0;
        var settingsWidth = this.TryFindResource("SettingsWidth", ActualThemeVariant, out var sw) && sw is double s && s > 0
            ? s
            : DefaultSettingsWidth;

        var typeface = new Typeface(FontFamily, FontStyle.Normal, FontWeight.SemiBold);
        var maxLabelWidth = 0.0;
        if (_model is not null)
        {
            foreach (var item in _model.VisibleOutlineItems)
            {
                var ft = new FormattedText(item.Title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, Brushes.Black);
                if (ft.WidthIncludingTrailingWhitespace > maxLabelWidth)
                    maxLabelWidth = ft.WidthIncludingTrailingWhitespace;
            }
        }

        // 2px left + 10px right label padding + 6px safety margin so SemiBold/subpixel rounding never clips.
        var labelClipWidth = Math.Ceiling(Math.Max(64, maxLabelWidth) + 18);
        if (Bounds.Width > 0)
            labelClipWidth = Math.Min(labelClipWidth, Math.Max(64, Bounds.Width - 96));

        var lineExpandedHeight = Math.Max(14, Math.Round(fontSize * 1.15));
        OutlineRail.Resources["OutlineLabelWidth"] = labelClipWidth;
        OutlineRail.Resources["OutlineLineExpandedHeight"] = lineExpandedHeight;

        var railWidth = labelClipWidth + 28;
        var unitWidth = settingsWidth + DockedOutlineGap + railWidth;
        var docked = showOutline && Bounds.Width >= Math.Max(MinDockedWidth, unitWidth + 48);

        OutlineRail.Classes.Set("docked", docked);
        if (docked) OutlineRail.Classes.Set("expanded", false);

        if (docked)
        {
            var reserve = new GridLength(DockedOutlineGap + railWidth);
            HeaderGrid.MaxWidth = unitWidth;
            BodyGrid.MaxWidth = unitWidth;
            HeaderGrid.Margin = BodyGrid.Margin = new Thickness(0, 0, 0, 16);
            HeaderGrid.ColumnDefinitions[1].Width = reserve;
            BodyGrid.ColumnDefinitions[1].Width = reserve;

            OutlineOverlayGrid.MaxWidth = unitWidth;
            OutlineOverlayGrid.ColumnDefinitions[1].Width = reserve;
            Grid.SetColumn(OutlineRail, 1);
            OutlineRail.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            OutlineRail.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            OutlineRail.Margin = new Thickness(DockedOutlineGap, 0, 0, 0);
        }
        else
        {
            var zero = new GridLength(0);
            HeaderGrid.MaxWidth = settingsWidth;
            BodyGrid.MaxWidth = settingsWidth;
            HeaderGrid.Margin = BodyGrid.Margin = new Thickness(0, 0, 44, 16);
            HeaderGrid.ColumnDefinitions[1].Width = zero;
            BodyGrid.ColumnDefinitions[1].Width = zero;

            OutlineOverlayGrid.MaxWidth = double.PositiveInfinity;
            OutlineOverlayGrid.ColumnDefinitions[1].Width = zero;
            Grid.SetColumn(OutlineRail, 0);
            OutlineRail.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            OutlineRail.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            OutlineRail.Margin = new Thickness(0, 0, 16, 0);
        }
    }

    private void ScrollThemes(double delta)
    {
        var max = Math.Max(0, ThemeScroller.Extent.Width - ThemeScroller.Viewport.Width);
        var target = Math.Clamp(ThemeScroller.Offset.X + delta, 0, max);
        ThemeScroller.SetCurrentValue(ScrollViewer.OffsetProperty, ThemeScroller.Offset.WithX(target));
        UpdateThemeScrollButtons();
    }

    private void UpdateThemeStrip()
    {
        var viewport = ThemeScroller.Viewport.Width - ThemeScroller.Padding.Left - ThemeScroller.Padding.Right;
        var count = ThemePicker.ItemCount;
        if (viewport > 0 && count > 0 && ThemePicker.ItemsPanelRoot is UniformGrid panel)
        {
            var visible = Math.Min(count, MaxVisibleThemes);
            var gap = panel.ColumnSpacing;
            var fitWidth = (viewport - (visible - 1) * gap) / visible;
            var minWidth = MinThemeTileWidth * ThemePicker.FontSize / ThemeLabelBaseSize;
            var tileWidth = Math.Max(fitWidth, minWidth);
            ThemePicker.Width = Math.Max(viewport, count * tileWidth + (count - 1) * gap);
        }

        UpdateThemeScrollButtons();
    }

    private void UpdateThemeScrollButtons()
    {
        var max = Math.Max(0, ThemeScroller.Extent.Width - ThemeScroller.Viewport.Width);
        var overflows = max > 1;
        ThemePrevButton.IsVisible = overflows;
        ThemeNextButton.IsVisible = overflows;
        ThemePrevButton.IsEnabled = overflows && ThemeScroller.Offset.X > 1;
        ThemeNextButton.IsEnabled = overflows && ThemeScroller.Offset.X < max - 1;
    }

    private List<(SettingsSectionId Id, Control Section)> VisibleSections()
    {
        var visible = new List<(SettingsSectionId, Control)>(_sections.Length);
        foreach (var (id, section, _) in _sections)
        {
            if (section.IsVisible) visible.Add((id, section));
        }
        return visible;
    }

    private void OnJumpRequested(SettingsSectionId id)
    {
        var match = _sections.FirstOrDefault(s => s.Id == id);
        if (match.Section is not { IsVisible: true } target) return;

        _cascadeTimer?.Stop();
        _cascadeTarget = null;
        _suppressNextScrollSync = true;
        _model?.SetActiveOutlineSection(id);

        UpdateLayout();
        if (target.TranslatePoint(default, SettingsScroller.Presenter ?? (Control)SettingsScroller) is { } at)
        {
            var maxScroll = Math.Max(0, SettingsScroller.Extent.Height - SettingsScroller.Viewport.Height);
            SettingsScroller.Offset = SettingsScroller.Offset.WithY(Math.Clamp(SettingsScroller.Offset.Y + at.Y, 0, maxScroll));
        }
        _lastScrollY = SettingsScroller.Offset.Y;
        if (_model is not null) _model.ScrollOffset = SettingsScroller.Offset.Y;
        Dispatcher.UIThread.Post(() => _suppressNextScrollSync = false, DispatcherPriority.Loaded);
    }

    private void OnSettingsWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_model is null || !this.IsAttachedToVisualTree()) return;
        if (e.Source is Visual src && src.FindAncestorOfType<ScrollViewer>() is { } inner && inner != SettingsScroller) return;

        var visible = VisibleSections();
        if (visible.Count == 0) return;

        var scrollY = SettingsScroller.Offset.Y;
        var maxScroll = Math.Max(0, SettingsScroller.Extent.Height - SettingsScroller.Viewport.Height);
        var curIdx = visible.FindIndex(v => v.Id == _model.ActiveOutlineSection);
        if (curIdx < 0) curIdx = 0;

        if (e.Delta.Y < 0 && scrollY >= maxScroll - 1)
        {
            var nextIdx = Math.Min(visible.Count - 1, curIdx + 1);
            if (nextIdx != curIdx) AnimateActiveOutlineTo(visible[nextIdx].Id, visible);
        }
        else if (e.Delta.Y > 0 && scrollY <= 1)
        {
            var prevIdx = Math.Max(0, curIdx - 1);
            if (prevIdx != curIdx) AnimateActiveOutlineTo(visible[prevIdx].Id, visible);
        }
    }

    private void UpdateActiveFromScroll(bool force = false)
    {
        if (_model is null || !this.IsAttachedToVisualTree() || !_scrollReady) return;
        var scrollY = SettingsScroller.Offset.Y;
        var delta = scrollY - _lastScrollY;
        _lastScrollY = scrollY;
        if (_suppressNextScrollSync) return;
        if (!force && Math.Abs(delta) < 0.5) return;
        if (force && _cascadeTarget is not null) return;

        var maxScroll = Math.Max(0, SettingsScroller.Extent.Height - SettingsScroller.Viewport.Height);
        var scrollingDown = delta > 0.5 || (Math.Abs(delta) <= 0.5 && maxScroll > 1 && scrollY >= maxScroll - 1);

        var visible = VisibleSections();
        if (PickActiveSectionForScroll(visible, scrollingDown) is { } active)
            AnimateActiveOutlineTo(active, visible);
    }

    private SettingsSectionId? PickActiveSectionForScroll(List<(SettingsSectionId Id, Control Section)> visible, bool scrollingDown)
    {
        if (visible.Count == 0) return null;

        var scrollY = SettingsScroller.Offset.Y;
        var viewportH = SettingsScroller.Viewport.Height;
        var maxScroll = Math.Max(0, SettingsScroller.Extent.Height - viewportH);

        if (viewportH <= 0 || scrollY <= 1) return visible[0].Id;
        if (scrollingDown && maxScroll > 1 && scrollY >= maxScroll - 1) return visible[^1].Id;

        var host = SettingsScroller.Presenter ?? (Control)SettingsScroller;

        if (scrollingDown)
        {
            SettingsSectionId? chosen = null;
            SettingsSectionId? centerMatch = null;
            SettingsSectionId? topPassed = null;
            foreach (var (id, section) in visible)
            {
                if (section.TranslatePoint(default, host) is not { } at) continue;
                var top = at.Y;
                var bottom = at.Y + section.Bounds.Height;
                if (top <= 24) topPassed = id;
                if (top <= viewportH * 0.5 && bottom >= viewportH * 0.5) centerMatch = id;

                var fullyVisible = top >= -2 && bottom <= viewportH + 2;
                var dominatesViewport = top <= viewportH * 0.45 && bottom > viewportH;
                if (fullyVisible || dominatesViewport) chosen = id;
            }
            return chosen ?? centerMatch ?? topPassed ?? visible[0].Id;
        }

        SettingsSectionId? firstVisible = null;
        foreach (var (id, section) in visible)
        {
            if (section.TranslatePoint(default, host) is not { } at) continue;
            var top = at.Y;
            var bottom = at.Y + section.Bounds.Height;
            var fullyVisible = top >= -2 && bottom <= viewportH + 2;
            var dominatesViewport = top <= 24 && bottom >= viewportH * 0.45;
            if (fullyVisible || dominatesViewport) return id;
            if (firstVisible is null && bottom > 24) firstVisible = id;
        }
        return firstVisible ?? visible[0].Id;
    }

    private void AnimateActiveOutlineTo(SettingsSectionId target, List<(SettingsSectionId Id, Control Section)> visible)
    {
        if (_model is null) return;

        var curIdx = visible.FindIndex(v => v.Id == _model.ActiveOutlineSection);
        var targetIdx = visible.FindIndex(v => v.Id == target);
        if (curIdx < 0 || targetIdx < 0 || curIdx == targetIdx || Math.Abs(targetIdx - curIdx) <= 1 || StillMotion.On)
        {
            _cascadeTimer?.Stop();
            _cascadeTarget = null;
            _model.SetActiveOutlineSection(target);
            return;
        }

        _cascadeTarget = target;
        var nextIdx = curIdx + Math.Sign(targetIdx - curIdx);
        _model.SetActiveOutlineSection(visible[nextIdx].Id);

        if (_cascadeTimer is null)
        {
            _cascadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
            _cascadeTimer.Tick += (_, _) =>
            {
                if (_model is null || _cascadeTarget is not { } goal || !this.IsAttachedToVisualTree())
                {
                    _cascadeTimer?.Stop();
                    return;
                }
                var list = VisibleSections();
                var cur = list.FindIndex(v => v.Id == _model.ActiveOutlineSection);
                var end = list.FindIndex(v => v.Id == goal);
                if (cur < 0 || end < 0 || cur == end)
                {
                    _cascadeTarget = null;
                    _cascadeTimer?.Stop();
                    return;
                }
                var step = cur + Math.Sign(end - cur);
                _model.SetActiveOutlineSection(list[step].Id);
                if (step == end)
                {
                    _cascadeTarget = null;
                    _cascadeTimer?.Stop();
                }
            };
        }
        _cascadeTimer.Start();
    }

    // Restores the saved scroll position when returning to Settings within the retention window,
    // or scrolls to a part requested by another page (Reveal takes precedence). Before the page's first frame, or it
    // is seen at the top first.
    private void RestoreOrReveal()
    {
        _scrollReady = false;
        BeforeFrame.Post(() =>
        {
            if (!this.IsAttachedToVisualTree() || _model is null) return;

            if (_model.TakeReveal() is { } part)
            {
                ScrollToPart(part);
            }
            else if (_model.ScrollOffset > 0)
            {
                UpdateLayout();
                var maxScroll = Math.Max(0, SettingsScroller.Extent.Height - SettingsScroller.Viewport.Height);
                var target = Math.Clamp(_model.ScrollOffset, 0, maxScroll);
                _suppressNextScrollSync = true;
                SettingsScroller.Offset = SettingsScroller.Offset.WithY(target);
                UpdateLayout();
                _lastScrollY = SettingsScroller.Offset.Y;
                _suppressNextScrollSync = false;
            }
            else
            {
                _lastScrollY = SettingsScroller.Offset.Y;
                SyncActiveOutlineImmediate();
            }

            _scrollReady = true;
        });
    }

    private void SyncActiveOutlineImmediate()
    {
        if (_model is null || !this.IsAttachedToVisualTree()) return;
        var visible = VisibleSections();
        var maxScroll = Math.Max(0, SettingsScroller.Extent.Height - SettingsScroller.Viewport.Height);
        var atBottom = maxScroll > 1 && SettingsScroller.Offset.Y >= maxScroll - 1;
        if (PickActiveSectionForScroll(visible, scrollingDown: atBottom) is { } active)
        {
            _cascadeTimer?.Stop();
            _cascadeTarget = null;
            _model.SetActiveOutlineSection(active);
        }
    }

    // Another page sent the viewer to a part of this one: scroll it to the top of the view once the page is laid out.
    private void ShowReveal() => Dispatcher.UIThread.Post(() =>
    {
        if (!this.IsAttachedToVisualTree() || _model?.TakeReveal() is not { } part) return;
        ScrollToPart(part);
        _scrollReady = true;
    }, DispatcherPriority.Loaded);

    private void ScrollToPart(SettingsPart part)
    {
        Control target = part switch
        {
            SettingsPart.TmdbKey => TmdbKeyPart,
            SettingsPart.OmdbKey => OmdbKeyPart,
            _ => ImdbDataPanel,
        };
        UpdateLayout();
        if (target.FindAncestorOfType<ScrollViewer>() is { } scroller && target.TranslatePoint(default, scroller.Presenter ?? (Control)scroller) is { } at)
        {
            _suppressNextScrollSync = true;
            var maxScroll = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            scroller.Offset = scroller.Offset.WithY(Math.Clamp(scroller.Offset.Y + at.Y, 0, maxScroll));
            UpdateLayout();
            _lastScrollY = scroller.Offset.Y;
            if (_model is not null) _model.ScrollOffset = scroller.Offset.Y;
            SyncActiveOutlineImmediate();
            _suppressNextScrollSync = false;
        }
    }

    // The password form opens and closes under the focus, and its Save button is disabled during a request. Either would
    // leave the keyboard in something hidden.
    private void OnAccountChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AccountViewModel.IsChangingPassword) || (e.PropertyName == nameof(AccountViewModel.IsBusy) && _account is { IsBusy: false }))
            FocusAccount();
    }

    // The controls show in the layout pass, so wait for it. Silent: no cue on code focus.
    private void FocusAccount() => Dispatcher.UIThread.Post(() =>
    {
        UpdateLayout();
        (_account is { IsChangingPassword: true } ? (Control)CurrentPasswordBox : ChangePasswordButton).Focus();
    }, DispatcherPriority.Loaded);
}
