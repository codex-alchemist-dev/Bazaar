using System.Net;
using System.Text.Json.Serialization;

namespace Bazaar.Server.MailDns;

/// <summary>How a DNS lookup ended. A resolver failure is a status, never an exception the checker lets escape.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DnsLookupStatus>))]
public enum DnsLookupStatus
{
    /// <summary>The server answered. The record list may be empty (the name exists but holds no such record).</summary>
    Ok,

    /// <summary>The name does not exist.</summary>
    NxDomain,

    /// <summary>No answer in time.</summary>
    Timeout,

    /// <summary>The server failed or refused.</summary>
    ServFail,
}

/// <summary>The outcome of one lookup: a status and the records, which are empty unless the status is <see cref="DnsLookupStatus.Ok"/>.</summary>
public sealed record DnsLookupResult<T>(DnsLookupStatus Status, IReadOnlyList<T> Records);

/// <summary>Builders for <see cref="DnsLookupResult{T}"/>.</summary>
public static class DnsLookup
{
    /// <summary>A successful lookup.</summary>
    public static DnsLookupResult<T> Found<T>(IReadOnlyList<T> records) => new(DnsLookupStatus.Ok, records);

    /// <summary>A failed lookup with no records.</summary>
    public static DnsLookupResult<T> Failed<T>(DnsLookupStatus status) => new(status, []);
}

/// <summary>One MX record.</summary>
public sealed record MxRecord(int Preference, string Host);

/// <summary>
/// Read-only DNS lookups for the checker. Implementations never throw for a DNS failure (they return the status); the shipped one
/// sits on the DnsClient package, tests use a stub so CI needs no network. DNS text is untrusted input.
/// </summary>
public interface IDnsResolver
{
    /// <summary>The TXT records at <paramref name="name"/>, each record's character strings joined.</summary>
    Task<DnsLookupResult<string>> TxtAsync(string name, CancellationToken cancellationToken);

    /// <summary>The PTR names of <paramref name="address"/>.</summary>
    Task<DnsLookupResult<string>> PtrAsync(IPAddress address, CancellationToken cancellationToken);

    /// <summary>The A and AAAA addresses of <paramref name="name"/>.</summary>
    Task<DnsLookupResult<IPAddress>> AddressesAsync(string name, CancellationToken cancellationToken);

    /// <summary>The MX records of <paramref name="name"/>.</summary>
    Task<DnsLookupResult<MxRecord>> MxAsync(string name, CancellationToken cancellationToken);
}
