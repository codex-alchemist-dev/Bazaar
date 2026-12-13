using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.InstallProof;
using Npgsql;

// Commands (scripts/proof/card-to-merge.sh drives them):
//   grant --base URL --token T --db CONNECTION --out DIR   enrols the owner's software device, signs the work-loop bundle once, waits for the roster to be hired, writes DIR/roster.json
//   seed  --db CONNECTION --engineer GUID                  writes the stand-ins a fresh install still needs (see Seed.cs)
//   forge --port N --git-root DIR --seed DIR --cert-out FILE   runs the test double of GitHub (REST, installation tokens, Events feed, a git remote) until killed
//   run   ...                                              (see Proof.cs) takes a card from Ready to a merged pull request
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: Bazaar.InstallProof <grant|run> [--name value]...");
    return 64;
}

var options = new Options(args.Skip(1));
switch (args[0])
{
    case "grant":
        return await GrantAsync(options);
    case "run":
        return await new Proof(options).RunAsync();
    case "forge":
        return await ForgeAsync(options);
    case "team":
        return await new Team(options).RunAsync();
    case "seed":
        await using (var db = NpgsqlDataSource.Create(options.Require("db")))
        {
            await using var cmd = db.CreateCommand("SELECT id FROM human WHERE role = 'owner' AND status = 'active' LIMIT 1");
            var owner = (Guid)(await cmd.ExecuteScalarAsync() ?? throw new InvalidOperationException("The install has no owner."));
            await Seed.RunAsync(db, owner, Guid.Parse(options.Require("engineer")), CancellationToken.None);
        }

        Console.WriteLine("seeded");
        return 0;
    default:
        Console.Error.WriteLine("unknown command " + args[0]);
        return 64;
}

