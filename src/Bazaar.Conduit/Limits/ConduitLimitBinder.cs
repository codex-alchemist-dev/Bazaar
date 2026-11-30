using Bazaar.Conduit.Settings;
using Cdax.Conduit;
using Cdax.Conduit.Security;

namespace Bazaar.Conduit.Limits;

/// <summary>
/// Turns the <c>conduit.lockout.*</c> and <c>conduit.rate.*</c> settings into the module's policies (doc 49 section 5). The setting validators
/// already refuse a value past the floor on write, so a stored value past it means the store was edited around the validators. Reads fail
/// closed: such a value is pulled back to the floor by the module's <c>Clamped()</c>, never used as stored, and the result is reported in
/// <see cref="ConduitBoundLimits.FloorViolations"/> so the caller can log and audit it.
/// </summary>
public static class ConduitLimitBinder
{
    /// <summary>Reads every limit key from <paramref name="settings"/> and returns policies that are valid and within the floor.</summary>
    public static ConduitBoundLimits Bind(IConduitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var violations = new List<string>();

        var rate = ConduitRateLimitPolicy.Shipped;
        foreach (var route in ConduitSettings.RateRoutes)
        {
            var limit = settings.Read(route.Limit.Name, route.Limit.Default);
            var window = settings.Read(route.Window.Name, route.Window.Default);
            if (ConduitSettings.CheckRateFloor(route, limit, window) is { } problem)
            {
                violations.Add(problem);
            }

            rate = rate.With(RouteClass(route.Route), new ConduitRateLimit(limit, TimeSpan.FromSeconds(window)));
        }

        var lockout = new ConduitLockoutPolicy
        {
            Threshold = settings.Read(ConduitSettings.LockoutThreshold.Name, ConduitSettings.LockoutThreshold.Default),
            Window = TimeSpan.FromSeconds(settings.Read(ConduitSettings.LockoutWindow.Name, ConduitSettings.LockoutWindow.Default)),
            BaseLockout = TimeSpan.FromSeconds(settings.Read(ConduitSettings.LockoutBase.Name, ConduitSettings.LockoutBase.Default)),
            Cap = TimeSpan.FromSeconds(settings.Read(ConduitSettings.LockoutCap.Name, ConduitSettings.LockoutCap.Default)),
        };

        violations.AddRange(rate.Validate());
        violations.AddRange(rate.ValidateAgainstFloor());
        violations.AddRange(lockout.Validate());
        violations.AddRange(lockout.ValidateAgainstFloor());

        return new ConduitBoundLimits(rate.Clamped(), lockout.Clamped(), violations.Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>Maps the route name used in the setting keys to the module's route class.</summary>
    public static ConduitRouteClass RouteClass(string route) => route switch
    {
        "sign-in" => ConduitRouteClass.SignIn,
        "read" => ConduitRouteClass.Read,
        "write" => ConduitRouteClass.Write,
        "webhook-ingress" => ConduitRouteClass.WebhookIngress,
        "streaming" => ConduitRouteClass.Streaming,
        "file-upload" => ConduitRouteClass.FileUpload,
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown route class."),
    };
}

/// <summary>Policies bound from settings.</summary>
/// <param name="Rate">Rate-limit policy, valid and within the floor.</param>
/// <param name="Lockout">Lockout policy, valid and within the floor.</param>
/// <param name="FloorViolations">Problems found in the stored values before they were pulled back to the floor. Empty when the settings were clean.</param>
public sealed record ConduitBoundLimits(ConduitRateLimitPolicy Rate, ConduitLockoutPolicy Lockout, IReadOnlyList<string> FloorViolations);

/// <summary>Reads every key from the supplied defaults. Used when the host registers no <see cref="IConduitSettings"/>, so the shipped policy applies.</summary>
public sealed class DefaultConduitSettings : IConduitSettings
{
    /// <inheritdoc />
    public T Read<T>(string key, T defaultValue) => defaultValue;
}
