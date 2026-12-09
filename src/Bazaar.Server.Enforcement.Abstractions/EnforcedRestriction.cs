namespace Bazaar.Server.Enforcement;

/// <summary>The restrictions a provider may promise (doc 50 section 2.1, "Restrictions listed").</summary>
public enum EnforcedRestriction
{
    /// <summary>Egress is denied unless an explicit path allows it.</summary>
    DefaultDenyEgress,

    /// <summary>Egress can only leave through the operator's proxy.</summary>
    ProxyOnlyPath,

    /// <summary>The guest cannot resolve names directly; DNS goes through the proxy.</summary>
    NoDirectDns,

    /// <summary>Mounts are limited to the folders the instance declared.</summary>
    MountsLimitedToDeclared,

    /// <summary>The guest has no access to host devices.</summary>
    NoHostDeviceAccess,

    /// <summary>Child processes started inside the instance are confined.</summary>
    ChildProcessConfinement,

    /// <summary>Writable state is discarded when the instance closes.</summary>
    WritableStateDiscarded,

    /// <summary>The instance's disk is capped.</summary>
    DiskCap,

    /// <summary>The instance's memory is capped.</summary>
    MemoryCap,

    /// <summary>Network access is off unless the instance asks for it.</summary>
    NetworkOffByDefault,
}
