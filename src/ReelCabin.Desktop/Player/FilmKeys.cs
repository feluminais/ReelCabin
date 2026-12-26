using Avalonia.Input;

namespace ReelCabin.Desktop.Player;

/// <summary>The keys that act on the film itself, in the main window and in the small one.</summary>
internal static class FilmKeys
{
    /// <param name="model">The film.</param>
    /// <param name="e">The key.</param>
    /// <param name="moved">It took the film to another place.</param>
    /// <returns>False for a key that does none of it.</returns>
    public static bool Press(PlayerModel model, KeyEventArgs e, out bool moved)
    {
        moved = false;
        switch (e.KeyModifiers)
        {
            case KeyModifiers.Control when e.Key is Key.Left or Key.Right:
                moved = model.StepChapter(forward: e.Key == Key.Right);
                return true;
            case KeyModifiers.Shift when e.Key == Key.N:
                model.PlayNext();
                return true;
            case KeyModifiers.None:
                break;
            default:
                return false;
        }

        // The brackets go by their place, which every layout has.
        if (e.PhysicalKey is PhysicalKey.BracketLeft or PhysicalKey.BracketRight)
        {
            model.StepSpeed(e.PhysicalKey == PhysicalKey.BracketRight ? 1 : -1);
            return true;
        }

        switch (e.Key)
        {
            case Key.Space or Key.K:
                model.PlayOrPause();
                return true;
            case Key.Left or Key.J or Key.Right or Key.L:
                model.SkipBy(e.Key is Key.Left or Key.J ? -1 : 1);
                moved = model is { IsOpen: true, CanSteer: true };
                return true;
            case Key.Up or Key.Down:
                model.StepVolume(e.Key == Key.Up ? 1 : -1);
                return true;
            case Key.M:
                model.ToggleMute();
                return true;
            case Key.S:
                model.ToggleSubtitles();
                return true;
            default:
                return false;
        }
    }
}
