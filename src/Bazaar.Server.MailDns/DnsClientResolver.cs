using System.Net;
using System.Net.Sockets;
using DnsClient;
using DnsClient.Protocol;

namespace Bazaar.Server.MailDns;

/// <summary>
/// The shipped <see cref="IDnsResolver"/>, on the DnsClient package (Apache-2.0). Uses the operating system's name servers unless a
/// <see cref="LookupClient"/> is supplied. It only reads; a DNS or network failure comes back as a status, never an exception.
/// </summary>
public sealed class DnsClientResolver : IDnsResolver
{
    private readonly LookupClient _client;

    /// <summary>Creates a resolver with the operating system's name servers, a 5 second timeout and one retry.</summary>
    public DnsClientResolver()
        : this(new LookupClient(new LookupClientOptions { Timeout = TimeSpan.FromSeconds(5), Retries = 1, ThrowDnsErrors = false, UseCache = true }))
    {
    }

    /// <summary>Creates a resolver over <paramref name="client"/> (for a fixed name server or a test server).</summary>
    public DnsClientResolver(LookupClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public Task<DnsLookupResult<string>> TxtAsync(string name, CancellationToken cancellationToken) =>
        RunAsync(() => _client.QueryAsync(name, QueryType.TXT, QueryClass.IN, cancellationToken), answers => answers.TxtRecords().Select(record => string.Concat(record.Text)).ToList(), cancellationToken);

    /// <inheritdoc />
    public Task<DnsLookupResult<string>> PtrAsync(IPAddress address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        return RunAsync(() => _client.QueryReverseAsync(address, cancellationToken), answers => answers.PtrRecords().Select(record => record.PtrDomainName.Value).ToList(), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DnsLookupResult<IPAddress>> AddressesAsync(string name, CancellationToken cancellationToken)
    {
        var v4 = await RunAsync(() => _client.QueryAsync(name, QueryType.A, QueryClass.IN, cancellationToken), answers => answers.ARecords().Select(record => record.Address).ToList(), cancellationToken).ConfigureAwait(false);
        var v6 = await RunAsync(() => _client.QueryAsync(name, QueryType.AAAA, QueryClass.IN, cancellationToken), answers => answers.AaaaRecords().Select(record => record.Address).ToList(), cancellationToken).ConfigureAwait(false);
        if (v4.Status == DnsLookupStatus.Ok || v6.Status == DnsLookupStatus.Ok)
        {
            return DnsLookup.Found<IPAddress>([.. v4.Records, .. v6.Records]);
        }

        // Both failed: report the more informative status (NxDomain over Timeout over ServFail).
        return v4.Status == DnsLookupStatus.NxDomain || v6.Status == DnsLookupStatus.NxDomain
            ? DnsLookup.Failed<IPAddress>(DnsLookupStatus.NxDomain)
            : DnsLookup.Failed<IPAddress>(v4.Status);
    }

    /// <inheritdoc />
    public Task<DnsLookupResult<MxRecord>> MxAsync(string name, CancellationToken cancellationToken) =>
        RunAsync(() => _client.QueryAsync(name, QueryType.MX, QueryClass.IN, cancellationToken), answers => answers.MxRecords().Select(record => new MxRecord(record.Preference, record.Exchange.Value)).ToList(), cancellationToken);

    private static async Task<DnsLookupResult<T>> RunAsync<T>(Func<Task<IDnsQueryResponse>> query, Func<IEnumerable<DnsResourceRecord>, List<T>> select, CancellationToken cancellationToken)
    {
        try
        {
            var response = await query().ConfigureAwait(false);
            return response.Header.ResponseCode switch
            {
                DnsHeaderResponseCode.NoError => DnsLookup.Found<T>(select(response.Answers)),
                DnsHeaderResponseCode.NotExistentDomain => DnsLookup.Failed<T>(DnsLookupStatus.NxDomain),
                _ => DnsLookup.Failed<T>(DnsLookupStatus.ServFail),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return DnsLookup.Failed<T>(DnsLookupStatus.Timeout);
        }
        catch (DnsResponseException ex)
        {
            return DnsLookup.Failed<T>(ex.Code == DnsClient.DnsResponseCode.ConnectionTimeout ? DnsLookupStatus.Timeout : DnsLookupStatus.ServFail);
        }
        catch (SocketException)
        {
            return DnsLookup.Failed<T>(DnsLookupStatus.ServFail);
        }
        catch (TimeoutException)
        {
            return DnsLookup.Failed<T>(DnsLookupStatus.Timeout);
        }
    }
}