static async Task<int> GrantAsync(Options o)
{
    var ct = CancellationToken.None;
    var outDir = o.Require("out");
    Directory.CreateDirectory(outDir);
    await using var db = NpgsqlDataSource.Create(o.Require("db"));
    // The scripted model is up before anyone is hired, so each hire's introduction wake (doc 06 "Onboarding of hired agents") is answered and the agent becomes Active on its own.
    await using var model = await Bazaar.EndToEnd.Tests.Harness.StubModelServer.StartAsync(o.GetInt("model-port", 7391));
    var device = await OwnerDevice.EnsureAsync(db, Path.Combine(outDir, "owner-device.key"), ct);
    using var http = new HttpClient { BaseAddress = new Uri(o.Require("base")) };
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", o.Require("token"));

    using (var pending = await http.GetAsync("/talent/tool-bundles/pending", ct))
    {
        Console.WriteLine($"pending bundles: HTTP {(int)pending.StatusCode} {await pending.Content.ReadAsStringAsync(ct)}");
    }

    var status = await device.GrantBundleAsync(http, "work-loop", ct);
    Console.WriteLine($"grant work-loop: HTTP {status}");
    if (status != 204)
    {
        return 1;
    }

    // The grant tells the team step's listener, which hires the parked roles; wait for the roster to show up as agents.
    var deadline = DateTimeOffset.UtcNow.AddSeconds(120);
    var roster = new List<(Guid Id, string Name)>();
    while (DateTimeOffset.UtcNow < deadline)
    {
        roster.Clear();
        await using var cmd = db.CreateCommand("SELECT agent_id, name FROM agent WHERE state <> 'retired' ORDER BY name");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            roster.Add((reader.GetGuid(0), reader.GetString(1)));
        }

        if (roster.Count >= 5)
        {
            break;
        }

        await Task.Delay(2000, ct);
    }

    // Hire writes agent_schedule from the default shift (Mon-Fri 09-17 UTC, curfew 23-07), so a weekend or night run would hold the introduction wake, and the shift scheduler stores
    // "off shift" from it. The proof gives every hire an all-day schedule and drops the stored state (named stand-ins, GAPS.md); the state of the agent is not touched, onboarding does that.
    // Repeated each pass because a hire's rows appear one after another.
    var onboardingDeadline = DateTimeOffset.UtcNow.AddSeconds(o.GetInt("onboarding-timeout-seconds", 240));
    while (DateTimeOffset.UtcNow < onboardingDeadline)
    {
        await using (var sched = db.CreateCommand("UPDATE agent_schedule SET shifts = '[{\"days\":\"Mon,Tue,Wed,Thu,Fri,Sat,Sun\",\"start\":\"00:00\",\"end\":\"23:59\"}]'::jsonb, curfew = NULL WHERE shifts::text NOT LIKE '%Sat%'"))
        {
            if (await sched.ExecuteNonQueryAsync(ct) > 0)
            {
                await using var avail = db.CreateCommand("DELETE FROM availability WHERE state = 'off' AND agent_id IN (SELECT agent_id FROM agent WHERE role IS NOT NULL)");
                await avail.ExecuteNonQueryAsync(ct);
            }
        }

        await using var pending = db.CreateCommand("SELECT (SELECT count(*) FROM agent WHERE role IS NOT NULL AND state NOT IN ('active', 'retired')) + (SELECT greatest(0, 4 - count(*)) FROM agent WHERE role IS NOT NULL AND state = 'active')");
        if ((long)(await pending.ExecuteScalarAsync(ct) ?? 0L) == 0)
        {
            break;
        }

        await Task.Delay(2000, ct);
    }

    foreach (var (id, name) in roster)
    {
        await using var st = db.CreateCommand("SELECT state FROM agent WHERE agent_id = $1");
        st.Parameters.AddWithValue(id);
        Console.WriteLine($"agent {id:D} {name} {await st.ExecuteScalarAsync(ct)}");
    }

    await File.WriteAllTextAsync(Path.Combine(outDir, "roster.json"), JsonSerializer.Serialize(roster.Select(r => new { id = r.Id.ToString("D"), name = r.Name })), ct);
    await using (var left = db.CreateCommand("SELECT count(*) FROM agent WHERE role IS NOT NULL AND state NOT IN ('active', 'retired')"))
    {
        if ((long)(await left.ExecuteScalarAsync(ct) ?? 0L) != 0)
        {
            Console.WriteLine("onboarding did not finish for every hire");
            return 1;
        }
    }

    return roster.Count >= 5 ? 0 : 1;
}

static async Task<int> ForgeAsync(Options o)
{
    var gitRoot = o.Require("git-root");
    var bare = Path.Combine(gitRoot, "acme", "sample.git");
    if (!Directory.Exists(bare))
    {
        Directory.CreateDirectory(Path.GetDirectoryName(bare)!);
        await Run("git", "-c", "safe.directory=*", "clone", "--bare", "--quiet", o.Require("seed"), bare);
        await Run("git", "-C", bare, "config", "http.receivepack", "true");
    }

    await using var stub = await Bazaar.EndToEnd.Tests.Harness.StubGitHubServer.StartAsync(gitRoot, Bazaar.EndToEnd.Tests.Harness.StubGitHubServer.InstallationToken, o.GetInt("port", 7392));
    File.Copy(Bazaar.EndToEnd.Tests.Harness.StubGitHubServer.CertificatePemPath, o.Require("cert-out"), overwrite: true);
    Console.WriteLine($"forge {stub.BaseAddress}");
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();
    try
    {
        await Task.Delay(Timeout.Infinite, stop.Token);
    }
    catch (OperationCanceledException)
    {
    }

    return 0;
}

static async Task Run(string file, params string[] args)
{
    var psi = new System.Diagnostics.ProcessStartInfo(file);
    foreach (var a in args)
    {
        psi.ArgumentList.Add(a);
    }

    using var p = System.Diagnostics.Process.Start(psi)!;
    await p.WaitForExitAsync();
    if (p.ExitCode != 0)
    {
        throw new InvalidOperationException($"{file} {string.Join(' ', args)} exited {p.ExitCode}");
    }
}
