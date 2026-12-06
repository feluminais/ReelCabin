using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Tests.Settings;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void SettingsStore_WritesThePosterSizeByName()
    {
        var store = new SettingsStore(SettingsPath);

        store.Save(new AppSettings { PosterSize = PosterSize.Large, UiSizePercent = 115 });

        Assert.Contains("\"posterSize\": \"Large\"", File.ReadAllText(SettingsPath));
        Assert.Equal(PosterSize.Large, new SettingsStore(SettingsPath).Load().PosterSize);
    }

    [Fact]
    public void RatingSource_and_OmdbKey_round_trip()
    {
        var store = new SettingsStore(SettingsPath);

        store.Save(new AppSettings { RatingSource = RatingSource.Imdb, OmdbKey = "abc123" });

        Assert.Contains("\"ratingSource\": \"Imdb\"", File.ReadAllText(SettingsPath));
        var loaded = new SettingsStore(SettingsPath).Load();
        Assert.Equal(RatingSource.Imdb, loaded.RatingSource);
        Assert.Equal("abc123", loaded.OmdbKey);
    }

    [Fact]
    public void Defaults_are_imdb_and_no_omdb_key()
    {
        var settings = new AppSettings();

        Assert.Equal(RatingSource.Imdb, settings.RatingSource);
        Assert.Null(settings.OmdbKey);
    }

    [Fact]
    public void SettingsStore_MissingFile_ReturnsDefaults()
    {
        var loaded = new SettingsStore(SettingsPath).Load();

        Assert.Equal(new AppSettings(), loaded);
    }

    [Fact]
    public void SettingsStore_CorruptFile_ReturnsDefaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{ not json");

        Assert.Equal(new AppSettings(), new SettingsStore(SettingsPath).Load());
    }

    [Fact]
    public void Update_ChangesOneSetting_AndKeepsTheRest()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new AppSettings { TmdbKey = "k-123", DefaultPlayerId = "vlc" });

        store.Update(s => s with { DefaultPlayerId = "mpc-hc" });

        Assert.Equal(new AppSettings { TmdbKey = "k-123", DefaultPlayerId = "mpc-hc" }, store.Load());
    }

    [Fact]
    public void Update_WhenTheFileCannotBeRead_RefusesToSave_AndKeepsTheKey()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new AppSettings { TmdbKey = "k-123", DefaultPlayerId = "vlc" });

        // Another program holds the file without letting anyone read it (it may still be replaced).
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            Assert.Throws<SettingsUnreadableException>(() => store.Update(s => s with { DefaultPlayerId = "mpc-hc" }));
        }

        Assert.Equal(new AppSettings { TmdbKey = "k-123", DefaultPlayerId = "vlc" }, store.Load());
    }

    [Fact]
    public void Update_OverACorruptFile_StartsFromDefaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{ not json");
        var store = new SettingsStore(SettingsPath);

        store.Update(s => s with { TmdbKey = "k-123" });

        Assert.Equal("k-123", store.Load().TmdbKey);
    }

    [Fact]
    public void TryLoad_NoFile_IsMissing()
    {
        Assert.IsType<SettingsReadResult.Missing>(new SettingsStore(SettingsPath).TryLoad());
    }

    [Fact]
    public void TryLoad_SavedFile_IsOk()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new AppSettings { Mode = AppMode.ThisPc });

        var read = Assert.IsType<SettingsReadResult.Ok>(store.TryLoad());

        Assert.Equal(AppMode.ThisPc, read.Settings.Mode);
    }

    [Fact]
    public void TryLoad_FileHeldByAnotherProgram_IsUnreadable()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new AppSettings());

        using var held = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Delete);

        Assert.IsType<SettingsReadResult.Unreadable>(store.TryLoad());
    }

    [Fact]
    public void TryLoad_CorruptFile_IsCorrupt_AndKeepsTheFileAside()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{ \"tmdbKey\": \"k-123\", not json");
        var store = new SettingsStore(SettingsPath);
        var told = new List<string>();
        store.CorruptKept += told.Add;

        var read = Assert.IsType<SettingsReadResult.Corrupt>(store.TryLoad());

        Assert.Equal(SettingsPath + ".bad", read.KeptAs);
        Assert.Equal([read.KeptAs], told);
        Assert.False(File.Exists(SettingsPath));
        Assert.Contains("k-123", File.ReadAllText(read.KeptAs));
        Assert.IsType<SettingsReadResult.Missing>(store.TryLoad()); // said once: the next read finds no file
    }

    // The next save writes defaults, so the file must be out of the way before it.
    [Fact]
    public void Update_OverACorruptFile_SavesTheChange_AndKeepsTheFileAside()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{ \"tmdbKey\": \"k-123\", not json");
        var store = new SettingsStore(SettingsPath);
        var told = new List<string>();
        store.CorruptKept += told.Add;

        store.Update(s => s with { ScrollLongText = false });

        Assert.Equal([SettingsPath + ".bad"], told);
        Assert.Contains("k-123", File.ReadAllText(SettingsPath + ".bad"));
        Assert.False(store.Load().ScrollLongText);
    }

    [Fact]
    public void ASecondCorruptFile_LeavesTheFirstOneKept()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath + ".bad", "first");
        File.WriteAllText(SettingsPath, "second {");

        new SettingsStore(SettingsPath).Load();

        Assert.Equal("first", File.ReadAllText(SettingsPath + ".bad"));
        Assert.Equal("second {", File.ReadAllText(SettingsPath + ".2.bad"));
    }

    [Fact]
    public void SettingsStore_WritesTheModeByName()
    {
        var store = new SettingsStore(SettingsPath);

        store.Save(new AppSettings { Mode = AppMode.Server });

        Assert.Contains("\"mode\": \"Server\"", File.ReadAllText(SettingsPath));
        Assert.Equal(AppMode.Server, new SettingsStore(SettingsPath).Load().Mode);
    }

    [Fact]
    public void SettingsStore_FileWithNoMode_IsUnset()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, """{ "tmdbKey": "k-123" }""");

        Assert.Equal(AppMode.Unset, new SettingsStore(SettingsPath).Load().Mode);
    }

    [Fact]
    public void SettingsStore_Save_RaisesChanged()
    {
        var store = new SettingsStore(SettingsPath);
        AppSettings? seen = null;
        store.Changed += s => seen = s;

        var saved = new AppSettings { TmdbKey = "abc" };
        store.Save(saved);

        Assert.Equal(saved, seen);
    }

    [Fact]
    public void SettingsStore_Save_CreatesMissingDirectory()
    {
        var nested = Path.Combine(_dir, "a", "b", "settings.json");

        new SettingsStore(nested).Save(new AppSettings { DefaultPlayerId = "vlc" });

        Assert.Equal("vlc", new SettingsStore(nested).Load().DefaultPlayerId);
    }
}
