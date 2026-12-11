using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>A title's poster as large as the screen allows, with a button that saves the picture.</summary>
[SuppressMessage("Design", "CA1001", Justification = "Cancelled on close. A source with no timer and no wait handle holds nothing to release.")]
public partial class PosterViewerDialog : Window
{
    // The dialog's title strip, its buttons and the space around them.
    private const double Around = 150;

    private readonly CancellationTokenSource _closed = new();
    private Bitmap? _shown;

    public PosterViewerDialog()
    {
        InitializeComponent();
        Title = "Poster";
        DialogFrame.Apply(this, Title);
        CloseButton.Click += (_, _) => Close();
    }

    public PosterViewerDialog(PosterPicture poster, Size screen) : this()
    {
        DataContext = poster;
        Frame.Height = Math.Clamp(screen.Height * 0.92 - Around, 240, 1200);
        Frame.Width = Math.Round(Frame.Height * 2 / 3);
        Opened += async (_, _) =>
        {
            CloseButton.Focus();
            await ShowAsync(poster);
        };
        SaveButton.Click += async (_, _) =>
        {
            SaveButton.IsEnabled = false;
            Problem.Text = await poster.Save();
            SaveButton.IsEnabled = true;
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _closed.Cancel();
        Show(null);
    }

    private async Task ShowAsync(PosterPicture poster)
    {
        try
        {
            if (poster.Preview is { } preview) Show(await ReadAsync(preview));
            if (await poster.Load(_closed.Token) is { } full) Show(await ReadAsync(full));
            else if (_shown is null) Problem.Text = PosterPicture.NotLoaded;
        }
        catch (OperationCanceledException)
        {
            // Closed before the picture came.
        }
    }

    // Read at the size it is drawn at. A poster is often several times that.
    private Task<Bitmap?> ReadAsync(string file)
    {
        var height = (int)Math.Ceiling(Frame.Height * RenderScaling);
        return Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(file);
                return Bitmap.DecodeToHeight(stream, height);
            }
            catch (Exception)
            {
                return null; // no picture, or a damaged one
            }
        });
    }

    private void Show(Bitmap? picture)
    {
        if (_closed.IsCancellationRequested)
        {
            picture?.Dispose();
            picture = null;
        }
        else if (picture is null)
        {
            return;
        }

        var before = _shown;
        _shown = picture;
        Picture.Source = picture;
        if (picture is not null) Frame.Width = Math.Round(Frame.Height * picture.Size.Width / picture.Size.Height);
        before?.Dispose();
    }
}
