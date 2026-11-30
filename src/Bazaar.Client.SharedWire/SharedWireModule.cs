using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Modules;

namespace Bazaar.Client.SharedWire;

/// <summary>
/// The client module for the shared wire socket (<see cref="SharedWireClient"/>). It registers no pane and no command: it exists so the
/// head's module host checks it like every other first-party module (doc 41 section 8, doc 41b section 2c). The head creates the socket.
/// </summary>
public sealed class SharedWireModule : IClientModule
{
    /// <summary>The module id, also its manifest id.</summary>
    public const string ModuleId = "bazaar.shared-wire";

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(SharedWireModule), ModuleId, [], ["network:host"]);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
    }
}
