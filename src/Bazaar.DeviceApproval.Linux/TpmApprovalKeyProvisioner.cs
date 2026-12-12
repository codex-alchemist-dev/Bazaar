namespace Bazaar.DeviceApproval.Linux;

/// <summary>
/// Creates the approval key in the TPM for enrolment (doc 32 sections 5a.2 and 5b). It makes a key only when the handle is empty and never
/// evicts or replaces one: an occupied handle that is not a valid approval key is a refusal, not an overwrite. The attestation list is
/// empty, because no Linux attestor exists yet; the server then refuses the key rather than trusting a faked statement.
/// </summary>
public sealed class TpmApprovalKeyProvisioner(ITpmToolRunner runner, TpmApprovalOptions? options = null, IApprovalKeyAttestationSource? attestation = null) : IApprovalKeyProvisioner
{
    private const string _attributes = "fixedtpm|fixedparent|sensitivedataorigin|userwithauth|sign";
    private readonly TpmApprovalOptions _options = options ?? new TpmApprovalOptions();

    /// <inheritdoc />
    public async ValueTask<ProvisionedApprovalKey> ProvisionAsync(string keyName, ReadOnlyMemory<byte> nonce, CancellationToken cancellationToken)
    {
        if (await TpmApprovalKey.ReadAsync(runner, _options, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return new ProvisionedApprovalKey(existing, await AttestAsync(keyName, nonce, cancellationToken).ConfigureAwait(false), _options.Handle);
        }

        using var temp = new PrivateTempDirectory();
        string P(string name) => Path.Combine(temp.Path, name);
        await RunAsync("tpm2_createprimary", ["-C", "o", "-g", "sha256", "-G", "ecc", "-c", P("primary.ctx")], cancellationToken).ConfigureAwait(false);
        try
        {
            await RunAsync(
                "tpm2_create", ["-C", P("primary.ctx"), "-g", "sha256", "-G", "ecc256:ecdsa-sha256", "-a", _attributes, "-u", P("key.pub"), "-r", P("key.priv")],
                cancellationToken).ConfigureAwait(false);
            await RunAsync("tpm2_flushcontext", ["-t"], cancellationToken).ConfigureAwait(false);
            await RunAsync("tpm2_load", ["-C", P("primary.ctx"), "-u", P("key.pub"), "-r", P("key.priv"), "-c", P("key.ctx")], cancellationToken).ConfigureAwait(false);
            await RunAsync("tpm2_evictcontrol", ["-C", "o", "-c", P("key.ctx"), _options.Handle], cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Free the transient objects; the persistent key stays. A failure here only leaves a loaded object that the next reset clears.
            try
            {
                await runner.RunAsync("tpm2_flushcontext", ["-t"], CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is FileNotFoundException or IOException or TimeoutException)
            {
            }
        }

        var spki = await TpmApprovalKey.ReadAsync(runner, _options, cancellationToken).ConfigureAwait(false)
            ?? throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "The TPM did not keep the new approval key.");
        return new ProvisionedApprovalKey(spki, await AttestAsync(keyName, nonce, cancellationToken).ConfigureAwait(false), _options.Handle);
    }

    private async ValueTask<IReadOnlyList<byte[]>> AttestAsync(string keyName, ReadOnlyMemory<byte> nonce, CancellationToken cancellationToken) =>
        attestation is null ? [] : await attestation.AttestAsync(keyName, nonce, cancellationToken).ConfigureAwait(false);

    private async Task RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        TpmToolResult result;
        try
        {
            result = await runner.RunAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or TimeoutException)
        {
            throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "tpm2-tools is not installed or the TPM did not answer.", e);
        }

        if (result.ExitCode != 0)
        {
            throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, $"{tool} failed, so no approval key was made.");
        }
    }
}
