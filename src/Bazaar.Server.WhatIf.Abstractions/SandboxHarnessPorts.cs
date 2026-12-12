namespace Bazaar.Server.WhatIf;

/// <summary>One task for the coding harness inside a sandbox VM (docs/design/26 section 3, "What If sandbox flow").</summary>
/// <param name="RunId">The What If run.</param>
/// <param name="Branch">The branch name inside the run.</param>
/// <param name="SandboxId">The sandbox id of the VM the task runs in (the guest channel directory key).</param>
/// <param name="Task">The task text. It is the whole context the harness receives.</param>
public sealed record SandboxHarnessRequest(Guid RunId, string Branch, Guid SandboxId, string Task);

/// <summary>How a harness task ended.</summary>
/// <param name="Completed">False when the harness could not finish the task (not the same as CI failing).</param>
/// <param name="Tokens">Tokens the harness used for this call. Never negative.</param>
/// <param name="FailureCode">A short, secret-free code when <paramref name="Completed"/> is false.</param>
public sealed record SandboxHarnessResult(bool Completed, long Tokens, string? FailureCode = null);

/// <summary>The reviewer's verdict on a finished branch.</summary>
/// <param name="Band">Low is approve, Medium approve with comments, High changes requested (doc 26 gap decisions).</param>
/// <param name="Tokens">Tokens the review used.</param>
public sealed record SandboxReview(ReviewBand Band, long Tokens);

/// <summary>
/// The one place a task text becomes a coding-harness run (docs/design/17 "VM execution"): a coding session as a sandbox principal with no
/// Passport and no push tool, whose tools execute in that VM's guest. It also owns the guest workspace (the repository checkout at the
/// host's <c>RepoPath</c>). The production binding is the coding runner and is separate work; unbound, a run ends as a failed branch.
/// </summary>
public interface ISandboxHarness
{
    /// <summary>
    /// Puts the repository checkout into the sandbox's guest at the host's <c>RepoPath</c>. The VM host calls it once the guest channel is up and
    /// before it reads the base commit. The default does nothing, for a harness whose guest image already holds the checkout.
    /// </summary>
    Task PrepareWorkspaceAsync(SandboxHarnessRequest request, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Runs one task to completion in the sandbox's guest.</summary>
    Task<SandboxHarnessResult> RunTaskAsync(SandboxHarnessRequest request, CancellationToken ct = default);

    /// <summary>Reviews the branch's diff and returns its band.</summary>
    Task<SandboxReview> ReviewAsync(SandboxHarnessRequest request, CancellationToken ct = default);
}

/// <summary>
/// Pushes a sandbox branch from a git bundle, host side (DECISIONS-LOG C05: pushes are host-side, tokens never enter a VM). Only
/// <c>sandbox/*</c> refs; it never opens a pull request. The production binding is the GitHub adapter and is separate work.
/// </summary>
public interface ISandboxRefPusher
{
    /// <summary>Fetches the bundle's <c>HEAD</c> into the ref and pushes it. Returns the ref that was pushed.</summary>
    Task<string> PushBundleAsync(string sandboxRef, Stream bundle, CancellationToken ct = default);
}
