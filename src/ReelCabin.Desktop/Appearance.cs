using Avalonia.Styling;

namespace ReelCabin.Desktop;

public static class Appearance
{
    /// <summary>Follows Windows' light or dark mode.</summary>
    public const string DefaultId = "default";
    public const string LightId = "light";
    public const string DarkId = "dark";
    public const string StarPlatinumId = "star-platinum";
    public const string HazeId = "haze-purple-oled";
    public const string GruvboxId = "gruvbox-dark";
    public static ThemeVariant StarPlatinum { get; } = new(StarPlatinumId, ThemeVariant.Dark);
    public static ThemeVariant Haze { get; } = new(HazeId, ThemeVariant.Dark);
    public static ThemeVariant Gruvbox { get; } = new(GruvboxId, ThemeVariant.Dark);

    /// <summary>The themes chosen by name, each built on Dark.</summary>
    public static IReadOnlyList<ThemeVariant> Named { get; } = [StarPlatinum, Haze, Gruvbox];

    /// <summary>The variant for what is drawn over a film, which is dark: the app's own, or Dark in the place of Light.</summary>
    public static ThemeVariant OverFilm(ThemeVariant app)
    {
        ThemeVariant? theme = app;
        while (theme is not null && theme != ThemeVariant.Dark) theme = theme.InheritVariant;
        return theme is null ? ThemeVariant.Dark : app;
    }

    public static ThemeVariant Resolve(string? id) => id switch
    {
        LightId => ThemeVariant.Light,
        DarkId => ThemeVariant.Dark,
        _ => Named.FirstOrDefault(v => (string)v.Key == id) ?? ThemeVariant.Default,
    };
}
