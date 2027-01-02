using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// A short message over the bottom of the page after an edit, with a button that takes the edit back. It goes away on
/// its own a few seconds later, but not while the pointer is over it.
/// </summary>
public sealed partial class UndoNoticeViewModel : ObservableObject
{
    /// <summary>How long a message stays once the pointer is off it.</summary>
    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(6);

    /// <summary>The same for an edit of many things, where a mistake takes longer to notice.</summary>
    private static readonly TimeSpan ShownLonger = TimeSpan.FromSeconds(20);

    private readonly TimeProvider _time;
    private Func<Task>? _undo;
    private bool _isLarge;
    // Counts each start and stop of the time, so a wait that was overtaken closes nothing.
    private int _wait;

    public UndoNoticeViewModel(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>The message. Null while none shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    public partial string? Text { get; private set; }

    public bool IsOpen => Text is not null;

    /// <summary>Shows the message in place of any other, with an Undo that runs <paramref name="undo"/>.</summary>
    /// <param name="isLarge">Many things changed at once, so it stays longer.</param>
    public void Show(string text, Func<Task> undo, bool isLarge = false)
    {
        Text = text;
        _isLarge = isLarge;
        _undo = undo;
        Release();
    }

    /// <summary>Keeps the message while the pointer is over it.</summary>
    public void Hold() => _wait++;

    /// <summary>Starts the time again once the pointer leaves it.</summary>
    public void Release()
    {
        var wait = ++_wait;
        if (Text is not null) _ = CloseLaterAsync(wait);
    }

    [RelayCommand]
    private async Task Undo()
    {
        var undo = _undo;
        Close();
        if (undo is not null) await undo();
    }

    private async Task CloseLaterAsync(int wait)
    {
        await Task.Delay(_isLarge ? ShownLonger : Shown, _time);
        if (wait == _wait) Close();
    }

    private void Close()
    {
        Hold();
        Text = null;
        _undo = null;
    }
}
