using Cdax.Setup;

namespace Bazaar.Server.MailDns;

/// <summary>
/// The DNS advice step (doc 22 DNS checker, doc 45 step 11). It does nothing when email is off. When on, it checks the mail domain
/// and puts counts and fix hints in the step message. It always succeeds: the report is advice (DNS may not have propagated), and a
/// Fail never blocks setup. It writes no DNS and no audit detail; the applier writes the audit row.
/// </summary>
public sealed class MailDnsSetupStep(IMailDnsChecker checker, IMailDnsRequestSource requests) : ISetupStep
{
    /// <summary>Doc 45 step 11 (email), in the repo's order scale (step number times ten).</summary>
    public const int StepOrder = 110;

    /// <inheritdoc />
    public string Id => "email.dns";

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public IReadOnlyCollection<string> Covers { get; } = ["email"];

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        if (!plan.Email.Enabled)
        {
            return new SetupStepResult(true, "Email is off; no DNS check.");
        }

        var request = await requests.GetAsync(plan.Email.Backend, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return new SetupStepResult(true, "No mail domain is configured yet; set one in the mail panel, then run the DNS check.");
        }

        var report = await checker.CheckAsync(request, cancellationToken).ConfigureAwait(false);
        var lines = new List<string>
        {
            $"DNS check for {report.Domain}: {report.Count(DnsCheckStatus.Pass)} pass, {report.Count(DnsCheckStatus.Warn)} warn, {report.Count(DnsCheckStatus.Fail)} fail, {report.Count(DnsCheckStatus.NotApplicable)} not applicable.",
        };
        lines.AddRange(report.Results
            .Where(result => result.Status is DnsCheckStatus.Warn or DnsCheckStatus.Fail)
            .Select(result => $"{result.Kind} {result.Status}: {result.Detail}{(string.IsNullOrEmpty(result.Fix) ? string.Empty : " Fix: " + result.Fix)}"));
        return new SetupStepResult(true, string.Join('\n', lines));
    }
}
