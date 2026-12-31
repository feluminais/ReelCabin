using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>The fields TMDB sends beside the cast, for a movie and for a show, in the shapes its reference documents.</summary>
public sealed class TmdbFieldsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly List<Uri> _asked = [];

    private Task<TitleDetails> Read(TitleKind kind, string json) => new TmdbClient(
        new HttpClient(new StubHandler((_, request) =>
        {
            _asked.Add(request.RequestUri!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        })),
        () => "0123456789abcdef0123456789abcdef", new ActivityHub()).GetTitleAsync(1, kind, Ct);

    [Fact]
    public async Task AMovie_BringsItsFields_InOneRequest()
    {
        var movie = await Read(TitleKind.Movie, """
            {"id":1,"title":"M","release_date":"2008-07-16","tagline":"Why so serious?","homepage":"https://example.com/m",
             "budget":185000000,"revenue":1004558444,"belongs_to_collection":{"id":263,"name":"The Dark Knight Collection"},
             "production_companies":[{"id":429,"name":"DC Comics"},{"id":923,"name":"Legendary Pictures"}],
             "production_countries":[{"iso_3166_1":"GB","name":"United Kingdom"},{"iso_3166_1":"US","name":"United States of America"}],
             "origin_country":["US"],
             "credits":{"cast":[],"crew":[{"id":5,"name":"Ann","job":"Screenplay"},{"id":5,"name":"Ann","job":"Story"},
               {"id":8,"name":"Di","job":"Executive Producer"},{"id":6,"name":"Bo","job":"Producer"},{"id":7,"name":"Cy","job":"Writer"}]},
             "keywords":{"keywords":[{"id":849,"name":"dc comics"},{"id":853,"name":"crime fighter"}]},
             "release_dates":{"results":[{"iso_3166_1":"DE","release_dates":[{"certification":"16","type":3}]},
               {"iso_3166_1":"US","release_dates":[{"certification":"","type":1},{"certification":"NR","type":5},{"certification":"PG-13","type":3}]}]},
             "videos":{"results":[{"site":"YouTube","type":"Teaser","key":"teaser","official":true},
               {"site":"YouTube","type":"Trailer","key":"fan-made","official":false},{"site":"YouTube","type":"Trailer","key":"kmJLuwP3MbY","official":true}]}}
            """);

        Assert.Contains("credits,keywords,release_dates,videos", Uri.UnescapeDataString(Assert.Single(_asked).Query), StringComparison.Ordinal);
        var facts = movie.Facts!;
        Assert.Equal(["dc comics", "crime fighter"], facts.Keywords);
        Assert.Equal([new PersonRef(5, "Ann"), new PersonRef(7, "Cy")], facts.Writers);
        Assert.Equal([new PersonRef(6, "Bo")], facts.Producers);
        Assert.Equal([new StudioRef("DC Comics", 429), new StudioRef("Legendary Pictures", 923)], facts.Studios);
        Assert.Equal(["GB", "US"], facts.Countries);
        Assert.Equal(("PG-13", "The Dark Knight Collection", null), (facts.AgeRating, facts.Collection, facts.Status));
        Assert.Equal(
            new TitleExtras
            {
                Tagline = "Why so serious?", Released = new DateOnly(2008, 7, 16), Budget = 185_000_000, BoxOffice = 1_004_558_444,
                TrailerUrl = "https://www.youtube.com/watch?v=kmJLuwP3MbY", Website = "https://example.com/m",
            },
            movie.Extras);
    }

    [Fact]
    public async Task AShow_BringsItsFields_InOneRequest()
    {
        var show = await Read(TitleKind.Show, """
            {"id":1,"name":"S","first_air_date":"2011-04-17","status":"Ended","type":"Miniseries","tagline":"Winter Is Coming","homepage":"",
             "networks":[{"id":49,"name":"HBO"}],"production_companies":[{"id":9,"name":"Not this"}],
             "production_countries":[],"origin_country":["US"],
             "aggregate_credits":{"cast":[],"crew":[{"id":1,"name":"Few","jobs":[{"job":"Writer","episode_count":2}]},
               {"id":2,"name":"None","jobs":[{"job":"Producer","episode_count":70}]},{"id":3,"name":"Most","jobs":[{"job":"Writer","episode_count":40},
                 {"job":"Executive Producer","episode_count":10}]},{"id":4,"name":"Boss","jobs":[{"job":"Executive Producer","episode_count":60}]}]},
             "keywords":{"results":[{"id":6091,"name":"war"}]},
             "content_ratings":{"results":[{"iso_3166_1":"DE","rating":"16"},{"iso_3166_1":"US","rating":"TV-MA"}]},
             "videos":{"results":[{"site":"Vimeo","type":"Trailer","key":"1","official":true}]}}
            """);

        Assert.Contains("external_ids,aggregate_credits,keywords,content_ratings,videos",
            Uri.UnescapeDataString(Assert.Single(_asked).Query), StringComparison.Ordinal);
        var facts = show.Facts!;
        Assert.Equal(["war"], facts.Keywords);
        Assert.Equal(["Most", "Few"], facts.Writers!.Select(w => w.Name));
        Assert.Equal(["Boss", "Most"], facts.Producers!.Select(p => p.Name));
        Assert.Equal([new StudioRef("HBO", 49)], facts.Studios);
        Assert.Equal(["US"], facts.Countries);
        Assert.Equal(("TV-MA", null, "Ended"), (facts.AgeRating, facts.Collection, facts.Status));
        Assert.Equal(
            new TitleExtras { Tagline = "Winter Is Coming", Released = new DateOnly(2011, 4, 17), ShowType = "Miniseries" }, show.Extras);
    }

    // A label with nothing after it starts here: what TMDB leaves empty is null, never an empty list, a zero or a blank.
    [Theory]
    [InlineData(TitleKind.Movie, """{"id":1,"title":"M","tagline":"","homepage":"","budget":0,"revenue":0,"production_companies":[],"production_countries":[],"origin_country":[],"keywords":{"keywords":[]},"release_dates":{"results":[]},"videos":{"results":[]},"credits":{"cast":[],"crew":[]}}""")]
    [InlineData(TitleKind.Show, """{"id":1,"name":"S","tagline":"","homepage":"","status":"","type":"","networks":[],"production_countries":[],"origin_country":[],"keywords":{"results":[]},"content_ratings":{"results":[]},"videos":{"results":[]},"aggregate_credits":{"cast":[],"crew":[]}}""")]
    [InlineData(TitleKind.Movie, """{"id":1,"title":"M"}""")]
    [InlineData(TitleKind.Show, """{"id":1,"name":"S"}""")]
    public async Task WhatTmdbLeavesEmpty_IsNoValue(TitleKind kind, string json)
    {
        var title = await Read(kind, json);

        Assert.Equal(new TitleExtras(), title.Extras);
        Assert.Equal(new TitleFacts([], [], []) { Producers = [] }, title.Facts); // null would say it was never asked
    }

    [Theory]
    [InlineData(TitleKind.Movie, """{"id":1,"title":"M","credits":{"crew":[{"id":8,"name":"Di","job":"Executive Producer"}]}}""")]
    [InlineData(TitleKind.Show, """{"id":1,"name":"S","aggregate_credits":{"crew":[{"id":8,"name":"Di","jobs":[{"job":"Producer","episode_count":3}]}]}}""")]
    public async Task WithoutTheUsualProducers_TheOtherOnesAreTaken(TitleKind kind, string json) =>
        Assert.Equal([new PersonRef(8, "Di")], (await Read(kind, json)).Facts!.Producers);

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("not an address")]
    public async Task AnAddressThatIsNoWebPage_IsLeftOut(string homepage) =>
        Assert.Null((await Read(TitleKind.Movie, $$"""{"id":1,"title":"M","homepage":"{{homepage}}"}""")).Extras!.Website);

    [Fact]
    public async Task ATrailerWithAnOddKey_IsLeftOut() => Assert.Null((await Read(TitleKind.Movie,
        """{"id":1,"title":"M","videos":{"results":[{"site":"YouTube","type":"Trailer","key":"a&b=c","official":true}]}}""")).Extras!.TrailerUrl);

    [Fact]
    public async Task LongLists_AreCutToWhatACardCarries()
    {
        var many = string.Join(',', Enumerable.Range(1, 60).Select(i => $$"""{"id":{{i}},"name":"n{{i}}"}"""));

        var facts = (await Read(TitleKind.Movie,
            $$$"""{"id":1,"title":"M","production_companies":[{{{many}}}],"keywords":{"keywords":[{{{many}}}]}}""")).Facts!;

        Assert.Equal((TitleFacts.MaxKeywords, TitleFacts.MaxStudios), (facts.Keywords!.Count, facts.Studios!.Count));
    }
}
