using System.IO.Compression;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// The outbound archive-bomb check (doc 76 section 5.3, Resibo's symmetric bomb check): every zip a provider writes passes the
/// same size, entry-count and expansion-ratio limits that doc 44 section 8.3 applies to inbound archives, plus the entry-name path
/// rules, so a corrupt or hostile record set cannot produce an export that is itself a bomb for the reader. Sizes are read from the
/// archive's directory, which the first-party writer produced in this process.
/// </summary>
internal static class OutboundArchiveCheck
{
    /// <summary>True when the file is an archive this check covers (by media type or <c>.zip</c> extension).</summary>
    public static bool IsArchive(ExportFileRef file) =>
        file.MediaType.Equals("application/zip", StringComparison.OrdinalIgnoreCase)
        || file.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns null when the archive passes, otherwise the error code.</summary>
    public static string? Check(Stream archive, long archiveBytes, ExportFrameworkOptions limits)
    {
        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > limits.OutboundMaxEntries)
            {
                return ExportErrorCodes.ArchiveBomb;
            }

            long expanded = 0;
            foreach (var entry in zip.Entries)
            {
                if (!ExportPaths.IsSafe(entry.FullName.TrimEnd('/')))
                {
                    return ExportErrorCodes.ArchiveBomb;
                }

                if (entry.Length > limits.MaxRunBytes)
                {
                    return ExportErrorCodes.ArchiveBomb;
                }

                expanded += entry.Length;
                if (expanded > limits.MaxRunBytes)
                {
                    return ExportErrorCodes.ArchiveBomb;
                }

                // Per entry ratio, so one hugely compressible file cannot hide among incompressible ones.
                if (entry.CompressedLength > 0 && entry.Length / entry.CompressedLength > limits.OutboundMaxExpansionRatio)
                {
                    return ExportErrorCodes.ArchiveBomb;
                }

                if (entry.CompressedLength == 0 && entry.Length > 0)
                {
                    return ExportErrorCodes.ArchiveBomb;
                }
            }

            return expanded / Math.Max(1, archiveBytes) > limits.OutboundMaxExpansionRatio ? ExportErrorCodes.ArchiveBomb : null;
        }
        catch (InvalidDataException)
        {
            return ExportErrorCodes.ArchiveInvalid;
        }
    }
}
