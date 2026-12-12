using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.Skills.Avalonia;

/// <summary>
/// The body of the Skills pane: on the left the versions grouped by state and the Vault folders not yet registered; on the right the selected
/// version with its digest, taint label, actions, files and, once approved, the grant list. Skill text is shown in read-only boxes, never rendered
/// as markup or links. The whole body is rebuilt when the model changes state; there are no typed fields to lose.
/// </summary>
internal static class SkillsPaneView
{
    /// <summary>Below this width the pane shows one column.</summary>
    internal const double WideLayoutMinWidth = 820;

    private static readonly FontFamily _mono = new("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");

    internal static Control Create(SkillsPaneViewModel pane)
    {
        if (pane.Model is not { } model)
        {
            return new StackPanel
            {
                Margin = new Thickness(16),
                Children = { new TextBlock { Name = "SkillsNotice", Text = SkillsPaneViewModel.NotConnectedText, TextWrapping = TextWrapping.Wrap } },
            };
        }

        var list = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
        var detail = new StackPanel { Spacing = 10, Margin = new Thickness(16) };

        // Wide: list and detail side by side, each scrolling on its own. Narrow (a pane beside the chat): one column, the detail below the list.
        var left = new ScrollViewer();
        var right = new ScrollViewer();
        Grid.SetColumn(right, 1);
        var divider = new Border { BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Brushes.Gray, Opacity = 0.4, IsHitTestVisible = false };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*"), Children = { left, divider, right } };
        var column = new StackPanel();
        var narrow = new ScrollViewer { Content = column };
        var host = new Border { Name = "SkillsLayout" };
        bool? wide = null;
        void Arrange(double width)
        {
            var nowWide = width <= 0 || width >= WideLayoutMinWidth;
            if (wide == nowWide)
            {
                return;
            }

            wide = nowWide;
            left.Content = null;
            right.Content = null;
            column.Children.Clear();
            if (nowWide)
            {
                left.Content = list;
                right.Content = detail;
                host.Child = grid;
            }
            else
            {
                column.Children.Add(list);
                column.Children.Add(new Separator { Margin = new Thickness(16, 0) });
                column.Children.Add(detail);
                host.Child = narrow;
            }
        }

        Arrange(0);
        host.SizeChanged += (_, e) => Arrange(e.NewSize.Width);

        SkillVersionInfo? shown = null;
        void Fill()
        {
            FillList(list, model);
            FillDetail(detail, model);

            // In one column the detail sits below the list, so a new selection scrolls it into view.
            if (wide == false && model.Selected is { } selected && selected != shown)
            {
                Dispatcher.UIThread.Post(() => detail.BringIntoView(), DispatcherPriority.Background);
            }

            shown = model.Selected;
        }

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
        return host;
    }

