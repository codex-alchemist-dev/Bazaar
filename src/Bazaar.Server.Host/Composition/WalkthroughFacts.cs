using Bazaar.Server.Company;
using Bazaar.Server.Walkthrough;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The walkthrough's three facts from the server's own stores: the company profile (Company module), the seed markers (setup first-run)
/// and the first chat's authorship (the GC log). A first task is given when the person has written in the first chat. It never reads
/// message text, only who wrote.
/// </summary>
public sealed class SeededWalkthroughFactsProvider(ICompanyProfileReader company, IFirstRunSeedReader seed) : IWalkthroughFactsProvider
{
    public async Task<WalkthroughServerFacts> ReadAsync(string personId, CancellationToken cancellationToken = default)
    {
        var created = await company.GetAsync(cancellationToken).ConfigureAwait(false) is not null;
        var state = await seed.ReadSeedAsync(cancellationToken).ConfigureAwait(false);
        var given = state.FirstChatId is { } chat
            && Guid.TryParse(personId, out var person)
            && await seed.HasPostedAsync(chat, person, cancellationToken).ConfigureAwait(false);
        return new WalkthroughServerFacts(created, state.FirstAgentName, given, state.FirstAgentId, state.FirstChatId);
    }
}
