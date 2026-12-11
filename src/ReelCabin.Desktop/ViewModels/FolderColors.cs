using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The colours a collection's folder is offered, and the way one is written in a <see cref="CollectionLook"/>.</summary>
public static class FolderColors
{
    /// <summary>Mid-tones that stand out from the page of every theme, light and dark.</summary>
    public static IReadOnlyList<(string Name, Color Color)> Presets { get; } =
    [
        ("Red", Color.FromRgb(0xC9, 0x48, 0x3F)),
        ("Orange", Color.FromRgb(0xC4, 0x61, 0x1C)),
        ("Amber", Color.FromRgb(0xA6, 0x7C, 0x14)),
        ("Green", Color.FromRgb(0x3F, 0x8F, 0x50)),
        ("Teal", Color.FromRgb(0x1F, 0x8A, 0x8C)),
        ("Blue", Color.FromRgb(0x2F, 0x7C, 0xCB)),
        ("Indigo", Color.FromRgb(0x65, 0x71, 0xD8)),
        ("Purple", Color.FromRgb(0x9A, 0x5C, 0xD2)),
        ("Pink", Color.FromRgb(0xC9, 0x4F, 0x8D)),
        ("Slate", Color.FromRgb(0x6C, 0x7B, 0x91)),
    ];

    public static string Code(Color color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

    /// <summary>The colour "#RRGGBB" names, with or without the #. Null for anything else, the theme's colour included.</summary>
    public static Color? Parse(string? code)
    {
        var digits = code?.Trim().TrimStart('#');
        return digits is { Length: 6 } && uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? Color.FromUInt32(0xFF000000 | rgb)
            : null;
    }

    /// <summary>The blur of the sample picture in Settings, as much for its width as <see cref="PosterPhoto.Blurred"/> gives a photo.</summary>
    public static readonly IValueConverter SampleBlur = new FuncValueConverter<int, IEffect?>(percent =>
        percent == 0 ? null : new ImmutableBlurEffect(percent * 0.3));

    /// <summary>The blur a look asks for, in the range a settings file edited by hand may leave.</summary>
    public static int BlurOf(CollectionLook look) => Math.Clamp(look.Blur ?? 0, 0, 100);
}
