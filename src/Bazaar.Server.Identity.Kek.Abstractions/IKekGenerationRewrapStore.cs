namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// A text-keyed re-wrap store that only the generation jobs (<c>kek.generation_rewrap</c>, <c>kek.generation_cleanup</c>) discover. A module registers it under
/// this type and not under <see cref="IKekKeyedRewrapStore"/>, because the secret store's scope-key rotation resolves the single
/// <see cref="IKekKeyedRewrapStore"/> and a second registration of that type would take its place (or be taken by its <c>TryAdd</c>). It may run while the
/// host serves requests: it takes the owner's own per-row locks, and when it cannot (the owner is busy) it throws <see cref="KekRewrapBusyException"/>.
/// </summary>
public interface IKekGenerationKeyedRewrapStore : IKekKeyedRewrapStore
{
}

/// <summary>
/// Thrown by a re-wrap store that cannot take its lock now (the owner is serving a request on the row). It is a deferral and not a failure: the job names the
/// store as deferred, keeps every generation the store may still use, and the next run resumes where this one stopped.
/// </summary>
public sealed class KekRewrapBusyException : Exception
{
    public KekRewrapBusyException(string message)
        : base(message)
    {
    }

    public KekRewrapBusyException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
