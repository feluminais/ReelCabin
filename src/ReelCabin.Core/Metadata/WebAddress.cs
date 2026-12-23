namespace ReelCabin.Core.Metadata;

/// <summary>Addresses a source sends, which anyone can edit there.</summary>
public static class WebAddress
{
    /// <summary>The address when it is a web page's. Null for anything else, so a link never opens a file or a program.</summary>
    public static string? Of(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.AbsoluteUri
            : null;
}
