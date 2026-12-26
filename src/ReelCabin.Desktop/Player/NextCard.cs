using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

/// <summary>Offers the next episode over the film: its picture, number and name. All of it is one button.</summary>
internal sealed class NextCard : Border
{
    private const double MaxCardWidth = 320;
    private const double StillWidth = 96;
    private const double StillHeight = 54;

    private readonly PlayerModel _model;
    private readonly Border _frame = new() { Classes = { "filmStill" }, Width = StillWidth, Height = StillHeight, ClipToBounds = true, IsVisible = false };
    private readonly Image _still = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _line = new() { Classes = { "filmMeta" }, TextTrimming = TextTrimming.CharacterEllipsis };
    private int _load;
    private int? _shown;

    public NextCard(PlayerModel model)
    {
        _model = model;
        Classes.AddRange(["floating", "filmCard"]);
        _frame.Child = _still;
        Press = new Button
        {
            Classes = { "filmRow" },
            Content = new DockPanel
            {
                HorizontalSpacing = 12,
                Children =
                {
                    _frame,
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { new TextBlock { Text = "Next episode", FontWeight = FontWeight.SemiBold }, _line },
                    },
                },
            },
        };
        Press.Click += (_, _) => model.PlayNext();
        Child = Press;
    }

    public Button Press { get; }

    protected override Type StyleKeyOverride => typeof(Border);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = Math.Min(MaxCardWidth, availableSize.Width);
        return base.MeasureOverride(availableSize.WithWidth(width)).WithWidth(width);
    }

    /// <summary>Shows what comes next. The picture follows when it is there.</summary>
    public void Refresh()
    {
        var line = _model.CardLine;
        _line.Text = line;
        _line.IsVisible = line is not null;
        AutomationProperties.SetName(Press, line is null ? "Next episode" : $"Next episode, {line}");
        var file = _model.InRoom ? null : _model.Facts?.Next?.FileId;
        if (file == _shown) return;
        Forget();
        _shown = file;
        if (file is { } id && _model.Parts.Still is { } find) _ = LoadAsync(id, find);
    }

    /// <summary>Lets the picture go.</summary>
    public void Forget()
    {
        _load++;
        _shown = null;
        _frame.IsVisible = false;
        var old = _still.Source as Bitmap;
        _still.Source = null;
        old?.Dispose();
    }

    // The place for it is there from the start. An episode without a picture gives the place back.
    private async Task LoadAsync(int file, Func<int, CancellationToken, Task<string?>> find)
    {
        var load = _load;
        _frame.IsVisible = true;
        var width = (int)Math.Ceiling(StillWidth * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * 2);
        Bitmap? picture = null;
        try
        {
            picture = await Task.Run(async () =>
            {
                if (await find(file, CancellationToken.None) is not { } path) return null;
                await using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, width);
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // No such file, or no picture in it: the card is as good without it.
        }

        if (_load != load)
        {
            picture?.Dispose();
            return;
        }

        _frame.IsVisible = picture is not null;
        if (picture is null) return;
        _still.Transitions = null;
        _still.Opacity = StillMotion.On ? 1 : 0;
        _still.Source = picture;
        if (StillMotion.On) return;
        _still.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = Fade.In }];
        _still.Opacity = 1;
    }
}
