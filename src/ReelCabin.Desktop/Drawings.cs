using Avalonia.Platform;
using SkiaSharp;

namespace ReelCabin.Desktop;

/// <summary>A picture that comes with the app, to choose for a collection or a group of videos.</summary>
/// <param name="Key">Its file name in Assets/Drawings, which is also what is stored where one is in use.</param>
/// <param name="Set">The heading it is listed under.</param>
public sealed record Drawing(string Key, string Name, string Set)
{
    private Uri Address => new($"avares://ReelCabin.Desktop/Assets/Drawings/{Key}.webp");

    /// <summary>The picture, a square. What it shows is in the middle, so a wide tile and a poster can both be cut from it.</summary>
    public Stream Open() => AssetLoader.Open(Address);

    /// <summary>The middle of it as a poster (PNG), the size photos are kept at.</summary>
    public byte[] ToPoster()
    {
        using var stream = Open();
        using var square = SKBitmap.Decode(stream);
        using var poster = new SKBitmap(new SKImageInfo(PosterPhoto.Width, PosterPhoto.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(poster))
        using (var image = SKImage.FromBitmap(square))
        {
            var side = (float)PosterPhoto.Height;
            canvas.DrawImage(image, SKRect.Create((PosterPhoto.Width - side) / 2, 0, side, side), new SKSamplingOptions(SKCubicResampler.Mitchell));
        }

        using var png = poster.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}

public static class Drawings
{
    public static IReadOnlyList<Drawing> All { get; } =
    [
        .. Set("Nature",
            ("mount", "Mountains"),
            ("lake", "Lake"),
            ("forest", "Forest"),
            ("fall", "Waterfall"),
            ("snow", "Snowy cabin"),
            ("autumn", "Autumn"),
            ("beach", "Beach"),
            ("coast", "Coast from above"),
            ("desert", "Desert"),
            ("aurora", "Northern lights"),
            ("field", "Fields from above"),
            ("reef", "Underwater")),
        .. Set("Trips",
            ("city", "City at night"),
            ("town", "Old town"),
            ("road", "Open road"),
            ("flight", "Flight"),
            ("sail", "Sailing"),
            ("train", "Train"),
            ("camper", "Camper van"),
            ("balloons", "Hot-air balloons"),
            ("fire", "Campfire"),
            ("windmill", "Windmill and tulips")),
        .. Set("Occasions",
            ("cake", "Birthday"),
            ("party", "Concert"),
            ("xmas", "Christmas"),
            ("fireworks", "Fireworks"),
            ("wedding", "Wedding"),
            ("baby", "Baby"),
            ("graduation", "Graduation"),
            ("halloween", "Halloween")),
        .. Set("Pets and hobbies",
            ("cat", "Cat"),
            ("dog", "Dog"),
            ("football", "Football"),
            ("ski", "Skiing"),
            ("bike", "Cycling"),
            ("games", "Games"),
            ("music", "Music"),
            ("cooking", "Cooking"),
            ("screen", "Screen recordings")),
        .. Set("Movies and shows",
            ("cinema", "Cinema"),
            ("popcorn", "Movie night"),
            ("space", "Space"),
            ("castle", "Castle"),
            ("haunted", "Haunted house"),
            ("crime", "Crime"),
            ("romance", "Romance"),
            ("hero", "Superhero"),
            ("robot", "Robot"),
            ("dino", "Dinosaurs"),
            ("pirate", "Pirate ship"),
            ("japan", "Japan"),
            ("race", "Racing")),
    ];

    private static IEnumerable<Drawing> Set(string name, params (string Key, string Name)[] drawings) =>
        drawings.Select(d => new Drawing(d.Key, d.Name, name));
}
