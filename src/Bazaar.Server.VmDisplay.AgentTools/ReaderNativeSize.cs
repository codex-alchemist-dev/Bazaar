using Bazaar.Server.VmDisplay.Abstractions;

namespace Bazaar.Server.VmDisplay.AgentTools;

/// <summary>Adapts the display module's <see cref="IDisplayNativeSizeReader"/> to the tools' <see cref="IDisplayNativeSize"/> port.</summary>
internal sealed class ReaderNativeSize(IDisplayNativeSizeReader reader) : IDisplayNativeSize
{
    public (int Width, int Height)? TryGet(DisplayTarget target) => reader.TryGetNativeSize(target);
}
