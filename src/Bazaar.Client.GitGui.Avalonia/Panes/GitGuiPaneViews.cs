using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.GitGui.Diff;
using Bazaar.Client.GitGui.ViewModels;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Git;

namespace Bazaar.Client.GitGui.Panes;

/// <summary>
/// The pane bodies. Each view rebuilds itself when its view model changes and starts the first load when it reaches the
/// screen. Colours come from the theme tokens, never a fixed value.
/// </summary>
internal static class GitGuiPaneViews
{
    internal static Control Prs(GitPrsPaneViewModel pane)
    {
        var list = pane.List;
        return Live(list, () => list.LoadAsync(), body =>
        {
            if (list.StaleBanner is { } banner)
            {
                body.Children.Add(Themed(new TextBlock { Text = banner, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary));
            }

            var filters = GitVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.sm");
            foreach (var state in PrListViewModel.States)
            {
                var button = new Button { Content = state, IsEnabled = !string.Equals(state, list.State, StringComparison.Ordinal) };
                AutomationProperties.SetName(button, $"Show {state} {list.PrNoun}s");
                var chosen = state;
                button.Click += (_, _) => _ = list.SetStateAsync(chosen);
                filters.Children.Add(button);
            }

            body.Children.Add(filters);
            Status(body, list.IsLoading, list.Error);

            if (list.Items.Count == 0 && !list.IsLoading && list.Error is null)
            {
                body.Children.Add(Themed(new TextBlock { Text = $"No {list.State} {list.PrNoun}s." }, GitVisuals.TextSecondary));
            }

            foreach (var pr in list.Items)
            {
                var row = GitVisuals.Spaced(new StackPanel(), "space.xs");
                row.Children.Add(new TextBlock { Text = $"#{pr.Number} {pr.Title}", TextWrapping = TextWrapping.Wrap });
                row.Children.Add(Meta(pr.AuthorLogin, pr.State, pr.Draft, pr.HeadBranch, pr.BaseBranch));
                body.Children.Add(row);
            }

            var pager = GitVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.sm");
            var previous = new Button { Content = "Previous", IsEnabled = list.HasPrevious };
            previous.Click += (_, _) => _ = list.PreviousPageAsync();
            var next = new Button { Content = "Next", IsEnabled = list.HasMore };
            next.Click += (_, _) => _ = list.NextPageAsync();
            pager.Children.Add(previous);
            pager.Children.Add(new TextBlock { Text = $"Page {list.Page}", VerticalAlignment = VerticalAlignment.Center });
            pager.Children.Add(next);
            body.Children.Add(pager);
        });
    }

    internal static Control Pr(GitPrPaneViewModel pane)
    {
        var detail = pane.Detail;
        return Live(detail, () => detail.LoadAsync(), body =>
        {
            Status(body, detail.IsLoading, detail.Error);
            if (detail.Detail is not { } d)
            {
                return;
            }

            var ui = detail.ProviderUi;
            if (detail.StaleNotice is { } stale)
            {
                body.Children.Add(Themed(new TextBlock { Text = stale, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary));
            }

            var s = d.Summary;
            var title = new TextBlock { Text = s.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            ThemeBinding.BindLength(title, "font.size.heading", size => title.FontSize = size);
            title.Bind(TextBlock.FontFamilyProperty, title.GetResourceObservable("Bazaar.font.family.heading"));
            body.Children.Add(title);
            body.Children.Add(Meta(s.AuthorLogin, s.State, s.Draft, s.HeadBranch, s.BaseBranch));
            body.Children.Add(Themed(new TextBlock { Text = Changes(d.ChangedFiles, d.Additions, d.Deletions), TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary));
            if (d.Body.Length > 0)
            {
                body.Children.Add(new TextBlock { Text = d.Body, TextWrapping = TextWrapping.Wrap });
            }

            body.Children.Add(Heading("Files"));
            foreach (var file in detail.Files)
            {
                var button = new Button { Content = $"{file.Path} ({Spaced(file.Status).ToLowerInvariant()}, {file.Additions.ToString(CultureInfo.InvariantCulture)} added, {file.Deletions.ToString(CultureInfo.InvariantCulture)} removed)", HorizontalAlignment = HorizontalAlignment.Stretch };
                var path = file.Path;
                button.Click += (_, _) => detail.SelectFile(path);
                body.Children.Add(button);
            }

            body.Children.Add(Heading("Checks"));
            if (detail.Checks.Count == 0)
            {
                body.Children.Add(Themed(new TextBlock { Text = "No checks reported." }, GitVisuals.TextSecondary));
            }

            foreach (var check in detail.Checks)
            {
                body.Children.Add(StateRow(check.Name, Label(ui?.CheckLabel(check.State), check.State, CheckWord), CheckPill(check.State)));
            }

            body.Children.Add(Heading("Reviews"));
            if (detail.Reviews.Count == 0)
            {
                body.Children.Add(Themed(new TextBlock { Text = "No reviews yet." }, GitVisuals.TextSecondary));
            }

            foreach (var review in detail.Reviews)
            {
                body.Children.Add(StateRow(review.AuthorLogin, Label(ui?.ReviewLabel(review.Verdict), review.Verdict, ReviewWord), ReviewPill(review.Verdict)));
            }

            if (detail.Merge is { } card)
            {
                var merge = new Button { Content = "Request owner merge", IsEnabled = detail.CanMerge, HorizontalAlignment = HorizontalAlignment.Left };
                ThemeBinding.BindLength(merge, "space.sm", space => merge.Margin = new Thickness(0, space, 0, 0));
                if (detail.CanMerge)
                {
                    merge.Classes.Add("primary");
                }

                AutomationProperties.SetName(merge, $"Request owner merge of head {card.HeadSha}");
                merge.Click += (_, _) => _ = detail.MergeAsync();
                body.Children.Add(merge);
                body.Children.Add(card.BlockedReason is { } blocked
                    ? Themed(new TextBlock { Text = blocked, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary)
                    : ReadyLine(card.HeadSha));
                if (detail.MergeMessage is { } mergeMessage)
                {
                    body.Children.Add(Themed(new TextBlock { Text = mergeMessage, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary));
                }
            }

            if (detail.SelectedDiff is { } diff)
            {
                body.Children.Add(DiffBlock(pane.Surfaces, diff));
            }
        });
    }

    internal static Control DiffPane(GitDiffPaneViewModel pane)
    {
        var detail = pane.Detail;
        return Live(detail, () => pane.LoadAsync(), body =>
        {
            Status(body, detail.IsLoading, detail.Error);
            if (detail.StaleNotice is { } stale)
            {
                body.Children.Add(Themed(new TextBlock { Text = stale, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary));
            }

            if (detail.SelectedDiff is { } diff)
            {
                body.Children.Add(DiffBlock(pane.Surfaces, diff));
            }
            else if (!detail.IsLoading && detail.Error is null)
            {
                body.Children.Add(Themed(new TextBlock { Text = "No file selected." }, GitVisuals.TextSecondary));
            }
        });
    }

    internal static Control View(GitViewPaneViewModel pane)
    {
        if (pane.View is not { } view)
        {
            return Themed(new TextBlock { Text = "No repository source is connected.", TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary);
        }

        return Live(view, () => view.LoadAsync(), body =>
        {
            if (view.Error is { } error)
            {
                body.Children.Add(Themed(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextDanger));
            }

            body.Children.Add(Heading("Repositories"));
            foreach (var repo in view.Repos)
            {
                var button = new Button { Content = repo.FullName, IsEnabled = repo != view.SelectedRepo };
                var chosen = repo;
                button.Click += (_, _) => _ = view.SelectRepoAsync(chosen);
                body.Children.Add(button);
            }

            body.Children.Add(Heading("Branches"));
            foreach (var branch in view.Branches)
            {
                var row = GitVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.sm");
                var select = new Button { Content = branch.Name, IsEnabled = branch.Name != view.SelectedBranch };
                var name = branch.Name;
                select.Click += (_, _) => _ = view.SelectBranchAsync(name);
                var constellation = new Button { Content = "Open in Constellation" };
                AutomationProperties.SetName(constellation, $"Open branch {branch.Name} in Constellation");
                constellation.Click += (_, _) => view.OpenInConstellation(name);
                row.Children.Add(select);
                row.Children.Add(constellation);
                body.Children.Add(row);
            }

            body.Children.Add(Heading("Recent commits"));
            foreach (var commit in view.Commits)
            {
                var row = GitVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.sm");
                var selected = commit.Sha == view.SelectedCommitSha;
                row.Children.Add(Themed(
                    GitVisuals.Mono(new TextBlock { Text = commit.Sha[..Math.Min(7, commit.Sha.Length)], VerticalAlignment = VerticalAlignment.Center }),
                    GitVisuals.TextMuted));

                // The person's own selection takes the accent and the weight, so colour is not the only cue.
                var summary = new TextBlock
                {
                    Text = commit.Summary,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
                };
                row.Children.Add(selected ? Themed(summary, GitVisuals.TextAccent) : summary);
                row.Children.Add(Themed(new TextBlock { Text = commit.AuthorLogin, VerticalAlignment = VerticalAlignment.Center }, GitVisuals.TextSecondary));
                AutomationProperties.SetName(row, $"{(selected ? "Selected: " : string.Empty)}{commit.Sha[..Math.Min(7, commit.Sha.Length)]} {commit.Summary}, by {commit.AuthorLogin}");
                var constellation = new Button { Content = "Open in Constellation" };
                AutomationProperties.SetName(constellation, $"Open commit {commit.Sha} in Constellation");
                var sha = commit.Sha;
                constellation.Click += (_, _) => view.OpenInConstellation(sha);
                row.Children.Add(constellation);
                body.Children.Add(row);
            }
        });
    }

    private static Border DiffBlock(DiffSurfaceRegistry surfaces, DiffModel model) =>
        new Border { Height = 420, Child = (Control)(surfaces.Resolve()?.Create(model) ?? NativeDiffSurface.CreateControl(model)) };

    /// <summary>
    /// Builds a host panel, fills it with <paramref name="render"/> now and after every change of <paramref name="source"/>, and
    /// runs <paramref name="load"/> once when the panel first reaches the screen.
    /// </summary>
    private static StackPanel Live(INotifyPropertyChanged source, Func<Task> load, Action<StackPanel> render)
    {
        var host = GitVisuals.Spaced(new StackPanel(), "space.sm");

        void Rebuild()
        {
            host.Children.Clear();
            render(host);
        }

        source.PropertyChanged += (_, _) => Rebuild();
        var started = false;
        host.AttachedToVisualTree += (_, _) =>
        {
            if (!started)
            {
                started = true;
                _ = load();
            }
        };
        Rebuild();
        return host;
    }

    private static void Status(StackPanel body, bool loading, string? error)
    {
        if (loading)
        {
            body.Children.Add(Themed(new TextBlock { Text = "Loading…" }, GitVisuals.TextSecondary));
        }

        if (error is not null)
        {
            body.Children.Add(Themed(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextDanger));
        }
    }

    private static TextBlock Heading(string text) => GitVisuals.Label(text);

    /// <summary>
    /// A pull request's metadata, each part in its own place instead of a string joined with dots: the author, the state, a draft
    /// tag, and the branches in mono ("feature into main").
    /// </summary>
    private static WrapPanel Meta(string author, string state, bool draft, string head, string target)
    {
        var meta = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(TextBlock part)
        {
            ThemeBinding.BindLength(part, "space.md", space => part.Margin = new Thickness(0, 0, space, 0));
            meta.Children.Add(Themed(part, GitVisuals.TextSecondary));
        }

        Add(new TextBlock { Text = author });
        Add(new TextBlock { Text = draft ? $"{Sentence(state)}, draft" : Sentence(state) });
        var branches = new StackPanel { Orientation = Orientation.Horizontal };
        branches.Children.Add(Themed(GitVisuals.Mono(new TextBlock { Text = head }), GitVisuals.TextSecondary));
        branches.Children.Add(Themed(new TextBlock { Text = " into " }, GitVisuals.TextMuted));
        branches.Children.Add(Themed(GitVisuals.Mono(new TextBlock { Text = target }), GitVisuals.TextSecondary));
        meta.Children.Add(branches);
        return meta;
    }

    // "3 files changed, 12 lines added, 4 removed".
    private static string Changes(int files, int additions, int deletions)
    {
        var fileWord = files == 1 ? "1 file changed" : $"{files.ToString(CultureInfo.InvariantCulture)} files changed";
        var added = additions == 1 ? "1 line added" : $"{additions.ToString(CultureInfo.InvariantCulture)} lines added";
        return $"{fileWord}, {added}, {deletions.ToString(CultureInfo.InvariantCulture)} removed";
    }

    // "Ready for the owner at head 1a2b3c4": the hash is a machine value, so it sits in mono beside the sentence.
    private static WrapPanel ReadyLine(string headSha)
    {
        var line = new WrapPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(Themed(new TextBlock { Text = "Ready for the owner at head ", TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary));
        var sha = Themed(GitVisuals.Mono(new TextBlock { Text = headSha[..Math.Min(7, headSha.Length)] }), GitVisuals.TextSecondary);
        AutomationProperties.SetName(line, $"Ready for the owner at head {headSha}.");
        line.Children.Add(sha);
        return line;
    }

    // A check or review row: the name, then its state as a word in the theme's state pill, never a raw wire word (doc 101 section 1.1).
    private static WrapPanel StateRow(string name, string word, PillState state)
    {
        var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(label, "space.sm", space => label.Margin = new Thickness(0, 0, space, 0));
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Children = { label, ThemeVisuals.StatePill(word, state) } };
        AutomationProperties.SetName(row, $"{name}: {word}");
        return row;
    }

    // The provider's label when it has one for this value; a provider passes a value it does not know through unchanged, and then (or with
    // no provider UI) the neutral words stand in, so a raw wire value ("timed_out") is never shown.
    private static string Label(string? provider, string value, Func<string, string> neutral) =>
        provider is { Length: > 0 } && !string.Equals(provider, value, StringComparison.Ordinal) ? Sentence(provider) : neutral(value);

    // The neutral words for the values the providers publish today.
    private static string CheckWord(string state) => state switch
    {
        "pending" => "Pending",
        "success" => "Passed",
        "failure" => "Failed",
        "skipped" => "Skipped",
        _ => Spaced(state),
    };

    private static string ReviewWord(string verdict) => verdict switch
    {
        "comment" => "Commented",
        "requestchanges" => "Changes requested",
        "approve" => "Approved",
        _ => Spaced(verdict),
    };

    private static PillState CheckPill(string state) => state switch
    {
        "success" => PillState.Healthy,
        "failure" => PillState.Failing,
        "pending" => PillState.Recovering,
        "skipped" => PillState.Frozen,
        _ => PillState.Unobserved,
    };

    private static PillState ReviewPill(string verdict) => verdict switch
    {
        "approve" => PillState.Healthy,
        "requestchanges" => PillState.Degraded,
        _ => PillState.Unobserved,
    };

    // An unknown wire word ("timed_out") as plain words ("Timed out").
    private static string Spaced(string word) => Sentence(word.Replace('_', ' ').Replace('-', ' ').ToLowerInvariant());

    private static string Sentence(string word) => word.Length > 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word;

    private static TextBlock Themed(TextBlock block, string token) => GitVisuals.Themed(block, token);
}
