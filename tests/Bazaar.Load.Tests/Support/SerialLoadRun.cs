namespace Bazaar.Load.Tests;

/// <summary>
/// Load and soak tests measure process-wide numbers: managed memory growth (<c>GC.GetTotalMemory</c>), latency and throughput. Test classes that run at
/// the same time allocate into the same heap and compete for the same cores, so a bound on one test's memory or time would also count the others' work.
/// On a quiet process the 10x job backlog grows managed memory by about half a MiB; run beside the other classes the same test read 60 to 140 MiB.
/// Every test class of this project joins this collection, which runs on its own: one class at a time, and none beside any other collection.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialLoadRun
{
    /// <summary>The collection name.</summary>
    public const string Name = "load";
}
