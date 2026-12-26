using System.Diagnostics;
using Avalonia.Threading;

namespace ReelCabin.Desktop.Player;

/// <summary>Has the media keys work on the open film, and Windows show what it is. Kept alive by the model it listens to.</summary>
internal sealed class FilmOnKeys
{
    private readonly PlayerModel _model;
    private readonly IMediaKeys _keys;
    private int? _pictureOf;
    private string? _picture;

    public FilmOnKeys(PlayerModel model, IMediaKeys keys)
    {
        (_model, _keys) = (model, keys);
        model.Changed += Show;
        keys.Pressed += press => Dispatcher.UIThread.Post(() => Press(press));
    }

    private void Show()
    {
        if (_model.IsLoading) return; // the film before it stays until this one plays
        if (!_model.IsOpen)
        {
            _keys.Show(null);
            return;
        }

        var facts = _model.Facts;
        if (facts?.FileId != _pictureOf)
        {
            (_pictureOf, _picture) = (facts?.FileId, null);
            if (facts is not null && _model.Parts.Cover is { } find) _ = FindPictureAsync(facts, find);
        }

        _keys.Show(new MediaKeysLook(facts?.Title ?? "ReelCabin", facts?.EpisodeLine, _picture, _model.State.Playing, _model.CanPlayNext));
    }

    private async Task FindPictureAsync(FilmFacts facts, Func<FilmFacts, CancellationToken, Task<string?>> find)
    {
        try
        {
            var picture = await Task.Run(() => find(facts, CancellationToken.None));
            if (picture is null || _pictureOf != facts.FileId) return;
            _picture = picture;
            Show();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The film's picture for the media keys wasn't found: {e.GetType().Name}: {e.Message}");
        }
    }

    private void Press(MediaKeyPress press)
    {
        switch (press)
        {
            case MediaKeyPress.Play:
                _model.Play();
                break;
            case MediaKeyPress.Pause:
                _model.Pause();
                break;
            case MediaKeyPress.Next:
                if (_model.CanPlayNext) _model.PlayNext();
                break;
        }
    }
}
