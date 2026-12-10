using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The app shows that something can be clicked with colour, a hover fill or the cursor, never with a text underline.
/// This holds the views and their code to it: a text decoration set to underline as an attribute, through a style setter or as a
/// <c>TextDecoration</c> element, an <c>Underline</c> inline, and <c>TextDecorations.Underline</c> in code. Accent bars
/// and underline animations draw their line with a border or a shape, which this leaves alone.
/// </summary>
public sealed partial class TextUnderlineTests
{
    [Fact]
    public void NoViewOrCode_UnderlinesText()
    {
        var src = Path.Combine(ClickHandlerTests.RepoRoot(), "src");
        var views = SourceFiles(src, "*.axaml").ToList();
        // A moved folder would otherwise pass with nothing checked.
        Assert.NotEmpty(views);

        var found = views.SelectMany(path => InView(path).Select(line => Where(src, path, line)))
            .Concat(SourceFiles(src, "*.cs").SelectMany(path => InCode(path).Select(line => Where(src, path, line))))
            .ToList();

        Assert.True(found.Count == 0,
            "Text is underlined here. The app shows that something can be clicked with colour, a hover fill or the " +
            "cursor, never with an underline, so use one of those:" + Environment.NewLine + string.Join(Environment.NewLine, found));
    }

    private static IEnumerable<int> InView(string path)
    {
        var document = XDocument.Load(path, LoadOptions.SetLineInfo);
        foreach (var element in document.Descendants())
        {
            var name = element.Name.LocalName;
            var underlines =
                element.Attributes().Any(a => IsDecorations(a.Name.LocalName) && Says(a.Value))
                || (name == "Setter" && IsDecorations((string?)element.Attribute("Property")) && Says((string?)element.Attribute("Value")))
                || (name == "TextDecoration" && Says((string?)element.Attribute("Location")))
                || name == "Underline";
            if (underlines) yield return ((IXmlLineInfo)element).LineNumber;
        }
    }

    private static IEnumerable<int> InCode(string path)
    {
        var lines = File.ReadAllLines(path);
        for (var i = 0; i < lines.Length; i++)
            if (UnderlineInCode().IsMatch(lines[i])) yield return i + 1;
    }

    // TextDecorations, or TextBlock.TextDecorations and the like.
    private static bool IsDecorations(string? name) =>
        name is not null && (name == "TextDecorations" || name.EndsWith(".TextDecorations", StringComparison.Ordinal));

    private static bool Says(string? value) => value?.Contains("Underline", StringComparison.OrdinalIgnoreCase) == true;

    private static string Where(string src, string path, int line) => $"  {Path.GetRelativePath(src, path)}:{line}";

    private static IEnumerable<string> SourceFiles(string src, string pattern)
    {
        var bin = $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}";
        var obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        return Directory.EnumerateFiles(src, pattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains(bin, StringComparison.Ordinal) && !path.Contains(obj, StringComparison.Ordinal));
    }

    [GeneratedRegex(@"TextDecorations\.Underline|TextDecorationLocation\.Underline|new\s+Underline\s*\(")]
    private static partial Regex UnderlineInCode();
}
