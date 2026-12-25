using System.IO.Compression;
using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata.Imdb;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>Settings › IMDb pack, over the real services with IMDb's server answered by the test.</summary>
public sealed class ImdbDataViewModelTests : IDisposable
{
    private static readonly DateTimeOffset Published = new(2026, 12, 1, 5, 30, 0, TimeSpan.Zero);

    private readonly ShellStack _stack;
    private readonly List<string> _asked = [];
    private Func<string, HttpResponseMessage> _answer;

    public ImdbDataViewModelTests()
    {
        _answer = url => url switch
        {
            ImdbDataUpdater.RatingsUrl => File("tconst\taverageRating\tnumVotes", "tt0113277\t8.3\t750000", "tt4477554\t8.4\t21000"),
            ImdbDataUpdater.EpisodesUrl => File("tconst\tparentTconst\tseasonNumber\tepisodeNumber", "tt4477554\ttt3032476\t2\t6"),
            _ => File("tconst\ttitleType\tprimaryTitle\toriginalTitle\tisAdult\tstartYear\tendYear\truntimeMinutes\tgenres",
                "tt4477554\ttvEpisode\tBali Ha'i\tBali Ha'i\t0\t2016\t\\N\t47\tCrime"),
        };
        _stack = new ShellStack(services => services.AddSingleton(_ => new HttpClient(new Imdb(this))));
        _stack.Settings.Update(s => s with { TmdbKey = "tmdb" });
    }

    public void Dispose() => _stack.Dispose();

    private SettingsViewModel Settings => _stack.Services.GetRequiredService<SettingsViewModel>();

    private static HttpResponseMessage File(string header, params string[] rows)
    {
        var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new StreamWriter(gz, new UTF8Encoding(false)))
        {
            writer.Write(header + "\n");
            foreach (var row in rows) writer.Write(row + "\n");
        }

        packed.Position = 0;
        var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(packed) };
        reply.Content.Headers.LastModified = Published;
        return reply;
    }

    private sealed class Imdb(ImdbDataViewModelTests test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            test._asked.Add(url);
            return Task.FromResult(test._answer(url));
        }
    }

    [AvaloniaFact]
    public async Task Download_LoadsTheFile_SaysWhatItHolds_AndMakesImdbASourceToChoose()
    {
        var settings = Settings;
        var file = settings.ImdbData!;
        Assert.True(settings.ShowImdbData);
        Assert.Equal(("Not downloaded", "Download", false), (file.Status, file.ActionLabel, file.CanRemove));
        Assert.False(settings.ShowRatingSource); // a TMDB key alone

        await file.DownloadCommand.ExecuteAsync(null);
        Ui.Flush();

        Assert.Equal([ImdbDataUpdater.RatingsUrl, ImdbDataUpdater.EpisodesUrl, ImdbDataUpdater.BasicsUrl], _asked);
        Assert.Equal("Data from 1 Dec 2026. Ratings for 1 titles and 1 episodes.", file.Status);
        Assert.Equal(("Update", true, false), (file.ActionLabel, file.CanRemove, file.IsBusy));
        Assert.Null(file.Problem);
        Assert.True(settings.ShowRatingSource);
        Assert.True(_stack.Settings.Load().ImdbData);
        Assert.Contains(_stack.Hub.Recent, e => e.Message == "IMDb pack downloaded.");
    }

    [AvaloniaFact]
    public async Task AnUpdateWithNothingNew_SaysThePackIsUpToDate()
    {
        var file = Settings.ImdbData!;
        await file.DownloadCommand.ExecuteAsync(null);
        var loaded = file.Status;

        _answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        await file.DownloadCommand.ExecuteAsync(null);
        Ui.Flush();

        Assert.Equal((loaded, null), (file.Status, file.Problem));
        Assert.Contains(_stack.Hub.Recent, e => e.Message == "The IMDb pack is up to date.");
    }

    [AvaloniaFact]
    public async Task Remove_GoesBackToNotDownloaded_AndTheSourceChoiceLeaves()
    {
        var settings = Settings;
        var file = settings.ImdbData!;
        await file.DownloadCommand.ExecuteAsync(null);

        await file.RemoveCommand.ExecuteAsync(null);
        Ui.Flush();

        Assert.Equal(("Not downloaded", "Download", false), (file.Status, file.ActionLabel, file.CanRemove));
        Assert.False(settings.ShowRatingSource);
        Assert.False(_stack.Settings.Load().ImdbData);
    }

    [AvaloniaFact]
    public async Task ADownloadThatFails_SaysSoOnThePage_AndInActivity_AndKeepsWhatWasLoaded()
    {
        var file = Settings.ImdbData!;
        await file.DownloadCommand.ExecuteAsync(null);
        var loaded = file.Status;

        _answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await file.DownloadCommand.ExecuteAsync(null);
        Ui.Flush();

        Assert.Equal("Couldn't download the IMDb pack. Check the connection and try again.", file.Problem);
        Assert.True(file.ShowProblem);
        Assert.Equal(loaded, file.Status);
        Assert.Contains(_stack.Hub.Recent, e => e.Level == ActivityLevel.Warning && e.Message == file.Problem);

        _answer = url => File("not", "imdb");
        await file.DownloadCommand.ExecuteAsync(null);
        Assert.Equal("IMDb's file couldn't be read. Try again later.", file.Problem);
        Assert.Equal(loaded, file.Status);
    }

    [AvaloniaFact]
    public void TheKeyGuide_ListsWhatThePackGives_BesideTheKeys()
    {
        var guide = new GuideViewModel(_stack.Settings, Settings, _stack.Hub);
        guide.Show(GuidePage.Keys);
        var window = new Window { Width = 800, Height = 1400, Content = new GuidePanel { DataContext = guide } };
        window.Show();
        Ui.Flush();

        var header = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "IMDb pack" && t.Parent is Grid);
        Assert.True(header.IsEffectivelyVisible);
        var cells = ((Grid)header.Parent!).Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) == Grid.GetColumn(header))
            .OrderBy(Grid.GetRow).Select(t => t.Text);
        Assert.Equal(["IMDb pack", "IMDb", "No", "No", "No"], cells);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheSettingsPage_ShowsTheFileUnderTheKeys_WithImdbsCredit()
    {
        var settings = Settings;
        var view = new SettingsView { DataContext = settings };
        var window = new Window { Width = 1000, Height = 800, Content = view };
        window.Show();
        Ui.Flush();

        var panel = view.GetVisualDescendants().OfType<ImdbDataPanel>().Single();
        Assert.False(panel.IsEffectivelyVisible); // folded once a key is saved
        view.FindControl<Button>("KeysHeading")!.Command!.Execute(null);
        Ui.Flush();

        Assert.True(panel.IsEffectivelyVisible);
        Assert.Equal("Download", panel.FindControl<Button>("ImdbDataDownload")!.Content);
        Assert.Equal("Not downloaded", panel.FindControl<TextBlock>("ImdbDataStatus")!.Text);
        Assert.Contains(panel.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text == ImdbDataset.Credit);

        await settings.ImdbData!.DownloadCommand.ExecuteAsync(null);
        Ui.Flush();

        Assert.Equal("Update", panel.FindControl<Button>("ImdbDataDownload")!.Content);
        Assert.True(panel.FindControl<Button>("ImdbDataRemove")!.IsEffectivelyVisible);
        window.Close();
    }
}
