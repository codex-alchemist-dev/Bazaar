using Bazaar.Server.Support.Abstractions;

namespace Bazaar.Server.Support.Tests;

/// <summary>The pure parts: lifecycle table, ticket ids, subject fingerprints and id extraction (doc 77 sections 9.1, 9.2, 9.4).</summary>
public sealed class LifecycleTests
{
    [Theory]
    [InlineData(TicketStatus.Open, TicketStatus.InProgress)]
    [InlineData(TicketStatus.Open, TicketStatus.Resolved)]
    [InlineData(TicketStatus.Open, TicketStatus.Closed)]
    [InlineData(TicketStatus.InProgress, TicketStatus.Resolved)]
    [InlineData(TicketStatus.InProgress, TicketStatus.Closed)]
    [InlineData(TicketStatus.Resolved, TicketStatus.InProgress)]
    [InlineData(TicketStatus.Resolved, TicketStatus.Closed)]
    public void Legal_transitions_are_allowed(TicketStatus from, TicketStatus to) =>
        Assert.True(TicketLifecycle.CanTransition(from, to));

    [Theory]
    [InlineData(TicketStatus.InProgress, TicketStatus.Open)]
    [InlineData(TicketStatus.Resolved, TicketStatus.Open)]
    [InlineData(TicketStatus.Open, TicketStatus.Open)]
    [InlineData(TicketStatus.Closed, TicketStatus.Open)]
    [InlineData(TicketStatus.Closed, TicketStatus.InProgress)]
    [InlineData(TicketStatus.Closed, TicketStatus.Resolved)]
    [InlineData(TicketStatus.Closed, TicketStatus.Closed)]
    public void Illegal_transitions_are_refused_and_closed_is_terminal(TicketStatus from, TicketStatus to) =>
        Assert.False(TicketLifecycle.CanTransition(from, to));

    [Fact]
    public void A_new_id_has_the_prefix_and_twelve_crockford_characters()
    {
        var id = TicketId.New();

        Assert.StartsWith("TKT-", id.Value, StringComparison.Ordinal);
        Assert.Equal(16, id.Value.Length);
        Assert.True(id.IsWellFormed);
        Assert.NotEqual(id, TicketId.New());
    }

    [Theory]
    [InlineData("TKT-0123456789AB", true)]
    [InlineData("tkt-0123456789ab", true)]
    [InlineData("TKT-0123456789A", false)]
    [InlineData("TKT-0123456789ABC", false)]
    [InlineData("TKT-0123456789IL", false)]
    [InlineData("TKT-0123456789OU", false)]
    [InlineData("TICKET-0123456789AB", false)]
    [InlineData("", false)]
    public void Ids_parse_ignoring_case_and_reject_other_text(string text, bool ok)
    {
        Assert.Equal(ok, TicketId.TryParse(text, out var id));
        if (ok)
        {
            Assert.Equal(text.ToUpperInvariant(), id.Value);
        }
    }

    [Fact]
    public void The_fingerprint_ignores_case_spacing_and_unicode_form()
    {
        Assert.Equal(SubjectFingerprint.Of("Access to  the repo"), SubjectFingerprint.Of("  access TO the   repo "));
        Assert.Equal(SubjectFingerprint.Of("café"), SubjectFingerprint.Of("café"));
        Assert.NotEqual(SubjectFingerprint.Of("access to repo a"), SubjectFingerprint.Of("access to repo b"));
    }

    [Fact]
    public void Ids_are_found_in_prose_once_each_and_not_inside_longer_words()
    {
        var found = SupportReasonLinks.Extract("See (TKT-0123456789AB), also tkt-0123456789ab and TKT-ZZZZZZZZZZZZ. XTKT-0123456789AB and TKT-0123456789ABC no.")
            .Select(i => i.Value).ToList();

        Assert.Equal(["TKT-0123456789AB", "TKT-ZZZZZZZZZZZZ"], found);
    }
}
