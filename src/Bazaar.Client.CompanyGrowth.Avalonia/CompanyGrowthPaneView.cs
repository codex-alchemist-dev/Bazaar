using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.CompanyGrowth.Avalonia;

/// <summary>
/// The body of the Company growth pane: the hire form, the grant card when a hire waits for one, and the open-chat form. Typed fields are
/// built once and write to the model as the owner types; only the parts the model changes (notices, the grant card, the agent list) are
/// rebuilt, so a field never loses its text or focus. Colours, sizes and spacing come from theme tokens (doc 101 section 1.1); each form
/// has one primary button, and the grant card is a raised card with a strong edge so it reads as waiting on the owner.
/// </summary>
internal static class CompanyGrowthPaneView
{
    internal static Control Create(CompanyGrowthPaneViewModel pane)
    {
        var root = Stack("space.md");
        ThemeBinding.BindLength(root, "space.lg", margin => root.Margin = new global::Avalonia.Thickness(margin));
        if (pane.Model is not { } model)
        {
            root.Children.Add(new TextBlock { Name = "GrowthNotice", Text = CompanyGrowthPaneViewModel.NotConnectedText, TextWrapping = TextWrapping.Wrap });
            return root;
        }

        root.Children.Add(Heading("Hire an agent"));
        root.Children.Add(Field(model, "Name", "AgentName", nameof(CompanyGrowthViewModel.Name), () => model.Name, v => model.Name = v));
        root.Children.Add(Field(model, "Prompt (what the agent is and how it works)", "AgentPrompt", nameof(CompanyGrowthViewModel.Prompt), () => model.Prompt, v => model.Prompt = v, multiline: true));
        root.Children.Add(Field(model, "Role (optional)", "AgentRole", nameof(CompanyGrowthViewModel.Role), () => model.Role, v => model.Role = v));
        root.Children.Add(Field(model, "Tools it asks for, one per line (optional; each needs your approval)", "AgentTools", nameof(CompanyGrowthViewModel.ToolsText), () => model.ToolsText, v => model.ToolsText = v, multiline: true));
        root.Children.Add(Field(model, "Models, one per line (blank takes the default route)", "AgentModels", nameof(CompanyGrowthViewModel.ModelsText), () => model.ModelsText, v => model.ModelsText = v, multiline: true));
        var hire = new Button { Name = "HireButton", Content = "Hire", HorizontalAlignment = HorizontalAlignment.Left, Classes = { "primary" } };
        hire.Click += async (_, _) => await model.HireAsync();
        root.Children.Add(hire);
        var addState = Stack("space.sm");
        root.Children.Add(addState);

        root.Children.Add(new Separator());
        root.Children.Add(Heading("Open a chat"));
        root.Children.Add(Field(model, "Title", "ChatTitle", nameof(CompanyGrowthViewModel.ChatTitle), () => model.ChatTitle, v => model.ChatTitle = v));
        var direct = new CheckBox { Name = "ChatDirect", Content = "Direct chat with one agent", IsChecked = model.ChatDirect };
        direct.IsCheckedChanged += (_, _) => model.ChatDirect = direct.IsChecked == true;
        root.Children.Add(direct);
        var picker = Stack("space.xs");
        root.Children.Add(picker);
        root.Children.Add(Field(model, "Agent ids, one per line (when no list is shown above)", "ChatAgentIds", nameof(CompanyGrowthViewModel.AgentIdsText), () => model.AgentIdsText, v => model.AgentIdsText = v, multiline: true));
        var open = new Button { Name = "OpenChatButton", Content = "Open chat", HorizontalAlignment = HorizontalAlignment.Left, Classes = { "primary" } };
        open.Click += async (_, _) => await model.OpenChatAsync();
        root.Children.Add(open);
        var chatState = Stack("space.sm");
        root.Children.Add(chatState);

        void Fill()
        {
            addState.Children.Clear();
            if (model.AddNotice.Length > 0)
            {
                addState.Children.Add(new TextBlock { Name = "AddNotice", Text = model.AddNotice, TextWrapping = TextWrapping.Wrap });
            }

            if (model.GrantCard is { } card)
            {
                addState.Children.Add(GrantCard(model, card));
            }

            hire.IsEnabled = !model.AddBusy;

            picker.Children.Clear();
            if (model.Choices.Count > 0)
            {
                picker.Children.Add(ThemeVisuals.Label("Agents to add"));
                foreach (var choice in model.Choices)
                {
                    var box = new CheckBox { Name = "Pick-" + choice.Id, Content = choice.Name, IsChecked = model.IsSelected(choice.Id) };
                    var id = choice.Id;
                    box.IsCheckedChanged += (_, _) => model.SetSelected(id, box.IsChecked == true);
                    picker.Children.Add(box);
                }
            }

            open.IsEnabled = !model.ChatBusy;
            chatState.Children.Clear();
            if (model.ChatNotice.Length > 0)
            {
                chatState.Children.Add(new TextBlock { Name = "ChatNotice", Text = model.ChatNotice, TextWrapping = TextWrapping.Wrap });
            }
        }

        Fill();
        model.PropertyChanged += (_, e) =>
        {
            // A typed field raises its own name; only the model's whole-state change rebuilds the parts below the buttons.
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
        _ = model.LoadAgentsAsync();
        return new ScrollViewer { Content = root };
    }

    private static Border GrantCard(CompanyGrowthViewModel model, Bazaar.Client.TalentPool.ToolGrantCard card)
    {
        var body = Stack("space.sm");
        body.Children.Add(new TextBlock { Name = "GrantTitle", Text = $"Grant tools to {card.Name} (version {card.Version})", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "These tools need your own approval. Exact tools:" });
        // Tool names are machine values, so they are set in the mono face.
        var tools = new TextBlock { Name = "GrantTools", Text = string.Join(", ", card.Tools), TextWrapping = TextWrapping.Wrap };
        tools.Bind(TextBlock.FontFamilyProperty, tools.GetResourceObservable("Bazaar.font.family.mono"));
        body.Children.Add(tools);
        if (model.CanSignGrant)
        {
            var approve = new Button { Name = "ApproveGrantButton", Content = "Approve tools", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = !model.AddBusy, Classes = { "primary" } };
            approve.Click += async (_, _) => await model.ApproveGrantAsync();
            body.Children.Add(approve);
            body.Children.Add(ThemeVisuals.Muted("Approving asks for your fingerprint or face. To decline, do nothing.", small: true));
        }

        if (model.GrantNotice.Length > 0)
        {
            body.Children.Add(new TextBlock { Name = "GrantNotice", Text = model.GrantNotice, TextWrapping = TextWrapping.Wrap });
        }

        var border = new Border { BorderThickness = new global::Avalonia.Thickness(1), Child = body };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.strong");
        ThemeBinding.BindRadius(border, "radius.md");
        ThemeBinding.BindLength(border, "space.md", pad => border.Padding = new global::Avalonia.Thickness(pad));
        return border;
    }

    private static TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(heading, "font.size.heading", size => heading.FontSize = size);
        return heading;
    }

    private static StackPanel Stack(string spacingToken)
    {
        var stack = new StackPanel();
        ThemeBinding.BindLength(stack, spacingToken, space => stack.Spacing = space);
        return stack;
    }

    private static StackPanel Field(CompanyGrowthViewModel model, string label, string name, string property, Func<string> get, Action<string> set, bool multiline = false)
    {
        var box = new TextBox { Name = name, Text = get(), AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 60 : 0 };
        box.TextChanged += (_, _) => set(box.Text ?? "");

        // The model clears a form after it succeeds; the box follows it.
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property)
            {
                return;
            }

            void Sync()
            {
                if ((box.Text ?? "") != get())
                {
                    box.Text = get();
                }
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                Sync();
            }
            else
            {
                Dispatcher.UIThread.Post(Sync);
            }
        };
        var field = Stack("space.xs");
        field.Children.Add(ThemeVisuals.Label(label));
        field.Children.Add(ThemeVisuals.Input(box));
        return field;
    }
}
