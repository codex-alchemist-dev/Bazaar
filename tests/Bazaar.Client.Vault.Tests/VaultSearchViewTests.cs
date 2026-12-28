using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Vault.Tests;

/// <summary>
/// The revamped Vault search pane (doc 18; doc 100 section 4, doc 101 section 1.1): list plus detail, the narrow switch, the empty
/// and no-result states, the match highlight, wiki-links, recent notes, the list as a panes-region selectable, and frames in the
/// real bundled themes (PNGs only when <c>BAZAAR_SCREENSHOT_DIR</c> is set).
/// </summary>
public sealed class VaultSearchViewTests
{
    private const string _body =
        "Every outbound call that can fail goes through one retry policy, so agents never invent their own loops. Back off " +
        "exponentially from 200 ms with full jitter and stop after six tries. The limits come from [[Gateway limits]] and the " +
        "incident in [[2026-11-04 FreeLLMAPI outage|the November outage]].\n\nWhen the last try fails, say so in the working chat: " +
        "name the call, the last error and what to check next. Never retry a signed approval; see [[Approvals]].";

    private static readonly (string Path, string Title, string Type, string? Project, string[] Headings, string Basis, string Gist)[] _notes =
    [
        ("decisions/retry-policy.md", "Retry policy for outbound calls", "decision", "bazaar", ["Retry policy"], "Extracted", "One retry policy for every outbound call: back off exponentially with full jitter, stop after six tries."),
        ("notes/gateway/limits.md", "Gateway limits", "research", "bazaar", ["Gateway", "Limits"], "Extracted", "Upstream rate limits per provider; the retry backoff starts at 200 ms and never exceeds 30 s. See [[FreeLLMAPI]]."),
        ("incidents/2026-11-04-freellmapi-outage.md", "FreeLLMAPI outage, 4 November", "deep-dive", "bazaar", ["Timeline"], "Extracted", "Agents retried without backoff and tripped the provider's abuse guard for forty minutes."),
        ("memory/charles/working-notes.md", "Charles: working notes", "memory-working", null, ["Flaky tests"], "Inferred", "Flaky network tests pass on the second run; worth a retry with a short backoff before calling it red."),
        ("runbooks/approvals.md", "Approvals runbook", "plan", "bazaar", ["Signed approvals"], "Extracted", "A signed approval is never retried: a retry would replay the payload. Ask the owner to sign again."),
        ("notes/mail/outbound.md", "Outbound mail queue", "summary", "bazaar", ["Delivery"], "Inferred", "The mail queue keeps undelivered messages for 72 hours and backs off between delivery attempts."),
        ("decisions/webhooks.md", "Webhook delivery", "decision", "bazaar", ["Retries"], "Extracted", "Webhooks retry with the shared policy; the receiver must be idempotent because a retry can arrive twice."),
        ("memory/ada/code-review.md", "Ada: code review habits", "memory-procedure", null, ["Network code"], "Inferred", "Look for a hand-rolled loop around HttpClient calls; point it at the shared retry policy instead."),
    ];

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(respond(request));
        }
    }

    private static string SearchJson(int count) => JsonSerializer.Serialize(new
    {
        cards = _notes.Take(count).Select((n, i) => new Dictionary<string, object?>
        {
            ["doc_id"] = Guid.Parse($"00000000-0000-7000-8000-0000000{i + 1:00000}"),
            ["ordinal"] = 0,
            ["path"] = n.Path,
            ["title"] = n.Title,
            ["type"] = n.Type,
            ["project"] = n.Project,
            ["heading_path"] = n.Headings,
            ["basis"] = n.Basis,
            ["score"] = 1.0 - (i / 10.0),
            ["gist"] = n.Gist,
            ["approx_tokens"] = 120,
        }),
        lexical_only = false,
        indexed_commit = "a1b2c3d",
    });

    private static (VaultSearchPaneViewModel Pane, FakeHandler Handler) Pane(int results = 8)
    {
        var handler = new FakeHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                request.RequestUri!.AbsolutePath == "/vault/doc" ? JsonSerializer.Serialize(new { body = _body }) : SearchJson(results),
                Encoding.UTF8,
                "application/json"),
        });
        var api = new VaultApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:8080/") }, () => "secret");
        var descriptor = new PaneDescriptor(PaneKinds.VaultSearch, "Vault search", "vault.read",
            JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["vault"] = "00000000-0000-7000-8000-00000000d001" }));
        return (new VaultSearchPaneViewModel(descriptor, api), handler);
    }

    private static Window Show(Control content, double width, double height = 900)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static List<Button> Rows(Control root) => [.. Find<StackPanel>(root, "ResultsPanel")!.Children.OfType<Button>()];

    private static IEnumerable<Run> Runs(TextBlock block) => block.Inlines?.OfType<Run>() ?? [];

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task Frames_show_eight_results_and_an_opened_note(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var (pane, _) = Pane();
        pane.Query = "retry backoff";
        var view = new VaultSearchView(pane);
        var window = Show(view, 1000);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        await pane.OpenAsync(pane.Results[0], TestContext.Current.CancellationToken);
        await Until(() => Find<TextBlock>(window, "OpenedBody")!.IsVisible);

        Assert.Equal(8, Rows(window).Count);
        Frames.Save(window, "vault-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public void The_empty_query_states_the_purpose_and_the_key_to_search()
    {
        using var theme = new BundledTheme("void");
        var (pane, _) = Pane();
        var window = Show(new VaultSearchView(pane), 1000);

        var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains(texts, t => t?.StartsWith("The Vault holds what the company writes down", StringComparison.Ordinal) == true);
        Assert.Contains("Notes you open appear here.", texts);
        Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Enter");
        Frames.Save(window, "vault-empty-void");
        window.Close();
    }

    [AvaloniaFact]
    public async Task No_results_say_so_and_suggest_what_to_try()
    {
        var (pane, _) = Pane(results: 0);
        pane.Query = "zebra crossing";
        var window = Show(new VaultSearchView(pane), 1000);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        var none = Find<StackPanel>(window, "NoResults")!;
        Assert.True(none.IsEffectivelyVisible);
        var texts = none.Children.OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Equal("No notes you can read match “zebra crossing”.", texts[0]);
        Assert.StartsWith("Try fewer words", texts[1], StringComparison.Ordinal);
        Assert.False(Find<TextBlock>(window, "StatusText")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Snippets_mark_the_query_words_with_the_accent_subtle_fill()
    {
        using var theme = new BundledTheme("void");
        var (pane, _) = Pane();
        pane.Query = "retry backoff";
        var window = Show(new VaultSearchView(pane), 1000);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        // "Upstream rate limits per provider; the retry backoff starts at 200 ms ...": both words are marked, nothing else.
        var snippet = Rows(window)[1].GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("snippet"));
        var marks = Runs(snippet).Where(r => r.Classes.Contains(VaultText.MatchClass)).ToList();
        Assert.Equal(["retry", "backoff"], marks.Select(r => r.Text));
        var subtle = theme.Colour("color.accent.subtle");
        Assert.All(marks, r => Assert.Equal(subtle, Assert.IsType<SolidColorBrush>(r.Background, exactMatch: false).Color));
        Assert.DoesNotContain(Runs(snippet).Where(r => !r.Classes.Contains(VaultText.MatchClass)), r => r.Background is not null);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_opened_note_draws_wiki_links_as_links_without_brackets()
    {
        using var theme = new BundledTheme("void");
        var (pane, _) = Pane();
        pane.Query = "retry";
        var window = Show(new VaultSearchView(pane), 1000);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        Rows(window)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var body = Find<TextBlock>(window, "OpenedBody")!;
        await Until(() => body.IsVisible);

        var links = Runs(body).Where(r => r.Classes.Contains(VaultText.LinkClass)).ToList();
        Assert.Equal(["Gateway limits", "the November outage", "Approvals"], links.Select(r => r.Text));
        Assert.All(links, r => Assert.Equal(theme.Colour("color.text.accent"), Assert.IsType<SolidColorBrush>(r.Foreground, exactMatch: false).Color));
        Assert.DoesNotContain(Runs(body), r => r.Text?.Contains("[[", StringComparison.Ordinal) == true);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Below_the_narrow_width_the_note_replaces_the_list_and_escape_returns()
    {
        var (pane, _) = Pane();
        pane.Query = "retry";
        var view = new VaultSearchView(pane);
        var window = Show(view, 600);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Rows(window)[0].IsEffectivelyVisible);

        Rows(window)[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<TextBlock>(window, "OpenedBody")!.IsVisible);

        Assert.True(view.ShowsDetail);
        Assert.False(Rows(window)[0].IsEffectivelyVisible);
        Assert.True(Find<TextBlock>(window, "OpenedBody")!.IsEffectivelyVisible);
        Assert.True(Find<Border>(window, "BackHint")!.IsEffectivelyVisible);

        Find<TextBlock>(window, "OpenedBody")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        Assert.False(view.ShowsDetail);
        Assert.True(Rows(window)[0].IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_results_are_a_selectable_that_opens_the_selected_note()
    {
        var (pane, handler) = Pane();
        pane.Query = "retry";
        var view = new VaultSearchView(pane);
        var window = Show(view, 600);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        var changes = 0;
        view.Selection.Changed += (_, _) => changes++;

        Assert.Equal(8, view.Selection.Count);
        Assert.Equal(-1, view.Selection.Selected);

        // The shell's panes region finds the list through ISelectableHost, with no head-specific registration.
        Assert.Same(view.Selection, new PaneSelectable(window).Current);

        view.Selection.Select(1);
        await Until(() => pane.OpenedCard is not null);
        Assert.Equal("Gateway limits", pane.OpenedCard!.Title);
        Assert.Equal(1, view.Selection.Selected);
        Assert.True(changes > 0);
        Assert.Contains(handler.Paths, p => p.StartsWith("/vault/doc", StringComparison.Ordinal));
        Assert.Single(window.GetVisualDescendants().OfType<ListRow>(), r => r.IsSelected);
        Assert.False(view.ShowsDetail);

        view.Selection.Activate();
        Assert.True(view.ShowsDetail);
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_empty_query_lists_the_notes_opened_in_this_pane()
    {
        var (pane, _) = Pane();
        pane.Query = "retry";
        var view = new VaultSearchView(pane);
        var window = Show(view, 1000);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        await pane.OpenAsync(pane.Results[2], TestContext.Current.CancellationToken);

        pane.Query = string.Empty;
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        var recent = Find<StackPanel>(window, "RecentPanel")!;
        Assert.True(recent.IsEffectivelyVisible);
        Assert.Equal(["FreeLLMAPI outage, 4 November"], recent.GetVisualDescendants().OfType<ListRow>().Select(r => r.TitleText.Text));
        Assert.Equal(1, view.Selection.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_failed_open_says_what_happened_and_stays_out_of_the_recent_notes()
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath == "/vault/doc"
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SearchJson(8), Encoding.UTF8, "application/json") });
        var api = new VaultApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:8080/") }, () => "secret");
        var pane = new VaultSearchPaneViewModel(
            new PaneDescriptor(PaneKinds.VaultSearch, "Vault search", "vault.read", JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["vault"] = "00000000-0000-7000-8000-00000000d001" })),
            api)
        { Query = "retry" };
        var window = Show(new VaultSearchView(pane), 1000);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        await pane.OpenAsync(pane.Results[0], TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        Assert.True(pane.OpenFailed);
        Assert.StartsWith("This document is not available to you.", Find<TextBlock>(window, "OpenError")!.Text, StringComparison.Ordinal);
        Assert.False(Find<TextBlock>(window, "OpenedBody")!.IsVisible);

        pane.Query = string.Empty;
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(Find<StackPanel>(window, "RecentPanel")!.GetVisualDescendants().OfType<ListRow>());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Marks_follow_the_searched_words_not_the_text_typed_since()
    {
        var (pane, _) = Pane();
        pane.Query = "retry";
        var window = Show(new VaultSearchView(pane), 1000);
        await pane.SearchAsync(TestContext.Current.CancellationToken);
        pane.Query = "outage";
        await pane.OpenAsync(pane.Results[1], TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        var snippet = Rows(window)[1].GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("snippet"));
        Assert.Equal(["retry"], Runs(snippet).Where(r => r.Classes.Contains(VaultText.MatchClass)).Select(r => r.Text));
        Assert.Equal("retry", pane.SearchedText);
        window.Close();
    }

    [Fact]
    public async Task An_older_open_that_finishes_last_does_not_replace_the_newer_one()
    {
        var slow = new TaskCompletionSource();
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/vault/doc")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SearchJson(8), Encoding.UTF8, "application/json") };
            }

            var first = request.RequestUri.Query.Contains("00001", StringComparison.Ordinal);
            if (first) slow.Task.Wait(TestContext.Current.CancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { body = first ? "old" : "new" }), Encoding.UTF8, "application/json") };
        });
        var api = new VaultApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:8080/") }, () => "secret");
        var pane = new VaultSearchPaneViewModel(
            new PaneDescriptor(PaneKinds.VaultSearch, "Vault search", "vault.read", JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["vault"] = "00000000-0000-7000-8000-00000000d001" })),
            api)
        { Query = "retry" };
        await pane.SearchAsync(TestContext.Current.CancellationToken);

        var older = Task.Run(() => pane.OpenAsync(pane.Results[0], TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await pane.OpenAsync(pane.Results[1], TestContext.Current.CancellationToken);
        slow.SetResult();
        await older;

        Assert.Equal("new", pane.OpenedBody);
        Assert.Equal(pane.Results[1], pane.OpenedCard);
    }

    [Fact]
    public void Matches_are_case_insensitive_and_overlaps_merge()
    {
        // Edge quotes go, one-letter words go, and a repeat in another case counts once.
        Assert.Equal(["Retry", "policy"], VaultText.Terms("Retry  \"retry policy\" a"));

        // "retry" (4 to 9) and "try policy" (6 to 16) overlap and merge; "RETRY" matches regardless of case.
        Assert.Equal([(4, 12), (18, 5)], VaultText.Matches("the retry policy, RETRY", ["retry", "try policy"]));
        Assert.Empty(VaultText.Matches("nothing here", ["retry"]));
    }

    [Fact]
    public void A_wiki_link_inside_a_code_span_or_a_fence_is_not_a_link()
    {
        // Doc 18 section 3: "[[x]] in code spans and fences is not a link".
        const string note = "See [[Approvals]] and `[[not a link]]` or ``a `[[tick]]` span``.\n" +
            "```markdown\nWrite [[Target|alias]] to link.\n```\n" +
            "~~~~\n[[Inside tildes]]\n~~~\nstill fenced [[Still code]]\n~~~~\n" +
            "After: [[Gateway limits]], an escaped \\`[[Escaped tick]] and a lone ` before [[Last]].";

        Assert.Equal(["Approvals", "Gateway limits", "Escaped tick", "Last"], VaultText.Links(note).Select(m => m.Groups[1].Value));
        Assert.False(VaultText.HasWikiLinks("Only `[[code]]` here."));
        Assert.False(VaultText.HasWikiLinks("```\n[[unclosed fence]] runs to the end"));
        Assert.True(VaultText.HasWikiLinks("   ```\ncode\n   ```\n[[After the fence]]"));
        // Four spaces is not a fence (it would be an indented code block, which doc 18 does not name), so the link stays.
        Assert.True(VaultText.HasWikiLinks("    ```\n[[Not fenced]]"));
        // Code binds before links: a link that runs into a code span is not a link either.
        Assert.Empty(VaultText.Links("see [[a `b]]` here"));
    }

    [Fact]
    public void A_snippet_cut_from_the_middle_of_a_fence_keeps_its_links_and_its_code_spans()
    {
        // A search snippet may start inside a fence, so its closing fence must not open one: only code spans per line count.
        const string gist = "the tail of a code block\n```\nsee [[Roadmap]] and `[[in a span]]`";

        Assert.Empty(VaultText.Links(gist));
        Assert.Equal(["Roadmap"], VaultText.Links(gist, fragment: true).Select(m => m.Groups[1].Value));
    }

    [AvaloniaFact]
    public void Fill_keeps_a_wiki_link_in_code_as_written_and_draws_the_others_as_links()
    {
        using var theme = new BundledTheme("void");
        var block = new TextBlock();

        VaultText.Fill(block, "Link [[Approvals]], not `[[Approvals]]`.", []);

        Assert.Equal(["Approvals"], Runs(block).Where(r => r.Classes.Contains(VaultText.LinkClass)).Select(r => r.Text));
        Assert.Contains(Runs(block), r => r.Text?.Contains("`[[Approvals]]`", StringComparison.Ordinal) == true);
    }
}
