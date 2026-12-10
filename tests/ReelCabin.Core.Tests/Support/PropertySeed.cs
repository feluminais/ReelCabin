namespace ReelCabin.Core.Tests.Support;

/// <summary>
/// The seed every property test starts from, so a run tries the same generated inputs as the last one and a failure
/// is the code's, never the draw's. A failure prints the seed of its own case and the shrunk input. To look further
/// afield, run with another seed here, locally.
/// </summary>
internal static class PropertySeed
{
    public const string Replay = "(20261211,3)";
}
