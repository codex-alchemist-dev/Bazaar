using System.Text;
using Bazaar.Approvals;

namespace Bazaar.Skills.Tests;

/// <summary>An owner-signature verifier that accepts exactly the signature bytes <c>[1]</c>, so a test decides validity without keys.</summary>
internal sealed class FakeVerifier : IOwnerSignatureVerifier
{
    public static readonly byte[] Good = [1];

    public Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(signature.AsSpan().SequenceEqual(Good) ? OwnerSignatureVerdict.Valid : OwnerSignatureVerdict.BadSignature);
}

/// <summary>A Vault working tree in a temp folder, the in-memory store and a service over them.</summary>
internal sealed class SkillsFixture : IDisposable
{
    public static readonly Guid Owner = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    public static readonly Guid Agent = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    public SkillsFixture(ISkillStore? store = null, SkillSettingsSnapshot? settings = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "bazaar-skills-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "skills"));
        Store = store ?? new InMemorySkillStore();
        Files = new FileSystemSkillFileSource(Root);
        Service = new SkillService(Store, Files, new FakeVerifier(), new DefaultSkillSettings(settings), TimeProvider.System);
    }

    public string Root { get; }

    public ISkillStore Store { get; }

    public FileSystemSkillFileSource Files { get; }

    public SkillService Service { get; }

    public string Write(string name, string file, string content)
    {
        var path = Path.Combine(Root, "skills", name, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    public static OwnerPayload PayloadFor(string name, string digest) => new(
        SkillService.ApproveAction, Guid.NewGuid(), SkillService.ArgsHashFor(name, digest), null, Owner, "dev-1",
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), new byte[OwnerSignedPayload.NonceLength]);

    /// <summary>Registers, reviews and approves a skill, and grants it to <see cref="Agent"/>. Returns the digest.</summary>
    public async Task<string> ApprovedAsync(string name, SkillSourceTrust trust = SkillSourceTrust.Owner, string body = "---\ndescription: Do the thing well.\n---\n# Skill\nSteps.\n")
    {
        Write(name, "SKILL.md", body);
        var registered = await Service.RegisterAsync(name, trust, "owner", CancellationToken.None);
        var digest = registered.Digest!;
        Assert.Equal(SkillActionOutcome.Done, await Service.ReviewAsync(name, digest, "owner", CancellationToken.None));
        Assert.Equal(SkillActionOutcome.Done, await Service.ApproveAsync(name, digest, PayloadFor(name, digest), FakeVerifier.Good, CancellationToken.None));
        await Service.GrantAsync(Agent, name, "owner", CancellationToken.None);
        return digest;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
        }
    }
}
