using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

using Path = Avalonia.Controls.Shapes.Path;

namespace ReelCabin.Desktop.Views;

/// <summary>A small drawing on a guide page, made from the same parts as the app's own screens.</summary>
public sealed class GuidePictureView : UserControl
{
    public static readonly StyledProperty<GuidePicture?> PictureProperty =
        AvaloniaProperty.Register<GuidePictureView, GuidePicture?>(nameof(Picture));

    public GuidePicture? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PictureProperty)
            Content = Picture switch
            {
                GuidePicture.EpisodeGraph => EpisodeGraph(),
                _ => null,
            };
    }

    // One season's episodes as the graph draws them: rated cells in their rating's colour, a blank one with no rating,
    // and one with the pencil of a score entered by hand.
    private static StackPanel EpisodeGraph()
    {
        (double? Rating, bool Edited)[] episodes = [(8.4, false), (9.1, false), (null, false), (7.6, false), (8.8, true), (6.9, false)];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Left };
        for (var i = 0; i < episodes.Length; i++)
        {
            var (rating, edited) = episodes[i];
            var ink = RatingColors.DarkText(rating) ? Brushes.Black : Brushes.White;
            var cell = new Grid { Width = 40, Height = 28 };
            cell.Children.Add(new Border { Background = RatingColors.Fill(rating), CornerRadius = new CornerRadius(5) });
            if (rating is { } value)
                cell.Children.Add(new TextBlock
                {
                    Text = value.ToString("0.0", CultureInfo.CurrentCulture), Foreground = ink, FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                });
            if (edited)
                cell.Children.Add(new Path
                {
                    Data = RatingLabel.Pencil, Stroke = ink, StrokeThickness = 1, RenderTransform = new ScaleTransform(0.7, 0.7),
                    RenderTransformOrigin = RelativePoint.TopLeft, HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 1, 0), Width = 10, Height = 10,
                });

            var column = new StackPanel { Spacing = 2 };
            column.Children.Add(new TextBlock
            {
                Text = $"E{i + 1}", Classes = { "muted" }, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center,
            });
            column.Children.Add(cell);
            row.Children.Add(column);
        }

        return row;
    }
}
