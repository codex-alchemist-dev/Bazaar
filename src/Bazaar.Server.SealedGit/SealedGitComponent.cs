using Bazaar.Server.Modules.Health;
using Bazaar.Server.SealedStorage;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SealedGit;

/// <summary>The sealed git module (doc 61 Q1): a bare git repo whose files live in a sealed scope. The OS part (owner-only folders, file identity) comes from an <see cref="ISealedGitPlatform"/> provider module; with none registered every folder creation fails closed. Settings: <c>Bazaar:SealedGit:TempRoot</c>, <c>GitPath</c> and <c>LeaseTimeout</c> (a time span, default 00:02:00).</summary>
public sealed class SealedGitComponent : ICdaxModule
{
    public const string TempRootKey = "Bazaar:SealedGit:TempRoot";
    public const string GitPathKey = "Bazaar:SealedGit:GitPath";
    public const string LeaseTimeoutKey = "Bazaar:SealedGit:LeaseTimeout";
    public const string CommandTimeoutKey = "Bazaar:SealedGit:CommandTimeout";
    public const string CommandOutputMaxCharsKey = "Bazaar:SealedGit:CommandOutputMaxChars";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-git",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sealed-storage"],
        Provides: ["security:sealed-git"],
        Description: "Bare git repositories whose files live in sealed storage; folder creation fails closed without an OS platform provider.",
        Tags: ["git", "security", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var leaseTimeout = configuration[LeaseTimeoutKey] is { Length: > 0 } text
            ? TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > TimeSpan.Zero
                ? parsed
                : throw new InvalidOperationException($"{LeaseTimeoutKey} must be a positive time span such as 00:02:00.")
            : new SealedGitOptions().LeaseTimeout;
        var git = Bazaar.Server.Processes.BoundedProcessOptions.FromSettings(configuration[CommandTimeoutKey], configuration[CommandOutputMaxCharsKey], GitCommand.DefaultLimits);
        var options = new SealedGitOptions
        {
            TempRoot = configuration[TempRootKey] is { Length: > 0 } tempRoot ? tempRoot : null,
            GitPath = configuration[GitPathKey] is { Length: > 0 } gitPath ? gitPath : null,
            LeaseTimeout = leaseTimeout,
            CommandTimeout = git.Timeout,
            CommandOutputMaxChars = git.MaxOutputChars,
        };
        services.TryAddSingleton<ISealedGitRepoFactory>(sp => new SealedGitRepoFactory(
            sp.GetRequiredService<ISealedStore>(),
            sp.GetRequiredService<ISealAuditSink>(),
            options,
            sp.GetService<ISealedGitPlatform>()));
    }
}
