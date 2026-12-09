using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.Playtest.Abstractions;

namespace Bazaar.Server.Playtest.Host;

/// <summary>
/// Tier A headless host (doc 26 section 7): runs the scenario script inside the sandbox guest and parses its state dump. It runs nothing on
/// the server. <see cref="RequiredProfile"/> is what the guest provider is attested to be, so the runner refuses to start on a provider that
/// cannot promise no secrets and egress denied. Output is capped; a timeout, a crash, an oversized or malformed dump all end the run as a host failure.
/// </summary>
public sealed partial class GuestEngineHeadlessHost(IPlaytestGuestProvider provider, PlaytestHostSettings settings) : IEngineHeadlessHost
{
    private readonly PlaytestHostSettings _settings = settings.Validated();

    public HostProfile RequiredProfile => provider.Profile;

    public async Task<StateDump> RunAsync(PlaytestScenario scenario, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (!SafeScenarioId().IsMatch(scenario.ScenarioId))
        {
            throw new PlaytestHostException("The scenario id must be 1 to 64 letters, digits, '_' or '-'.");
        }

        var argv = BuildArgv(scenario);
        var guest = await provider.GetGuestAsync(scenario.BuildRef, cancellationToken);

        var stdout = new StringBuilder();
        var overflow = false;
        var result = await guest.ExecAsync(argv, scenario.Timeout, chunk =>
        {
            if (stdout.Length + chunk.Length > _settings.MaxOutputBytes)
            {
                overflow = true;
                return false;
            }

            stdout.Append(chunk);
            return true;
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (overflow)
        {
            throw new PlaytestHostException($"The scenario wrote more than {_settings.MaxOutputBytes} bytes of output.");
        }

        if (result.TimedOut)
        {
            // The runner maps a cancelled linked token to TimedOut; this keeps a guest-side timeout on the same path.
            throw new OperationCanceledException("The guest killed the scenario at its timeout.");
        }

        if (result.ExitCode != 0)
        {
            throw new PlaytestHostException($"The scenario exited with code {result.ExitCode}.");
        }

        return StateDumpParser.Parse(stdout.ToString());
    }

    private string[] BuildArgv(PlaytestScenario scenario)
    {
        var dir = _settings.ScenarioDirectory.TrimEnd('/');
        return scenario.Engine switch
        {
            PlaytestEngine.Godot => [_settings.GodotBinary, "--headless", "--script", $"{dir}/{scenario.ScenarioId}.gd"],
            PlaytestEngine.Luau => [_settings.LuauBinary, $"{dir}/{scenario.ScenarioId}.luau"],
            _ => throw new PlaytestHostException($"Engine '{scenario.Engine}' has no headless path."),
        };
    }

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{1,64}\z")]
    private static partial Regex SafeScenarioId();
}
