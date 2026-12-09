namespace Bazaar.Server.Agents.Turns.ToolResults;

/// <summary>
/// The advisory repeat nudge (doc 17, tool-result pipeline). When the same call (tool name and arguments) is made again right after
/// itself, the result carries a one-line reminder. It is advice only: the hard guard <c>runtime.guard.repeat_tool_call</c> (doc 06)
/// counts and trips on its own, and this type never feeds it.
/// </summary>
public sealed class RepeatNudge(int nudgeAt)
{
    /// <summary>The server-authored line appended to a repeated call's result.</summary>
    public const string Reminder = "Note: this is the same call you just made. A different approach is needed; repeating it again will be stopped.";

    private string? _last;
    private int _run;

    /// <summary>
    /// Records a call and returns the text to append to its result, or null. A different call resets the count. With
    /// <c>nudgeAt</c> of 0 the nudge is off.
    /// </summary>
    public string? Note(string toolName, string argumentsJson)
    {
        var key = string.Concat(toolName, "\0", argumentsJson);
        _run = string.Equals(key, _last, StringComparison.Ordinal) ? _run + 1 : 1;
        _last = key;
        return nudgeAt > 0 && _run >= nudgeAt ? Reminder : null;
    }
}
