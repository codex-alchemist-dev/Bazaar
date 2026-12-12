using System.Formats.Asn1;
using System.Security.Cryptography;

namespace Bazaar.DeviceApproval.Linux;

/// <summary>
/// Reads and checks the approval key in the TPM (doc 32 section 5a.2). The key must be a fixed-to-TPM P-256 ECDSA signing key made
/// inside the TPM; anything else is refused as <see cref="ApprovalRefusal.SoftwareKey"/>. Nothing here creates a key.
/// </summary>
internal static class TpmApprovalKey
{
    private const string _requiredAttributes = "fixedtpm|fixedparent|sensitivedataorigin|userwithauth|sign";

    /// <summary>Throws <see cref="ArgumentException"/> unless the handle is a hex persistent handle, so a setting cannot inject an argument.</summary>
    public static void ValidateHandle(string handle)
    {
        if (!TpmApprovalOptions.IsValidHandle(handle))
        {
            throw new ArgumentException("The handle must be eight hex digits after 0x.", nameof(handle));
        }
    }

    /// <summary>
    /// Reads the key's public half. Returns null when there is no key at the handle. Throws <see cref="ApprovalRefusedException"/>
    /// <see cref="ApprovalRefusal.NoTpm"/> when the tools or the TPM are missing, and <see cref="ApprovalRefusal.SoftwareKey"/> when
    /// the key is not what 5a.2 requires.
    /// </summary>
    public static async Task<byte[]?> ReadAsync(ITpmToolRunner runner, TpmApprovalOptions options, CancellationToken cancellationToken)
    {
        ValidateHandle(options.Handle);
        using var temp = new PrivateTempDirectory();
        var derPath = Path.Combine(temp.Path, "pub.der");
        TpmToolResult result;
        try
        {
            result = await runner.RunAsync("tpm2_readpublic", ["-c", options.Handle, "-f", "der", "-o", derPath], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or TimeoutException)
        {
            throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "tpm2-tools is not installed or the TPM did not answer, so no approval key can be used.", e);
        }

        if (result.ExitCode != 0)
        {
            // Nothing at the handle reads as a TPM "handle not present" error; a missing device reads as a TCTI error.
            if (result.StandardError.Contains("TCTI", StringComparison.OrdinalIgnoreCase) || result.StandardError.Contains("tpmrm", StringComparison.OrdinalIgnoreCase)
                || result.StandardError.Contains("Could not", StringComparison.OrdinalIgnoreCase) && result.StandardError.Contains("connect", StringComparison.OrdinalIgnoreCase))
            {
                throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "This device has no usable TPM 2.0, so no approval key can be used.");
            }

            return null;
        }

        var text = result.StandardOutput;
        if (!HasAttributes(text) || !text.Contains("NIST p256", StringComparison.OrdinalIgnoreCase) || !text.Contains("ecdsa", StringComparison.OrdinalIgnoreCase))
        {
            throw new ApprovalRefusedException(ApprovalRefusal.SoftwareKey, "The key at the approval handle is not a TPM-resident P-256 signing key, so it cannot approve.");
        }

        var spki = await File.ReadAllBytesAsync(derPath, cancellationToken).ConfigureAwait(false);
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(spki, out _);
            if (ec.KeySize != 256)
            {
                throw new ApprovalRefusedException(ApprovalRefusal.SoftwareKey, "The approval key is not P-256.");
            }
        }
        catch (CryptographicException e)
        {
            throw new ApprovalRefusedException(ApprovalRefusal.SoftwareKey, "The approval key could not be read as a P-256 public key.", e);
        }

        return spki;
    }

    private static bool HasAttributes(string text)
    {
        // The attribute line is "value: a|b|c"; the set must hold the required names and must not be exportable (no stclear-only tricks matter here).
        var required = _requiredAttributes.Split('|');
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("value:", StringComparison.Ordinal) || !trimmed.Contains("fixedtpm", StringComparison.Ordinal))
            {
                continue;
            }

            var names = trimmed["value:".Length..].Trim().Split('|', StringSplitOptions.TrimEntries);
            return required.All(r => names.Contains(r, StringComparer.Ordinal));
        }

        return false;
    }

    /// <summary>Converts the DER signature <c>tpm2_sign -f plain</c> writes to the 64-byte IEEE P1363 form the server checks.</summary>
    public static byte[] DerToP1363(ReadOnlySpan<byte> der)
    {
        try
        {
            var reader = new AsnReader(der.ToArray(), AsnEncodingRules.DER);
            var sequence = reader.ReadSequence();
            reader.ThrowIfNotEmpty();
            var r = sequence.ReadIntegerBytes().Span;
            var s = sequence.ReadIntegerBytes().Span;
            sequence.ThrowIfNotEmpty();
            var result = new byte[64];
            Place(r, result.AsSpan(0, 32));
            Place(s, result.AsSpan(32, 32));
            return result;
        }
        catch (AsnContentException e)
        {
            throw new CryptographicException("The TPM signature is not a DER ECDSA signature.", e);
        }
    }

    private static void Place(ReadOnlySpan<byte> value, Span<byte> destination)
    {
        value = value.TrimStart((byte)0);
        if (value.Length > destination.Length)
        {
            throw new CryptographicException("The signature value is too long for P-256.");
        }

        value.CopyTo(destination[(destination.Length - value.Length)..]);
    }
}

/// <summary>A temporary directory only the current user can open (mode 0700), removed on dispose. The payload and signature live there for one call.</summary>
internal sealed class PrivateTempDirectory : IDisposable
{
    public PrivateTempDirectory()
    {
        var info = Directory.CreateTempSubdirectory("bazaar-approval-");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(info.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Path = info.FullName;
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: the directory holds only a payload and a signature.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
