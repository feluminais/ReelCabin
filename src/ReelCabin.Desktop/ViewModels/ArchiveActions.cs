using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The words of moving titles into and out of the Archive, for a card's menu and the title page.</summary>
internal static class ArchiveActions
{
    public const string Move = "Move to Archive";
    public const string Return = "Back to library";
    public const string Remove = "Remove from Archive";

    /// <summary>What an archived title is called where others are listed too.</summary>
    public const string Archived = "Archived";

    /// <summary>The question before one title goes for good.</summary>
    public static ConfirmPrompt Prompt(string name, AfterFiles after) => new(
        $"Remove \"{name}\" from the Archive?", AfterFilesText.For(after, one: true), "Remove");

    public static ConfirmPrompt Prompt(int titles, AfterFiles after) => new(
        $"Remove {Plural.Of(titles, "title")} from the Archive?", AfterFilesText.For(after, one: false), "Remove");
}
