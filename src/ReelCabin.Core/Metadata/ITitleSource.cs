namespace ReelCabin.Core.Metadata;

/// <summary>One source of title data, asked with the ids it knows titles by.</summary>
public interface ITitleSource
{
    TitleSource Id { get; }

    /// <summary>Its key is set.</summary>
    bool IsOn { get; }

    /// <summary>The ids include the one this source knows titles by.</summary>
    bool Knows(TitleIds ids);

    /// <summary>The ids with any this source can add. The same ids when it can add none.</summary>
    Task<TitleIds> ResolveAsync(TitleIds ids, CancellationToken ct) => Task.FromResult(ids);

    /// <summary>The title as this source has it, under this source's own id. Only when <see cref="Knows"/>.</summary>
    Task<TitleDetails> GetTitleAsync(TitleIds ids, CancellationToken ct);

    /// <summary>A season of a show this source <see cref="Knows"/>.</summary>
    Task<SeasonDetails> GetSeasonAsync(TitleIds ids, int season, CancellationToken ct);
}
