using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Vault.Writes;

namespace Bazaar.Server.Playtest.Host;

/// <summary>
/// Writes the run report as one Vault page through the Vault's single writer (doc 26 section 7; doc 18 "Page writes"). The page id derives from
/// the run id, so a retry of the same run commits nothing new: one note per run.
/// </summary>
public sealed class VaultPlaytestNoteWriter(IVaultPageWriter writer, PlaytestHostSettings settings) : IPlaytestNoteWriter
{
    public const string AuthorId = "playtest";
    private readonly PlaytestHostSettings _settings = settings.Validated();

    public async Task WriteNotesAsync(PlaytestNoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var draft = new VaultPageDraft(
            DocIdFor(request.RunId),
            _settings.NotePrefix + request.RunId.ToString("D") + ".md",
            "Playtest " + SafeTitle(request.ScenarioId),
            "memory",
            PlaytestNoteRenderer.Render(request),
            AuthorId);
        await writer.CreateOrUpdatePageAsync(draft, cancellationToken);
    }

    private static string SafeTitle(string id)
    {
        var chars = id.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ' ').Take(64).ToArray();
        return chars.Length == 0 ? "run" : new string(chars);
    }

    /// <summary>A stable document id for a run: the first 16 bytes of SHA-256 over a fixed label and the run id.</summary>
    public static Guid DocIdFor(Guid runId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("playtest-note:" + runId.ToString("D")));
        return new Guid(hash.AsSpan(0, 16));
    }
}
