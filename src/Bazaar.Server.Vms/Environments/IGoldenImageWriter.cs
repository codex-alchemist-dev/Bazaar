namespace Bazaar.Server.Vms.Environments;

/// <summary>
/// Writes a golden image row (<c>golden_image</c>). The one caller is the image build module's registrar, which has verified the sealed
/// image first (doc 16, "Golden image build"). <see cref="IEnvironmentRepository"/>'s production class implements it.
/// </summary>
public interface IGoldenImageWriter
{
    /// <summary>Inserts the image. Throws when the id, or the OS and version pair, already exists.</summary>
    Task InsertGoldenImageAsync(GoldenImageRecord image, CancellationToken ct = default);
}
