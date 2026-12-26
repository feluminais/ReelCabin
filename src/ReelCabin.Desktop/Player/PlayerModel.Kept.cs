using System.Globalization;
using Avalonia.Threading;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Player;

// Volume, speed and the other values a viewer sets while watching, and the settings that some of them are kept in.
public sealed partial class PlayerModel
{
    public const int VolumeStep = 5;
    public const int BoostStep = 10;

    // A wheel changes the volume many times a second. The file is written once it rests.
    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(1);

    private readonly UiTimer _save;
    private bool _isLowSpec;
    private PlayerSettings _settings;
    private bool _unsaved;
    private Task _saving = Task.CompletedTask;
    private double? _speedBeforeHold;

    public PlayerSettings Settings => _settings;

    public PlayerTuning Tuning => Player?.Tuning ?? new PlayerTuning();

    /// <summary>What is heard, in percent: 0 while muted.</summary>
    public int Volume => _settings.Muted ? 0 : _settings.Volume;

    public FilmIcon VolumeIcon => Volume switch
    {
        0 => FilmIcon.Muted,
        < 50 => FilmIcon.VolumeLow,
        _ => FilmIcon.Volume,
    };

    public bool IsHeldFast => _speedBeforeHold is not null;

    /// <summary>When the film ends if it plays on from here.</summary>
    public EndTime EndsAt => EndTime.Of(_parts.Time.GetLocalNow().DateTime, Position, Duration, Tuning.Speed, CreditsStartS,
        _settings.EndsAtCredits, CultureInfo.CurrentCulture);

    /// <summary>What a film starts with: the kept values, over what the film before it had.</summary>
    public PlayerTuning Kept(PlayerTuning tuning) => tuning with
    {
        Volume = _settings.Volume * _settings.VolumeBoost / 100,
        Muted = _settings.Muted,
        ReduceLoudSounds = _settings.ReduceLoudSounds,
        SubtitleScale = _settings.SubtitleScale,
        SubtitlePosition = _settings.SubtitlePosition,
    };

    public void SetVolume(int percent)
    {
        Keep(_settings with { Volume = Math.Clamp(percent, 0, PlayerSettings.MaxVolume), Muted = false });
        SayVolume();
    }

    public void StepVolume(int steps) => SetVolume(Volume + steps * VolumeStep);

    public void ToggleMute()
    {
        // Sound that was turned all the way down comes back at half.
        Keep(_settings is { Muted: false, Volume: 0 } ? _settings with { Volume = 50 } : _settings with { Muted = !_settings.Muted });
        SayVolume();
    }

    public void SetVolumeBoost(int percent) => Keep(_settings with { VolumeBoost = percent });

    public void SetReduceLoudSounds(bool on) => Keep(_settings with { ReduceLoudSounds = on });

    public void SetSubtitleScale(double scale) => Keep(_settings with { SubtitleScale = scale });

    public void SetSubtitlePosition(int position) => Keep(_settings with { SubtitlePosition = position });

    public void SetSubtitlesAfterSkip(bool on) => Keep(_settings with { SubtitlesAfterSkip = on });

    public void SetMiniCorner(ScreenCorner corner) => Keep(_settings with { MiniCorner = corner });

    public void ToggleTimeLeft() => Keep(_settings with { ShowTimeLeft = !_settings.ShowTimeLeft });

    /// <summary>Counts the end time to the credits, or to the very end. Nothing when they are the same.</summary>
    public void ToggleCredits()
    {
        if (EndsAt.Other is not null) Keep(_settings with { EndsAtCredits = !_settings.EndsAtCredits });
    }

    public void SetAudioDelay(double seconds) => Tune(t => t with { AudioDelayS = seconds });

    public void SetSubtitleDelay(double seconds) => Tune(t => t with { SubtitleDelayS = seconds });

    public void SetFit(VideoFit fit) => Tune(t => t with { Fit = fit });

    /// <summary>A room keeps its own pace, so there is no other speed in it.</summary>
    public void SetSpeed(double speed)
    {
        if (!InRoom) Tune(t => t with { Speed = speed });
    }

    /// <summary>The next of the speeds to choose from, up or down.</summary>
    public void StepSpeed(int steps)
    {
        if (!IsOpen || InRoom) return;
        var speeds = PlayerRules.Speeds;
        var at = speeds.Index().MinBy(s => Math.Abs(s.Item - Tuning.Speed)).Index;
        SetSpeed(speeds[Math.Clamp(at + steps, 0, speeds.Count - 1)]);
        Say(NewsOfSpeed());
    }

    /// <summary>Twice the speed while the button is held on the picture. False where that isn't offered.</summary>
    public bool HoldFast()
    {
        if (!IsOpen || InRoom || !State.Playing || _speedBeforeHold is not null) return false;
        _speedBeforeHold = Tuning.Speed;
        Tune(t => t with { Speed = 2 });
        return true;
    }

    public void EndHold()
    {
        if (_speedBeforeHold is not { } speed) return;
        _speedBeforeHold = null;
        Tune(t => t with { Speed = speed });
    }

    public static string SpeedText(double speed) => string.Create(CultureInfo.InvariantCulture, $"{speed:0.##}×");

    private PlayerNews NewsOfSpeed() => new(SpeedText(Tuning.Speed), FilmIcon.Fast) { Spoken = $"Speed {SpeedText(Tuning.Speed)}" };

    private void SayVolume()
    {
        var volume = string.Create(CultureInfo.InvariantCulture, $"{_settings.Volume}%");
        Say(_settings.Muted ? new PlayerNews("Muted", VolumeIcon) : new PlayerNews(volume, VolumeIcon) { Spoken = $"Volume {volume}" });
    }

    private void Tune(Func<PlayerTuning, PlayerTuning> change)
    {
        if (Player is not { } player) return;
        player.Tune(change(player.Tuning));
        Tell();
    }

    private void Keep(PlayerSettings next)
    {
        next = next.Kept();
        if (next == _settings) return;
        _settings = next;
        _unsaved = true;
        _save.Start(SaveAfter);
        Tune(Kept);
    }

    /// <summary>Done once everything kept so far is written.</summary>
    internal Task Saving => _saving;

    private void SaveNow()
    {
        _save.Stop();
        if (!_unsaved) return;
        _unsaved = false;
        var (store, hub, here) = (_parts.Settings, _parts.Hub, _settings);
        _saving = _saving.ContinueWith(_ =>
        {
            try
            {
                store.Update(s => s with { Player = here.WithChoicesOf(s.Player) });
            }
            catch (Exception e) when (e is SettingsUnreadableException or IOException or UnauthorizedAccessException)
            {
                hub.Log(ActivityLevel.Error, $"Couldn't save settings: {e.Message}", "Make sure you can write to the ReelCabin data folder.");
            }
        }, TaskScheduler.Default);
    }

    // Raised on the thread that saved. What was set here and isn't written yet wins, but for the settings page's own part.
    private void OnSettingsSaved(AppSettings saved) => Dispatcher.UIThread.Post(() =>
    {
        _isLowSpec = saved.LowSpec.On;
        var next = saved.Player.Kept();
        if (_unsaved || !_saving.IsCompleted) next = _settings.WithChoicesOf(next);
        if (next == _settings) return;
        _settings = next;
        Tune(Kept);
        Tell();
    });
}
