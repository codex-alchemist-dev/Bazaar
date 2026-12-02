using Cdax.Telemetry.Redaction;

namespace Bazaar.Server.IssueFiler;

/// <summary>What the gate decided about one signal or rendered issue. Counts only: no matched text is ever kept.</summary>
/// <param name="Passed">True when the item may go on.</param>
/// <param name="Signal">The redacted signal when <paramref name="Passed"/> (null for a rendered-issue check).</param>
/// <param name="HoldReason">A <see cref="HoldReasons"/> code when held, otherwise null.</param>
/// <param name="FieldsChanged">Fields where a rule replaced text.</param>
/// <param name="FactsDropped">Facts dropped because the template did not declare them.</param>
public sealed record GateResult(bool Passed, IssueSignal? Signal, string? HoldReason, int FieldsChanged, int FactsDropped);

/// <summary>
/// The redaction gate (doc 70 section 7). Every string of a signal passes <see cref="IFieldRedactor"/>; a failed redaction or a residual
/// match holds the item, fail closed, and is not a setting. Facts a template did not declare are dropped and counted. The rendered issue
/// gets a last residual scan over the whole title and body. It adds no rules of its own: the rules are doc 43's.
/// </summary>
public sealed class IssueRedactionGate
{
    private readonly IFieldRedactor _redactor;
    private readonly Func<string, bool> _hasResidual;

    /// <summary>Creates the gate over doc 43's redactor.</summary>
    /// <param name="redactor">The redactor, used for both the per-field pass and the residual scan.</param>
    public IssueRedactionGate(Redactor redactor)
    {
        ArgumentNullException.ThrowIfNull(redactor);
        _redactor = redactor;
        _hasResidual = redactor.HasResidual;
    }

    internal IssueRedactionGate(IFieldRedactor redactor, Func<string, bool> hasResidual)
    {
        _redactor = redactor;
        _hasResidual = hasResidual;
    }

    /// <summary>Redacts a signal. <paramref name="declaredFactKeys"/> are the fact keys the signal's template may print.</summary>
    public GateResult Apply(IssueSignal signal, IReadOnlySet<string> declaredFactKeys)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(declaredFactKeys);
        var changed = 0;
        var dropped = 0;

        if (!Field(RedactionClass.FreeText, signal.Summary, ref changed, out var summary)
            || !Field(RedactionClass.Identifier, signal.Fingerprint, ref changed, out var fingerprint)
            || !Field(RedactionClass.Identifier, signal.SourceId, ref changed, out var sourceId)
            || !Field(RedactionClass.Identifier, signal.SignalKind, ref changed, out var kind)
            || !NullableField(RedactionClass.Identifier, signal.Version, ref changed, out var version))
        {
            return Held(changed, dropped);
        }

        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in signal.Facts)
        {
            if (!declaredFactKeys.Contains(key))
            {
                dropped++;
                continue;
            }

            if (!Field(RedactionClass.Identifier, key, ref changed, out var safeKey) || !Field(RedactionClass.FreeText, value, ref changed, out var safeValue))
            {
                return Held(changed, dropped);
            }

            facts[safeKey] = safeValue;
        }

        return new GateResult(true, signal with { Summary = summary, Fingerprint = fingerprint, SourceId = sourceId, SignalKind = kind, Version = version, Facts = facts }, null, changed, dropped);
    }

    /// <summary>The last check before a sink: the whole rendered title, body and labels must hold nothing a rule would still change.</summary>
    public GateResult CheckRendered(RenderedIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        foreach (var text in new[] { issue.Title, issue.Body, issue.Marker }.Concat(issue.Labels))
        {
            if (Residual(text))
            {
                return Held(0, 0);
            }
        }

        return new GateResult(true, null, null, 0, 0);
    }

    private bool Field(RedactionClass fieldClass, string input, ref int changed, out string output)
    {
        output = string.Empty;
        RedactionResult result;
        try
        {
            result = _redactor.Redact(fieldClass, input);
        }
#pragma warning disable CA1031 // Fail closed: any redactor failure holds the item.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }

        if (result.Status != RedactionStatus.Ok)
        {
            return false;
        }

        if (!string.Equals(result.Text, input, StringComparison.Ordinal))
        {
            changed++;
        }

        output = result.Text;
        return true;
    }

    private bool NullableField(RedactionClass fieldClass, string? input, ref int changed, out string? output)
    {
        output = null;
        return input is null || Field(fieldClass, input, ref changed, out output);
    }

    private bool Residual(string text)
    {
        try
        {
            return _hasResidual(text);
        }
#pragma warning disable CA1031 // Fail closed: a scan that cannot run counts as residual.
        catch (Exception)
#pragma warning restore CA1031
        {
            return true;
        }
    }

    private static GateResult Held(int changed, int dropped) => new(false, null, HoldReasons.ResidualScan, changed, dropped);
}