    private static void FillList(StackPanel list, SkillsViewModel model)
    {
        list.Children.Clear();
        list.Children.Add(new TextBlock { Text = "Skills", FontSize = 20, FontWeight = FontWeight.Bold });
        list.Children.Add(new TextBlock
        {
            Text = "A skill is text an agent may load. It runs nothing and grants no tool. Only approved skills with a grant reach an agent.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });
        if (model.ListNotice.Length > 0)
        {
            list.Children.Add(new TextBlock { Name = "ListNotice", Text = model.ListNotice, TextWrapping = TextWrapping.Wrap });
        }

        foreach (var state in new[] { SkillVersionState.Quarantined, SkillVersionState.Reviewed, SkillVersionState.Approved, SkillVersionState.Revoked })
        {
            var versions = model.InState(state);
            list.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = StateBrush(state), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Name = "StateHeading-" + StateName(state), Text = $"{StateTitle(state)} ({versions.Count})", FontWeight = FontWeight.SemiBold },
                },
            });
            foreach (var version in versions)
            {
                var selected = model.Selected is { } s && s.Name == version.Name && s.Digest == version.Digest;
                var row = new Button
                {
                    Name = $"SkillRow-{version.Name}-{version.ShortDigest}",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    IsEnabled = !model.Busy,
                    BorderThickness = new Thickness(selected ? 2 : 0),
                    BorderBrush = StateBrush(state),
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = version.Name, FontWeight = FontWeight.SemiBold },
                            new TextBlock { Text = $"{version.ShortDigest} · {version.Source} · {Size(version.SizeBytes)}", FontFamily = _mono, FontSize = 11, Opacity = 0.75 },
                            new TextBlock { Text = version.Description ?? "(no description)", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                        },
                    },
                };
                var v = version;
                row.Click += async (_, _) => await model.SelectAsync(v);
                list.Children.Add(row);
            }
        }

        list.Children.Add(new Separator { Margin = new Thickness(0, 8) });
        list.Children.Add(new TextBlock { Text = $"Not registered in the Vault ({model.UnregisteredFolders.Count})", FontWeight = FontWeight.SemiBold });
        if (model.UnregisteredFolders.Count > 0)
        {
            var source = new ComboBox { Name = "RegisterSource", ItemsSource = SkillsViewModel.Sources, SelectedItem = model.RegisterSource, MinWidth = 140 };
            source.SelectionChanged += (_, _) => model.RegisterSource = source.SelectedItem as string ?? "external";
            list.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new TextBlock { Text = "Written by", VerticalAlignment = VerticalAlignment.Center }, source },
            });
            foreach (var folder in model.UnregisteredFolders)
            {
                var register = new Button { Name = "RegisterButton-" + folder, Content = "Register", IsEnabled = !model.Busy };
                var name = folder;
                register.Click += async (_, _) => await model.RegisterAsync(name);
                list.Children.Add(new DockPanel
                {
                    LastChildFill = true,
                    Children = { Docked(register, Dock.Right), new TextBlock { Text = "skills/" + folder + "/", FontFamily = _mono, VerticalAlignment = VerticalAlignment.Center } },
                });
            }
        }
    }

    private static void FillDetail(StackPanel detail, SkillsViewModel model)
    {
        detail.Children.Clear();
        if (model.ActionNotice.Length > 0)
        {
            detail.Children.Add(Callout(new TextBlock { Name = "ActionNotice", Text = model.ActionNotice, TextWrapping = TextWrapping.Wrap }, Brushes.SteelBlue));
        }

        if (model.Selected is not { } version)
        {
            detail.Children.Add(new TextBlock { Name = "DetailHint", Text = "Pick a skill to read it.", Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
            return;
        }

        detail.Children.Add(new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            Children =
            {
                new TextBlock { Name = "SelectedName", Text = version.Name, FontSize = 20, FontWeight = FontWeight.Bold },
                new Border
                {
                    Background = StateBrush(version.State),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Name = "SelectedState", Text = StateName(version.State), Foreground = Brushes.White, FontSize = 12 },
                },
            },
        });
        detail.Children.Add(new SelectableTextBlock { Name = "SelectedDigest", Text = "Digest " + version.Digest, FontFamily = _mono, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        detail.Children.Add(new TextBlock { Name = "SelectedTaint", Text = $"Source: {SkillsViewModel.TaintLabel(version.Source)} · {Size(version.SizeBytes)}" + (version.ApprovedBy is { } by ? $" · signed by {(by.Length > 8 ? by[..8] : by)}" : ""), TextWrapping = TextWrapping.Wrap });

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        if (version.State == SkillVersionState.Quarantined)
        {
            var review = new Button { Name = "ReviewButton", Content = "Mark reviewed", IsEnabled = model.CanReview };
            review.Click += async (_, _) => await model.ReviewAsync();
            actions.Children.Add(review);
        }

        if (version.State == SkillVersionState.Reviewed && model.CanSign)
        {
            var approve = new Button { Name = "ApproveButton", Content = "Approve (signs on this device)", IsEnabled = model.CanApprove, Background = Brushes.SeaGreen, Foreground = Brushes.White };
            approve.Click += async (_, _) => await model.ApproveAsync();
            actions.Children.Add(approve);
        }

        if (version.State != SkillVersionState.Revoked)
        {
            var revoke = new Button { Name = "RevokeButton", Content = "Revoke", IsEnabled = model.CanRevoke };
            revoke.Click += async (_, _) => await model.RevokeAsync();
            actions.Children.Add(revoke);
        }

        if (actions.Children.Count > 0)
        {
            detail.Children.Add(actions);
        }

        if (version.State == SkillVersionState.Reviewed)
        {
            detail.Children.Add(new TextBlock
            {
                Name = "ApproveHint",
                Text = !model.CanSign
                    ? SkillsViewModel.NoSigningDeviceText
                    : model.SelectedFiles is null
                        ? "Approve turns on once the files below are shown and match the digest."
                        : "Approving asks for your fingerprint or face, then signs this exact name and digest. To decline, do nothing.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8,
            });
        }

        if (version.State == SkillVersionState.Approved)
        {
            detail.Children.Add(Grants(model, version));
        }

        if (model.ViewNotice.Length > 0)
        {
            detail.Children.Add(Callout(new TextBlock { Name = "ViewNotice", Text = model.ViewNotice, TextWrapping = TextWrapping.Wrap }, Brushes.DarkOrange));
        }

        if (model.SelectedFiles is { } files)
        {
            detail.Children.Add(new TextBlock { Name = "FilesVerified", Text = $"{files.Files.Count} file(s). Checked on this device: they hash to the digest above.", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
            foreach (var file in files.Files)
            {
                detail.Children.Add(new TextBlock { Text = $"{file.Path} · {Size(file.SizeBytes)} · sha256 {file.Sha256[..12]}", FontFamily = _mono, FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                detail.Children.Add(new TextBox
                {
                    Name = "File-" + file.Path,
                    Text = file.Text ?? $"(not text: {Size(file.SizeBytes)} of binary data, counted in the digest)",
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = _mono,
                    FontSize = 12,
                    MaxHeight = 420,
                });
            }
        }
    }

    private static Border Grants(SkillsViewModel model, SkillVersionInfo version)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock { Text = "Who may load it", FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = "Grants are off by default. Granting posts nothing in a chat; tell the agent yourself if it should use the skill.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });
        if (model.Agents.Count == 0)
        {
            body.Children.Add(new TextBlock { Name = "NoAgents", Text = "No agents to list.", Opacity = 0.75 });
        }

        foreach (var agent in model.Agents)
        {
            var granted = model.IsGranted(agent.Id);
            var box = new CheckBox { Name = "Grant-" + agent.Id, Content = agent.Name, IsChecked = granted, IsEnabled = model.CanGrant };
            var id = agent.Id;
            box.IsCheckedChanged += async (_, _) =>
            {
                if ((box.IsChecked == true) != granted)
                {
                    await model.SetGrantAsync(id, box.IsChecked == true);
                }
            };
            body.Children.Add(box);
        }

        return Callout(body, StateBrush(version.State));
    }

    private static Border Callout(Control child, IBrush accent) => new()
    {
        BorderThickness = new Thickness(3, 0, 0, 0),
        BorderBrush = accent,
        Padding = new Thickness(10, 6),
        Child = child,
    };

    private static Control Docked(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    private static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.#} KB";

    private static string StateName(SkillVersionState state) => state.ToString().ToLowerInvariant();

    private static string StateTitle(SkillVersionState state) => state switch
    {
        SkillVersionState.Quarantined => "Quarantined",
        SkillVersionState.Reviewed => "Reviewed, waiting for approval",
        SkillVersionState.Approved => "Approved",
        _ => "Revoked",
    };

    private static IBrush StateBrush(SkillVersionState state) => state switch
    {
        SkillVersionState.Quarantined => Brushes.DarkOrange,
        SkillVersionState.Reviewed => Brushes.SteelBlue,
        SkillVersionState.Approved => Brushes.SeaGreen,
        _ => Brushes.Gray,
    };
}
