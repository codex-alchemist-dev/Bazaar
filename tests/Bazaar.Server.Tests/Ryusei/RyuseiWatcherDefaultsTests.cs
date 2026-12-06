using System.Text.Json;
using Bazaar.RyuseiFuda.Orrery;

namespace Bazaar.Server.Tests.Ryusei;

/// <summary>
/// <c>ryusei.poll_seconds</c> and <c>ryusei.debounce_seconds</c> (doc 38, Settings) are the defaults a watcher spec gets when it
/// leaves a field out. A field the spec sets always wins, and without a default an omitted field is still refused.
/// </summary>
public sealed class RyuseiWatcherDefaultsTests
{
    private const string _omitted = """{"predicate":{"kind":"gc.message"}}""";

    private static JsonElement Schedule(string watcherSpec) => JsonElement.Parse($$"""
        {
          "kind": "watcher",
          "purpose": "watch the gc",
          "targets": ["aaaaaaaa-aaaa-7aaa-8aaa-aaaaaaaaaaaa"],
          "spec": {{watcherSpec}}
        }
        """);

    [Fact]
    public void An_omitted_watcher_field_takes_the_default()
    {
        var spec = Assert.IsType<RyuseiWatcherTriggerSpec>(RyuseiSpecJson.Decode(RyuseiTriggerKind.Watcher, _omitted, 45, 12));

        Assert.Equal(45, spec.PollSeconds);
        Assert.Equal(12, spec.DebounceSeconds);
    }

    [Fact]
    public void A_field_the_spec_sets_wins_over_the_default()
    {
        const string json = """{"predicate":{"kind":"gc.message"},"pollSeconds":90,"debounceSeconds":5}""";

        var spec = Assert.IsType<RyuseiWatcherTriggerSpec>(RyuseiSpecJson.Decode(RyuseiTriggerKind.Watcher, json, 45, 12));

        Assert.Equal(90, spec.PollSeconds);
        Assert.Equal(5, spec.DebounceSeconds);
    }

    [Fact]
    public void Without_a_default_an_omitted_field_is_still_refused()
    {
        Assert.Throws<InvalidDataException>(() => RyuseiSpecJson.Decode(RyuseiTriggerKind.Watcher, _omitted));
    }

    [Fact]
    public void A_schedule_call_with_omitted_fields_parses_once_the_defaults_are_known()
    {
        var args = Schedule(_omitted);

        Assert.False(RyuseiToolContract.ParseSchedule(args).IsValid);
        var parsed = RyuseiToolContract.ParseSchedule(args, 60, 30);

        Assert.True(parsed.IsValid);
        var spec = Assert.IsType<RyuseiWatcherTriggerSpec>(parsed.Request!.Spec);
        Assert.Equal(60, spec.PollSeconds);
        Assert.Equal(30, spec.DebounceSeconds);
    }
}
