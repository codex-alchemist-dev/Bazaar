using Bazaar.Server.WebAdmin;
using Cdax.Status;

namespace Bazaar.StatusTui;

/// <summary>Draws the status view as plain text. The drawing is Cdax.Status's <see cref="StatusText"/>; this adapts Bazaar's admin view to it.</summary>
internal static class StatusScreen
{
    public static string Render(AdminStatusView v) =>
        StatusText.Render(
            new StatusView(v.DisplayName, v.Version, v.Codename, v.StartedAt, v.UptimeSeconds, v.ProviderLines, v.Queues, v.Health),
            "Providers and host");
}
