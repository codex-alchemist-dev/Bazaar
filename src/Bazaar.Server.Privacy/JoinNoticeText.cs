using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Privacy;

/// <summary>
/// The join notice wording. COUNSEL TEXT OPEN: this is neutral placeholder text that only states the three facts doc 32 section 9
/// names (what is recorded, the owner can read DMs, agents process messages). It is not legal text and must be replaced with
/// counsel-approved wording before any public release; replacing it changes <see cref="Version"/> and <see cref="Hash"/>.
/// </summary>
public static class JoinNoticeText
{
    public const string Version = "placeholder-0";

    public const string Text =
        "[Placeholder, counsel text OPEN] This workspace records the group chats and activity you take part in. " +
        "The owner can read direct messages. AI agents process messages in the chats they belong to.";

    public static string Hash { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Text)));
}
