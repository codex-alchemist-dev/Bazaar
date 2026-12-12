using System.Text.Json;
using Bazaar.LoopSoak;
using Npgsql;

// Commands (scripts/soak/soak-loop.sh drives them):
//   seed --db CONNECTION --intake FILE [--cycle-minutes 30 --work-minutes 20 --stagger-minutes 5]
//        writes the named stand-ins a fresh install still needs (see Seed.cs) and the compressed work schedule
//   run  --ws URI --token T --db CONNECTION --intake FILE --minutes M --out DIR [...]
//        runs the scripted model and the monitor, acts as the owner (moves Review cards to Done), writes the summary
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: Bazaar.LoopSoak <seed|run> [--name value]...");
    return 64;
}

var options = new Options(args.Skip(1));
switch (args[0])
{
    case "seed":
        await using (var db = NpgsqlDataSource.Create(options.Require("db")))
        {
            await Seed.RunAsync(db, options, CancellationToken.None);
        }

        Console.WriteLine("seeded");
        return 0;
    case "run":
        return await new Runner(options).RunAsync();
    default:
        Console.Error.WriteLine("unknown command " + args[0]);
        return 64;
}

internal static class IntakeFile
{
    public static (Guid Project, Guid Vault) Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var intake = doc.RootElement.GetProperty("Bazaar").GetProperty("Intake");
        return (Guid.Parse(intake.GetProperty("ProjectId").GetString()!), Guid.Parse(intake.GetProperty("VaultId").GetString()!));
    }
}
