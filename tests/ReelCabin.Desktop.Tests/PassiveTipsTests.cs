using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

public class PassiveTipsTests
{
    [AvaloniaFact]
    public async Task MovingFromANameOntoItsPhoto_ClosesThePhoto()
    {
        var tip = new ToolTip { Content = new Border { Width = 120, Height = 180 } };
        var name = new Button { Content = "Al Pacino", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        ToolTip.SetTip(name, tip);
        ToolTip.SetShowDelay(name, 0);
        var window = new Window { Width = 500, Height = 400, Content = name };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(); // the pointer finds only what has been drawn
        window.MouseMove(new Point(10, 10));
        await Ui.WaitUntil(() => ToolTip.GetIsOpen(name) && tip.Bounds.Height > 0);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var onPhoto = tip.TranslatePoint(new Point(tip.Bounds.Width / 2, tip.Bounds.Height - 10), window)!.Value;
        Assert.False(name.Bounds.Contains(onPhoto));
        window.MouseMove(onPhoto);

        Assert.False(ToolTip.GetIsOpen(name));
        window.Close();
    }
}
