namespace ReelCabin.Core.Tests;

/// <summary>
/// Tests that cannot leave real time, such as the library watcher on the system clock. They run one at a time, apart
/// from the parallel rest, so load cannot stretch their waits.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealTime
{
    public const string Name = "RealTime";
}
