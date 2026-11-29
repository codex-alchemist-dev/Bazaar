using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.TalentPool;

/// <summary>The tool-list hash that keys a tool-grant approval. Pure logic, shared by the approver and the stores.</summary>
public static class TalentToolGrantHash
{
    /// <summary>Lowercase hex SHA-256 of the sorted tool list, so order does not matter and any change needs a new approval.</summary>
    public static string ToolsSha(IEnumerable<string> tools) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', tools.Order(StringComparer.Ordinal)))));
}
