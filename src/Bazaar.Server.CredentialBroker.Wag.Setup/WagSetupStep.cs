using System.Collections.Concurrent;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Identity.Signing;
using Cdax.Setup;

namespace Bazaar.Server.CredentialBroker.Wag.Setup;

/// <summary>What the WAG setup step can show about the public key.</summary>
public enum WagSetupKeyState
{
    /// <summary>A live <c>wag</c> key exists; <see cref="WagSetupKeyView.Jwks"/> is set.</summary>
    Ready,

    /// <summary>The signing service answers, but there is no <c>wag</c> key and the operator has not confirmed creating one.</summary>
    NoKey,

    /// <summary>No signing service, a refusing one, or a key that is not ES256: the module cannot be enabled.</summary>
    SigningUnavailable,
}

/// <summary>The public view of the <c>wag</c> key for the operator to paste into an authorization server. Public fields only.</summary>
/// <param name="State">What was found.</param>
/// <param name="Jwks">The JWKS document, or null unless <paramref name="State"/> is <see cref="WagSetupKeyState.Ready"/>.</param>
/// <param name="KeyId">The <c>kid</c>, or null.</param>
/// <param name="Fingerprint">The lowercase hex SHA-256 of the public key, or null.</param>
/// <param name="Created">True when this call created the key (the operator had confirmed).</param>
public sealed record WagSetupKeyView(WagSetupKeyState State, string? Jwks, string? KeyId, string? Fingerprint, bool Created);

/// <summary>
/// Setup step for the optional Workload Authorization Grant module (doc 97 "What adopting it would take" item 3, PROPOSED). It is registered
/// only by the Wag setup component, so without the module the wizard has no <c>wag.*</c> key and no step. The plan carries the
/// <c>wag.*</c> install settings (written and audited by the install settings step); this step validates them again, refuses cleanly when
/// the signing service is missing, projects <c>Bazaar:Wag</c> into <see cref="WagHostConfig"/>, appends its own audit entry, and returns the
/// public JWKS with the key id and fingerprint. It never reads, shows or exports a private key (the signing service has no such member), never
/// writes <c>IncludeNickname</c>, <c>IncludeRoles</c> or <c>PublishMetadata</c>, and creates the <c>wag</c> key only when
/// <c>wag.create_signing_key</c> is true in the plan.
/// </summary>
public sealed class WagSetupStep(Func<string> dataRoot, ISigningKeyService? keys, IAuditLog? audit, TimeProvider? clock = null) : ISetupStep
{
    /// <summary>The audit step id.</summary>
    public const string StepId = "wag.issuer";

    /// <summary>The audit kind of this step's own entry.</summary>
    public const string AuditKind = "setup.wag.configured";

    /// <summary>Right after the identity KEK step (1510), once the install settings (1500) are stored.</summary>
    public const int StepOrder = 1520;

    /// <summary>The text shown when the module cannot be enabled for lack of signing.</summary>
    public const string SigningUnavailableMessage = "Cannot enable WAG: identity signing is not available. Nothing was written.";

