using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The colour and blur of every collection that has none of its own, following settings.json.</summary>
public sealed class CollectionLooks
{
    private volatile CollectionLook _app = new();

    /// <summary>The theme's colour and no blur.</summary>
    public CollectionLooks()
    {
    }

    public CollectionLooks(SettingsStore settings)
    {
        _app = settings.Load().CollectionTiles ?? new();
        settings.Changed += saved =>
        {
            var look = saved.CollectionTiles ?? new();
            if (look == _app) return;

            _app = look;
            Changed?.Invoke();
        };
    }

    public CollectionLook App => _app;

    /// <summary>Raised on the thread that saved the settings.</summary>
    public event Action? Changed;
}
