namespace Bazaar.Server.Git;

/// <summary>A repository on any provider. <paramref name="Provider"/> is the provider id, for example <c>github</c> or <c>gitlab</c>; <paramref name="FullName"/> is <c>owner/name</c> (GitLab: the full project path).</summary>
public sealed record RepoRef(string Provider, string FullName);

/// <summary>A branch name, without the <c>refs/heads/</c> prefix.</summary>
public sealed record BranchName(string Value);

/// <summary>A pull or merge request on a provider. <paramref name="Number"/> is the provider's own number (GitLab: the MR iid).</summary>
public sealed record PrRef(string Provider, string FullName, long Number);