    private const string _actor = "setup";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (byte[]? Previous, bool Changed)> _previousByPlanHash = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <summary>
    /// The public key view for the operator. Reads only, unless <paramref name="createIfAbsent"/> is true, which is the operator's
    /// confirmation to create the key. Never returns private material.
    /// </summary>
    public async Task<WagSetupKeyView> DescribeKeyAsync(bool createIfAbsent, CancellationToken cancellationToken)
    {
        if (keys is null)
        {
            return new WagSetupKeyView(WagSetupKeyState.SigningUnavailable, null, null, null, false);
        }

        try
        {
            var created = false;
            SigningKeyInfo info;
            try
            {
                info = await keys.GetPublicKeyAsync(WagConstants.SigningPurpose, _actor, cancellationToken).ConfigureAwait(false);
            }
            catch (SigningKeyException ex) when (ex.Reason == SigningFailure.NoSuchKey)
            {
                if (!createIfAbsent)
                {
                    return new WagSetupKeyView(WagSetupKeyState.NoKey, null, null, null, false);
                }

                try
                {
                    info = await keys.CreateAsync(WagConstants.SigningPurpose, SigningAlgorithm.EcdsaP256Sha256, _actor, cancellationToken).ConfigureAwait(false);
                    created = true;
                }
                catch (SigningKeyException ex2) when (ex2.Reason == SigningFailure.AlreadyExists)
                {
                    info = await keys.GetPublicKeyAsync(WagConstants.SigningPurpose, _actor, cancellationToken).ConfigureAwait(false);
                }
            }

            if (info.Algorithm != SigningAlgorithm.EcdsaP256Sha256)
            {
                return new WagSetupKeyView(WagSetupKeyState.SigningUnavailable, null, null, null, false);
            }

            return new WagSetupKeyView(WagSetupKeyState.Ready, WagJwks.Build(info), WagJwks.KeyId(info), info.Fingerprint, created);
        }
        catch (Exception ex) when (ex is SigningKeyException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return new WagSetupKeyView(WagSetupKeyState.SigningUnavailable, null, null, null, false);
        }
    }

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);

        if (!WagSetupSettings.All.Any(d => plan.Settings.ContainsKey(d.Name)))
        {
            return new SetupStepResult(true, "No WAG settings in the plan; the module stays as configured.");
        }

        if (!TryRead(plan, out var enabled, out var issuer, out var seconds, out var perMinute, out var confirm, out var failure))
        {
            return new SetupStepResult(false, failure);
        }

        if (enabled && issuer.Length == 0)
        {
            return new SetupStepResult(false, "wag.issuer is required when wag.enabled is true.");
        }

        WagSetupKeyView? view = null;
        if (enabled)
        {
            if (keys is null || audit is null)
            {
                return new SetupStepResult(false, SigningUnavailableMessage);
            }

            view = await DescribeKeyAsync(confirm, cancellationToken).ConfigureAwait(false);
            if (view.State == WagSetupKeyState.SigningUnavailable)
            {
                return new SetupStepResult(false, SigningUnavailableMessage);
            }
        }

        var body = WagHostConfig.Render(enabled, issuer, seconds, perMinute);
        (byte[]? Previous, bool Changed) written;
        try
        {
            written = WagHostConfig.Write(dataRoot(), body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SetupStepResult(false, "The WAG host configuration file could not be written.");
        }

        _previousByPlanHash.TryAdd(context.PlanHash, written);
        if (audit is not null && (written.Changed || view is { Created: true }))
        {
            try
            {
                await audit.AppendAsync(new AuditEntry(_clock.GetUtcNow(), _actor, AuditKind, AuditPayload(enabled, issuer, seconds, perMinute, view, context.PlanHash), context.OperatorIdentity), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // An unaudited change is not allowed to stay.
                if (written.Changed)
                {
                    WagHostConfig.Restore(dataRoot(), written.Previous);
                }

                _previousByPlanHash.TryRemove(context.PlanHash, out _);
                return new SetupStepResult(false, "The audit log refused the WAG entry; the configuration file was put back.");
            }
        }

        return new SetupStepResult(true, Describe(enabled, view));
    }

    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        if (_previousByPlanHash.TryRemove(context.PlanHash, out var written) && written.Changed)
        {
            WagHostConfig.Restore(dataRoot(), written.Previous);
        }

        return Task.CompletedTask;
    }

    private static string Describe(bool enabled, WagSetupKeyView? view)
    {
        if (!enabled)
        {
            return "WAG is off. No key is created or shown.";
        }

        const string intro = "WAG is on. IncludeNickname and IncludeRoles are not offered at install: they are per-authorization-server grant opt-ins, off by default. Metadata is not published: paste the JWKS into each authorization server by hand.";
        return view switch
        {
            { State: WagSetupKeyState.Ready } => $"{intro} Public JWKS (kid {view.KeyId}, fingerprint {view.Fingerprint}{(view.Created ? ", key created now" : string.Empty)}): {view.Jwks}",
            _ => $"{intro} No wag signing key exists yet. Set wag.create_signing_key to true to confirm creating it; no JWKS is shown until then.",
        };
    }

    private static string AuditPayload(bool enabled, string issuer, int seconds, int perMinute, WagSetupKeyView? view, string planHash)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("step", StepId);
            w.WriteString("specRevision", WagConstants.SpecRevision);
            w.WriteBoolean("enabled", enabled);
            w.WriteString("issuer", issuer);
            w.WriteNumber("assertionSeconds", seconds);
            w.WriteNumber("maxAssertionsPerMinute", perMinute);
            w.WriteString("planHash", planHash);
            if (view is { State: WagSetupKeyState.Ready })
            {
                w.WriteString("keyId", view.KeyId);
                w.WriteString("fingerprint", view.Fingerprint);
                w.WriteBoolean("keyCreated", view.Created);
            }

            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static bool TryRead(SetupPlan plan, out bool enabled, out string issuer, out int seconds, out int perMinute, out bool confirm, out string? failure)
    {
        enabled = false;
        issuer = string.Empty;
        seconds = WagSetupSettings.AssertionSeconds.Default;
        perMinute = WagSetupSettings.MaxAssertionsPerMinute.Default;
        confirm = false;
        failure = null;

        foreach (var definition in WagSetupSettings.All)
        {
            if (!plan.Settings.TryGetValue(definition.Name, out var element))
            {
                continue;
            }

            // The registry check names the rule, never the value.
            var invalid = definition.CheckValue(element);
            if (invalid is not null)
            {
                failure = $"{definition.Name} {invalid}";
                return false;
            }
        }

        if (plan.Settings.TryGetValue(WagSetupSettings.EnabledName, out var e))
        {
            enabled = e.GetBoolean();
        }

        if (plan.Settings.TryGetValue(WagSetupSettings.IssuerName, out var i))
        {
            issuer = i.GetString() ?? string.Empty;
        }

        if (plan.Settings.TryGetValue(WagSetupSettings.AssertionSecondsName, out var s))
        {
            seconds = s.GetInt32();
        }

        if (plan.Settings.TryGetValue(WagSetupSettings.MaxAssertionsPerMinuteName, out var m))
        {
            perMinute = m.GetInt32();
        }

        if (plan.Settings.TryGetValue(WagSetupSettings.CreateSigningKeyName, out var c))
        {
            confirm = c.GetBoolean();
        }

        return true;
    }
}
