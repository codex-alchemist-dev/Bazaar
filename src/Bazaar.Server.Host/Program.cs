using Bazaar.Archive.Http;
using Bazaar.Constellation.Http;
using Bazaar.Host.Endpoints;
using Bazaar.Search.Http;
using Bazaar.Server.Alerts;
using Bazaar.Server.Alerts.Http;
using Bazaar.Server.Analytics;
using Bazaar.Server.Approvals.Http;
using Bazaar.Server.Blobs.Http;
using Bazaar.Server.Community.Drafts;
using Bazaar.Server.Community.Observatory;
using Bazaar.Server.Company.Http;
using Bazaar.Server.CompanyMemory;
using Bazaar.Server.Components.Backup.Http;
using Bazaar.Server.Council.Http;
using Bazaar.Server.Dashboard;
using Bazaar.Server.DeviceEnrolment.Http;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.GcMetadata;
using Bazaar.Server.GeneticMemory;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.Git.Reads;
using Bazaar.Server.GitHub;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Hosting;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Mail.BuiltIn.Identity.Http;
using Bazaar.Server.Mail.Delivery.Http;
using Bazaar.Server.Modules.Startup;
using Bazaar.Server.OfflineSync;
using Bazaar.Server.Settings.Http;
using Bazaar.Server.Setup.Host;
using Bazaar.Server.SignIn;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Bazaar.Server.SoulProfile;
using Bazaar.Server.Status.Http;
using Bazaar.Server.StatusIncidents.Http;
using Bazaar.Server.Support.Http;
using Bazaar.Server.TalentPool.Http;
using Bazaar.Server.Twin;
using Bazaar.Server.Walkthrough;
using Bazaar.Server.WebAdmin;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Discovery;
using Bazaar.UpdateFeed;
using Bazaar.Vault.Http;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Setup;

if (args.Length > 0 && args[0].Equals("migrate", StringComparison.OrdinalIgnoreCase))
{
    return await MigrateSubcommand.RunAsync(args[1..], Console.Out);
}

if (args.Length > 0 && args[0].Equals("kek", StringComparison.OrdinalIgnoreCase))
{
    return await KekSubcommand.RunAsync(args[1..], Console.Out);
}

if (args.Length > 0 && args[0].Equals("enrol-code", StringComparison.OrdinalIgnoreCase))
{
    return await EnrolCodeSubcommand.RunAsync(args[1..], Console.Out);
}

if (args.Length > 0 && args[0].Equals("github-app", StringComparison.OrdinalIgnoreCase))
{
    return await GitHubAppSubcommand.RunAsync(args[1..], Console.Out);
}

if (args.Length > 0 && args[0].Equals("gitlab-token", StringComparison.OrdinalIgnoreCase))
{
    return await GitLabTokenSubcommand.RunAsync(args[1..], Console.Out);
}

if (args.Length > 0 && args[0].Equals("db", StringComparison.OrdinalIgnoreCase))
{
    return await DbSubcommand.RunAsync(args[1..], Console.Out);
}

if (args.Length > 0 && args[0].Equals("volume", StringComparison.OrdinalIgnoreCase))
{
    return await VolumeSubcommand.RunAsync(args[1..], Console.Out);
}

if (args.Length > 0 && args[0].Equals("storage", StringComparison.OrdinalIgnoreCase))
{
    return await StorageSubcommand.RunAsync(args[1..], Console.Out);
}

// Operator commands that components contribute (BAZAAR-COMPONENTS section 3.3, PROPOSED): the host names none of them.
if (await HostSubcommands.TryRunAsync(args, Console.Out) is { } subcommandExit)
{
    return subcommandExit;
}

var builder = WebApplication.CreateBuilder(args);
// The sources the service shares with `migrate` (HostConfigurationSetup): legacy module settings, the host bootstrap port (BAZAAR-COMPONENTS
// section 3.1, PROPOSED: the owner's install set becomes Cdax:Modules:<id>:Enabled, so the host names no feature type), and the volume and KEK
// host configuration. Doc 63 sections 3 and 5: the host never creates a key, a volume or a cluster at start; it only mounts and verifies.
// Creation is setup: `storage init` or `storage bootstrap --setup-plan <file>`, run before the host.
builder.ApplyHostSources();

// Doc 63 section 5: a doc 63 install without its KEK is refused with one line and exit code 78, before the service graph opens it.
var preflightRefusal = StartupPreflights.Run(HostStartupPreflights.All, builder.Configuration, Console.Out);
if (preflightRefusal != 0)
{
    return preflightRefusal;
}

builder.Services.AddBazaarHostApplication(builder.Configuration);
builder.Services.AddBazaarDataVolume(builder.Configuration);

// Both integrations are no-ops unless the process runs under the matching service manager.
builder.Services.AddWindowsService(options => options.ServiceName = "Bazaar.Server");
builder.Services.AddSystemd();

var status = builder.Configuration.GetSection(BazaarStatusOptions.SectionName).Get<BazaarStatusOptions>() ?? new BazaarStatusOptions();
builder.WebHost.ConfigureKestrel(kestrel => HostTlsListener.Listen(kestrel, status.Address, status.Port));

var app = builder.Build();
app.UseBazaarGetOnly();
app.UseBazaarAuthenticatedCaller();
// Platform routes only (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED): status, web admin, update feed, sign-in, settings,
// setup and the wire transports. Every module's own routes come from its registered IModuleEndpoints, so a switched-off module has none.
app.MapBazaarStatus();
app.MapBazaarWebAdmin();
app.MapBazaarUpdateFeed();
app.MapBazaarSignIn();
app.MapBazaarSignInWebAuthn();
app.MapBazaarAuthWhoAmI();
app.MapBazaarAuthSignOut();
app.MapBazaarSettingsRoutes(HttpCallerGuard.Guarded);
app.MapBazaarSetup();
app.MapBazaarWireTransports();
if (CdaxModuleRegistration.IsEnabled(app.Configuration, WireDiscoveryComponent.Id))
{
    app.MapBazaarWireDiscovery();
}

app.MapBazaarModuleEndpoints();

// Doc 63 section 5: the data volume is verified before the host builds anything else. Hosted services are all constructed when the
// host starts, and some of them read the database while they are built, so waiting for StartupSequence would open the database first.
// The guards need only the KEK (custody events go to the local spool), never the database. StartupSequence still runs them again.
foreach (var guard in app.Services.GetServices<Bazaar.Server.DataVolume.IDataVolumeGuard>())
{
    try
    {
        await guard.VerifyAsync(CancellationToken.None);
    }
    catch (Bazaar.Server.DataVolume.DataVolumeRefusedException refusal)
    {
        Console.Out.WriteLine($"data volume refused ({refusal.Code}): {refusal.Message}");
        return Bazaar.Server.DataVolume.DataVolumeRefusedException.ExitCode;
    }
}

var setupStart = app.Services.GetService<SetupPlanStartOutcome>();

var runExit = await HostRun.RunAsync(app);

// --setup-only returns the plan's exit code (doc 45 section 1.7); a serving host returns its own.
return setupStart is { ExitCode: not 0 } ? setupStart.ExitCode : runExit;
