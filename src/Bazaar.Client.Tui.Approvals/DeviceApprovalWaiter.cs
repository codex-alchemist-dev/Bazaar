using Bazaar.Server.Security.Approvals;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Client.Tui.Approvals;

/// <summary>
/// Settings for the TUI approval step-up (doc 58 section 4a, PROPOSED). <see cref="WaitSeconds"/> is the settings key
/// <c>Bazaar:Tui:StepUp:WaitSeconds</c>: how long the terminal waits for an approval-key device to answer (default 120, clamped 10 to 600).
/// <see cref="PollInterval"/> is not a setting; tests shorten it.
/// </summary>
public sealed record TuiStepUpOptions(TimeSpan Wait, TimeSpan PollInterval)
{
    /// <summary>The shipped default: two minutes, polled every second.</summary>
    public static TuiStepUpOptions Default { get; } = new(TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(1));

    /// <summary>Reads <c>Bazaar:Tui:StepUp:WaitSeconds</c>; a missing or unreadable value is the default, and a value outside 10 to 600 is clamped.</summary>
    public static TuiStepUpOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var seconds = (int)Default.Wait.TotalSeconds;
        if (int.TryParse(configuration["Bazaar:Tui:StepUp:WaitSeconds"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            seconds = Math.Clamp(parsed, 10, 600);
        }

        return Default with { Wait = TimeSpan.FromSeconds(seconds) };
    }
}

/// <summary>What the wait saw: the row once it is decided, or why it never was.</summary>
internal sealed record DeviceAnswer(ApprovalRequest? Decided, string? Reason);

/// <summary>
/// Waits for the owner's approval-key device to record a signed decision on a pending approval. The terminal holds no key and signs nothing:
/// the device lists the same pending row and posts its decision to the normal decision endpoint (doc 15, doc 32 section 5a); this only
/// reads the row until it changes (doc 58 section 4a, PROPOSED).
/// </summary>
internal sealed class DeviceApprovalWaiter(IApprovalStore store, TimeProvider clock, TuiStepUpOptions options)
{
    public async Task<DeviceAnswer> WaitAsync(string approvalId, CancellationToken ct)
    {
        if (!Guid.TryParse(approvalId, out var id))
        {
            return new DeviceAnswer(null, "That is not an approval id.");
        }

        var deadline = clock.GetUtcNow() + options.Wait;
        while (true)
        {
            var row = await store.GetAsync(id, ct).ConfigureAwait(false);
            if (row is null)
            {
                return new DeviceAnswer(null, "No such approval.");
            }

            switch (row.Status)
            {
                case ApprovalStatus.Approved or ApprovalStatus.Denied or ApprovalStatus.Consumed:
                    return new DeviceAnswer(row, null);
                case ApprovalStatus.Expired:
                    return new DeviceAnswer(null, "The request expired.");
                case ApprovalStatus.Pending when clock.GetUtcNow() >= row.ExpiresAt:
                    return new DeviceAnswer(null, "The request expired.");
            }

            if (clock.GetUtcNow() >= deadline)
            {
                return new DeviceAnswer(null, "No device answered in time. Answer it on your owner device and try again.");
            }

            await Task.Delay(options.PollInterval, clock, ct).ConfigureAwait(false);
        }
    }
}
