using Bazaar.Archive.Http;
using Bazaar.Constellation.Http;
using Bazaar.UpdateFeed;
using Bazaar.Search.Http;
using Bazaar.Server.Analytics;
using Bazaar.Server.Alerts;
using Bazaar.Server.Alerts.Http;
using Bazaar.Server.Approvals.Http;
using Bazaar.Server.Blobs.Http;
using Bazaar.Server.Community.Drafts;
using Bazaar.Server.Community.Observatory;
using Bazaar.Server.CompanyMemory;
using Bazaar.Server.Components.Backup.Http;
using Bazaar.Server.Council.Http;
using Bazaar.Server.Dashboard;
using Bazaar.Server.DeviceEnrolment.Http;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.GcMetadata;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.Git.Reads;
using Bazaar.Server.GitHub;
using Bazaar.Server.Company.Http;
using Bazaar.Server.GeneticMemory;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Modules.Startup;
using Bazaar.Server.Hosting;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Mail.BuiltIn.Identity.Http;
using Bazaar.Server.Mail.Delivery.Http;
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

if (args.Length > 0 && args[0].Equals("github-app", StringComparison.OrdinalIgnoreCase))
{
    return await GitHubAppSubcommand.RunAsync(args[1..], Console.Out);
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

if (args.Length > 0 && args[0].Equals("memory-graph", StringComparison.OrdinalIgnoreCase))
{
    return await MemoryGraphSubcommand.RunAsync(args[1..], Console.Out);
}

var builder = WebApplication.CreateBuilder(args);
LegacyModuleSettings.Apply(builder.Configuration);

// BAZAAR-COMPONENTS section 3.1 (PROPOSED): the host bootstrap port. Components that must act before the service graph is built
// (the owner's install set becomes Cdax:Modules:<id>:Enabled) do it here, so the host names no feature type.
builder.RunHostBootstrap(HostComponents.All);

// Doc 63 sections 3 and 5: the host never creates a key, a volume or a cluster at start; it only mounts and verifies.
// Creation is setup: `storage init` or `storage bootstrap --setup-plan <file>`, run before the host.
builder.Configuration.AddVolumeHostConfig();
builder.Configuration.AddKekHostConfig();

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
app.MapBazaarStatus();
app.MapBazaarWebAdmin();
app.MapBazaarUpdateFeed();
app.MapBazaarSignIn();
app.MapBazaarSignInWebAuthn();
app.MapBazaarSearchRoutes(HttpCallerGuard.Guarded);
app.MapBazaarDmAccessRoutes(HttpCallerGuard.Guarded);
app.MapBazaarVaultRoutes(HttpCallerGuard.Guarded);
app.MapBazaarBlobRoutes(HttpCallerGuard.Guarded);
app.MapBazaarConstellationRoutes(HttpCallerGuard.Guarded);
Bazaar.Server.GitSolarSystem.GitSolarRoutes.Map(app, HttpCallerGuard.GuardAsync);
app.MapBazaarOfflineSync();
app.MapBazaarGeneticMemoryReview();
// The Kodo API (doc 46 section 15): HTTP authentication first, then the Kodo access check (the owner by default); the authenticated
// principal, never anything from the request, is what the control route hands to the Responder.
Bazaar.Server.Kodo.KodoEndpoints.MapBazaarKodo(app, route => route.AddEndpointFilter(async (context, next) =>
{
    var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(context.HttpContext);
    if (failure is not null)
    {
        return failure;
    }

    var access = context.HttpContext.RequestServices.GetService<Bazaar.Server.Kodo.IKodoStreamAccess>();
    if (access is null
        || !Enum.TryParse(principal!.Kind, ignoreCase: true, out Bazaar.Contracts.Gc.PrincipalKind kind)
        || !await access.CanViewAsync(principal.Id, kind, context.HttpContext.RequestAborted))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    context.HttpContext.Items[Bazaar.Server.Kodo.KodoControlEndpoints.CallerItem] = new Bazaar.Server.Kodo.KodoCaller(principal.Id, principal.Kind);
    return await next(context);
}));
app.MapTwin((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, principal.Id, principal.Kind)));
app.MapCompanyMemory((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, principal.Id.ToString("N"))));
app.MapArchive((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, principal.Id, principal.Kind)));
app.MapCouncilEscalations((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, principal.Id, principal.Kind)));
app.MapBazaarAuthWhoAmI();
app.MapBazaarGitHubRoutes(HttpCallerGuard.Guarded);
// Neutral git module routes (doc 52, Wire and routes): the guarded reads and the owner-signed merge, the only merge path.
app.MapBazaarGitReads(GitRouteGuard.Guard);
app.MapBazaarGitMerge(GitRouteGuard.Guard);
app.MapBazaarCompanyReadRoutes();
app.MapBazaarApprovalRoutes(HttpCallerGuard.Guarded);
// Alerts (doc 96, WP-A6): mapped only when the Alert module and its HTTP adapter are on, so a server without them answers 404 and clients leave the pane out.
if (CdaxModuleRegistration.IsEnabled(app.Configuration, AlertsComponent.ManifestDefinition.Id)
    && CdaxModuleRegistration.IsEnabled(app.Configuration, AlertsHttpComponent.ManifestDefinition.Id))
{
    app.MapBazaarAlertRoutes(HttpCallerGuard.Guarded);
}

