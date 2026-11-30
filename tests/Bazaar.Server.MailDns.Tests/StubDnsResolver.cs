using System.Net;

namespace Bazaar.Server.MailDns.Tests;

/// <summary>An in-memory resolver: names not added are NxDomain. No network.</summary>
internal sealed class StubDnsResolver : IDnsResolver
{
    private readonly Dictionary<string, DnsLookupResult<string>> _txt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DnsLookupResult<IPAddress>> _addresses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DnsLookupResult<MxRecord>> _mx = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DnsLookupResult<string>> _ptr = new(StringComparer.Ordinal);

    public int TxtFetches { get; private set; }

    public bool ThrowOnTxt { get; set; }

    public StubDnsResolver Txt(string name, params string[] records)
    {
        _txt[name] = DnsLookup.Found<string>(records);
        return this;
    }

    public StubDnsResolver TxtFails(string name, DnsLookupStatus status)
    {
        _txt[name] = DnsLookup.Failed<string>(status);
        return this;
    }

    public StubDnsResolver Address(string name, params string[] ips)
    {
        _addresses[name] = DnsLookup.Found<IPAddress>([.. ips.Select(IPAddress.Parse)]);
        return this;
    }

    public StubDnsResolver Mx(string name, params (int, string)[] records)
    {
        _mx[name] = DnsLookup.Found<MxRecord>([.. records.Select(r => new MxRecord(r.Item1, r.Item2))]);
        return this;
    }

    public StubDnsResolver Ptr(string ip, params string[] names)
    {
        _ptr[ip] = DnsLookup.Found<string>(names);
        return this;
    }

    public StubDnsResolver PtrFails(string ip, DnsLookupStatus status)
    {
        _ptr[ip] = DnsLookup.Failed<string>(status);
        return this;
    }

    public Task<DnsLookupResult<string>> TxtAsync(string name, CancellationToken cancellationToken)
    {
        TxtFetches++;
        if (ThrowOnTxt)
        {
            throw new InvalidOperationException("boom");
        }

        return Task.FromResult(_txt.TryGetValue(name, out var found) ? found : DnsLookup.Failed<string>(DnsLookupStatus.NxDomain));
    }

    public Task<DnsLookupResult<string>> PtrAsync(IPAddress address, CancellationToken cancellationToken) =>
        Task.FromResult(_ptr.TryGetValue(address.ToString(), out var found) ? found : DnsLookup.Failed<string>(DnsLookupStatus.NxDomain));

    public Task<DnsLookupResult<IPAddress>> AddressesAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(_addresses.TryGetValue(name, out var found) ? found : DnsLookup.Failed<IPAddress>(DnsLookupStatus.NxDomain));

    public Task<DnsLookupResult<MxRecord>> MxAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(_mx.TryGetValue(name, out var found) ? found : DnsLookup.Failed<MxRecord>(DnsLookupStatus.NxDomain));
}
