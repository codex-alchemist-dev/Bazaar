using Cdax.Setup;

namespace Bazaar.Setup.Naming;

/// <summary>
/// The one naming composition object Bazaar passes to Module.Setup (owner decision via coordinator, 2026-11-30). Bazaar keeps its
/// own names so its behaviour does not change. Call sites use <see cref="Options"/> and nothing else; the same instance is used
/// for every call in one process.
/// </summary>
public static class BazaarSetupNaming
{
    /// <summary>
    /// The template key names Bazaar refuses: GC messages and Soul instances, memories and agent history. Module.Setup keeps only the
    /// generic secret and personal-data names; Bazaar's own vocabulary is supplied here (doc 85 P-01).
    /// </summary>
    public static IReadOnlyList<SetupDeniedName> BazaarDeniedNames { get; } =
    [
            new SetupDeniedName("message", "GC messages"),
            new SetupDeniedName("messages", "GC messages"),
            new SetupDeniedName("gcmessage", "GC messages"),
            new SetupDeniedName("gcmessages", "GC messages"),
            new SetupDeniedName("gcmessageversion", "GC messages"),
            new SetupDeniedName("gcmessageversions", "GC messages"),
            new SetupDeniedName("transcript", "GC messages"),
            new SetupDeniedName("transcripts", "GC messages"),
            new SetupDeniedName("soul", "Soul instances, memories or agent history"),
            new SetupDeniedName("souls", "Soul instances, memories or agent history"),
            new SetupDeniedName("soulinstance", "Soul instances, memories or agent history"),
            new SetupDeniedName("soulinstances", "Soul instances, memories or agent history"),
            new SetupDeniedName("memory", "Soul instances, memories or agent history"),
            new SetupDeniedName("memories", "Soul instances, memories or agent history"),
            new SetupDeniedName("agenthistory", "Soul instances, memories or agent history"),
            new SetupDeniedName("agentmemory", "Soul instances, memories or agent history"),
            new SetupDeniedName("agentmemories", "Soul instances, memories or agent history"),
            new SetupDeniedName("soulmemory", "Soul instances, memories or agent history"),
            new SetupDeniedName("soulmemories", "Soul instances, memories or agent history")
    ];

    /// <summary>
    /// The Bazaar model source catalogue: the Module.Setup public defaults plus FreeLLMAPI, which has priority support (owner,
    /// 2026-10-24) and the doc 05b base URL (127.0.0.1 wins over localhost).
    /// </summary>
    public static IModelSourceCatalogue ModelSources { get; } = new ModelSourceCatalogue(
    [
        // FreeLLMAPI sits before the local runtimes, where the wizard listed it on main (option order is part of the answers).
        .. ModelSourceCatalogue.Default.Entries.TakeWhile(entry => entry.Id != "ollama"),
        new ModelSourceEntry("freellmapi", "gateway", "openai_chat", "http://127.0.0.1:3001/v1", "bearer", []),
        .. ModelSourceCatalogue.Default.Entries.SkipWhile(entry => entry.Id != "ollama")
    ]);

    /// <summary>The Bazaar values for every Module.Setup naming option.</summary>
    public static SetupNamingOptions Options { get; } = new()
    {
        ModulePrefix = "Bazaar",
        ConfigFileName = "bazaar-setup.json",
        SecretScheme = "secret://bazaar/",
        EnvironmentPrefix = "BAZAAR__SETUP__",
        TemplateHashHeader = "bazaar-template-hash/v1",
        PlanExtensions = [new FirstRunPlanExtension(), new GcPartitionCountPlanExtension()],
        TemplateExtensions =
        [
            new GcTypesTemplateExtension(),
            new KanbanColumnsTemplateExtension(),
            new CalendarPresetsTemplateExtension(),
            new QuotaPresetsTemplateExtension(),
            new SoulPresetsTemplateExtension()
        ],
        MailBackends = ["bazaar_client", "imap_smtp", "cloudflare", "builtin_server"],
        TemplateDeniedNames = BazaarDeniedNames,
        ModelSources = ModelSources,
    };


    /// <summary>
    /// The Bazaar value for <c>GitTemplateOptions.CacheRoot</c>. It is a plain string here because <c>GitTemplateOptions</c> lives in
    /// Cdax.Setup, and this project depends only on Cdax.Setup.Abstractions.
    /// </summary>
    public const string GitTemplateCacheRoot = "bazaar-template-cache";
}
