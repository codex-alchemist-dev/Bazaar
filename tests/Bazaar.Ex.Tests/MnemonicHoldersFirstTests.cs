using Bazaar.Client.Input;

namespace Bazaar.Ex.Tests;

/// <summary>
/// A conflict holder that was already announced keeps its mnemonic (doc 41 principle 6, DECIDED) without the reordering that gives it
/// priority changing any command's primary mnemonic, the order of the rows, or which tier wins.
/// </summary>
public class MnemonicHoldersFirstTests
{
    private static readonly KeyStroke[] _palette = [KeyStroke.OfChar('p')];

    private sealed class MemoryStore(MnemonicOverrideDocument document) : IMnemonicOverrideStore
    {
        public Task<MnemonicOverrideLoad> LoadAsync(CancellationToken ct = default) => Task.FromResult(new MnemonicOverrideLoad(document, null));

        public Task SaveAsync(MnemonicOverrideDocument saved, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static MnemonicAssignment Primary(string id, string mnemonic, MnemonicTier tier = MnemonicTier.Module) =>
        new(id, id, mnemonic, tier, "test");

    private static MnemonicAssignment Alias(string id, string mnemonic, MnemonicTier tier = MnemonicTier.Module) =>
        new(id, id, mnemonic, tier, "test", Alias: true);

    // mod.x has a primary and an alias; the alias ties with mod.y's primary. mod.x comes first, so it holds the key.
    private static IReadOnlyList<MnemonicAssignment> Defaults() =>
        [Primary("mod.x", "xx"), Alias("mod.x", "zz"), Primary("mod.y", "zz"), Primary("mod.w", "ww")];

    private static MnemonicOverrideDocument Noticed() => MnemonicOverrideDocument.Empty with { NoticedConflicts = ["zz|mod.x|mod.y"] };

    private static Task<MnemonicRuntime> CreateAsync(IEnumerable<MnemonicAssignment> defaults, MnemonicOverrideDocument document) =>
        MnemonicRuntime.CreateAsync(defaults, new MemoryStore(document), _palette, new MnemonicNoticeLog(_ => { }), ct: TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_holder_that_is_an_alias_does_not_become_its_commands_primary_or_move_the_rows()
    {
        var plain = await CreateAsync(Defaults(), MnemonicOverrideDocument.Empty);
        var noticed = await CreateAsync(Defaults(), Noticed());

        var row = noticed.Rows.Single(r => r.CommandId == "mod.x" && !r.Alias);
        Assert.Equal("xx", row.Mnemonic);
        Assert.Equal(plain.Rows.Select(r => r.CommandId), noticed.Rows.Select(r => r.CommandId));
        Assert.Equal(plain.Rows.Select(r => r.Mnemonic), noticed.Rows.Select(r => r.Mnemonic));
        Assert.Equal("mod.x", noticed.Session!.Effective.Single(a => a.Mnemonic == "zz").CommandId);
        Assert.Equal(plain.Session!.Effective.Select(a => (a.CommandId, a.Mnemonic)), noticed.Session.Effective.Select(a => (a.CommandId, a.Mnemonic)));
    }

    [Fact]
    public async Task The_holder_keeps_its_mnemonic_when_the_module_order_changes_and_the_tie_is_not_announced_again()
    {
        // Loaded the other way round, mod.y would win; the announced holder still keeps it.
        IReadOnlyList<MnemonicAssignment> swapped = [Primary("mod.y", "zz"), Primary("mod.x", "xx"), Alias("mod.x", "zz"), Primary("mod.w", "ww")];

        var runtime = await CreateAsync(swapped, Noticed());

        Assert.Equal("mod.x", runtime.Session!.Effective.Single(a => a.Mnemonic == "zz").CommandId);
        var conflict = Assert.Single(runtime.Conflicts);
        Assert.Equal("zz|mod.x|mod.y", conflict.Key);
        Assert.Empty(runtime.NewConflicts);
    }

    [Fact]
    public async Task The_remapper_still_finds_the_primary_of_a_command_whose_alias_was_moved_first()
    {
        var runtime = await CreateAsync(Defaults(), Noticed());

        var result = MnemonicRemapper.TryRemap(runtime.Defaults, runtime.Document, "mod.x", "xq", _palette);

        Assert.True(result.Accepted, result.Reason);
        var remapped = await CreateAsync(Defaults(), result.Document);
        Assert.Equal("xq", remapped.Rows.Single(r => r.CommandId == "mod.x" && !r.Alias).Mnemonic);
    }

    [Fact]
    public async Task A_holder_of_a_lower_tier_does_not_beat_a_higher_tier_default()
    {
        // mod.y is a first-party default on "zz"; mod.x's module alias on "zz" is not a tie, the higher tier wins whatever the order.
        IReadOnlyList<MnemonicAssignment> defaults = [Primary("mod.x", "xx"), Alias("mod.x", "zz"), Primary("mod.y", "zz", MnemonicTier.BuiltIn)];

        var runtime = await CreateAsync(defaults, Noticed());

        Assert.Equal("mod.y", runtime.Session!.Effective.Single(a => a.Mnemonic == "zz").CommandId);
    }
}
