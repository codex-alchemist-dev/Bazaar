using System.Runtime.CompilerServices;

// The Postgres provider reads the feature's internal forge mapping (GitHubForge) for its PR read model.
[assembly: InternalsVisibleTo("Bazaar.Server.GitHub.Postgres")]
