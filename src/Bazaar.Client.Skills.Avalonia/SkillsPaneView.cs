using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Icons;
using Bazaar.Client.Motion.Avalonia;
using ISelectable = Bazaar.Client.Focus.ISelectable;
using ISelectableHost = Bazaar.Client.Focus.ISelectableHost;

namespace Bazaar.Client.Skills.Avalonia;

/// <summary>
/// The body of the Skills pane as a list plus detail (doc 99 section 3.8, doc 100 section 4, doc 101 section 1.1). The list holds the
/// versions grouped by state, one 44 px row each (name, description, short digest, source trust shown as its taint, and size), then
/// the Vault folders not yet registered. The detail holds the selected version: its name and state as a word, what it does, its facts
/// (source and taint, digest, size, signer), the actions, the grant list once approved (a Grant or Remove toggle per agent), and the
/// files, shown only after they hash to the digest on this device. Skill text is shown in read-only boxes, never rendered as markup or
/// links. Wide, the detail sits right of the list; below 820 pixels it sits below the list and scrolls into view when a row is opened.
/// The list and the detail are rebuilt when the model changes; they hold no typed fields.
/// </summary>
public sealed class SkillsPaneView : Border, ISelectableHost
{
    /// <summary>Below this width the pane is one column with the detail below the list (doc 99 section 3.8).</summary>
    public const double NarrowWidth = ListDetail.NarrowWidth;

    // What the pane is for, the purpose line of its empty states.
    private const string _purposeText = "A skill is text an agent may load. It runs nothing and grants no tool.";

    private static readonly SkillVersionState[] _stateOrder =
        [SkillVersionState.Quarantined, SkillVersionState.Reviewed, SkillVersionState.Approved, SkillVersionState.Revoked];

    private readonly SkillsViewModel? _model;
    private readonly RowSelection _selection;
    private readonly List<SkillVersionInfo> _rows = [];
    private readonly StackPanel _listBody = new();
    private readonly StackPanel _detail = new();
    private readonly TextBlock _count = ThemeVisuals.Caption(string.Empty);
    private readonly ListDetail? _layout;

    private SkillsPaneView(SkillsPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        _model = pane.Model;
        _selection = new RowSelection(() => _rows.Count, SelectedIndex, Select, () => _layout?.OpenDetail());
        ThemeBinding.BindBrush(this, BackgroundProperty, "color.background.surface");
        if (_model is not { } model)
        {
            Child = State("SkillsNotice", SkillsPaneViewModel.NotConnectedText);
            return;
        }

        ThemeBinding.BindLength(_detail, "space.lg", x => _detail.Spacing = x);
        var heading = ThemeVisuals.Heading("Skills");
        _count.VerticalAlignment = heading.VerticalAlignment = VerticalAlignment.Center;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Children = { heading, _count } };
        ThemeBinding.BindLength(header, "space.sm", x => header.Spacing = x);
        _layout = new ListDetail(header, _listBody, _detail) { Name = "SkillsLayout" };

