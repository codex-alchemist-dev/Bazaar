using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.CompanyGrowth.Avalonia;

/// <summary>
/// The body of the Company growth pane: the hire form, the grant card when a hire waits for one, and the open-chat form. Typed fields are
/// built once and write to the model as the owner types; only the parts the model changes (notices, the grant card, the agent list) are
/// rebuilt, so a field never loses its text or focus.
/// </summary>
internal static class CompanyGrowthPaneView
{
    internal static Control Create(CompanyGrowthPaneViewModel pane)
    {
        var root = new StackPanel { Spacing = 14, Margin = new global::Avalonia.Thickness(16) };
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
        var hire = new Button { Name = "HireButton", Content = "Hire", HorizontalAlignment = HorizontalAlignment.Left };
        hire.Click += async (_, _) => await model.HireAsync();
        root.Children.Add(hire);
        var addState = new StackPanel { Spacing = 8 };
        root.Children.Add(addState);

        root.Children.Add(new Separator());
        root.Children.Add(Heading("Open a chat"));
        root.Children.Add(Field(model, "Title", "ChatTitle", nameof(CompanyGrowthViewModel.ChatTitle), () => model.ChatTitle, v => model.ChatTitle = v));
        var direct = new CheckBox { Name = "ChatDirect", Content = "Direct chat with one agent", IsChecked = model.ChatDirect };
        direct.IsCheckedChanged += (_, _) => model.ChatDirect = direct.IsChecked == true;
        root.Children.Add(direct);
        var picker = new StackPanel { Spacing = 4 };
        root.Children.Add(picker);
        root.Children.Add(Field(model, "Agent ids, one per line (when no list is shown above)", "ChatAgentIds", nameof(CompanyGrowthViewModel.AgentIdsText), () => model.AgentIdsText, v => model.AgentIdsText = v, multiline: true));
        var open = new Button { Name = "OpenChatButton", Content = "Open chat", HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += async (_, _) => await model.OpenChatAsync();
        root.Children.Add(open);
        var chatState = new StackPanel { Spacing = 8 };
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
                picker.Children.Add(new TextBlock { Text = "Agents to add", FontWeight = FontWeight.Bold });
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
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(new TextBlock { Name = "GrantTitle", Text = $"Grant tools to {card.Name} (version {card.Version})", FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "These tools need your own approval. Exact tools:" });
        body.Children.Add(new TextBlock { Name = "GrantTools", Text = string.Join(", ", card.Tools), TextWrapping = TextWrapping.Wrap });
        if (model.CanSignGrant)
        {
            var approve = new Button { Name = "ApproveGrantButton", Content = "Approve tools", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = !model.AddBusy };
            approve.Click += async (_, _) => await model.ApproveGrantAsync();
            body.Children.Add(approve);
            body.Children.Add(new TextBlock { Text = "Approving asks for your fingerprint or face. To decline, do nothing.", TextWrapping = TextWrapping.Wrap });
        }

        if (model.GrantNotice.Length > 0)
        {
            body.Children.Add(new TextBlock { Name = "GrantNotice", Text = model.GrantNotice, TextWrapping = TextWrapping.Wrap });
        }

        return new Border { BorderThickness = new global::Avalonia.Thickness(1), BorderBrush = Brushes.OrangeRed, Padding = new global::Avalonia.Thickness(8), CornerRadius = new global::Avalonia.CornerRadius(4), Child = body };
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 18, FontWeight = FontWeight.Bold };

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
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(new TextBlock { Text = label });
        field.Children.Add(box);
        return field;
    }
}
