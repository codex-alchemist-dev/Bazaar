using Bazaar.Client.Input;

namespace Bazaar.Client.Input.Tests;

/// <summary>Doc 100, section 3.3: motions, counts, Command mode, leader and Esc semantics.</summary>
public class MotionTests
{
    private static KeyRouter NewRouter() => new(InputTestData.Table());

    private static RouteResult Type(KeyRouter router, string keys)
    {
        RouteResult? last = null;
        foreach (var key in keys)
        {
            last = router.Handle(InputTestData.C(key), InputTestData.Normal);
        }

        return last!;
    }

    private static RouteResult Press(KeyRouter router, KeyStroke key) => router.Handle(key, InputTestData.Normal);

    [Theory]
    [InlineData('h', -1)]
    [InlineData('l', 1)]
    public void H_and_l_move_the_region(char key, int delta)
    {
        var result = Type(NewRouter(), key.ToString());

        Assert.Equal(RouteOutcome.Consumed, result.Outcome);
        Assert.Equal(RouterActionKind.MoveRegion, result.Action!.Kind);
        Assert.Equal(delta, result.Action.Delta);
    }

    [Theory]
    [InlineData("j", 1)]
    [InlineData("k", -1)]
    [InlineData("3j", 3)]
    [InlineData("12k", -12)]
    [InlineData("999j", 999)]
    [InlineData("5000j", 999)]
    [InlineData("10j", 10)]
    public void J_and_k_move_the_selection_by_the_count(string keys, int delta)
    {
        var result = Type(NewRouter(), keys);

        Assert.Equal(RouterActionKind.MoveSelection, result.Action!.Kind);
        Assert.Equal(delta, result.Action.Delta);
    }

    [Fact]
    public void A_count_is_pending_and_shown_until_a_motion_consumes_it()
    {
        var router = NewRouter();

        var digit = Type(router, "3");
        Assert.Equal(RouteOutcome.Pending, digit.Outcome);
        Assert.Equal("3", digit.Pending);
        Assert.True(digit.Chord.IsEmpty);

        var motion = Type(router, "j");
        Assert.Equal(3, motion.Count);
        Assert.Equal(string.Empty, motion.Pending);
        Assert.Equal(1, Type(router, "j").Action!.Delta);
    }

    [Fact]
    public void A_leading_zero_is_not_a_count()
    {
        var result = Type(NewRouter(), "0");

        Assert.Equal(RouteOutcome.NoMatch, result.Outcome);
        Assert.Equal(string.Empty, result.Pending);
    }

    [Fact]
    public void Zero_inside_a_count_counts()
    {
        Assert.Equal(20, Type(NewRouter(), "20j").Action!.Delta);
    }

    [Fact]
    public void Gg_and_capital_g_select_first_and_last()
    {
        var router = NewRouter();

        var g = Type(router, "g");
        Assert.Equal(RouteOutcome.Pending, g.Outcome);
        Assert.Equal("g", g.Pending);
        Assert.Equal(RouterActionKind.SelectFirst, Type(router, "g").Action!.Kind);
        Assert.Equal(RouterActionKind.SelectLast, Type(router, "G").Action!.Kind);
    }

    [Theory]
    [InlineData("gt", RouterActionKind.NextTab, 0)]
    [InlineData("gT", RouterActionKind.PrevTab, 0)]
    [InlineData("2gt", RouterActionKind.NextTab, 2)]
    [InlineData("4gT", RouterActionKind.PrevTab, 4)]
    public void Gt_and_capital_gt_switch_tabs(string keys, RouterActionKind kind, int count)
    {
        var result = Type(NewRouter(), keys);

        Assert.Equal(kind, result.Action!.Kind);
        Assert.Equal(count, result.Action.Count);
    }

    [Fact]
    public void G_followed_by_something_else_clears_and_is_no_match()
    {
        var router = NewRouter();

        var result = Type(router, "3gx");

        Assert.Equal(RouteOutcome.NoMatch, result.Outcome);
        Assert.Equal(string.Empty, result.Pending);
        Assert.Equal(1, Type(router, "j").Action!.Delta);
    }

    [Fact]
    public void Enter_with_an_empty_buffer_activates_and_still_reaches_the_focused_control()
    {
        var result = Press(NewRouter(), InputTestData.Enter);

        Assert.Equal(RouteOutcome.Passthrough, result.Outcome);
        Assert.Equal(RouterActionKind.Activate, result.Action!.Kind);
    }

