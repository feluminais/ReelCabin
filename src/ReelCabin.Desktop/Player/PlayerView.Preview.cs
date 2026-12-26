using Avalonia.Controls;

namespace ReelCabin.Desktop.Player;

// What is at the place under the pointer on the seek bar.
public partial class PlayerView
{
    private void PointAt(double? at)
    {
        if (at is { } place) ShowPreview(place, withPicture: true);
        else if (_controls != Controls.Peek) Preview.IsVisible = false;
    }

    private void ShowPreview(double at, bool withPicture)
    {
        if (_model is not { IsOpen: true } model || model.Duration <= TimeSpan.Zero)
        {
            Preview.IsVisible = false;
            return;
        }

        var place = TimeSpan.FromSeconds(at * model.Duration.TotalSeconds);
        var time = FilmTime.Text(place, model.Duration);
        PreviewText.Text = model.MarkAt(place.TotalSeconds) is { } name ? $"{time} · {name}" : time;
        PreviewFrame.IsVisible = withPicture && PreviewPicture.Source is not null;
        Preview.IsVisible = true;
        Preview.UpdateLayout();
        var width = Preview.DesiredSize.Width;
        Canvas.SetLeft(Preview, Math.Clamp(Seek.XOf(at) - width / 2, 0, Math.Max(0, Seek.Bounds.Width - width)));
    }
}
