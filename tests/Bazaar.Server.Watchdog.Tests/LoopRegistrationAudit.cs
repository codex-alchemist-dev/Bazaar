using System.Reflection;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>
/// The "every loop registers a descriptor" rule (doc 75 section 9): Resibo's recorded gap was that nobody called Kick. A test hands
/// this the types of a component's assembly and the service ids that component registers; every hosted background loop (a type that
/// implements <c>Microsoft.Extensions.Hosting.IHostedService</c>) must carry <see cref="WatchedLoopAttribute"/> naming a registered
/// service, or be listed as exempt with a reason. Reflection by interface name, so this project and the audited ones need no
/// shared hosting reference.
/// </summary>
internal static class LoopRegistrationAudit
{
    private const string _hostedServiceInterface = "Microsoft.Extensions.Hosting.IHostedService";

    /// <summary>Loops that are not watched, with a written reason each. An exemption is visible in review.</summary>
    internal static IReadOnlyList<string> Violations(
        IEnumerable<Type> types,
        IReadOnlySet<string> registeredServiceIds,
        IReadOnlyDictionary<Type, string>? exempt = null)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(registeredServiceIds);
        var problems = new List<string>();
        foreach (var type in types.Where(IsLoop))
        {
            if (exempt is not null && exempt.TryGetValue(type, out var reason) && reason.Length > 0)
            {
                continue;
            }

            var attribute = type.GetCustomAttribute<WatchedLoopAttribute>();
            if (attribute is null)
            {
                problems.Add($"{type.FullName} is a background loop with no [WatchedLoop]; it must register a descriptor and kick.");
            }
            else if (!registeredServiceIds.Contains(attribute.ServiceId))
            {
                problems.Add($"{type.FullName} names service '{attribute.ServiceId}', which no descriptor registers.");
            }
        }

        return problems;
    }

    private static bool IsLoop(Type type) =>
        type is { IsClass: true, IsAbstract: false }
        && type.GetInterfaces().Any(i => string.Equals(i.FullName, _hostedServiceInterface, StringComparison.Ordinal));
}
