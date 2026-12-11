using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>A folder tile's colour and the blur of its photo, in Settings and in the Folder look dialog.</summary>
public partial class CollectionLookEditorView : UserControl
{
    public CollectionLookEditorView()
    {
        InitializeComponent();
        SwatchList.AddHandler(Button.ClickEvent, Choose);
    }

    private void Choose(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CollectionLookEditor editor || e.Source is not Button { DataContext: FolderSwatch swatch } button) return;

        if (!swatch.IsCustom)
        {
            editor.Choose(swatch);
            return;
        }

        // It starts from the folder as it looks now, so a theme's colour can be taken a little further.
        editor.StartCustom(editor.Tint ?? ThemeColor(button));
        new Flyout { Content = new ColorPickerView { DataContext = editor }, Placement = PlacementMode.Bottom }.ShowAt(button);
    }

    // A swatch's folder has the colour of the theme it stands in.
    private Color ThemeColor(Button button) =>
        this.TryFindResource("FolderBrush", button.ActualThemeVariant, out var found) && found is ISolidColorBrush brush ? brush.Color : Colors.SlateGray;
}
