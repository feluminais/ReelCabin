using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The default folder colour for collections, following settings.json.</summary>
public sealed class CollectionLooks
{
    private volatile CollectionLook _app = new();

    /// <summary>The theme's colour.</summary>
    public CollectionLooks()
    {
    }

    public CollectionLooks(SettingsStore settings)
    {
        _app = new CollectionLook { Color = settings.Load().CollectionTiles?.Color };
        settings.Changed += saved =>
        {
            var look = new CollectionLook { Color = saved.CollectionTiles?.Color };
            if (look == _app) return;

            _app = look;
            Changed?.Invoke();
        };
    }

    public CollectionLook App => _app;

    /// <summary>Raised on the thread that saved the settings.</summary>
    public event Action? Changed;
}
