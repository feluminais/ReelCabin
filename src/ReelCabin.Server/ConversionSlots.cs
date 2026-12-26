namespace ReelCabin.Server;

/// <summary>
/// How many videos are converted at once on the owner's PC, who may be using it. At most one of them is a smaller copy to
/// download, so someone can always play one meanwhile.
/// </summary>
internal sealed class ConversionSlots
{
    private const int AtOnce = 2;
    private const int CopiesAtOnce = 1;

    private readonly Lock _gate = new();
    private int _taken;
    private int _copies;

    /// <returns>False when every place is taken.</returns>
    public bool TryTake(bool forCopy = false)
    {
        lock (_gate)
        {
            if (_taken >= AtOnce || (forCopy && _copies >= CopiesAtOnce)) return false;

            _taken++;
            if (forCopy) _copies++;
            return true;
        }
    }

    public void Release(bool fromCopy = false)
    {
        lock (_gate)
        {
            _taken--;
            if (fromCopy) _copies--;
        }
    }
}
