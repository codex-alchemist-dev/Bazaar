using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Constellation.Rendering;

/// <summary>
/// A renderer that draws with a camera owned by the caller. The camera maps graph units to device pixels; the renderer reads
/// it at each draw, so the caller changes the same instance and then calls <see cref="CameraChanged"/> to redraw.
/// Null removes the camera, and the renderer goes back to fitting the nodes itself.
/// </summary>
public interface IConstellationCameraTarget
{
    /// <summary>Sets the camera the renderer draws with. The renderer reads the instance; it does not copy it.</summary>
    void SetCamera(Camera2D? camera);

    /// <summary>Tells the renderer the camera changed, so the next draw shows it.</summary>
    void CameraChanged();
}
