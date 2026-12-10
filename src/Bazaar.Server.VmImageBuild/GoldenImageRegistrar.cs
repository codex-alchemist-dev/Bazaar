using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.VmImageBuild;

/// <summary>How a registration ended.</summary>
public enum GoldenImageRegistration
{
    /// <summary>A new Ready <c>golden_image</c> row was written.</summary>
    Registered,

    /// <summary>The row exists with the same hash; nothing was written.</summary>
    AlreadyRegistered,

    /// <summary>The image failed verification, or its id exists with another hash, or the row could not be written. Nothing was written.</summary>
    Refused,
}

/// <summary>The outcome of one registration. <see cref="Message"/> names no secret.</summary>
public sealed record GoldenImageRegistrationResult(GoldenImageRegistration Outcome, string Message, Guid? ImageId = null);

/// <summary>
/// Turns a sealed, verified Linux image into a <c>golden_image</c> row (doc 16, "Golden image build"), so the hire path's provisioner finds
/// a Ready image. It verifies the seal first, never changes an existing row, and never marks anything Ready that did not verify.
/// </summary>
public sealed class GoldenImageRegistrar(IEnumerable<IGuestImageBuilder> builders, IGoldenImageLookup images, IGoldenImageWriter writer, TimeProvider clock)
{
    /// <summary>Verifies the seal record and registers its image as Ready on the KVM backend.</summary>
    public async Task<GoldenImageRegistrationResult> RegisterAsync(string sealRecordPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sealRecordPath);
        var builder = builders.FirstOrDefault(b => b.Os == VmGuestOs.Linux);
        if (builder is null)
        {
            return new GoldenImageRegistrationResult(GoldenImageRegistration.Refused, "No Linux image builder is installed to verify the image.");
        }

        ImageSealRecord record;
        try
        {
            record = ImageSealRecordJson.Load(await File.ReadAllTextAsync(sealRecordPath, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return new GoldenImageRegistrationResult(GoldenImageRegistration.Refused, $"The seal record cannot be read: {ex.GetType().Name}.");
        }

        var existing = await images.GetGoldenImageAsync(record.ImageId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return string.Equals(existing.Sha256, record.Sha256, StringComparison.Ordinal)
                ? new GoldenImageRegistrationResult(GoldenImageRegistration.AlreadyRegistered, "The image is already registered.", record.ImageId)
                : new GoldenImageRegistrationResult(GoldenImageRegistration.Refused, "A row with this image id exists with a different hash; it is left as it is.", record.ImageId);
        }

        var verified = await builder.VerifyAsync(sealRecordPath, record.GuestAgentVersion, cancellationToken).ConfigureAwait(false);
        if (verified.Outcome != GuestImageBuildOutcome.Verified)
        {
            return new GoldenImageRegistrationResult(GoldenImageRegistration.Refused, "The image did not verify: " + verified.Message, record.ImageId);
        }

        try
        {
            await writer.InsertGoldenImageAsync(
                new GoldenImageRecord(record.ImageId, VmOs.Linux, record.Version, record.Sha256, record.GuestAgentVersion, GoldenImageState.Ready, clock.GetUtcNow(), VmBackendKeys.Kvm),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Typically a second image with the same OS and version; the type only, never row text.
            return new GoldenImageRegistrationResult(GoldenImageRegistration.Refused, $"The row could not be written ({ex.GetType().Name}); an image with this OS and version may already exist.", record.ImageId);
        }

        return new GoldenImageRegistrationResult(GoldenImageRegistration.Registered, $"Registered image {record.ImageId:N} (version {record.Version}).", record.ImageId);
    }
}