// Docs 74, 75 and 76 client routes: each is mapped only when its adapter is enabled, so a server without it answers 404 and clients leave the pane out.
if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.Reimport.Http.ReimportHttpComponent.ManifestDefinition.Id))
{
    Bazaar.Server.Reimport.Http.ReimportEndpoints.MapBazaarReimportRoutes(app, HttpCallerGuard.Guarded);
}

if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.IssueFiler.Http.IssueFilerHttpComponent.ManifestDefinition.Id))
{
    Bazaar.Server.IssueFiler.Http.IssueFilerEndpoints.MapBazaarIssueFilerRoutes(app, HttpCallerGuard.Guarded);
}

if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.HardwareProbe.Http.HardwareProbeHttpComponent.ManifestDefinition.Id))
{
    Bazaar.Server.HardwareProbe.Http.HardwareProbeEndpoints.MapBazaarHardwareProbeRoutes(app, HttpCallerGuard.Guarded);
}

if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.Watchdog.Http.WatchdogHttpComponent.ManifestDefinition.Id))
{
    Bazaar.Server.Watchdog.Http.WatchdogEndpoints.MapBazaarWatchdogRoutes(app, HttpCallerGuard.Guarded);
}

if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.SleepWake.Http.SleepWakeHttpComponent.ManifestDefinition.Id))
{
    Bazaar.Server.SleepWake.Http.SleepWakeEndpoints.MapBazaarSleepWakeRoutes(app, HttpCallerGuard.Guarded);
}

// Support and status incidents (doc 77, section 9 and 11): each route set is mapped only when its module and its HTTP adapter are on, so a server without them answers 404 and clients leave the pane out.
if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.Support.SupportComponent.ManifestDefinition.Id)
    && CdaxModuleRegistration.IsEnabled(app.Configuration, SupportHttpComponent.ManifestDefinition.Id))
{
    app.MapBazaarSupportRoutes(HttpCallerGuard.Guarded);
}

if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.StatusIncidents.StatusIncidentsComponent.ManifestDefinition.Id)
    && CdaxModuleRegistration.IsEnabled(app.Configuration, StatusIncidentsHttpComponent.ManifestDefinition.Id))
{
    app.MapBazaarStatusIncidentRoutes(HttpCallerGuard.Guarded);
}

app.MapBazaarSettingsRoutes(HttpCallerGuard.Guarded);
// Mailbox credential routes (doc 22 WP9): mapped only when the Identity module and its HTTP adapter are on, so otherwise they answer 404.
if (CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.Mail.BuiltIn.Identity.MailBuiltInIdentityComponent.ManifestDefinition)
    && CdaxModuleRegistration.IsEnabled(app.Configuration, Bazaar.Server.Mail.BuiltIn.Identity.Http.MailCredentialHttpComponent.ManifestDefinition))
{
    app.MapBazaarMailCredentialRoutes(HttpCallerGuard.Guarded);
}

// Mail re-queue routes (doc 22): mapped only while the mail-delivery-http component is enabled, so otherwise they answer 404.
app.MapBazaarMailDeliveryRequeueRoutesWhenEnabled(app.Configuration, HttpCallerGuard.Guarded);
app.MapBazaarDeviceEnrolmentRoutes();
app.MapCommunityLog();
app.MapBazaarTalentToolGrants(route => route.RequireBazaarAuth());
app.MapBazaarTalentLibrary(route => route.RequireBazaarAuth());
app.MapCommunityDraftDecision();
app.MapCommunityDraftReads();
app.MapBazaarAnalytics(AnalyticsAuthentication.ResolveAsync);
app.MapGcMessageHistory((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, principal.Id, principal.Kind)));
app.MapBazaarDashboard((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, new DashboardViewer(principal.Id, principal.Kind))));
if (CdaxModuleRegistration.IsEnabled(app.Configuration, BackupHttpComponent.ManifestDefinition.Id))
{
    app.MapBazaarRestoreRoutes();
}

app.MapBazaarSetup();
app.MapBazaarWalkthrough();
app.MapBazaarSoulProfile();
app.MapBazaarAuthSignOut();
app.MapBazaarWireTransports();
if (CdaxModuleRegistration.IsEnabled(app.Configuration, WireDiscoveryComponent.Id))
{
    app.MapBazaarWireDiscovery();
}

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
