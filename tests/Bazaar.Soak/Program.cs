using Bazaar.Soak;
using Npgsql;

// Commands (scripts/soak/soak.sh drives them):
//   host-args --agents N --owner GUID --model-url URL [--lease SECONDS]   prints the host's command-line keys, one per line
//   seed      --db CONNECTION --agents N --owner GUID                      writes the soak's group chats, agents and grants
//   run       --ws URI --token T --db CONNECTION --agents N --minutes M --out DIR [...]   runs the load and writes the report
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: Bazaar.Soak <host-args|seed|run> [--name value]...");
    return 64;
}

var options = new Options(args.Skip(1));
switch (args[0])
{
    case "host-args":
        foreach (var line in HostArgs(options))
        {
            Console.WriteLine(line);
        }

        return 0;
    case "seed":
        await using (var db = NpgsqlDataSource.Create(options.Require("db")))
        {
            await Seeder.SeedAsync(db, options.GetInt("agents", 6), Guid.Parse(options.Require("owner")), CancellationToken.None);
        }

        Console.WriteLine("seeded");
        return 0;
    case "run":
        return await new Runner(options).RunAsync();
    default:
        Console.Error.WriteLine("unknown command " + args[0]);
        return 64;
}

static IEnumerable<string> HostArgs(Options o)
{
    var agents = o.GetInt("agents", 6);
    yield return "--Bazaar:Host:DataVolume:DevOptOut=true";
    yield return "--Bazaar:DevAuth:Enabled=true";
    yield return "--Bazaar:DevAuth:TokenSecret=env:SOAK_DEV_TOKEN";
    yield return $"--Bazaar:DevAuth:PrincipalId={o.Require("owner")}";
    // The soak agents have no Soul, so posts are allowed unbound (tests/Bazaar.EndToEnd.Tests/GAPS.md, gap 5).
    yield return "--Bazaar:Gc:AgentPost:RequireSoulBinding=false";
    yield return "--Bazaar:Gateway:FreeLlmApi:Enabled=true";
    yield return $"--Bazaar:Gateway:FreeLlmApi:BaseUrl={o.Require("model-url")}";
    yield return "--Bazaar:Gateway:FreeLlmApi:ApiKey=env:SOAK_FREELLM_KEY";
    yield return $"--Bazaar:Gateway:FreeLlmApi:DefaultModel={SoakModel.ModelId}";
    yield return $"--Bazaar:Intake:ProjectId={Options.IntakeProjectId}";
    yield return $"--Bazaar:Intake:VaultId={Options.IntakeVaultId}";
    // The scripted traffic (a mention every 30 s per lane, cards, chains) is far above what the shipped loop guard allows per agent and hour; the guard trips and
    // correctly stops waking the agents (found by the first 2 h soak). The soak lifts the limits unless asked to keep them (--shipped-guards 1).
    if (o.GetInt("shipped-guards", 0) == 0)
    {
        yield return "--Bazaar:Runtime:Guard:WakesPerHour=100000";
        yield return "--Bazaar:Runtime:Guard:ThreadAgentMessages=100000";
        yield return "--Bazaar:Runtime:Guard:PingPongLimit=100000";
        yield return "--Bazaar:Runtime:Guard:MentionDepth=100000";
    }

    if (o.GetInt("lease", 0) > 0)
    {
        yield return $"--Bazaar:Turns:LeaseSeconds={o.GetInt("lease", 0)}";
    }

    for (var i = 0; i < agents; i++)
    {
        yield return $"--Bazaar:DevAgents:Agents:{i}:AgentId={Options.Agent(i)}";
    }
}
