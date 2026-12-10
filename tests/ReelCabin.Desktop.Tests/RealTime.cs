namespace ReelCabin.Desktop.Tests;

/// <summary>
/// Tests that cannot leave real time, such as a refused connect through the HTTP handler's own connect, which Windows
/// takes about 2 s to give up on. They run one at a time, apart from the parallel rest, so load cannot stretch their
/// waits.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealTime
{
    public const string Name = "RealTime";
}
