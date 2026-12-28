using Bazaar.Client.Calcinato.Panes;

namespace Bazaar.Client.Calcinato.Avalonia.Tests;

/// <summary>The terminal status line names the mode in sentence case, not all caps (doc 101 section 1.1).</summary>
public class TerminalStatusTextTests
{
    [Theory]
    [InlineData("NORMAL", "Normal")]
    [InlineData("INSERT", "Insert")]
    [InlineData("V-LINE", "V-line")]
    [InlineData("", "")]
    public void Mode_names_read_in_sentence_case(string modeName, string label)
    {
        Assert.Equal(label, TerminalControl.ModeLabel(modeName));
    }

    [Fact]
    public void Status_text_joins_the_mode_label_status_and_markers()
    {
        var snap = TerminalPaneSnapshot.Empty with { ModeName = "NORMAL", StatusLine = "bash", IsReplaying = true, IsReadOnly = true };
        Assert.Equal(" Normal | bash [replay] [read-only]", TerminalControl.StatusText(snap));
    }
}
