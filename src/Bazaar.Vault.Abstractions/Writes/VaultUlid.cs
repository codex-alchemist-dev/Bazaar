namespace Bazaar.Server.Vault.Writes;

/// <summary>Front-matter id helpers shared by the Vault writer and the callers that render Vault Markdown (doc 18).</summary>
public static class VaultUlid
{
    /// <summary>
    /// The 26-character Crockford base32 form of a document id (doc 18: front-matter ids are ULIDs). The 128 bits are
    /// read big-endian from the id's text form, so a time-ordered UUID v7 keeps its time order.
    /// </summary>
    public static string ToUlid(Guid id)
    {
        const string alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        var value = new System.Numerics.BigInteger(Convert.FromHexString(id.ToString("N")), isUnsigned: true, isBigEndian: true);
        var chars = new char[26];
        for (var i = chars.Length - 1; i >= 0; i--)
        {
            chars[i] = alphabet[(int)(value & 31)];
            value >>= 5;
        }

        return new string(chars);
    }
}
