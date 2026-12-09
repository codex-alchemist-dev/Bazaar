using System.Text;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// Injects leased credentials into plain HTTP requests (doc 14 "Injection beyond cookies", PROPOSED; doc 16 WP9). Runs as an
/// <see cref="IProxyRequestFilter"/>, so it can only ever see plain HTTP: a CONNECT tunnel is opaque and the proxy does not intercept
/// TLS, so HTTPS credentials go through the brokered call instead. Rules, all decided on the host:
/// <list type="bullet">
/// <item>A value is injected only when the request's host equals one of the credential's host set. The proxy sets Host from the
/// checked target itself, so the guest cannot choose it.</item>
/// <item>The caller's own value for the injected header (or cookie) is always removed first, on every request to a matching host.</item>
/// <item>A placeholder is replaced only on a matching host. Anywhere else it is sent as typed and carries no value.</item>
/// <item>If the credential source fails, the request is refused. It is never sent without the credential it was meant to carry, and
/// never with a caller-chosen value in its place.</item>
/// <item>The value never reaches the guest, an audit row or a log.</item>
/// </list>
/// </summary>
public sealed class CredentialInjectionFilter(EgressAuditor auditor, IProxyCredentialSource? source = null) : IProxyRequestFilter
{
    /// <summary>Audit reason prefix for injection rows; the row carries the lease id and shape, never the value.</summary>
    public const string InjectReason = "injected";

    /// <inheritdoc />
    public async ValueTask FilterAsync(ProxyRequestContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (source is null)
        {
            return;
        }

        IReadOnlyList<ResolvedInjection> injections;
        try
        {
            injections = source is IHostScopedCredentialSource scoped
                ? await scoped.GetInjectionsForHostAsync(context.AgentId, context.Host, ct).ConfigureAwait(false)
                : await source.GetInjectionsAsync(context.AgentId, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            context.Rejected = true;
            return;
        }

        foreach (var injection in injections)
        {
            if (!Matches(injection, context.Host))
            {
                // A placeholder sent to another host is sent as typed. Nothing is replaced and nothing is set.
                continue;
            }

            if (!Apply(context, injection))
            {
                context.Rejected = true;
                return;
            }

            await auditor.InjectAsync(context.AgentId, context.Host, context.Port, injection.LeaseId + ":" + injection.Shape, ct).ConfigureAwait(false);
        }
    }

    private static bool Matches(ResolvedInjection injection, string host)
    {
        foreach (var allowed in injection.Hosts)
        {
            if (string.Equals(allowed, host, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Apply(ProxyRequestContext context, ResolvedInjection injection)
    {
        if (string.IsNullOrEmpty(injection.Value) || HasControl(injection.Value))
        {
            return false;
        }

        if (injection.Placeholder is { Length: > 0 } placeholder)
        {
            for (var i = 0; i < context.Headers.Count; i++)
            {
                var (name, value) = context.Headers[i];
                if (value.Contains(placeholder, StringComparison.Ordinal))
                {
                    context.Headers[i] = new(name, value.Replace(placeholder, injection.Value, StringComparison.Ordinal));
                }
            }

            return true;
        }

        switch (injection.Shape)
        {
            case InjectionShape.Bearer:
                Set(context, "Authorization", "Bearer " + injection.Value);
                return true;
            case InjectionShape.Basic:
                Set(context, "Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(injection.Value)));
                return true;
            case InjectionShape.ApiKeyHeader:
                if (!ValidHeaderName(injection.Name))
                {
                    return false;
                }

                Set(context, injection.Name, injection.Value);
                return true;
            case InjectionShape.Cookie:
                if (!ValidHeaderName(injection.Name) || injection.Value.Contains(';', StringComparison.Ordinal))
                {
                    return false;
                }

                SetCookie(context, injection.Name, injection.Value);
                return true;
            default:
                return false;
        }
    }

    private static void Set(ProxyRequestContext context, string name, string value)
    {
        context.Headers.RemoveAll(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        context.Headers.Add(new(name, value));
    }

    private static void SetCookie(ProxyRequestContext context, string cookieName, string value)
    {
        var kept = new List<string>();
        foreach (var header in context.Headers.Where(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var pair in header.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=', StringComparison.Ordinal);
                var key = eq < 0 ? pair : pair[..eq];
                if (!key.Trim().Equals(cookieName, StringComparison.Ordinal))
                {
                    kept.Add(pair);
                }
            }
        }

        kept.Add(cookieName + "=" + value);
        Set(context, "Cookie", string.Join("; ", kept));
    }

    private static bool ValidHeaderName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        return !name.Equals("Host", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasControl(string value) => value.Any(c => c < 0x20 || c == 0x7f);
}
