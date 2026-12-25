using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata.Imdb;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The IMDb ratings file on the Settings page and in the guide: what is loaded, and the buttons that download it,
/// download it again, and remove it.
/// </summary>
public sealed partial class ImdbDataViewModel : ObservableObject
{
    private readonly ImdbDataset _data;
    private readonly ImdbDataUpdater _updater;
    private readonly ActivityHub _hub;
    private CancellationTokenSource? _download;

    public ImdbDataViewModel(ImdbDataset data, ImdbDataUpdater updater, ActivityHub hub)
    {
        _data = data;
        _updater = updater;
        _hub = hub;
        Show();
    }

    /// <summary>Raised on the UI thread when the file was loaded or removed.</summary>
    public event Action? Changed;

    public string Credit => ImdbDataset.Credit;

    /// <summary>"Not downloaded", or the date of the data with how much it holds.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel), nameof(CanRemove))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>"Data from 1 Dec 2026". Null while nothing is loaded.</summary>
    public string? DateText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove), nameof(ShowProblem))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(RemoveCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>"Downloading 42%", or "Downloading" while the size is not known.</summary>
    [ObservableProperty]
    public partial string ProgressText { get; private set; } = "";

    /// <summary>Why the last download or removal failed, with what to do. Null after one that worked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProblem))]
    public partial string? Problem { get; private set; }

    public bool ShowProblem => Problem is not null && !IsBusy;

    public string ActionLabel => IsLoaded ? "Update" : "Download";

    public bool CanRemove => IsLoaded && !IsBusy;

    private bool CanStart() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task DownloadAsync()
    {
        using var download = new CancellationTokenSource();
        _download = download;
        IsBusy = true;
        Problem = null;
        ProgressText = "Downloading";
        try
        {
            // Progress<T> reports on the thread that made it, the UI thread here.
            var progress = new Progress<ImdbDownloadProgress>(p => ProgressText = p.Fraction is { } done
                ? string.Create(CultureInfo.InvariantCulture, $"Downloading {Math.Floor(done * 100):0}%")
                : "Downloading");
            var before = _data.Info;
            var info = await _updater.UpdateAsync(progress, download.Token);
            _hub.Log(ActivityLevel.Info, info == before ? "The IMDb pack is up to date." : "IMDb pack downloaded.", Holds(info));
        }
        catch (OperationCanceledException) when (download.IsCancellationRequested)
        {
            // Stopped by the person. What was loaded before is still there.
        }
        catch (HttpRequestException e)
        {
            Fail("Couldn't download the IMDb pack. Check the connection and try again.", e);
        }
        catch (InvalidDataException e)
        {
            Fail("IMDb's file couldn't be read. Try again later.", e);
        }
        catch (Exception e)
        {
            Fail("Couldn't load the IMDb pack.", e);
        }
        finally
        {
            _download = null;
            IsBusy = false;
            Show();
            Changed?.Invoke();
        }
    }

    [RelayCommand]
    private void Cancel() => _download?.Cancel();

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task RemoveAsync()
    {
        IsBusy = true;
        Problem = null;
        ProgressText = "Removing";
        try
        {
            await Task.Run(_updater.Remove);
        }
        catch (Exception e)
        {
            Fail("Couldn't remove the IMDb pack.", e);
        }
        finally
        {
            IsBusy = false;
            Show();
            Changed?.Invoke();
        }
    }

    private void Fail(string problem, Exception e)
    {
        Problem = problem;
        _hub.Log(ActivityLevel.Warning, problem, e.Message);
    }

    private void Show()
    {
        try
        {
            var info = _data.Info;
            IsLoaded = info is not null;
            DateText = info is null ? null : $"Data from {info.DataDate.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
            Status = info is null ? "Not downloaded" : $"{DateText}. {Holds(info)}";
        }
        catch (Exception e)
        {
            IsLoaded = false;
            DateText = null;
            Status = "Couldn't read the file";
            _hub.Log(ActivityLevel.Warning, "Couldn't read the IMDb pack.", e.Message, "imdb-data-unreadable");
        }
    }

    private static string Holds(ImdbDatasetInfo info) => string.Create(CultureInfo.InvariantCulture,
        $"Ratings for {info.Titles:N0} titles and {info.Episodes:N0} episodes.");
}
