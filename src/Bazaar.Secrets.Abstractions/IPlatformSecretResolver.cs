namespace Bazaar.Server.Secrets;

/// <summary>
/// An operating-system secret resolver (for example <c>dpapi:</c> on Windows or <c>systemd-creds:</c> on Linux). A platform
/// provider registers one behind its own platform guard; <c>SecretsComponent</c> composes whichever were registered and fails
/// closed when none is.
/// </summary>
public interface IPlatformSecretResolver : ISecretResolver
{
}
