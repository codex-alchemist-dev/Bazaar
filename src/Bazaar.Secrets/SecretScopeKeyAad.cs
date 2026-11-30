namespace Bazaar.Secrets;

/// <summary>The associated data that binds a scope's wrapped data key to its scope and to the KEK that wrapped it. One definition for the store and for the KEK re-wrap.</summary>
public static class SecretScopeKeyAad
{
    /// <summary>Associated data for the data key of <paramref name="scopeKey"/> wrapped under KEK <paramref name="kekId"/>.</summary>
    public static byte[] For(string scopeKey, string kekId) => SecretCrypto.DataKeyAad(scopeKey, kekId);
}
