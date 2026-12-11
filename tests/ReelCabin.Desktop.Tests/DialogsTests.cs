using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

public class DialogsTests
{
    [AvaloniaFact]
    public async Task WithoutAWindow_EveryPromptSaysNo()
    {
        Assert.False(await new Dialogs().ConfirmAsync("Remove it?", "Remove"));
        Assert.Null(await new Dialogs().PickFolderAsync("Add folder"));
        Assert.Null(await new Dialogs().PickProgramAsync());
        Assert.False(await new Dialogs().AskClosePlayerAsync("MPC-HC")); // leaves the player playing
    }

    [AvaloniaFact]
    public async Task HiddenWindow_ComesBackForTheDialog()
    {
        var owner = new Window();
        owner.Show();
        owner.Hide();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.AskFinishedAsync("Heat");
        Ui.Flush();

        Assert.True(owner.IsVisible);
        Assert.Single(owner.OwnedWindows).Close();
        Assert.Null(await answer);
        owner.Close();
    }

    [AvaloniaTheory]
    [InlineData("Remove", true)]
    [InlineData("Cancel", false)]
    public async Task Confirm_ShowsTheQuestion_AndReturnsTheButtonPressed(string button, bool expected)
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.ConfirmAsync("Remove \"Movies\" from the library? Your files are never touched.", "Remove");
        Ui.Flush();

        var dialog = Assert.Single(owner.OwnedWindows);
        var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Remove \"Movies\" from the library? Your files are never touched.", texts);
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == button)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(expected, await answer);
        owner.Close();
    }

    [AvaloniaTheory]
    [InlineData(true, "danger")]
    [InlineData(false, "accent")]
    public async Task Confirm_StylesTheYesButton(bool danger, string style)
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.ConfirmAsync("Remove Anna?", "Remove", danger);
        Ui.Flush();

        var dialog = Assert.Single(owner.OwnedWindows);
        var yes = dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == "Remove");
        Assert.Contains(style, yes.Classes);
        yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        await answer;
        owner.Close();
    }

    [AvaloniaTheory]
    [InlineData("Close it", true)]
    [InlineData("Leave it playing", false)]
    public async Task AskClosePlayer_NamesThePlayer_AndReturnsTheButtonPressed(string button, bool expected)
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.AskClosePlayerAsync("MPC-HC");
        Ui.Flush();

        var dialog = Assert.Single(owner.OwnedWindows);
        var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Close MPC-HC too?", texts);
        Assert.Contains("If it keeps playing, its position isn't saved.", texts);
        var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
        var leave = buttons.Single(b => (string?)b.Content == "Leave it playing");
        Assert.True(leave.IsDefault);
        Assert.True(leave.IsCancel);
        buttons.Single(b => (string?)b.Content == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(expected, await answer);
        owner.Close();
    }

    [AvaloniaTheory]
    [InlineData("Hide to tray", Sharing.QuitAction.HideToTray, true)]
    [InlineData("Quit", Sharing.QuitAction.Quit, true)]
    [InlineData("Cancel", Sharing.QuitAction.Cancel, false)]
    public async Task AskQuitOrTray_ReturnsTheButton_AndDontAskAgainExceptForCancel(string button, Sharing.QuitAction expected, bool dontAsk)
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.AskQuitOrTrayAsync("Sharing is on. Quit and stop sharing?");
        Ui.Flush();

        var dialog = Assert.Single(owner.OwnedWindows);
        dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => (string?)c.Content == "Don't ask again").IsChecked = true;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == button)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(new Sharing.CloseAnswer(expected, dontAsk), await answer);
        owner.Close();
    }

    // One accent button, and every other button in the same framed look: never a text-only one beside them.
    [AvaloniaFact]
    public async Task AskQuitOrTray_HasOneAccentButton_AndTheRestAlike()
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.AskQuitOrTrayAsync("Sharing is on. Quit and stop sharing?");
        Ui.Flush();

        var dialog = Assert.Single(owner.OwnedWindows);
        var row = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "Cancel" or "Quit" or "Hide to tray").ToList();
        Assert.Equal(3, row.Count);
        Assert.Equal("Hide to tray", (string?)Assert.Single(row, b => b.Classes.Contains("accent")).Content);
        Assert.All(row, b => Assert.DoesNotContain("plain", b.Classes));
        dialog.Close();
        Assert.Equal(new Sharing.CloseAnswer(Sharing.QuitAction.Cancel), await answer);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task Confirm_CentersEachButtonLabel()
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.ConfirmAsync("Mark \"Heat\" as not a movie or show?", "Mark", detail: "It leaves the library.");
        Ui.Flush();

        var dialog = Assert.Single(owner.OwnedWindows);
        foreach (var button in dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "Mark" or "Cancel"))
        {
            var label = button.GetVisualDescendants().OfType<TextBlock>().Single();
            var at = label.TranslatePoint(default, button)!.Value;
            var right = button.Bounds.Width - at.X - label.Bounds.Width;
            Assert.InRange(at.X - right, -1, 1);
        }
        dialog.Close();
        await answer;
        owner.Close();
    }
}
