using Bazaar.Server.Mail.BuiltIn;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>
/// The built-in submission listener's sink (doc 22 outbound flow, WP6; PROPOSED block "Inbound delivery, submission and mail sealing").
/// In order: refuse mail to a Bazaar address (it stays in GCs), ask the tier gate, then send once per idempotency key through the back end
/// the resolver names. The back end's encoder adds the AI-agent footer, so this sink never builds MIME. Anything that cannot be decided
/// or done now answers "try later": a message is never sent without an explicit Allow, and a failed send records nothing, so a retry may send.
/// With a durable outbound store (<see cref="OutboundDispatcher"/>, doc 22 "Durable outbound store and the Sent copy", PROPOSED) a message that
/// passed the gate is persisted before any send and answered "accepted" once stored; the send is tried at once and the retry worker finishes it.
/// </summary>
public sealed class SubmissionDeliverySink(
    IMailboxStore addresses,
    IOutboundTierGate gate,
    IOutboundBackendResolver backends,
    ISendLedger ledger,
    ILogger<SubmissionDeliverySink> logger,
    OutboundDispatcher? outbound = null) : IMailSubmissionSink
{
    /// <inheritdoc />
    public async Task<MailHandOverResult> SubmitAsync(OutboundMail mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        try
        {
            if (mail.To.Count == 0 || string.IsNullOrWhiteSpace(mail.Key))
            {
                return MailHandOverResult.Rejected;
            }

            foreach (var recipient in mail.To)
            {
                if (!TrySplit(recipient, out var domain, out var local))
                {
                    return MailHandOverResult.Rejected;
                }

                // Mail between two Bazaar addresses is refused whatever its domain's back end or state (doc 22 outbound step 5).
                if (await addresses.IsBazaarAddressAsync(domain, local, ct).ConfigureAwait(false))
                {
                    return MailHandOverResult.Rejected;
                }
            }

            switch (await gate.CheckAsync(mail, ct).ConfigureAwait(false))
            {
                case OutboundGateOutcome.Allow:
                    break;
                case OutboundGateOutcome.Refuse:
                    return MailHandOverResult.Rejected;
                default:
                    logger.SubmissionNeedsApproval();
                    return MailHandOverResult.Temporary;
            }

            var backend = backends.Resolve(mail.From);
            if (backend is null)
            {
                logger.NoBackend();
                return MailHandOverResult.Temporary;
            }

            if (outbound is not null)
            {
                var queued = await outbound.EnqueueAsync(mail, ct).ConfigureAwait(false);
                if (queued is null)
                {
                    logger.NoSenderMailbox();
                    return MailHandOverResult.Temporary;
                }

                if (queued.Status != OutboundStatus.Sent)
                {
                    // Persisted: the answer no longer depends on this attempt, so a failure here is logged and the worker retries.
                    try
                    {
                        await outbound.AttemptAsync(mail.Key, recheckGate: false, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
#pragma warning disable CA1031 // The message is stored; the retry worker finishes it.
                    catch (Exception ex)
#pragma warning restore CA1031
                    {
                        logger.SubmissionFailed(ex);
                    }
                }

                return MailHandOverResult.Accepted;
            }

            await ledger.SendOnceAsync(mail.Key, token => backend.SendAsync(mail, token), ct).ConfigureAwait(false);
            return MailHandOverResult.Accepted;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.SubmissionFailed(ex);
            return MailHandOverResult.Temporary;
        }
    }

    private static bool TrySplit(string address, out string domain, out string local)
    {
        domain = string.Empty;
        local = string.Empty;
        var at = address?.LastIndexOf('@') ?? -1;
        if (at <= 0 || at == address!.Length - 1)
        {
            return false;
        }

        local = address[..at].Trim().ToLowerInvariant();
        domain = address[(at + 1)..].Trim().ToLowerInvariant();
        return local.Length > 0 && domain.Length > 0;
    }
}

/// <summary>
/// The shipped tier gate: it fails closed. No approval service is built yet, so every message needs the owner's approval, which the
/// submission sink answers with "try later" (451) and sends nothing. A composed gate replaces it with <c>Replace</c>.
/// </summary>
public sealed class ApprovalRequiredTierGate : IOutboundTierGate
{
    /// <inheritdoc />
    public Task<OutboundGateOutcome> CheckAsync(OutboundMail mail, CancellationToken ct) => Task.FromResult(OutboundGateOutcome.NeedsApproval);
}

/// <summary>The shipped back end resolver: the only registered <see cref="IMailBackend"/>, or none when there are none or several (never a guess).</summary>
public sealed class SingleBackendResolver(IEnumerable<IMailBackend> registered) : IOutboundBackendResolver
{
    private readonly IMailBackend[] _backends = [.. registered];

    /// <inheritdoc />
    public IMailBackend? Resolve(MailboxRef from) => _backends.Length == 1 ? _backends[0] : null;
}