    [Fact]
    public void Counted_g_motions_carry_the_count()
    {
        Assert.Equal(5, Type(NewRouter(), "5G").Action!.Count);
        Assert.Equal(3, Type(NewRouter(), "3gg").Action!.Count);
    }

    [Fact]
    public void Question_mark_shows_which_key()
    {
        Assert.Equal(RouterActionKind.ShowWhichKey, Type(NewRouter(), "?").Action!.Kind);
    }

    [Fact]
    public void A_mnemonic_that_starts_with_a_digit_wins_over_a_count()
    {
        var result = MnemonicTable.Create([InputTestData.Space, InputTestData.Space], [new MnemonicBinding("2fa", "auth.2fa")]);
        var router = new KeyRouter(result.Table!);

        var typed = Type(router, "2fa");
        Assert.Equal("2fa", typed.Chord.Typed);
        Assert.Equal("auth.2fa", Press(router, InputTestData.Enter).CommandId);
    }

    [Fact]
    public void The_count_reaches_an_executed_mnemonic()
    {
        var router = NewRouter();

        Type(router, "3nc");
        var result = Press(router, InputTestData.Enter);

        Assert.Equal(RouteOutcome.Executed, result.Outcome);
        Assert.Equal("gc.open", result.CommandId);
        Assert.Equal(3, result.Count);
        Assert.Equal(string.Empty, result.Pending);
    }

    [Fact]
    public void Command_mode_runs_a_mnemonic_that_starts_with_a_motion_key()
    {
        var table = MnemonicTable.Create([InputTestData.Space, InputTestData.Space], [new MnemonicBinding("kanban", "nav.kanban")]);
        var router = new KeyRouter(table.Table!);

        // In Normal mode k is a motion.
        Assert.Equal(RouterActionKind.MoveSelection, Type(router, "k").Action!.Kind);

        var colon = Type(router, ":");
        Assert.Equal(InputMode.Command, colon.Mode);
        Assert.Equal(RouterActionKind.EnterCommand, colon.Action!.Kind);

        var typed = Type(router, "kanban");
        Assert.Equal(InputMode.Command, typed.Mode);
        Assert.Equal(RouterActionKind.CommandInput, typed.Action!.Kind);
        Assert.Equal('n', typed.Action.Character);
        Assert.Equal("kanban", typed.Chord.Typed);
        Assert.Equal(":kanban", typed.Pending);

        var run = Press(router, InputTestData.Enter);
        Assert.Equal(RouteOutcome.Executed, run.Outcome);
        Assert.Equal("nav.kanban", run.CommandId);
        Assert.Equal(InputMode.Normal, run.Mode);
    }

    [Fact]
    public void Command_mode_backspace_removes_a_character_and_leaves_when_empty()
    {
        var router = NewRouter();
        Type(router, ":nc");

        var back = Press(router, InputTestData.Backspace);
        Assert.Equal(RouterActionKind.CommandBackspace, back.Action!.Kind);
        Assert.Equal("n", back.Chord.Typed);

        Press(router, InputTestData.Backspace);
        var leave = Press(router, InputTestData.Backspace);

        Assert.Equal(RouteOutcome.Cancelled, leave.Outcome);
        Assert.Equal(InputMode.Normal, leave.Mode);
    }

    [Fact]
    public void Command_mode_enter_with_unknown_text_is_no_match_and_leaves()
    {
        var router = NewRouter();
        Type(router, ":zz");

        var result = Press(router, InputTestData.Enter);

        Assert.Equal(RouteOutcome.NoMatch, result.Outcome);
        Assert.Equal(InputMode.Normal, result.Mode);
    }

    [Fact]
    public void Command_mode_escape_leaves()
    {
        var router = NewRouter();
        Type(router, ":nc");

        var result = Press(router, InputTestData.Escape);

        Assert.Equal(RouteOutcome.Cancelled, result.Outcome);
        Assert.Equal(InputMode.Normal, result.Mode);
        Assert.True(result.Chord.IsEmpty);
    }

    [Fact]
    public void Command_mode_can_open_the_palette()
    {
        var table = MnemonicTable.Create("palette".Select(c => KeyStroke.OfChar(c)), []);
        var router = new KeyRouter(table.Table!);
        Type(router, ":palette");

        var result = Press(router, InputTestData.Enter);

        Assert.Equal(InputMode.Palette, result.Mode);
        Assert.Equal(RouterActionKind.OpenPalette, result.Action!.Kind);
    }

