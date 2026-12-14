using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class EpisodeGraphView : UserControl
{
    private const double CardWidth = 380;
    private const double CardOffset = 8;
    private const double PlotGap = 24;
    private const double MinimumPlotWidth = 240;

    private ScrollViewer? _scroller;
    private Control? _viewport;
    private OverlayLayer? _cardLayer;
    private EpisodeGraphViewModel? _model;
    private double _progressWidth;
    private double _ratingsWidth;
    private double _offeredWidth = double.NaN;

    public EpisodeGraphView()
    {
        InitializeComponent();
        Wire(Graph);
        Wire(ProgressPlot);
        LayoutUpdated += (_, _) =>
        {
            // The card in the window layer does not inherit the page's visibility.
            if (CardBox.IsVisible && !IsEffectivelyVisible) ClearHover();
        };
        Plots.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) ClearHover();
        };
        SeasonPicker.PointerEntered += (_, _) =>
        {
            var tip = SeasonPicker.GetVisualDescendants().OfType<Marquee>().FirstOrDefault(m => m.IsCut)?.Tip;
            ToolTip.SetShowDelay(SeasonPicker, (int)Marquee.TipDelay.TotalMilliseconds);
            ToolTip.SetTip(SeasonPicker, tip);
        };
    }

    // The plots are split from the width the page offers, not from their own: on a page that takes the width of what
    // is on it, the split changes how wide the legends wrap, which would change the width it was split from.
    protected override Size MeasureOverride(Size availableSize)
    {
        if (!availableSize.Width.Equals(_offeredWidth))
        {
            _offeredWidth = availableSize.Width;
            UpdateLayoutMode();
        }

        return base.MeasureOverride(availableSize);
    }

    private void Wire(EpisodeGraph graph)
    {
        graph.HoverChanged += OnHoverChanged;
        graph.Chosen += (_, e) => _model?.Choose(e.Season, e.Episode);
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        graph.ContextMenu = menu;
        graph.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            var entries = e.TryGetPosition(graph, out var position) && graph.EpisodeAt(position) is { } episode
                ? MenuFor(episode.Season, episode.Number)
                : null;
            if (entries is not { Count: > 0 })
            {
                e.Handled = true;
                return;
            }

            graph.Hover(null);
            menu.ItemsSource = MenuViews.Items(entries);
        }, RoutingStrategies.Tunnel);
    }

    private IReadOnlyList<MenuEntry> MenuFor(int season, int episode)
    {
        if (_model is not { } model) return [];
        var playback = model.EpisodeMenu?.Invoke(season, episode) ?? [];
        var ratings = model.RatingMenu(season, episode);
        return playback.Count > 0 && ratings.Count > 0 ? [.. playback, MenuEntry.Separator, .. ratings]
            : playback.Count > 0 ? playback : ratings;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree()) Observe(DataContext as EpisodeGraphViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Observe(DataContext as EpisodeGraphViewModel);
        _scroller = this.FindAncestorOfType<ScrollViewer>();
        if (_scroller is not null) _scroller.ScrollChanged += OnScrolled;
        _viewport = (Control?)_scroller ?? TopLevel.GetTopLevel(this);
        if (_viewport is not null)
        {
            _viewport.SizeChanged += OnViewportSizeChanged;
            UpdatePlotWidths();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_scroller is not null) _scroller.ScrollChanged -= OnScrolled;
        _scroller = null;
        if (_viewport is not null) _viewport.SizeChanged -= OnViewportSizeChanged;
        _viewport = null;
        ClearHover();
        if (_cardLayer is not null)
        {
            _cardLayer.Children.Remove(CardBox);
            CardHome.Children.Add(CardBox);
            _cardLayer = null;
        }
        Observe(null);
    }

    private void Observe(EpisodeGraphViewModel? model)
    {
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelChanged;
            _model.RevealRequested -= Reveal;
        }
        _model = model;
        if (_model is not null)
        {
            _model.PropertyChanged += OnModelChanged;
            _model.RevealRequested += Reveal;
        }
        UpdatePlotWidths();
    }

    // Before the next frame, or the graph is drawn at its start and then jumps to the episode.
    private void Reveal(int season, int episode) => BeforeFrame.Post(() =>
    {
        UpdateLayout();
        if (Graph.CellFor(season, episode) is { } cell) Graph.BringIntoView(cell);
    });

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EpisodeGraphViewModel.PlottedSeasons)) UpdatePlotWidths();
        else if (e.PropertyName is nameof(EpisodeGraphViewModel.Mode) or nameof(EpisodeGraphViewModel.HasRatings)
            or nameof(EpisodeGraphViewModel.ShowStatus)) UpdateLayoutMode();
    }

    private void OnViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged) UpdatePlotWidths();
    }

    private void UpdatePlotWidths()
    {
        var height = _viewport?.Bounds.Height ?? 0;
        Graph.SetViewportHeight(height);
        ProgressPlot.SetViewportHeight(height);
        if (_model is { ShowModes: true } model)
        {
            var counts = model.PlottedSeasons;
            _progressWidth = PlotWidth(counts, height, labels: false);
            _ratingsWidth = PlotWidth(counts, height, labels: true);
        }

        UpdateLayoutMode();
    }

    private static double PlotWidth(IReadOnlyList<GraphSeason> counts, double height, bool labels) =>
        Math.Max(MinimumPlotWidth, GraphLayout.ForSeasons(counts, double.PositiveInfinity, GraphMetrics.Compact, labels, height).Size.Width);

    private void UpdateLayoutMode()
    {
        var showModes = _model?.ShowModes == true;
        var width = double.IsFinite(_offeredWidth) ? _offeredWidth : Plots.Bounds.Width;
        var dual = showModes && _model!.HasRatings && width >= _progressWidth + PlotGap + _ratingsWidth;
        var mode = _model?.Mode ?? GraphMode.Ratings;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var moveFocus = dual && ModeButtons.IsVisible && (focused == ProgressButton || focused == RatingsButton);

        var extraWidth = width - _progressWidth - PlotGap - _ratingsWidth;
        Plots.ColumnDefinitions[0].Width = new GridLength(dual ? _progressWidth + Math.Floor(extraWidth / 2) : 0);
        Plots.ColumnDefinitions[1].Width = new GridLength(dual ? PlotGap : 0);
        Grid.SetColumn(ProgressLegend, dual ? 0 : 2);
        ModeButtons.IsVisible = showModes && !dual;
        ProgressPlot.IsVisible = ProgressHeading.IsVisible = RatingsHeading.IsVisible = dual;
        ProgressLegend.IsVisible = dual || mode == GraphMode.Progress;
        RatingsLegend.IsVisible = dual || mode == GraphMode.Ratings;
        StatusPanel.IsVisible = _model?.ShowStatus == true && (dual || mode == GraphMode.Ratings);
        Graph.Mode = dual ? GraphMode.Ratings : mode;

        if (moveFocus)
            Dispatcher.UIThread.Post(() =>
            {
                var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
                if (focusManager?.GetFocusedElement() is null or Button { IsEffectivelyVisible: false })
                    focusManager?.FindFirstFocusableElement()?.Focus();
            }, DispatcherPriority.Input);
    }

    // The cells moved under a pointer that did not: the card would point at the wrong one, so it goes until the pointer moves.
    private void OnScrolled(object? sender, ScrollChangedEventArgs e) => ClearHover();

    private void ClearHover()
    {
        Graph.Hover(null);
        ProgressPlot.Hover(null);
    }

    private void OnHoverChanged(object? sender, GraphHoverEventArgs e)
    {
        if (_model is not { } vm) return;

        vm.Card.Show(e.Episode);
        if (e.Episode is not null && sender is EpisodeGraph graph && graph.TranslatePoint(e.Cell.Position, Plots) is { } origin)
        {
            // The title page draws its season header and episode rows beyond the graph's bounds.
            // Host the card above that content so it can extend past the graph and stay visible.
            if (_cardLayer is null && OverlayLayer.GetOverlayLayer(this) is { } layer)
            {
                CardHome.Children.Remove(CardBox);
                layer.Children.Add(CardBox);
                _cardLayer = layer;
            }
            Place(new Rect(origin, e.Cell.Size));
        }
    }

    // Each placement stays entirely on one side of the cell, even when the card must fit less space.
    private void Place(Rect cell)
    {
        var viewport = CardViewport();
        var width = Math.Min(CardWidth, viewport.Width);
        CardBox.MaxHeight = double.PositiveInfinity;
        CardBox.Width = width;
        CardBox.Measure(Size.Infinity);
        var height = CardBox.DesiredSize.Height;
        var x = Math.Clamp(cell.X, viewport.Left, viewport.Right - width);
        var below = cell.Bottom + CardOffset;
        var above = cell.Top - CardOffset;
        var belowRoom = Math.Max(0, viewport.Bottom - below);
        var aboveRoom = Math.Max(0, above - viewport.Top);
        var right = cell.Right + CardOffset;
        var left = cell.Left - CardOffset;
        var rightRoom = Math.Max(0, viewport.Right - right);
        var leftRoom = Math.Max(0, left - viewport.Left);

        if (belowRoom >= height)
            SetCardPosition(x, below);
        else if (aboveRoom >= height)
            SetCardPosition(x, above - height);
        else if (width > 0 && Math.Max(rightRoom, leftRoom) >= width)
        {
            CardBox.MaxHeight = viewport.Height;
            var y = Math.Clamp(cell.Top, viewport.Top, viewport.Bottom - Math.Min(height, viewport.Height));
            SetCardPosition(rightRoom >= leftRoom ? right : left - width, y);
        }
        else if (Math.Max(belowRoom, aboveRoom) > 0)
        {
            var useBelow = belowRoom >= aboveRoom;
            CardBox.MaxHeight = useBelow ? belowRoom : aboveRoom;
            SetCardPosition(x, useBelow ? below : above - aboveRoom);
        }
        else
        {
            var useRight = rightRoom >= leftRoom;
            CardBox.Width = useRight ? rightRoom : leftRoom;
            CardBox.MaxHeight = viewport.Height;
            SetCardPosition(useRight ? right : viewport.Left, viewport.Top);
        }
    }

    private Rect CardViewport()
    {
        var host = (Control?)_scroller ?? TopLevel.GetTopLevel(this);
        var size = _scroller?.Viewport ?? host?.Bounds.Size ?? Plots.Bounds.Size;
        if (host?.TranslatePoint(default, Plots) is not { } topLeft
            || host.TranslatePoint(new Point(size.Width, size.Height), Plots) is not { } bottomRight)
            return new Rect(Plots.Bounds.Size);

        var left = Math.Clamp(topLeft.X, 0, Plots.Bounds.Width);
        var right = Math.Clamp(bottomRight.X, left, Plots.Bounds.Width);
        return new Rect(left, topLeft.Y, right - left, Math.Max(0, bottomRight.Y - topLeft.Y));
    }

    private void SetCardPosition(double x, double y)
    {
        var position = new Point(x, y);
        if (_cardLayer is not null && Plots.TranslatePoint(position, _cardLayer) is { } translated)
            position = translated;
        Canvas.SetLeft(CardBox, position.X);
        Canvas.SetTop(CardBox, position.Y);
    }
}
