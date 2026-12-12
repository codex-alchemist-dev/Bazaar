using Bazaar.Server.Components.Backup.Processes;

namespace Bazaar.Server.Components.Backup.Tests;

/// <summary>A temp directory deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir() => Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bazaar-backup-" + Guid.CreateVersion7().ToString("N"));

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
            Directory.Delete(Path, recursive: true);
    }
}

/// <summary>Records calls and returns scripted results.</summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Func<string, IReadOnlyList<string>, ProcessResult> _respond;

    public FakeProcessRunner(Func<string, IReadOnlyList<string>, ProcessResult>? respond = null) =>
        _respond = respond ?? ((_, _) => new ProcessResult(0, string.Empty, string.Empty));

    /// <summary>The calls a test scripts and asserts on. The repository probe and init of the restic target are kept apart in <see cref="RepositoryCalls"/>.</summary>
    public List<(string File, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string>? Env)> Calls { get; } = [];

    /// <summary><c>restic cat config</c> and <c>restic init</c>, which the restic target runs before an upload; they always succeed here (the repository "exists").</summary>
    public List<IReadOnlyList<string>> RepositoryCalls { get; } = [];

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
    {
        if (arguments.Contains("cat") || arguments.Contains("init"))
        {
            RepositoryCalls.Add(arguments.ToList());
            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
        }

        Calls.Add((fileName, arguments.ToList(), environment));
        return Task.FromResult(_respond(fileName, arguments));
    }
}