    [Fact]
    public void Space_is_the_leader_and_reports_leader_pending_with_the_group_hints()
    {
        var table = MnemonicTable.Create(
            [InputTestData.Space, InputTestData.Space],
            [new MnemonicBinding(" w", "win.menu"), new MnemonicBinding(" wc", "win.chat")]);
        var router = new KeyRouter(table.Table!);

        var leader = Press(router, InputTestData.Space);

        Assert.Equal(RouteOutcome.LeaderPending, leader.Outcome);
        Assert.Equal(["  ", " w", " wc"], leader.Chord.Hints.Select(hint => hint.Mnemonic).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Space_Space_opens_the_palette()
    {
        var router = NewRouter();
        Press(router, InputTestData.Space);

        var result = Press(router, InputTestData.Space);

        Assert.Equal(RouteOutcome.Executed, result.Outcome);
        Assert.Equal(RouterActionKind.OpenPalette, result.Action!.Kind);
        Assert.Equal(InputMode.Palette, result.Mode);
    }

    [Fact]
    public void Space_plus_letter_runs_a_leader_binding_without_enter_when_nothing_is_longer()
    {
        var table = MnemonicTable.Create(
            [InputTestData.Space, InputTestData.Space],
            [new MnemonicBinding(" t", "theme.menu"), new MnemonicBinding(" w", "win.menu"), new MnemonicBinding(" wc", "win.chat")]);
        var router = new KeyRouter(table.Table!);

        Press(router, InputTestData.Space);
        var theme = Type(router, "t");
        Assert.Equal(RouteOutcome.Executed, theme.Outcome);
        Assert.Equal("theme.menu", theme.CommandId);

        // " w" has a longer candidate, so it waits for more keys or Enter.
        Press(router, InputTestData.Space);
        var w = Type(router, "w");
        Assert.Equal(RouteOutcome.Pending, w.Outcome);
        Assert.Equal("win.menu", Press(router, InputTestData.Enter).CommandId);

        Press(router, InputTestData.Space);
        Type(router, "w");
        Assert.Equal("win.chat", Type(router, "c").CommandId);
    }

    [Fact]
    public void Space_followed_by_an_unbound_letter_is_no_match()
    {
        var router = NewRouter();
        Press(router, InputTestData.Space);

        var result = Type(router, "z");

        Assert.Equal(RouteOutcome.NoMatch, result.Outcome);
        Assert.Equal(string.Empty, result.Pending);
    }

    [Fact]
    public void Space_question_mark_shows_which_key()
    {
        var router = NewRouter();
        Press(router, InputTestData.Space);

        var result = Type(router, "?");

        Assert.Equal(RouterActionKind.ShowWhichKey, result.Action!.Kind);
        Assert.True(result.Chord.IsEmpty);
    }

    [Fact]
    public void Esc_clears_a_pending_count_then_a_second_esc_clears_the_region()
    {
        var router = NewRouter();
        Type(router, "4");

        var first = Press(router, InputTestData.Escape);
        Assert.Equal(RouteOutcome.Cancelled, first.Outcome);
        Assert.Equal(string.Empty, first.Pending);

        var second = Press(router, InputTestData.Escape);
        Assert.Equal(RouterActionKind.ClearRegion, second.Action!.Kind);
    }

    [Fact]
    public void Esc_clears_a_g_prefix_and_a_pending_leader()
    {
        var router = NewRouter();
        Type(router, "g");
        Assert.Equal(RouteOutcome.Cancelled, Press(router, InputTestData.Escape).Outcome);
        Press(router, InputTestData.Space);
        Assert.Equal(RouteOutcome.Cancelled, Press(router, InputTestData.Escape).Outcome);
        Assert.Equal(RouterActionKind.ClearRegion, Press(router, InputTestData.Escape).Action!.Kind);
    }

    [Fact]
    public void Esc_in_insert_returns_to_normal_without_clearing_the_region()
    {
        var router = NewRouter();
        router.Handle(InputTestData.C('i'), InputTestData.FocusableOnly);

        var result = router.Handle(InputTestData.Escape, InputTestData.Focused);

        Assert.Equal(RouterActionKind.ReleaseTextFocus, result.Action!.Kind);
        Assert.Equal(InputMode.Normal, result.Mode);
    }

    [Fact]
    public void Motions_are_not_taken_in_insert_mode()
    {
        var router = NewRouter();

        foreach (var key in "hjklgG:?")
        {
            Assert.Equal(RouteOutcome.Passthrough, router.Handle(InputTestData.C(key), InputTestData.Focused).Outcome);
        }
    }

    [Fact]
    public void Motions_wait_while_a_mnemonic_is_being_typed()
    {
        var router = NewRouter();
        Type(router, "w");

        // "wj" extends no mnemonic: the typed buffer owns the keys, so j is not a motion here.
        Assert.Equal(RouteOutcome.NoMatch, Type(router, "j").Outcome);
    }

    [Fact]
    public void Ime_composition_passes_motions_and_colon_through()
    {
        var router = NewRouter();
        var composing = new RouterContext(ImeComposing: true);

        foreach (var key in "jg:3 ")
        {
            Assert.Equal(RouteOutcome.Passthrough, router.Handle(InputTestData.C(key), composing).Outcome);
        }

        Assert.Equal(InputMode.Normal, router.Mode);
    }

    [Theory]
    [InlineData("gc")]
    [InlineData("ide")]
    public void Mnemonics_starting_with_g_or_i_fail_the_load(string mnemonic)
    {
        var result = MnemonicTable.Create([InputTestData.Space, InputTestData.Space], [new MnemonicBinding(mnemonic, "x")]);

        Assert.Null(result.Table);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void The_g_error_names_the_reserved_keys()
    {
        var result = MnemonicTable.Create([InputTestData.Space, InputTestData.Space], [new MnemonicBinding("gc", "x")]);

        Assert.Contains(result.Errors, error => error.Contains("motion or reserved", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("hide")]
    [InlineData("jump")]
    [InlineData("kanban")]
    [InlineData("list")]
    public void Mnemonics_starting_with_h_j_k_l_load_but_need_the_colon_prefix(string mnemonic)
    {
        var result = MnemonicTable.Create([InputTestData.Space, InputTestData.Space], [new MnemonicBinding(mnemonic, "x")]);

        Assert.NotNull(result.Table);
        Assert.True(MnemonicTable.RequiresCommandPrefix(mnemonic[0]));
        Assert.True(MnemonicTable.IsReservedFirstKey('g'));
    }

    [Fact]
    public void A_leader_mnemonic_may_contain_any_letters_after_the_space()
    {
        var result = MnemonicTable.Create([InputTestData.Space, InputTestData.Space], [new MnemonicBinding(" g", "go.menu")]);

        Assert.NotNull(result.Table);
    }

    /// <summary>The scripted keyboard walk from the revamp plan, with each result asserted.</summary>
    [Fact]
    public void Keyboard_walk()
    {
        var table = MnemonicTable.Create(
            [InputTestData.Space, InputTestData.Space],
            [new MnemonicBinding("kanban", "nav.kanban"), new MnemonicBinding("ngc1", "nav.gc.first"), new MnemonicBinding("ngc", "nav.gc")]);
        var router = new KeyRouter(table.Table!);

        Assert.Equal(RouteOutcome.LeaderPending, Press(router, InputTestData.Space).Outcome);
        var palette = Press(router, InputTestData.Space);
        Assert.Equal(InputMode.Palette, palette.Mode);
        Assert.Equal(RouterActionKind.ClosePalette, Press(router, InputTestData.Escape).Action!.Kind);

        Assert.Equal(1, Type(router, "l").Action!.Delta);
        Assert.Equal(1, Type(router, "l").Action!.Delta);
        Assert.Equal(-1, Type(router, "h").Action!.Delta);
        Assert.Equal(3, Type(router, "3j").Action!.Delta);
        Assert.Equal(-1, Type(router, "k").Action!.Delta);
        Assert.Equal(RouterActionKind.SelectFirst, Type(router, "gg").Action!.Kind);
        Assert.Equal(RouterActionKind.SelectLast, Type(router, "G").Action!.Kind);
        var tab = Type(router, "2gt");
        Assert.Equal((RouterActionKind.NextTab, 2), (tab.Action!.Kind, tab.Action.Count));
        Assert.Equal(RouterActionKind.PrevTab, Type(router, "gT").Action!.Kind);

        var insert = router.Handle(InputTestData.C('i'), InputTestData.FocusableOnly);
        Assert.Equal(InputMode.Insert, insert.Mode);
        var normal = router.Handle(InputTestData.Escape, InputTestData.Focused);
        Assert.Equal(InputMode.Normal, normal.Mode);

        Type(router, ":kanban");
        Assert.Equal("nav.kanban", Press(router, InputTestData.Enter).CommandId);

        Type(router, "ngc1");
        var first = Press(router, InputTestData.Enter);
        Assert.Equal(("nav.gc.first", 0), (first.CommandId, first.Count));

        Type(router, "3ngc");
        var counted = Press(router, InputTestData.Enter);
        Assert.Equal(("nav.gc", 3), (counted.CommandId, counted.Count));
    }
}
