using Bazaar.Server.MemberRoster;
using Bazaar.Server.Providers.ClaudeCode;

namespace Bazaar.Server.Gateway.ClaudeLane;

/// <summary>Counts the install's human members from the member roster, for the one-login-one-human guard (doc 91 rule T5). Every human row counts, whatever its status, so a disabled second human still keeps the lane off.</summary>
public sealed class MemberRosterHumanSource(IMemberRowSource members) : IClaudeCodeHumanSource
{
    /// <inheritdoc />
    public async Task<int> CountHumansAsync(CancellationToken ct)
    {
        var page = await members.FetchAsync("human", 1, 0, ct).ConfigureAwait(false);
        return (int)Math.Min(page.Total, int.MaxValue);
    }
}
