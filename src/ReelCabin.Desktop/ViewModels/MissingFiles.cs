using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The words of "Remove from library", for a card's menu and the title page.</summary>
internal static class MissingFiles
{
    public const string Remove = "Remove from library";

    /// <summary>Said when the library removed nothing: it asks the disk again before it deletes a row.</summary>
    public const string NothingRemoved = "Nothing was removed. The files are back on disk, or their folder can't be read right now.";

    /// <summary>The question before one title, episode or file goes.</summary>
    public static ConfirmPrompt Prompt(string name, AfterFiles after) => new(
        $"Remove \"{name}\" from the library?", AfterFilesText.For(after, one: true), "Remove");

    public static ConfirmPrompt Prompt(int titles, AfterFiles after) => new(
        $"Remove {Plural.Of(titles, "title")} from the library?", AfterFilesText.For(after, one: false), "Remove");
}
