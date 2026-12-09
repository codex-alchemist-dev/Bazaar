using System.Text.Json;
using Bazaar.Server.Browser.Abstractions;
using Bazaar.Server.OriginSets;
using Bazaar.Server.ToolHooks;
using Bazaar.Server.VmDisplay.Abstractions;
using Bazaar.Server.VmDisplay.Gate;

namespace Bazaar.Server.VmDisplay.AgentTools;

/// <summary>
/// Tells the origin-set hook (doc 59 section 5) which <c>screen.capture</c> and <c>screen.input</c> calls are browser actions: a capture whose
/// target is the browser hands page pixels to the model (a read), and input into the browser sends data to the page (a write). The session is the
/// agent's own browser session, resolved by the server from its display targets; the profile class comes from the display gate's classifier;
/// the host comes from the browser (<see cref="IBrowserPageHostSource"/>). The <c>target</c> argument only picks the agent's own display, as the
/// tools themselves do, and no host is ever taken from arguments or page text. When the host or the profile cannot be read the stricter value
/// is used (<see cref="BrowserHosts.Unknown"/>, an anonymous profile). A VM display is not a browser session and is not classified.
/// </summary>
public sealed class ScreenBrowserToolClassifier(
    IAgentDisplayTargets targets,
    IBrowserSessionClassifier? profiles = null,
    IBrowserPageHostSource? hosts = null) : IBrowserToolClassifier
{
    /// <inheritdoc />
    public async ValueTask<BrowserAction?> ClassifyAsync(HookCallContext context, string? resultJson, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        BrowserActionKind kind;
        if (context.Tool == ScreenCaptureTool.ToolName)
        {
            kind = BrowserActionKind.Read;
            if (resultJson is not null && !Succeeded(resultJson))
            {
                // A refused or failed capture handed nothing to the model.
                return null;
            }
        }
        else if (context.Tool == ScreenInputTool.ToolName)
        {
            kind = BrowserActionKind.Write;
        }
        else
        {
            return null;
        }

        if (context.Arguments.ValueKind != JsonValueKind.Object
            || !context.Arguments.TryGetProperty("target", out var target)
            || target.ValueKind != JsonValueKind.String
            || target.GetString() != "browser"
            || !Guid.TryParse(context.AgentId, out var agentId))
        {
            return null;
        }

        var display = await targets.ResolveAsync(agentId, AgentDisplayKind.Browser, cancellationToken).ConfigureAwait(false);
        if (display is not { BrowserSessionId: { Length: > 0 } session })
        {
            // No browser session: the tool refuses the call itself, and nothing reached the page or the model.
            return null;
        }

        var profile = BrowserProfileClass.Anonymous;
        if (profiles is not null)
        {
            try
            {
                var cls = await profiles.ClassifyAsync(display, cancellationToken).ConfigureAwait(false);
                profile = cls == BrowserSessionClass.Account ? BrowserProfileClass.Account : BrowserProfileClass.Anonymous;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Cannot tell: treat it as anonymous, which refuses where an account profile would only ask.
            }
        }

        string? host = null;
        if (hosts is not null)
        {
            try
            {
                host = await hosts.GetHostAsync(session, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Falls back to the unknown host below.
            }
        }

        return new BrowserAction(session, kind, string.IsNullOrWhiteSpace(host) ? BrowserHosts.Unknown : host, profile);
    }

    private static bool Succeeded(string resultJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(resultJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
