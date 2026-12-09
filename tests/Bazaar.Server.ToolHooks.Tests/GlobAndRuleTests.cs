using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.ToolHooks.Tests;

public class GlobAndRuleTests
{
    [Theory]
    [InlineData("gc.*", "gc.post", true)]
    [InlineData("gc.*", "mail.send", false)]
    [InlineData("*", "", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "ac", false)]
    [InlineData("*.send", "mail.send", true)]
    [InlineData("a*b*c", "aXXbYYc", true)]
    [InlineData("a*b*c", "aXXbYY", false)]
    [InlineData("[a-z]+", "abc", false)]
    [InlineData("a.c", "abc", false)]
    public void Glob_matches_only_star_and_question_mark(string pattern, string value, bool expected) =>
        Assert.Equal(expected, GlobMatcher.IsMatch(pattern, value));

    [Fact]
    public void Glob_stays_fast_on_the_classic_backtracking_trap()
    {
        var value = new string('a', GlobMatcher.MaxValueLength);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(GlobMatcher.IsMatch("*a*a*a*a*a*a*a*a*b", value));
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }

    [Fact]
    public void Rules_are_checked_deny_then_ask_then_allow_and_the_first_in_a_class_wins()
    {
        var rules = HookRule.ParseList("""
            [{"effect":"allow","tool":"*"},
             {"effect":"ask","tool":"gc.*"},
             {"effect":"deny","tool":"gc.post","args":{"/text":"*secret*"}}]
            """);

        Assert.Equal((HookRuleEffect.Deny, 2), RuleEvaluator.Match(rules, T.Call(args: """{"text":"a secret"}""")));
        Assert.Equal((HookRuleEffect.Ask, 1), RuleEvaluator.Match(rules, T.Call(args: """{"text":"fine"}""")));
        Assert.Equal((HookRuleEffect.Allow, 0), RuleEvaluator.Match(rules, T.Call("mail.send")));
    }

    [Fact]
    public void A_missing_argument_pointer_means_the_rule_does_not_apply()
    {
        var rules = HookRule.ParseList("""[{"effect":"deny","tool":"*","args":{"/path":"/etc/*"}}]""");
        Assert.Null(RuleEvaluator.Match(rules, T.Call(args: """{"text":"x"}""")));
        Assert.NotNull(RuleEvaluator.Match(rules, T.Call(args: """{"path":"/etc/passwd"}""")));
    }

    [Fact]
    public void Padding_a_value_past_the_limit_cannot_dodge_a_deny_rule_but_never_satisfies_an_allow_rule()
    {
        var big = new string('x', GlobMatcher.MaxValueLength + 1);
        var deny = HookRule.ParseList("""[{"effect":"deny","tool":"*","args":{"/text":"nomatch"}}]""");
        var allow = HookRule.ParseList("""[{"effect":"allow","tool":"*","args":{"/text":"*"}}]""");
        var call = T.Call(args: $$"""{"text":"{{big}}"}""");
        Assert.NotNull(RuleEvaluator.Match(deny, call));
        Assert.Null(RuleEvaluator.Match(allow, call));
    }

    [Fact]
    public void Label_rules_match_hard_taint_as_untrusted()
    {
        var rules = HookRule.ParseList("""[{"effect":"ask","tool":"*","labels":["untrusted"]}]""");
        Assert.Null(RuleEvaluator.Match(rules, T.Call()));
        var hard = SessionTaint.Clean with { State = TaintState.Hard };
        Assert.NotNull(RuleEvaluator.Match(rules, T.Call(taint: hard)));
    }

    [Theory]
    [InlineData("""{"effect":"deny"}""")]
    [InlineData("""[{"effect":"maybe","tool":"*"}]""")]
    [InlineData("""[{"effect":"deny","tool":"re(g|x)","regex":true}]""")]
    [InlineData("""[{"effect":"deny","tool":"*","args":{"text":"*"}}]""")]
    [InlineData("not json")]
    public void A_bad_rule_list_is_refused_whole(string json) => Assert.Throws<FormatException>(() => HookRule.ParseList(json));
}
