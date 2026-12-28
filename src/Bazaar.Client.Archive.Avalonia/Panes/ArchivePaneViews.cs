using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Archive.Panes;

/// <summary>
/// The pane body of the Archive book. The pane module registers it with the pane registry. Colours, sizes and spacing come from
/// theme tokens (one theme file drives every head); a source reference is a machine value, so it is set in the mono face.
/// </summary>
internal static class ArchivePaneViews
{
    /// <summary>
    /// The book: chapter navigation on top, then the selected chapter's sentences. Each sentence carries its source as a
    /// link; a sentence without a usable source shows the explicit "missing source" link. Read-only.
    /// </summary>
    internal static StackPanel Book(ArchivePaneViewModel archive)
    {
        var body = Stack("space.md");

        // Rebuilds the body from the view model. Called once now and again after each navigation.
        void Render()
        {
            body.Children.Clear();
            if (archive.SelectedChapter is not { } chapter)
            {
                body.Children.Add(ThemeVisuals.Muted("No chapters yet."));
                return;
            }

            body.Children.Add(Navigation(archive, Render));
            var title = new TextBlock { Text = chapter.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            ThemeBinding.BindLength(title, "font.size.heading", size => title.FontSize = size);
            body.Children.Add(title);
            if (Predecessor(archive, chapter, Render) is { } predecessor)
            {
                body.Children.Add(predecessor);
            }

            if (chapter.Sentences.Count == 0)
            {
                body.Children.Add(ThemeVisuals.Muted("This chapter has no sentences."));
            }

            foreach (var sentence in chapter.Sentences)
            {
                body.Children.Add(Sentence(sentence));
            }
        }

        Render();
        return body;
    }

    /// <summary>Previous and next buttons, a line of chapter position, and the buttons that select a chapter by id.</summary>
    private static StackPanel Navigation(ArchivePaneViewModel archive, Action render)
    {
        var previous = new Button
        {
            Content = "Previous",
            IsEnabled = archive.PreviousChapter is not null,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(previous, "Previous chapter");
        previous.Click += (_, _) =>
        {
            archive.SelectPrevious();
            render();
        };

        var next = new Button
        {
            Content = "Next",
            IsEnabled = archive.NextChapter is not null,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(next, "Next chapter");
        next.Click += (_, _) =>
        {
            archive.SelectNext();
            render();
        };

        var position = archive.Chapters.Count == 0
            ? string.Empty
            : $"Chapter {archive.SelectedIndex + 1} of {archive.Chapters.Count}";
        var contents = Stack("space.xs", Orientation.Horizontal);
        contents.Children.Add(previous);
        contents.Children.Add(next);

        var stack = Stack("space.sm");
        stack.Children.Add(contents);
        stack.Children.Add(ThemeVisuals.Muted(position, small: true));
        foreach (var chapter in archive.Chapters)
        {
            var id = chapter.Id;
            var select = new Button
            {
                Content = chapter.Title,
                IsEnabled = !ReferenceEquals(chapter, archive.SelectedChapter),
                HorizontalAlignment = HorizontalAlignment.Left,
                Tag = id,
            };
            AutomationProperties.SetName(select, $"Open chapter {chapter.Title}");
            select.Click += (_, _) =>
            {
                archive.SelectChapter(id);
                render();
            };
            stack.Children.Add(select);
        }

        return stack;
    }

    /// <summary>The predecessor line of a regenerated chapter: a link to the predecessor when it is in this book, else its id.</summary>
    private static Control? Predecessor(ArchivePaneViewModel archive, ArchiveChapterRow chapter, Action render)
    {
        if (chapter.PredecessorId is not { } predecessorId)
        {
            return null;
        }

        if (archive.PredecessorChapter is null)
        {
            return ThemeVisuals.Muted($"Regenerates chapter {predecessorId} (not in this book).");
        }

        var link = new HyperlinkButton { Content = $"Regenerates {archive.PredecessorChapter.Title}", Tag = predecessorId };
        AutomationProperties.SetName(link, $"Open predecessor chapter {archive.PredecessorChapter.Title}");
        link.Click += (_, _) =>
        {
            archive.SelectChapter(predecessorId);
            render();
        };
        return link;
    }

    /// <summary>One sentence with its source link. A missing source is shown as an explicit link, never as a blank.</summary>
    private static StackPanel Sentence(ArchiveSentenceRow sentence)
    {
        var source = new HyperlinkButton
        {
            Content = sentence.SourceLabel,
            Tag = sentence.SourceRef,
        };
        ThemeBinding.BindLength(source, "font.size.caption", size => source.FontSize = size);
        AutomationProperties.SetName(source, sentence.IsMissingSource ? "Missing source" : $"Source {sentence.SourceRef}");
        if (sentence.IsMissingSource)
        {
            ThemeBinding.BindBrush(source, TemplatedControl.ForegroundProperty, "color.text.secondary");
        }
        else
        {
            source.Bind(TemplatedControl.FontFamilyProperty, source.GetResourceObservable("Bazaar.font.family.mono"));
        }

        var stack = Stack("space.xs");
        stack.Children.Add(new TextBlock { Text = sentence.Text, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(source);
        return stack;
    }

    private static StackPanel Stack(string spacingToken, Orientation orientation = Orientation.Vertical)
    {
        var stack = new StackPanel { Orientation = orientation };
        ThemeBinding.BindLength(stack, spacingToken, space => stack.Spacing = space);
        return stack;
    }
}
