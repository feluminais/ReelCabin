using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

public class ScrollFocusTests
{
    [AvaloniaFact]
    public void UnspecifiedFocus_OnOffScreenTopControl_DoesNotScrollBackUp()
    {
        var (window, scroller, top, _) = ShowPage();
        try
        {
            scroller.Offset = new Vector(0, 600);
            Ui.Flush();
            Assert.Equal(600, scroller.Offset.Y);

            top.Focus(NavigationMethod.Unspecified);
            Ui.Flush();

            Assert.Equal(600, scroller.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PointerFocus_OnPartiallyVisibleControl_DoesNotJumpScroll()
    {
        var (window, scroller, _, middle) = ShowPage();
        try
        {
            // Scroll so the top half of the middle button is clipped above the viewport.
            scroller.Offset = new Vector(0, 520);
            Ui.Flush();
            Assert.Equal(520, scroller.Offset.Y);

            middle.Focus(NavigationMethod.Pointer);
            Ui.Flush();

            Assert.Equal(520, scroller.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(NavigationMethod.Tab)]
    [InlineData(NavigationMethod.Directional)]
    public void KeyboardFocus_OnOffScreenTopControl_BringsItIntoView(NavigationMethod method)
    {
        var (window, scroller, top, _) = ShowPage();
        try
        {
            scroller.Offset = new Vector(0, 600);
            Ui.Flush();
            Assert.Equal(600, scroller.Offset.Y);

            top.Focus(method);
            Ui.Flush();

            Assert.True(scroller.Offset.Y < 100, $"expected keyboard focus to bring top control into view, offset was {scroller.Offset.Y}");
        }
        finally
        {
            window.Close();
        }
    }

    private static (Window Window, ScrollViewer Scroller, Button Top, Button Middle) ShowPage()
    {
        var top = new Button { Content = "Top", Height = 40 };
        var middle = new Button { Content = "Middle", Height = 80 };
        var body = new StackPanel
        {
            Children =
            {
                top,
                new Border { Height = 460 },
                middle,
                new Border { Height = 700 },
            },
        };
        var scroller = new ScrollViewer { Classes = { "page" }, Content = body };
        var window = new Window { Width = 600, Height = 400, Content = scroller };
        window.Show();
        Ui.Flush();
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        return (window, scroller, top, middle);
    }
}
