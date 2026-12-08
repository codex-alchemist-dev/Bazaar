using Bazaar.Kodo.Sentinel;
using Cdax.Kodo.Runtime;
using Cdax.Kodo.Sentinel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

if (args.Length > 0 && args[0].Equals("add-trusted-key", StringComparison.OrdinalIgnoreCase))
{
    return TrustedKeysFile.Run(args[1..], Console.Out);
}

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

IConfigurationSection section = builder.Configuration.GetSection(SentinelOptions.SectionName);
var options = new SentinelOptions
{
    RuntimeRoot = section["RuntimeRoot"] ?? "",
    DataRoot = section["DataRoot"] ?? "",
    TrustedKeysFile = section["TrustedKeysFile"] ?? "",
    KodoEntryPoint = section["KodoEntryPoint"] ?? "kodo",
    ProbationMinutes = int.TryParse(section["ProbationMinutes"], out int probation) ? probation : 10,
    CrashLoopStarts = int.TryParse(section["CrashLoopStarts"], out int starts) ? starts : 5,
    LoopbackPort = int.TryParse(section["LoopbackPort"], out int loopbackPort) ? loopbackPort : 0,
    CrashLoopWindowMinutes = int.TryParse(section["CrashLoopWindowMinutes"], out int window) ? window : 10,
    HandoffEnabled = !bool.TryParse(section["HandoffEnabled"], out bool handoffEnabled) || handoffEnabled,
    HandoffTimeoutSeconds = int.TryParse(section["HandoffTimeoutSeconds"], out int handoffTimeout) ? handoffTimeout : 30,
};
if (options.Validate() is { } problem)
{
    Console.Error.WriteLine($"{SentinelManifest.ProcessName}: {problem}");
    return 78;
}

RuntimeTrustRoot trust;
try
{
    trust = TrustRootLoader.Load(options.TrustedKeysFile);
}
catch (InvalidDataException ex)
{
    Console.Error.WriteLine($"{SentinelManifest.ProcessName}: {ex.Message}");
    return 78;
}

var launcher = new ProcessKodoLauncher(options, TimeProvider.System);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IKodoRunner>(launcher);
builder.Services.AddSingleton<ISentinelStatusFile>(new FileSentinelStatusFile(options.DataRoot));
builder.Services.AddSingleton<ISentinelJournal>(new JsonLinesSentinelJournal(options.DataRoot));
builder.Services.AddSingleton(new CrashLoopDetector(options.CrashLoopStarts, TimeSpan.FromMinutes(options.CrashLoopWindowMinutes), TimeProvider.System));
builder.Services.AddSingleton(sp => new SlotSwitcher(
    new DirectorySentinelFileStore(options.RuntimeRoot),
    new RuntimeSignatureChecker(trust),
    launcher,
    sp.GetRequiredService<ISentinelJournal>(),
    sp.GetRequiredService<ISentinelStatusFile>(),
    new RestartBackoff(RestartBackoff.DefaultScheduleSeconds, RestartBackoff.DefaultStablePeriod),
    TimeProvider.System,
    new SlotSwitcherOptions(TimeSpan.FromMinutes(options.ProbationMinutes))));
builder.Services.AddHostedService<SentinelWorker>();
builder.Services.AddHostedService(sp => new SentinelCommandWatcher(
    options.DataRoot,
    sp.GetRequiredService<SlotSwitcher>().RollBackAsync,
    launcher,
    sp.GetRequiredService<ISentinelJournal>(),
    TimeProvider.System,
    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SentinelCommandWatcher>>(),
    sp.GetRequiredService<SlotSwitcher>().PromoteAsync,
    launcher));
if (options.LoopbackPort != 0)
{
    builder.Services.AddHostedService(_ => new LoopbackStatusServer(options.DataRoot, options.LoopbackPort));
}

await builder.Build().RunAsync().ConfigureAwait(false);
return 0;
