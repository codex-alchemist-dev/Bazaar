using Bazaar.Server.Mail.Quarantine;

namespace Bazaar.Server.Mail.Tests.Quarantine;

public sealed class ScamMailClassifierTests
{
    [Theory]
    [InlineData("Business proposal", "I am the next of kin of a late client and need your help to transfer the funds.")]
    [InlineData("You have won", "Claim your prize: you have won the lottery. Pay the processing fee today.")]
    [InlineData("Account notice", "Please verify your password and send your social security number to keep your account.")]
    [InlineData("Help", "Send the money by Western Union or buy a gift card.")]
    public void Advance_fee_lottery_and_credential_requests_are_suspected(string subject, string body)
    {
        Assert.True(ScamMailClassifier.IsScamSuspected(subject, body));
    }

    [Theory]
    [InlineData("Invoice 42", "Please send the wire transfer by Friday. Thanks.")]
    [InlineData("Standup", "Notes from the standup, nothing to claim.")]
    [InlineData(null, null)]
    [InlineData("", "")]
    public void Ordinary_mail_is_not_suspected(string? subject, string? body)
    {
        Assert.False(ScamMailClassifier.IsScamSuspected(subject, body));
    }

    [Fact]
    public void A_phrase_split_across_lines_and_in_capitals_still_matches()
    {
        Assert.True(ScamMailClassifier.IsScamSuspected(null, "DEAR\r\n  BENEFICIARY, you are the NEXT\nOF   KIN."));
    }

    [Fact]
    public void The_rules_report_a_scam_reason_whatever_the_options()
    {
        var headers = new InboundHeaders("a@example.net", "pass", "pass", "pass", 100, [], [], "Dear beneficiary", "You are next of kin.");

        var decision = InboundQuarantineRules.Evaluate(headers, new InboundQuarantineOptions());

        Assert.Equal(QuarantineAction.Quarantine, decision.Action);
        Assert.Contains(QuarantineReason.ScamSuspected, decision.Reasons);
    }
}
