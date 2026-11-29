namespace Bazaar.Server.VmTransport.HyperVSocket.Tests;

/// <summary>Longest any single wait in these tests may take. Only a hang reaches it.</summary>
internal static class Bound
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    public static Task<T> WithinAsync<T>(this Task<T> task) => task.WaitAsync(Wait);

    public static Task WithinAsync(this Task task) => task.WaitAsync(Wait);
}
