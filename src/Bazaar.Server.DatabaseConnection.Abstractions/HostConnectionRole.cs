namespace Bazaar.Server.DatabaseConnection;

/// <summary>Which database login a caller needs (doc 42 section 6.4 and 6.8).</summary>
public enum HostConnectionRole
{
    /// <summary>The owner: the cluster superuser in Managed mode. Migrations, extensions and role changes only.</summary>
    Owner,

    /// <summary>The application role: least privilege, what the serving host and the operator commands that only read and write data use. Falls back to the owner on a host that has no KEK to seal its password.</summary>
    Application,
}