        Fill();
        model.PropertyChanged += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                return;
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                Fill();
            }
            else
            {
                Dispatcher.UIThread.Post(Fill);
            }
        };
        _ = model.LoadAsync();
    }

    /// <summary>
    /// The version list for the panes region (doc 100 section 3.3): <c>j</c>/<c>k</c> select a version and load its files, <c>Enter</c>
    /// opens the detail (in the narrow layout it scrolls the detail below the list into view). The shell's panes region finds it through
    /// <see cref="ISelectableHost"/> while this pane is the shown one.
    /// </summary>
    public ISelectable Selection => _selection;

    /// <summary>True below <see cref="NarrowWidth"/>: one column, the detail below the list.</summary>
    public bool IsNarrow => _layout?.IsNarrow ?? false;

    internal static Control Create(SkillsPaneViewModel pane) => new SkillsPaneView(pane);

    private int SelectedIndex() =>
        _model?.Selected is { } s ? _rows.FindIndex(v => v.Name == s.Name && v.Digest == s.Digest) : -1;

    private void Select(int index)
    {
        if (_model is { Busy: false } model)
        {
            _ = model.SelectAsync(_rows[index]);
        }
    }

    private void Fill()
    {
        var model = _model!;
        _rows.Clear();
        _rows.AddRange(_stateOrder.SelectMany(model.InState));

        // Nothing listed: the whole pane says why (still loading, no skills yet, or a refusal) instead of an empty column.
        if (_rows.Count == 0 && model.UnregisteredFolders.Count == 0)
        {
            Child = model.ListNotice.Length > 0 ? State("ListNotice", model.ListNotice) : State("ListNotice", "Loading skills.");
            _selection.Raise();
            return;
        }

        Child = _layout;
        _count.Text = _rows.Count.ToString(CultureInfo.InvariantCulture);
        FillList(model);
        FillDetail(model);
        _selection.Raise();
    }

    private void FillList(SkillsViewModel model)
    {
        _listBody.Children.Clear();
        if (model.ListNotice.Length > 0)
        {
            _listBody.Children.Add(Padded(PaneBlocks.Notice(model.ListNotice, "ListNotice")));
        }

        foreach (var state in _stateOrder)
        {
            var versions = model.InState(state);
            if (versions.Count == 0)
            {
                continue;
            }

            var label = PaneBlocks.HeadingWithCount(StateTitle(state), versions.Count, small: true);
            label.Name = "StateHeading-" + StateName(state);
            _listBody.Children.Add(GroupLabel(label));
            foreach (var version in versions)
            {
                _listBody.Children.Add(Row(model, version));
            }
        }

        if (model.UnregisteredFolders.Count == 0)
        {
            return;
        }

        _listBody.Children.Add(GroupLabel(PaneBlocks.HeadingWithCount("Not registered yet", model.UnregisteredFolders.Count, small: true)));
        var source = new ComboBox { Name = "RegisterSource", ItemsSource = SkillsViewModel.Sources, SelectedItem = model.RegisterSource };
        AutomationProperties.SetName(source, "Who wrote the skills you register");
        source.SelectionChanged += (_, _) => model.RegisterSource = source.SelectedItem as string ?? "external";
        var writtenBy = ThemeVisuals.Muted("Written by", small: true);
        writtenBy.VerticalAlignment = VerticalAlignment.Center;
        var sourceLine = new StackPanel { Orientation = Orientation.Horizontal, Children = { writtenBy, source } };
        ThemeBinding.BindLength(sourceLine, "space.sm", x => sourceLine.Spacing = x);
        _listBody.Children.Add(Padded(sourceLine));
        foreach (var folder in model.UnregisteredFolders)
        {
            var register = ThemeVisuals.Secondary(new Button { Name = "RegisterButton-" + folder, Content = "Register", IsEnabled = !model.Busy });
            AutomationProperties.SetName(register, $"Register skills/{folder}/");
            var name = folder;
            register.Click += async (_, _) => await model.RegisterAsync(name);
            var path = PaneBlocks.MonoCaption("skills/" + folder + "/");
            path.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(register, Dock.Right);
            var line = new DockPanel { Children = { register, path } };
            ThemeBinding.BindLength(line, "layout.listrow.height", h => line.MinHeight = h);
            _listBody.Children.Add(Padded(line, vertical: false));
        }
    }

    private Button Row(SkillsViewModel model, SkillVersionInfo version)
    {
        var row = ThemeVisuals.ListRow(
            version.Name,
            version.Description ?? "No description in SKILL.md",
            PaneBlocks.Icon(StateIcon(version.State)),
            RowFacts(version));
        row.IsSelected = model.Selected is { } s && s.Name == version.Name && s.Digest == version.Digest;
        var button = PaneBlocks.RowButton(row, $"SkillRow-{version.Name}-{version.ShortDigest}", $"{version.Name}, {StateName(version.State)}");
        button.IsEnabled = !model.Busy;
        button.Click += async (_, _) =>
        {
            _layout?.OpenDetail();
            await model.SelectAsync(version);
        };
        return button;
    }

    // The right side of a list row (doc 99 section 3.8 "List"): the short digest on top, the source trust as its taint and the size
    // below, each in its own position (no joined meta string). Machine values in mono, the taint word in caption text.
    private static StackPanel RowFacts(SkillVersionInfo version)
    {
        var digest = PaneBlocks.MonoCaption(version.ShortDigest[..Math.Min(7, version.ShortDigest.Length)]);
        digest.HorizontalAlignment = HorizontalAlignment.Right;
        var trust = ThemeVisuals.Caption(TrustWord(version.Source));
        trust.Name = "RowTrust";
        var size = PaneBlocks.MonoCaption(Size(version.SizeBytes));
        size.Name = "RowSize";
        trust.VerticalAlignment = size.VerticalAlignment = VerticalAlignment.Center;
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { trust, size } };
        ThemeBinding.BindLength(line, "space.sm", x => line.Spacing = x);
        return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { digest, line } };
    }

    /// <summary>
    /// The source trust as its taint, the short word a list row shows (doc 99 section 3.8: "source trust (shown as its taint: owner,
    /// external = hard taint, agent = soft taint)").
    /// </summary>
    internal static string TrustWord(string source) => source switch
    {
        "owner" => "Owner",
        "agent" => "Soft taint",
        _ => "Hard taint",
    };

    private void FillDetail(SkillsViewModel model)
    {
        _detail.Children.Clear();
        if (model.ActionNotice.Length > 0)
        {
            _detail.Children.Add(PaneBlocks.Notice(model.ActionNotice, "ActionNotice"));
        }

        if (model.Selected is not { } version)
        {
            var hint = ThemeVisuals.EmptyState(_purposeText + " Pick one to read it, review it and choose who may load it.", "j", "move down the list");
            ((TextBlock)hint.Children[0]).Name = "DetailHint";
            _detail.Children.Add(hint);
            return;
        }

        var title = ThemeVisuals.Title(version.Name);
        title.Name = "SelectedName";
        var pill = ThemeVisuals.StatePill(PaneBlocks.Sentence(StateName(version.State)), PillFor(version.State));
        ((StackPanel)pill.Child!).Children.OfType<TextBlock>().First().Name = "SelectedState";
        title.VerticalAlignment = VerticalAlignment.Center;
        var titleLine = new WrapPanel { Orientation = Orientation.Horizontal, Children = { title, pill } };
        ThemeBinding.BindLength(titleLine, "space.md", x => titleLine.ItemSpacing = x);
        var about = version.Description is { } description ? ThemeVisuals.Body(description) : ThemeVisuals.Muted("No description in SKILL.md.");
        _detail.Children.Add(new StackPanel { Spacing = 0, Children = { titleLine, Spaced(about, "space.sm") } });
        _detail.Children.Add(Facts(version));

        var actions = Actions(model, version);
        if (actions.Children.Count > 0)
        {
            _detail.Children.Add(actions);
        }

        if (version.State == SkillVersionState.Reviewed)
        {
            var approveHint = ThemeVisuals.Muted(
                !model.CanSign
                    ? SkillsViewModel.NoSigningDeviceText
                    : model.SelectedFiles is null
                        ? "Approve turns on once the files below are shown and match the digest."
                        : "Approving asks for your fingerprint or face, then signs this exact name and digest. To decline, do nothing.");
            approveHint.Name = "ApproveHint";
            approveHint.MaxWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize);
            approveHint.HorizontalAlignment = HorizontalAlignment.Left;
            _detail.Children.Add(approveHint);
        }

        if (model.ViewNotice.Length > 0)
        {
            _detail.Children.Add(PaneBlocks.Notice(model.ViewNotice, "ViewNotice"));
        }

        if (version.State == SkillVersionState.Approved)
        {
            _detail.Children.Add(Section(Grants(model)));
        }

        if (model.SelectedFiles is { } files)
        {
            _detail.Children.Add(Section(Files(files)));
        }
    }

    private static Grid Facts(SkillVersionInfo version)
    {
        var taint = ThemeVisuals.Body(PaneBlocks.Sentence(SkillsViewModel.TaintLabel(version.Source)));
        taint.Name = "SelectedTaint";
        var digest = new SelectableTextBlock { Name = "SelectedDigest", Text = version.Digest, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(digest, "font.size.mono", x => digest.FontSize = x);
        digest.Bind(TextBlock.FontFamilyProperty, digest.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindBrush(digest, TextBlock.ForegroundProperty, "color.text.primary");
        var facts = new List<(string, Control)>
        {
            ("Source", taint),
            ("Version", digest),
            ("Size", ThemeVisuals.Mono(Size(version.SizeBytes))),
        };
        if (version.ApprovedBy is { } by)
        {
            facts.Add(("Signed by", ThemeVisuals.Mono(by.Length > 8 ? by[..8] : by)));
        }

        return PaneBlocks.Facts([.. facts]);
    }

    private static WrapPanel Actions(SkillsViewModel model, SkillVersionInfo version)
    {
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(actions, "space.sm", x => actions.ItemSpacing = actions.LineSpacing = x);
        if (version.State == SkillVersionState.Quarantined)
        {
            var review = ThemeVisuals.Primary(new Button { Name = "ReviewButton", Content = "Mark reviewed", IsEnabled = model.CanReview });
            review.Click += async (_, _) => await model.ReviewAsync();
            actions.Children.Add(review);
        }

        if (version.State == SkillVersionState.Reviewed && model.CanSign)
        {
            var approve = ThemeVisuals.Primary(new Button { Name = "ApproveButton", Content = "Approve and sign", IsEnabled = model.CanApprove });
            approve.Click += async (_, _) => await model.ApproveAsync();
            actions.Children.Add(approve);
        }

        if (version.State != SkillVersionState.Revoked)
        {
            var revoke = ThemeVisuals.Secondary(new Button { Name = "RevokeButton", Content = "Revoke", IsEnabled = model.CanRevoke });
            revoke.Classes.Add("danger");
            revoke.Click += async (_, _) => await model.RevokeAsync();
            actions.Children.Add(revoke);
        }

        return actions;
    }

    private static StackPanel Grants(SkillsViewModel model)
    {
        // Held to the reading measure, so each toggle stays near the agent it acts on in a wide pane.
        var body = new StackPanel { MaxWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize), HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBinding.BindLength(body, "space.sm", x => body.Spacing = x);
        body.Children.Add(ThemeVisuals.Heading("Who may load it"));
        body.Children.Add(ThemeVisuals.Muted("Grants are off by default. Granting posts nothing in a chat; tell the agent yourself if it should use the skill."));
        if (model.Agents.Count == 0)
        {
            var none = ThemeVisuals.Muted("No agents to list.");
            none.Name = "NoAgents";
            body.Children.Add(none);
        }

        // One line per agent: the name, then a Grant or Remove toggle (doc 99 section 3.8 "Grants") that sends PUT or DELETE
        // /skills/{name}/grants/{agentId}. The model reloads the grants after each answer and the list is rebuilt from them.
        foreach (var agent in model.Agents)
        {
            var granted = model.IsGranted(agent.Id);
            var toggle = ThemeVisuals.Secondary(new Button
            {
                Name = "Grant-" + agent.Id,
                Content = granted ? "Remove" : "Grant",
                IsEnabled = model.CanGrant,
            });
            AutomationProperties.SetName(toggle, granted ? $"Remove {agent.Name}'s grant" : $"Grant {agent.Name}");
            var id = agent.Id;
            toggle.Click += async (_, _) => await model.SetGrantAsync(id, !granted);
            var name = ThemeVisuals.Body(agent.Name);
            name.VerticalAlignment = VerticalAlignment.Center;
            var state = ThemeVisuals.Caption(granted ? "May load it" : "Not granted");
            state.Name = "GrantState-" + agent.Id;
            state.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(toggle, Dock.Right);
            var words = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, state } };
            ThemeBinding.BindLength(words, "space.md", x => words.Spacing = x);
            var line = new DockPanel { Children = { toggle, words } };
            ThemeBinding.BindLength(line, "layout.listrow.height", h => line.MinHeight = h);
            body.Children.Add(line);
        }

        return body;
    }

    private static StackPanel Files(SkillFilesView files)
    {
        var body = new StackPanel();
        ThemeBinding.BindLength(body, "space.sm", x => body.Spacing = x);
        body.Children.Add(PaneBlocks.HeadingWithCount("Files", files.Files.Count));
        var verified = ThemeVisuals.Muted("Checked on this device: they hash to the version above.");
        verified.Name = "FilesVerified";
        body.Children.Add(verified);
        foreach (var file in files.Files)
        {
            var path = ThemeVisuals.Mono(file.Path);
            var size = PaneBlocks.MonoCaption(Size(file.SizeBytes));
            var hash = PaneBlocks.MonoCaption("sha256 " + file.Sha256[..Math.Min(12, file.Sha256.Length)]);
            path.VerticalAlignment = size.VerticalAlignment = hash.VerticalAlignment = VerticalAlignment.Center;
            var head = new StackPanel { Orientation = Orientation.Horizontal, Children = { path, size, hash } };
            ThemeBinding.BindLength(head, "space.md", x => head.Spacing = x);
            var text = PaneBlocks.Sink(ThemeVisuals.Input(new TextBox
            {
                Name = "File-" + file.Path,
                Text = file.Text ?? $"Not text: {Size(file.SizeBytes)} of binary data, counted in the digest.",
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
            }));
            text.Bind(TextBlock.FontFamilyProperty, text.GetResourceObservable("Bazaar.font.family.mono"));

            // A long file scrolls inside its box, about a sheet's width tall, so the files after it stay in reach.
            ThemeBinding.BindLength(text, "layout.sheet.width", x => text.MaxHeight = x);
            ThemeBinding.BindLength(text, "font.size.mono", x => text.FontSize = x);
            AutomationProperties.SetName(text, $"Text of {file.Path}");
            body.Children.Add(Spaced(head, "space.sm"));
            body.Children.Add(text);
        }

        return body;
    }

    // A whole-pane state (not connected, loading, no skills, a refusal): the pane's heading, its purpose line, then what is the matter.
    private static StackPanel State(string name, string text)
    {
        var state = ThemeVisuals.EmptyState(_purposeText);
        var notice = ThemeVisuals.Body(text);
        notice.Name = name;
        var panel = new StackPanel { Children = { ThemeVisuals.Heading("Skills"), state, notice } };
        ThemeBinding.BindLength(panel, "space.md", x => panel.Spacing = x);
        ThemeBinding.BindLength(panel, "space.xl", x => panel.Margin = new Thickness(x));
        return panel;
    }

    // A group label in the list, lined up with the row text, a large space above the group it names.
    private static Border GroupLabel(Control label)
    {
        var border = new Border { Child = label };
        double side = 0, top = 0;
        void Pad() => border.Padding = new Thickness(side, top, side, top / 4);
        ThemeBinding.BindLength(border, "space.md", x => { side = x; Pad(); });
        ThemeBinding.BindLength(border, "space.lg", x => { top = x; Pad(); });
        return border;
    }

    private static Border Padded(Control child, bool vertical = true)
    {
        var border = new Border { Child = child };
        ThemeBinding.BindPadding(border, "space.md", vertical ? "space.sm" : "space.xs");
        return border;
    }

    // A detail section starts a medium space further down than the lines inside a section.
    private static Border Section(Control child)
    {
        var border = new Border { Child = child };
        ThemeBinding.BindLength(border, "space.sm", x => border.Padding = new Thickness(0, x, 0, 0));
        return border;
    }

    private static Border Spaced(Control child, string token)
    {
        var border = new Border { Child = child };
        ThemeBinding.BindLength(border, token, x => border.Padding = new Thickness(0, x, 0, 0));
        return border;
    }

    private static string Size(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB");

    private static string StateName(SkillVersionState state) => state.ToString().ToLowerInvariant();

    private static string StateTitle(SkillVersionState state) => state switch
    {
        SkillVersionState.Quarantined => "Quarantined",
        SkillVersionState.Reviewed => "Reviewed, waiting for approval",
        SkillVersionState.Approved => "Approved",
        _ => "Revoked",
    };

    // The state as a word plus a health colour (doc 101 section 1.1): quarantine is a hold, a reviewed version waits on the owner,
    // an approved one works, a revoked one has no effect.
    private static PillState PillFor(SkillVersionState state) => state switch
    {
        SkillVersionState.Quarantined => PillState.Frozen,
        SkillVersionState.Reviewed => PillState.Degraded,
        SkillVersionState.Approved => PillState.Healthy,
        _ => PillState.Unobserved,
    };

    private static IconKind StateIcon(SkillVersionState state) => state switch
    {
        SkillVersionState.Quarantined => IconKind.Lock,
        SkillVersionState.Reviewed => IconKind.Check,
        SkillVersionState.Approved => IconKind.Approval,
        _ => IconKind.Archive,
    };
}
