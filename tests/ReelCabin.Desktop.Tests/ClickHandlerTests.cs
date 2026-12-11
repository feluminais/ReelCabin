using System.Xml.Linq;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// A button or menu item with both a <c>Click</c> handler and a <c>Command</c> raises <c>Click</c> first and runs the
/// command after it. A handler that closes the flyout or popup holding the control takes the control out of the window
/// first, and the command then never runs, with nothing thrown or logged. So each such handler hands its work to the
/// dispatcher, to run once the click is done.
/// </summary>
public sealed class ClickHandlerTests
{
    private static readonly string[] MemberStarts = ["\n    private ", "\n    public ", "\n    protected ", "\n    internal "];

    [Fact]
    public void ClickHandler_BesideACommand_RunsAfterTheClick()
    {
        var app = Path.Combine(RepoRoot(), "src", "ReelCabin.Desktop");
        var handlers = Directory.EnumerateFiles(app, "*.axaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => XDocument.Load(path).Descendants()
                .Where(element => element.Attribute("Click") is not null && element.Attribute("Command") is not null)
                .Select(element => (View: path, Name: element.Attribute("Click")!.Value)))
            .ToList();
        // A moved folder would otherwise pass with nothing checked.
        Assert.NotEmpty(handlers);

        var wrong = handlers
            .Where(handler => !Body(handler.View + ".cs", handler.Name).Contains("Dispatcher.UIThread.Post", StringComparison.Ordinal))
            .Select(handler => $"{Path.GetFileName(handler.View)}: {handler.Name}")
            .ToList();
        Assert.True(wrong.Count == 0,
            "These Click handlers sit beside a Command and act during the click, which can keep the command from running. " +
            "Hand their work to Dispatcher.UIThread.Post: " + string.Join(", ", wrong));
    }

    // From the handler's name to the next member of the class.
    private static string Body(string codeBehind, string name)
    {
        var code = File.ReadAllText(codeBehind).ReplaceLineEndings("\n");
        var start = code.IndexOf($"void {name}(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{name} is not in {Path.GetFileName(codeBehind)}.");
        var end = MemberStarts.Select(member => code.IndexOf(member, start, StringComparison.Ordinal)).Where(at => at >= 0).DefaultIfEmpty(code.Length).Min();
        return code[start..end];
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "ReelCabin.sln"))) dir = dir.Parent ?? throw new DirectoryNotFoundException("ReelCabin.sln is above no test folder.");
        return dir.FullName;
    }
}
