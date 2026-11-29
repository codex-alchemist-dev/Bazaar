namespace Bazaar.Server.Gc.Read;

/// <summary>Hands out wake-up subscriptions for GC commits. The Postgres listener implements it; consumers depend on this.</summary>
public interface IGcWakeSource
{
    /// <summary>Registers a consumer, optionally only for one GC.</summary>
    IGcWakeSubscription Subscribe(Guid? gcId = null);
}
