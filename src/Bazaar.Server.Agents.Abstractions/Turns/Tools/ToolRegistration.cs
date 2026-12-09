namespace Bazaar.Server.Agents.Turns.Tools;

/// <summary>
/// One tool offered to agents, under the exact name a model calls it by. Components register one of these per tool. The host
/// collects them into the <see cref="ToolRegistry"/> that <see cref="AgentTurnsComponent"/> provides, so a component never needs
/// the registry itself and a tool is offered only when its component registered it (doc 06, Tool dispatch). A tool a model
/// should see also needs a <c>ModelToolDefinition</c> with the same name, which <see cref="ToolCatalogue"/> collects.
/// </summary>
/// <param name="Name">The exact name a model calls the tool by.</param>
/// <param name="Tool">The tool body.</param>
/// <param name="ConcurrencySafe">
/// A scheduling hint (doc 17, tool-result pipeline): the tool only reads, so adjacent calls to concurrency-safe tools in one model step
/// may run in parallel. Default false. Only a read-only tool may set it. Policy, taint and approval checks still run per call.
/// </param>
public sealed record ToolRegistration(string Name, ITool Tool, bool ConcurrencySafe)
{
    /// <summary>A registration that is not concurrency-safe: the tool runs alone, in call order. Kept so existing callers compile and link unchanged.</summary>
    public ToolRegistration(string name, ITool tool)
        : this(name, tool, false)
    {
    }
}
