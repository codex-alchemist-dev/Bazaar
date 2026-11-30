using Bazaar.Server.GeneticMemory.Abstractions;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.GeneticMemory;

/// <summary>The <see cref="HttpContext.Items"/> key under which the host's authentication stores the caller's principal for the review routes.</summary>
public static class GmtReviewerPrincipal
{
    public const string ItemKey = "Bazaar.GeneticMemory.Principal";
}

/// <summary>
/// Owner only, until the architect has a role in the principal model: the authenticated principal of kind <c>owner</c> reviews,
/// everyone else (agents, other humans, a missing principal) is refused. The role never comes from the request.
/// </summary>
public sealed class OwnerOnlyReviewerResolver : IGmtReviewerResolver
{
    /// <inheritdoc />
    public Task<GmtReviewer?> ResolveAsync(HttpContext http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var owner = http.Items.TryGetValue(GmtReviewerPrincipal.ItemKey, out var item)
            && item is PrincipalRef { Kind: "owner" };
        return Task.FromResult<GmtReviewer?>(owner ? GmtReviewer.Owner : null);
    }
}

/// <summary>
/// Resolves a child's session for <c>gmt.propose_lesson</c>: the receiving agent's memory slug is its id (the same slug the memory
/// writer uses), the session is tainted when its recorded taint is soft or hard (the lesson then stays T1), and the agent is
/// quarantined when the state reader says so. Without a taint store the session is unknown and nothing is recorded (fail closed).
/// The names to keep out are empty: the host has no source of people or customer names, so only the secret screen and the reviewer apply.
/// </summary>
public sealed class SessionChildContext(IServiceProvider services) : IGmtChildContext
{
    /// <inheritdoc />
    public async Task<GmtChildContext?> ResolveAsync(Guid agentId, Guid sessionId, CancellationToken ct)
    {
        if (agentId == Guid.Empty || sessionId == Guid.Empty || services.GetService<ISessionTaintReader>() is not { } taint)
        {
            return null;
        }

        var state = await taint.LoadAsync(sessionId, ct).ConfigureAwait(false);
        var slug = agentId.ToString("D");
        var quarantined = services.GetService<IAgentStateReader>()?.IsQuarantined(slug) ?? false;
        return new GmtChildContext(slug, state.State != TaintState.Clean, quarantined, GmtTerms.None);
    }
}
