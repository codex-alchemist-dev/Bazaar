namespace Bazaar.Server.IssueFiler;

/// <summary>Effective consent (doc 70 section 9.1), shared by the pipeline and sources that carry out decisions made elsewhere.</summary>
public static class ConsentResolution
{
    /// <summary>
    /// The most restrictive of the signal scope's row, the install row and <c>default_mode</c>. No row at all means off, and a person's off
    /// is never overridden by an install-level auto.
    /// </summary>
    public static async ValueTask<ConsentMode> ResolveAsync(IIssueConsentStore store, IssueFilerOptions options, SignalScope scope, string signalKind, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        var rows = new List<ConsentMode>();
        var own = await store.GetAsync(scope, signalKind, options.SinkId, ct).ConfigureAwait(false);
        if (own is not null)
        {
            rows.Add(own.Mode);
        }

        var install = new SignalScope("install", options.InstallScopeId);
        if (scope != install)
        {
            var row = await store.GetAsync(install, signalKind, options.SinkId, ct).ConfigureAwait(false);
            if (row is not null)
            {
                rows.Add(row.Mode);
            }
        }

        if (rows.Count == 0)
        {
            return ConsentMode.Off;
        }

        return (ConsentMode)Math.Min((int)rows.Min(), (int)options.DefaultMode);
    }
}
