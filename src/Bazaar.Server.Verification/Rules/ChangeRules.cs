using Bazaar.Server.Coding.Checks;

namespace Bazaar.Server.Verification.Rules;

/// <summary>The one implementation of <see cref="IChangeRules"/>: it delegates to the pure rule classes in this folder.</summary>
public sealed class ChangeRules : IChangeRules
{
    /// <inheritdoc />
    public IReadOnlyList<FlagFinding> ScanForFakeSuccess(IReadOnlyList<ChangedFile> files) => FakeSuccessScanner.Scan(files);

    /// <inheritdoc />
    public IReadOnlyList<FlagFinding> FlagTestFileChanges(IReadOnlyList<ChangedFile> files) => TestFileChangeFlagger.Flag(files);

    /// <inheritdoc />
    public FlagFinding? EvaluateTestCount(int baseCount, int headCount, int tolerance) => TestCountGate.Evaluate(baseCount, headCount, tolerance);

    /// <inheritdoc />
    public bool Summarize(int? buildExitCode, IReadOnlyList<FlagFinding> flags, FlagFinding? countFinding, IReadOnlySet<string> allowedCodes) =>
        CheckSummary.Summarize(buildExitCode, flags, countFinding, allowedCodes);
}
