namespace Bazaar.Server.Gc.Body;

/// <summary>
/// The hook a key-shred path calls so an opened-key cache stops serving a destroyed key at once (docs/design/01, "Personal data and
/// erasure"; docs/design/61). The GC body codec keeps a short, bounded cache of opened data keys; without this call a destroyed key
/// keeps opening bodies until its entry expires, which is at most the cache time to live. Calling it never fails and never opens a key.
/// </summary>
public interface IDataKeyInvalidator
{
    /// <summary>Drops the cached data key with this key id, if any.</summary>
    void Invalidate(Guid keyId);

    /// <summary>Drops every cached data key. Use it after a bulk erase, or when the key ids are not known.</summary>
    void InvalidateAll();
}
