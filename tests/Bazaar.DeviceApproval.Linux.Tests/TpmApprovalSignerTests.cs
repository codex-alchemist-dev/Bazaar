using System.Security.Cryptography;
using Bazaar.DeviceApproval;
using Bazaar.DeviceApproval.Linux;

namespace Bazaar.DeviceApproval.Linux.Tests;

public sealed class TpmApprovalSignerTests(SwtpmFixture tpm) : IClassFixture<SwtpmFixture>
{
    private SystemTpmToolRunner Runner() => new SystemTpmToolRunner(tpm.Options!);

    private static byte[] Payload() => RandomNumberGenerator.GetBytes(120);

    [Fact]
    public async Task A_key_made_in_the_tpm_signs_in_the_form_the_server_checks()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var provisioner = new TpmApprovalKeyProvisioner(Runner(), tpm.Options);
        var key = await provisioner.ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        var signer = new TpmApprovalSigner(Runner(), tpm.Options);
        var payload = Payload();

        var signature = await signer.SignAsync(payload, TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalKeyCustody.Tpm, signature.Custody);
        Assert.Equal(64, signature.Signature.Length);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key.PublicKeySpki, out _);
        Assert.True(verifier.VerifyData(payload, signature.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.False(verifier.VerifyData(Payload(), signature.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Empty(key.Attestation);
    }

    [Fact]
    public async Task Provisioning_twice_returns_the_same_key_and_never_replaces_it()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var provisioner = new TpmApprovalKeyProvisioner(Runner(), tpm.Options);

        var first = await provisioner.ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        var second = await provisioner.ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);

        Assert.Equal(first.PublicKeySpki, second.PublicKeySpki);
    }

    [Fact]
    public async Task No_key_at_the_handle_signs_nothing_and_creates_nothing()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var empty = tpm.Options! with { Handle = "0x81010B3C" };
        var signer = new TpmApprovalSigner(new SystemTpmToolRunner(empty), empty);

        var refusal = await Assert.ThrowsAsync<ApprovalRefusedException>(async () => await signer.SignAsync(Payload(), TestContext.Current.CancellationToken));

        Assert.Equal(ApprovalRefusal.NoTpm, refusal.Reason);
        Assert.False(TpmApprovalSigner.KeyExists(new SystemTpmToolRunner(empty), empty));
    }

    [Fact]
    public async Task A_key_without_the_required_attributes_is_a_software_key_refusal()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        // A TPM key that is not fixed to the TPM could be duplicated off it, so it is treated as software custody.
        var handle = tpm.Options! with { Handle = "0x81010B4D" };
        var runner = new SystemTpmToolRunner(handle);
        using var dir = new TempDir();
        await Run(runner, "tpm2_createprimary", "-C", "o", "-G", "ecc", "-c", dir.Path("p.ctx"));
        await Run(runner, "tpm2_create", "-C", dir.Path("p.ctx"), "-G", "ecc256:ecdsa-sha256", "-a", "sign|userwithauth|sensitivedataorigin", "-u", dir.Path("k.pub"), "-r", dir.Path("k.priv"));
        await Run(runner, "tpm2_flushcontext", "-t");
        await Run(runner, "tpm2_load", "-C", dir.Path("p.ctx"), "-u", dir.Path("k.pub"), "-r", dir.Path("k.priv"), "-c", dir.Path("k.ctx"));
        await Run(runner, "tpm2_evictcontrol", "-C", "o", "-c", dir.Path("k.ctx"), handle.Handle);
        await Run(runner, "tpm2_flushcontext", "-t");
        var signer = new TpmApprovalSigner(runner, handle);

        var refusal = await Assert.ThrowsAsync<ApprovalRefusedException>(async () => await signer.SignAsync(Payload(), TestContext.Current.CancellationToken));

        Assert.Equal(ApprovalRefusal.SoftwareKey, refusal.Reason);
    }

    [Fact]
    public async Task Missing_tools_refuse_as_no_tpm()
    {
        var options = new TpmApprovalOptions(ToolDirectory: "/nonexistent-tpm-tools");
        var signer = new TpmApprovalSigner(new SystemTpmToolRunner(options), options);

        var refusal = await Assert.ThrowsAsync<ApprovalRefusedException>(async () => await signer.SignAsync(Payload(), TestContext.Current.CancellationToken));

        Assert.Equal(ApprovalRefusal.NoTpm, refusal.Reason);
        Assert.False(TpmApprovalSigner.KeyExists(new SystemTpmToolRunner(options), options));
    }

    [Theory]
    [InlineData("0x81010B2A; rm -rf /")]
    [InlineData("-c")]
    [InlineData("81010B2A")]
    public void A_handle_that_is_not_eight_hex_digits_is_refused(string handle)
    {
        Assert.Throws<ArgumentException>(() => TpmApprovalKey.ValidateHandle(handle));
    }

    [Fact]
    public void A_der_signature_becomes_64_bytes_with_leading_zeros_kept()
    {
        byte[] r = [7];
        var s = new byte[32];
        s.AsSpan().Fill(0x41);
        var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteIntegerUnsigned(r);
            writer.WriteIntegerUnsigned(s);
        }

        var p1363 = TpmApprovalKey.DerToP1363(writer.Encode());

        Assert.Equal(64, p1363.Length);
        Assert.Equal(7, p1363[31]);
        Assert.Equal(0x41, p1363[32]);
    }

    private static async Task Run(SystemTpmToolRunner runner, string tool, params string[] arguments)
    {
        var result = await runner.RunAsync(tool, arguments, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, $"{tool}: {result.StandardError}");
    }

    private sealed class TempDir : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("bazaar-tpmtest-").FullName;

        public string Path(string name) => System.IO.Path.Combine(_root, name);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
