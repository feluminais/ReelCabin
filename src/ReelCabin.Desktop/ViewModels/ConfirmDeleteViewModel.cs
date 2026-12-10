using System.Globalization;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <param name="Note">Set when Windows may delete the file for good instead of using the Recycle Bin.</param>
public sealed record PathRow(string Path, string? Note);

/// <summary>What the "Delete from disk" confirmation says: the size, and every path with its note.</summary>
public sealed class ConfirmDeleteViewModel(DeletePreview preview)
{
    public string Heading { get; } = $"Delete {Plural.Of(preview.Files.Count, "file")} of {preview.TitleName}?";

    public string Intro => "Moves files to the Recycle Bin when Windows allows it.";

    public IReadOnlyList<PathRow> Paths { get; } = preview.Files
        .Select(f => new PathRow(f.Path, f.MayDeletePermanently ? "May be deleted permanently" : null))
        .ToList();

    public string SizeText { get; } = FormatSize(preview.TotalSize);

    /// <summary>
    /// How many of the files Windows may delete for good, shown above the list so it is read without scrolling.
    /// Null when no file is flagged.
    /// </summary>
    public string? PermanentText { get; } = preview.Files.Count(f => f.MayDeletePermanently) is > 0 and var count
        ? $"{Plural.Of(count, "file")} may be deleted permanently"
        : null;

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : string.Create(CultureInfo.InvariantCulture, $"{value:0.0} {units[unit]}");
    }
}

internal static class Plural
{
    /// <summary>"1 file", "2 files".</summary>
    public static string Of(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
